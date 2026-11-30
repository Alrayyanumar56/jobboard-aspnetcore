using JobBoard.Domain.Enums;

namespace JobBoard.Infrastructure.Seeding
{
    // The shape of Seeding/demo-data.json. Records refer to each other by a short "key" (never by
    // database id), and every date is an offset from the moment of seeding, so the data looks fresh
    // whenever it is seeded. DemoDataValidator checks the file against the domain rules.
    public class DemoData
    {
        public List<DemoEmployer> Employers { get; set; } = new();
        public List<DemoJob> Jobs { get; set; } = new();
        public List<DemoCandidate> Candidates { get; set; } = new();
        public List<DemoApplication> Applications { get; set; } = new();
    }

    public class DemoEmployer
    {
        public string Key { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;

        // The one account per role that is advertised for people to log in with.
        // Lockout is switched off for it, so strangers can't lock it with wrong passwords.
        public bool IsPublicDemo { get; set; }

        public string CompanyName { get; set; } = string.Empty;
        public string? Website { get; set; }
        public string? About { get; set; }
        public string? City { get; set; }
    }

    public class DemoJob
    {
        public string Key { get; set; } = string.Empty;

        // DemoEmployer.Key of the owner.
        public string Employer { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public JobType JobType { get; set; }
        public Location JobLocation { get; set; }
        public string? City { get; set; }
        public ExperienceLevel ExperienceLevel { get; set; }
        public string? SalaryRange { get; set; }
        public int PostedDaysAgo { get; set; }

        // Days from now; negative = the deadline has already passed. Null = no deadline.
        public int? DeadlineInDays { get; set; }

        // Null = open.
        public int? ClosedDaysAgo { get; set; }

        public List<string> Skills { get; set; } = new();
    }

    public class DemoCandidate
    {
        public string Key { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public bool IsPublicDemo { get; set; }

        public string FullName { get; set; } = string.Empty;
        public string? Headline { get; set; }
        public string? Summary { get; set; }
        public string? City { get; set; }
        public string? Country { get; set; }
        public string? CvUrl { get; set; }
        public int? YearsOfExperience { get; set; }
        public ExperienceLevel? ExperienceLevel { get; set; }
        public List<string> Skills { get; set; } = new();
        public List<DemoEducation> Education { get; set; } = new();
    }

    public class DemoEducation
    {
        public string Institution { get; set; } = string.Empty;
        public string Degree { get; set; } = string.Empty;
        public string FieldOfStudy { get; set; } = string.Empty;
        public DateOnly StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
        public string? Description { get; set; }
    }

    public class DemoApplication
    {
        // DemoCandidate.Key and DemoJob.Key.
        public string Candidate { get; set; } = string.Empty;
        public string Job { get; set; } = string.Empty;

        public int AppliedDaysAgo { get; set; }
        public string? CoverLetter { get; set; }

        // The status changes AFTER "Applied", in order, e.g. ["UnderReview", "Shortlisted"].
        // Empty = still Applied. Every step must be allowed by ApplicationStatusRules.
        public List<ApplicationStatus> Path { get; set; } = new();
    }
}
