using JobBoard.Domain.Enums;
using JobBoard.Domain.Rules;
using System.Net.Mail;

namespace JobBoard.Infrastructure.Seeding
{
    // Checks demo-data.json against the same rules the API enforces (lengths, URLs, skills, status
    // transitions) plus the file's own consistency (keys resolve, dates make sense). The seeder refuses
    // to run on a file with errors, and a unit test runs this on every `dotnet test`.
    public static class DemoDataValidator
    {
        public static List<string> Validate(DemoData data)
        {
            var errors = new List<string>();
            void Check(bool ok, string message) { if (!ok) errors.Add(message); }

            // ---------- Accounts ----------
            var allEmails = data.Employers.Select(e => e.Email).Concat(data.Candidates.Select(c => c.Email)).ToList();
            foreach (var email in allEmails)
            {
                Check(MailAddress.TryCreate(email, out _), $"Invalid email '{email}'.");
            }
            foreach (var dup in allEmails.GroupBy(e => e, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                Check(false, $"Email '{dup.Key}' is used more than once.");
            }
            Check(data.Employers.Count(e => e.IsPublicDemo) == 1, "Exactly one employer must have isPublicDemo = true.");
            Check(data.Candidates.Count(c => c.IsPublicDemo) == 1, "Exactly one candidate must have isPublicDemo = true.");

            // ---------- Employers ----------
            CheckUniqueKeys(data.Employers.Select(e => e.Key), "employer", errors);
            foreach (var e in data.Employers)
            {
                var at = $"Employer '{e.Key}'";
                Check(IsText(e.CompanyName, 150), $"{at}: companyName is required, max 150.");
                Check(e.Website == null || IsHttpUrl(e.Website), $"{at}: website must be an http(s) URL.");
                Check(Fits(e.Website, 200) && Fits(e.About, 2000) && Fits(e.City, 100), $"{at}: a field is too long.");
            }

            // ---------- Jobs ----------
            CheckUniqueKeys(data.Jobs.Select(j => j.Key), "job", errors);
            var employerKeys = data.Employers.Select(e => e.Key).ToHashSet();
            foreach (var j in data.Jobs)
            {
                var at = $"Job '{j.Key}'";
                Check(employerKeys.Contains(j.Employer), $"{at}: unknown employer '{j.Employer}'.");
                Check(IsText(j.Title, 100), $"{at}: title is required, max 100.");
                Check(IsText(j.Description, 1000), $"{at}: description is required, max 1000.");
                Check(Fits(j.SalaryRange, 100) && Fits(j.City, 100), $"{at}: salaryRange/city too long.");
                Check(Enum.IsDefined(j.JobType) && Enum.IsDefined(j.JobLocation) && Enum.IsDefined(j.ExperienceLevel), $"{at}: undefined enum value.");
                Check(j.PostedDaysAgo >= 0, $"{at}: postedDaysAgo can't be negative.");
                Check(j.ClosedDaysAgo == null || (j.ClosedDaysAgo >= 0 && j.ClosedDaysAgo <= j.PostedDaysAgo),
                    $"{at}: closedDaysAgo must be between 0 and postedDaysAgo.");
                Check(j.DeadlineInDays == null || -j.DeadlineInDays < j.PostedDaysAgo, $"{at}: deadline is before the job was posted.");
                CheckSkills(j.Skills, at, errors, required: true);
            }
            foreach (var dup in data.Jobs.GroupBy(j => (j.Employer, j.Title)).Where(g => g.Count() > 1))
            {
                // The seeder recognises an already-seeded job by employer + title.
                Check(false, $"Employer '{dup.Key.Employer}' has two jobs titled '{dup.Key.Title}'.");
            }

            // ---------- Candidates ----------
            CheckUniqueKeys(data.Candidates.Select(c => c.Key), "candidate", errors);
            foreach (var c in data.Candidates)
            {
                var at = $"Candidate '{c.Key}'";
                Check(IsText(c.FullName, 100), $"{at}: fullName is required, max 100.");
                Check(Fits(c.Headline, 150) && Fits(c.Summary, 2000) && Fits(c.City, 100) && Fits(c.Country, 100) && Fits(c.CvUrl, 500),
                    $"{at}: a field is too long.");
                Check(c.CvUrl == null || IsHttpUrl(c.CvUrl), $"{at}: cvUrl must be an http(s) URL.");
                Check(c.YearsOfExperience is null or (>= 0 and <= 60), $"{at}: yearsOfExperience must be 0..60.");
                CheckSkills(c.Skills, at, errors, required: false);
                foreach (var ed in c.Education)
                {
                    Check(IsText(ed.Institution, 200) && IsText(ed.Degree, 150) && IsText(ed.FieldOfStudy, 150) && Fits(ed.Description, 2000),
                        $"{at}: education '{ed.Institution}' has a missing or too long field.");
                    Check(ed.EndDate == null || ed.EndDate >= ed.StartDate, $"{at}: education '{ed.Institution}' ends before it starts.");
                }
            }

            // ---------- Applications ----------
            var jobs = data.Jobs.ToDictionary(j => j.Key);
            var candidateKeys = data.Candidates.Select(c => c.Key).ToHashSet();
            foreach (var a in data.Applications)
            {
                var at = $"Application '{a.Candidate}' -> '{a.Job}'";
                Check(candidateKeys.Contains(a.Candidate), $"{at}: unknown candidate.");
                Check(Fits(a.CoverLetter, 4000), $"{at}: coverLetter max 4000.");
                if (jobs.TryGetValue(a.Job, out var job))
                {
                    // The same rules the API applies when someone applies.
                    Check(a.AppliedDaysAgo >= 0 && a.AppliedDaysAgo <= job.PostedDaysAgo, $"{at}: applied before the job was posted.");
                    Check(job.ClosedDaysAgo == null || a.AppliedDaysAgo > job.ClosedDaysAgo, $"{at}: applied after the job was closed.");
                    Check(job.DeadlineInDays == null || -a.AppliedDaysAgo < job.DeadlineInDays, $"{at}: applied after the deadline.");
                }
                else
                {
                    Check(false, $"{at}: unknown job.");
                }

                var pathError = CheckPath(a.Path);
                Check(pathError == null, $"{at}: {pathError}");
            }
            foreach (var dup in data.Applications.GroupBy(a => (a.Candidate, a.Job)).Where(g => g.Count() > 1))
            {
                Check(false, $"'{dup.Key.Candidate}' applies to '{dup.Key.Job}' twice.");
            }

            return errors;
        }

        // Walks the path from Applied using ApplicationStatusRules. Null when every step is allowed.
        public static string? CheckPath(IReadOnlyList<ApplicationStatus> path)
        {
            var current = ApplicationStatus.Applied;
            for (var i = 0; i < path.Count; i++)
            {
                var next = path[i];
                var allowed = next == ApplicationStatus.Withdrawn
                    ? ApplicationStatusRules.CanWithdraw(current)
                    : ApplicationStatusRules.CanEmployerMove(current, next);
                if (!allowed)
                {
                    return $"status step {current} -> {next} is not allowed.";
                }
                current = next;
            }
            return null;
        }

        private static void CheckSkills(List<string> skills, string at, List<string> errors, bool required)
        {
            var cleaned = SkillNameRules.CleanList(skills);
            if (required && cleaned.Count == 0) errors.Add($"{at}: needs at least one skill.");
            if (cleaned.Count > SkillNameRules.MaxSkillsPerItem) errors.Add($"{at}: more than {SkillNameRules.MaxSkillsPerItem} skills.");
            if (cleaned.Count != skills.Count) errors.Add($"{at}: skills contain blanks or repeats.");
            foreach (var s in cleaned.Where(s => s.Length > SkillNameRules.MaxLength)) errors.Add($"{at}: skill '{s}' is too long.");
        }

        private static void CheckUniqueKeys(IEnumerable<string> keys, string kind, List<string> errors)
        {
            foreach (var key in keys)
            {
                if (string.IsNullOrWhiteSpace(key)) errors.Add($"A {kind} has no key.");
            }
            foreach (var dup in keys.GroupBy(k => k).Where(g => g.Count() > 1))
            {
                errors.Add($"Duplicate {kind} key '{dup.Key}'.");
            }
        }

        private static bool IsText(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;

        private static bool Fits(string? value, int max) => value == null || value.Length <= max;

        private static bool IsHttpUrl(string value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
