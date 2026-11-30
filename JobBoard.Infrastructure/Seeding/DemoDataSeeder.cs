using JobBoard.Domain.Entities;
using JobBoard.Domain.Enums;
using JobBoard.Domain.Rules;
using JobBoard.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobBoard.Infrastructure.Seeding
{
    // What one seeding run did.
    public record DemoSeedSummary(int UsersCreated, int ProfilesCreated, int JobsCreated, int ApplicationsCreated, int SkillsCreated);

    // Fills the database with the demo data in demo-data.json. Run on purpose with
    // `dotnet run --project JobBoard.Api -- --seed-demo-data`; normal startup never calls it.
    //
    // It writes through UserManager (accounts) and the DbContext (everything else) instead of the API
    // handlers, because demo data needs dates in the past and the handlers always stamp "now".
    // The domain rules still apply: the file is validated first (status paths against
    // ApplicationStatusRules, skill names through SkillNameRules) and nothing is written if it fails.
    //
    // Safe to run again: everything that already exists is skipped (accounts by email, profiles by
    // owner, jobs by employer + title, applications by job + candidate).
    public class DemoDataSeeder
    {
        private readonly ApplicationDbContext dbContext;
        private readonly UserManager<ApplicationUser> userManager;
        private readonly ILogger<DemoDataSeeder> logger;

        public DemoDataSeeder(ApplicationDbContext dbContext, UserManager<ApplicationUser> userManager, ILogger<DemoDataSeeder> logger)
        {
            this.dbContext = dbContext;
            this.userManager = userManager;
            this.logger = logger;
        }

        public async Task<DemoSeedSummary> SeedAsync(string password, DateTimeOffset now)
        {
            var data = DemoDataLoader.Load();
            var errors = DemoDataValidator.Validate(data);
            if (errors.Count > 0)
            {
                throw new InvalidOperationException("demo-data.json is invalid:\n- " + string.Join("\n- ", errors));
            }

            // 1. Accounts. UserManager saves each one itself, so this part is not in the transaction
            //    below; it is skip-if-exists, so a failed run can simply be run again.
            var usersCreated = 0;
            var employerIds = new Dictionary<string, string>();
            foreach (var e in data.Employers)
            {
                var (id, created) = await EnsureUser(e.Email, UserRole.Employer, e.IsPublicDemo, password);
                employerIds[e.Key] = id;
                usersCreated += created ? 1 : 0;
            }
            var candidateIds = new Dictionary<string, string>();
            foreach (var c in data.Candidates)
            {
                var (id, created) = await EnsureUser(c.Email, UserRole.JobSeeker, c.IsPublicDemo, password);
                candidateIds[c.Key] = id;
                usersCreated += created ? 1 : 0;
            }

            // 2. Everything else: one transaction, all or nothing. Inside the execution strategy because
            //    the DbContext retries transient errors (same pattern as the repositories).
            var strategy = dbContext.Database.CreateExecutionStrategy();
            var summary = await strategy.ExecuteAsync(async () =>
            {
                dbContext.ChangeTracker.Clear();
                await using var transaction = await dbContext.Database.BeginTransactionAsync();

                var skillsCreated = 0;
                var skillIds = await EnsureSkills(data, () => skillsCreated++);
                var profilesCreated = 0;

                // Employer profiles
                foreach (var e in data.Employers)
                {
                    var ownerId = employerIds[e.Key];
                    if (await dbContext.EmployerProfile.AnyAsync(p => p.EmployerId == ownerId))
                    {
                        continue;
                    }
                    dbContext.EmployerProfile.Add(new EmployerProfile
                    {
                        EmployerId = ownerId,
                        CompanyName = e.CompanyName,
                        Website = e.Website,
                        About = e.About,
                        City = e.City,
                        CreatedAt = now.AddDays(-60),
                        UpdatedAt = now.AddDays(-60)
                    });
                    profilesCreated++;
                }
                await dbContext.SaveChangesAsync();

                // Jobs (+ skill links)
                var jobsCreated = 0;
                var jobIds = new Dictionary<string, int>();
                foreach (var j in data.Jobs)
                {
                    var ownerId = employerIds[j.Employer];
                    var existingId = await dbContext.Job
                        .Where(x => x.EmployerId == ownerId && x.Title == j.Title)
                        .Select(x => (int?)x.Id)
                        .FirstOrDefaultAsync();
                    if (existingId.HasValue)
                    {
                        jobIds[j.Key] = existingId.Value;
                        continue;
                    }

                    var job = new Job
                    {
                        Title = j.Title,
                        Description = j.Description,
                        JobType = j.JobType,
                        JobLocation = j.JobLocation,
                        City = j.City,
                        ExperienceLevel = j.ExperienceLevel,
                        SalaryRange = j.SalaryRange,
                        EmployerId = ownerId,
                        PostedAt = now.AddDays(-j.PostedDaysAgo),
                        ApplicationDeadline = j.DeadlineInDays.HasValue ? now.AddDays(j.DeadlineInDays.Value) : null,
                        ClosedAt = j.ClosedDaysAgo.HasValue ? now.AddDays(-j.ClosedDaysAgo.Value) : null
                    };
                    dbContext.Job.Add(job);
                    await dbContext.SaveChangesAsync();   // gives job.Id for the links

                    dbContext.JobSkill.AddRange(SkillIdsFor(j.Skills, skillIds)
                        .Select(skillId => new JobSkill { JobId = job.Id, SkillId = skillId }));
                    jobIds[j.Key] = job.Id;
                    jobsCreated++;
                }
                await dbContext.SaveChangesAsync();

                // Candidate profiles (+ skill links + education)
                foreach (var c in data.Candidates)
                {
                    var ownerId = candidateIds[c.Key];
                    if (await dbContext.CandidateProfile.AnyAsync(p => p.JobSeekerId == ownerId))
                    {
                        continue;
                    }

                    var profile = new CandidateProfile
                    {
                        JobSeekerId = ownerId,
                        FullName = c.FullName,
                        Headline = c.Headline,
                        Summary = c.Summary,
                        City = c.City,
                        Country = c.Country,
                        CvUrl = c.CvUrl,
                        YearsOfExperience = c.YearsOfExperience,
                        ExperienceLevel = c.ExperienceLevel,
                        CreatedAt = now.AddDays(-50),
                        UpdatedAt = now.AddDays(-50)
                    };
                    dbContext.CandidateProfile.Add(profile);
                    await dbContext.SaveChangesAsync();   // gives profile.Id

                    dbContext.CandidateProfileSkill.AddRange(SkillIdsFor(c.Skills, skillIds)
                        .Select(skillId => new CandidateProfileSkill { CandidateProfileId = profile.Id, SkillId = skillId }));
                    dbContext.CandidateEducation.AddRange(c.Education.Select(ed => new CandidateEducation
                    {
                        CandidateProfileId = profile.Id,
                        Institution = ed.Institution,
                        Degree = ed.Degree,
                        FieldOfStudy = ed.FieldOfStudy,
                        StartDate = ed.StartDate,
                        EndDate = ed.EndDate,
                        Description = ed.Description
                    }));
                    profilesCreated++;
                }
                await dbContext.SaveChangesAsync();

                // Applications (+ one history row per status change)
                var applicationsCreated = 0;
                var jobsByKey = data.Jobs.ToDictionary(j => j.Key);
                foreach (var a in data.Applications)
                {
                    var jobId = jobIds[a.Job];
                    var seekerId = candidateIds[a.Candidate];
                    if (await dbContext.JobApplication.AnyAsync(x => x.JobId == jobId && x.JobSeekerId == seekerId))
                    {
                        continue;
                    }

                    var demoJob = jobsByKey[a.Job];
                    var appliedAt = now.AddDays(-a.AppliedDaysAgo);
                    var steps = StatusTimeline(a, demoJob, appliedAt, now);

                    var application = new JobApplication
                    {
                        JobId = jobId,
                        JobSeekerId = seekerId,
                        ApplicationDate = appliedAt,
                        CoverLetter = a.CoverLetter,
                        Status = a.Path.Count == 0 ? ApplicationStatus.Applied : a.Path[^1],
                        StatusChangedAt = steps.Count == 0 ? appliedAt : steps[^1].At
                    };
                    dbContext.JobApplication.Add(application);
                    await dbContext.SaveChangesAsync();   // gives application.Id for the history

                    var from = ApplicationStatus.Applied;
                    foreach (var (to, at) in steps)
                    {
                        dbContext.JobApplicationStatusHistory.Add(new JobApplicationStatusHistory
                        {
                            JobApplicationId = application.Id,
                            FromStatus = from,
                            ToStatus = to,
                            ChangedAt = at,
                            // Withdrawing is the seeker's move; every other step is the employer's.
                            ChangedByUserId = to == ApplicationStatus.Withdrawn ? seekerId : employerIds[demoJob.Employer]
                        });
                        from = to;
                    }
                    applicationsCreated++;
                }
                await dbContext.SaveChangesAsync();

                await transaction.CommitAsync();
                return new DemoSeedSummary(usersCreated, profilesCreated, jobsCreated, applicationsCreated, skillsCreated);
            });

            logger.LogInformation(
                "Demo data seeded: {Users} users, {Profiles} profiles, {Jobs} jobs, {Applications} applications, {Skills} skills created (existing rows skipped).",
                summary.UsersCreated, summary.ProfilesCreated, summary.JobsCreated, summary.ApplicationsCreated, summary.SkillsCreated);
            return summary;
        }

        // Creates the account with its role if the email isn't registered yet. An existing account is
        // reused only if it already has the expected role, so seeding never changes a real user's role.
        private async Task<(string Id, bool Created)> EnsureUser(string email, UserRole role, bool isPublicDemo, string password)
        {
            var user = await userManager.FindByEmailAsync(email);
            var created = false;
            if (user == null)
            {
                user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
                ThrowIfFailed(await userManager.CreateAsync(user, password), $"create {email}");
                ThrowIfFailed(await userManager.AddToRoleAsync(user, role.ToString()), $"assign role to {email}");
                created = true;
            }
            else if (!await userManager.IsInRoleAsync(user, role.ToString()))
            {
                throw new InvalidOperationException($"{email} already exists without the {role} role; not touching it.");
            }

            // The advertised demo logins are shared with strangers: with lockout on, anyone could lock
            // them for 15 minutes with five wrong passwords. Rate limiting still protects them.
            if (isPublicDemo && await userManager.GetLockoutEnabledAsync(user))
            {
                ThrowIfFailed(await userManager.SetLockoutEnabledAsync(user, false), $"disable lockout for {email}");
            }
            return (user.Id, created);
        }

        // Every skill named anywhere in the file, as normalized name -> Skill.Id, creating missing ones.
        private async Task<Dictionary<string, int>> EnsureSkills(DemoData data, Action onCreated)
        {
            var names = SkillNameRules.CleanList(data.Jobs.SelectMany(j => j.Skills).Concat(data.Candidates.SelectMany(c => c.Skills)));
            var keys = names.Select(SkillNameRules.Normalize).ToList();

            var existing = await dbContext.Skill
                .Where(s => keys.Contains(s.NormalizedName))
                .ToDictionaryAsync(s => s.NormalizedName, s => s.Id);

            var added = new List<Skill>();
            foreach (var name in names)
            {
                var key = SkillNameRules.Normalize(name);
                if (!existing.ContainsKey(key))
                {
                    var skill = new Skill { Name = name, NormalizedName = key };
                    dbContext.Skill.Add(skill);
                    added.Add(skill);
                    onCreated();
                }
            }
            await dbContext.SaveChangesAsync();

            foreach (var skill in added)
            {
                existing[skill.NormalizedName] = skill.Id;
            }
            return existing;
        }

        private static IEnumerable<int> SkillIdsFor(IEnumerable<string> rawNames, Dictionary<string, int> skillIds) =>
            SkillNameRules.CleanList(rawNames).Select(name => skillIds[SkillNameRules.Normalize(name)]);

        // Spreads the status changes evenly between the application date and "the end" (now, or the
        // moment the job was closed), so each history row has a believable, increasing timestamp.
        private static List<(ApplicationStatus To, DateTimeOffset At)> StatusTimeline(
            DemoApplication a, DemoJob job, DateTimeOffset appliedAt, DateTimeOffset now)
        {
            var end = job.ClosedDaysAgo.HasValue ? now.AddDays(-job.ClosedDaysAgo.Value) : now;
            var gap = (end - appliedAt) / (a.Path.Count + 1);
            return a.Path.Select((to, i) => (to, appliedAt + gap * (i + 1))).ToList();
        }

        private static void ThrowIfFailed(IdentityResult result, string what)
        {
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Could not {what}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
            }
        }
    }
}
