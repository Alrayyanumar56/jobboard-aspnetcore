using JobBoard.Domain.Enums;
using JobBoard.Infrastructure.Seeding;

namespace JobBoard.Tests
{
    // The embedded demo-data.json must follow the same rules as the API, so a bad edit fails
    // `dotnet test` instead of failing (or seeding nonsense) at seed time. The second half checks
    // that the validator really catches each kind of mistake.
    public class DemoDataTests
    {
        private static DemoData Load() => DemoDataLoader.Load();

        [Fact]
        public void Demo_data_loads_and_passes_validation()
        {
            var errors = DemoDataValidator.Validate(Load());

            Assert.True(errors.Count == 0, "demo-data.json errors:\n" + string.Join("\n", errors));
        }

        [Fact]
        public void Demo_data_has_the_planned_size()
        {
            var data = Load();

            Assert.Equal(8, data.Employers.Count);
            Assert.Equal(30, data.Jobs.Count);
            Assert.Equal(15, data.Candidates.Count);
            Assert.InRange(data.Applications.Count, 35, 45);
        }

        [Fact]
        public void Demo_data_shows_every_application_status()
        {
            var finalStatuses = Load().Applications
                .Select(a => a.Path.Count == 0 ? ApplicationStatus.Applied : a.Path[^1])
                .ToHashSet();

            Assert.All(Enum.GetValues<ApplicationStatus>(), status => Assert.Contains(status, finalStatuses));
        }

        [Fact]
        public void Demo_data_shows_closed_jobs_passed_deadlines_and_every_location()
        {
            var jobs = Load().Jobs;

            Assert.Contains(jobs, j => j.ClosedDaysAgo != null);
            Assert.Contains(jobs, j => j.DeadlineInDays < 0);
            Assert.Contains(jobs, j => j.DeadlineInDays == null && j.ClosedDaysAgo == null);
            Assert.All(Enum.GetValues<Location>(), l => Assert.Contains(jobs, j => j.JobLocation == l));
        }

        [Fact]
        public void Public_demo_accounts_have_data_to_show()
        {
            var data = Load();
            var employer = data.Employers.Single(e => e.IsPublicDemo);
            var seeker = data.Candidates.Single(c => c.IsPublicDemo);
            var employerJobs = data.Jobs.Where(j => j.Employer == employer.Key).Select(j => j.Key).ToHashSet();

            Assert.True(data.Applications.Count(a => employerJobs.Contains(a.Job)) >= 10);
            Assert.True(data.Applications.Count(a => a.Candidate == seeker.Key) >= 5);
            Assert.EndsWith(".test", employer.Email);
            Assert.EndsWith(".test", seeker.Email);
        }

        // ---------- The validator catches mistakes ----------

        private static DemoData Minimal() => new()
        {
            Employers = [new DemoEmployer { Key = "e", Email = "e@demo.jobboard.test", IsPublicDemo = true, CompanyName = "Test Co" }],
            Candidates = [new DemoCandidate { Key = "c", Email = "c@demo.jobboard.test", IsPublicDemo = true, FullName = "Test Person" }],
            Jobs =
            [
                new DemoJob
                {
                    Key = "j", Employer = "e", Title = "Developer", Description = "Build things.",
                    ExperienceLevel = ExperienceLevel.Junior, PostedDaysAgo = 10, DeadlineInDays = -2, Skills = ["C#"]
                }
            ],
            Applications = [new DemoApplication { Candidate = "c", Job = "j", AppliedDaysAgo = 5 }]
        };

        [Fact]
        public void Minimal_valid_data_passes()
        {
            Assert.Empty(DemoDataValidator.Validate(Minimal()));
        }

        [Fact]
        public void Skipping_a_status_stage_is_caught()
        {
            var data = Minimal();
            data.Applications[0].Path = [ApplicationStatus.Hired];

            Assert.Contains(DemoDataValidator.Validate(data), e => e.Contains("Applied -> Hired"));
        }

        [Fact]
        public void Leaving_a_final_status_is_caught()
        {
            Assert.NotNull(DemoDataValidator.CheckPath([ApplicationStatus.Rejected, ApplicationStatus.UnderReview]));
            Assert.NotNull(DemoDataValidator.CheckPath([ApplicationStatus.Withdrawn, ApplicationStatus.Withdrawn]));
            Assert.Null(DemoDataValidator.CheckPath([ApplicationStatus.UnderReview, ApplicationStatus.Withdrawn]));
        }

        [Fact]
        public void Applying_after_the_deadline_is_caught()
        {
            var data = Minimal();
            data.Applications[0].AppliedDaysAgo = 1;   // deadline was 2 days ago

            Assert.Contains(DemoDataValidator.Validate(data), e => e.Contains("after the deadline"));
        }

        [Fact]
        public void Applying_after_the_job_closed_is_caught()
        {
            var data = Minimal();
            data.Jobs[0].DeadlineInDays = null;
            data.Jobs[0].ClosedDaysAgo = 7;   // applied 5 days ago

            Assert.Contains(DemoDataValidator.Validate(data), e => e.Contains("after the job was closed"));
        }

        [Fact]
        public void Unknown_references_and_duplicate_emails_are_caught()
        {
            var data = Minimal();
            data.Applications[0].Job = "missing";
            data.Candidates[0].Email = data.Employers[0].Email;

            var errors = DemoDataValidator.Validate(data);

            Assert.Contains(errors, e => e.Contains("unknown job"));
            Assert.Contains(errors, e => e.Contains("used more than once"));
        }

        [Fact]
        public void Too_many_or_repeated_skills_are_caught()
        {
            var data = Minimal();
            data.Jobs[0].Skills = Enumerable.Range(1, 21).Select(i => $"Skill {i}").ToList();
            data.Candidates[0].Skills = ["C#", "c#"];

            var errors = DemoDataValidator.Validate(data);

            Assert.Contains(errors, e => e.Contains("more than 20 skills"));
            Assert.Contains(errors, e => e.Contains("blanks or repeats"));
        }

        [Fact]
        public void Non_http_urls_are_caught()
        {
            var data = Minimal();
            data.Employers[0].Website = "ftp://example.com";
            data.Candidates[0].CvUrl = "file:///C:/cv.pdf";

            var errors = DemoDataValidator.Validate(data);

            Assert.Contains(errors, e => e.Contains("website"));
            Assert.Contains(errors, e => e.Contains("cvUrl"));
        }
    }
}
