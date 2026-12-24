using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Candidates;

/// <summary>The "Recruitment" section.</summary>
public sealed class RecruitmentSettings
{
    /// <summary>How long after a rejection the same person waits before applying to the company again. 0 = no wait.</summary>
    public int ReapplyMonths { get; set; } = 6;

    /// <summary>An application untouched for this long counts as overdue.</summary>
    public int OverdueDays { get; set; } = 3;

    /// <summary>Interviewers are reminded about missing feedback this often. 0 turns it off.</summary>
    public int FeedbackReminderDays { get; set; } = 1;

    /// <summary>How long a candidate can use an upload link.</summary>
    public int UploadLinkDays { get; set; } = 7;

    /// <summary>Suggested time for the answer to a letter. HR can change it for each letter.</summary>
    public int LetterValidDays { get; set; } = 7;

    /// <summary>HR is reminded this many days before somebody joins. 0 turns joining reminders off.</summary>
    public int JoiningReminderDays { get; set; } = 3;

    /// <summary>Limits of the requisition ageing report, in days since approval.</summary>
    public int[]? AgeingDays { get; set; }
}

public static class ConsentMethods
{
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["Email"] = "By email", ["Phone"] = "By phone", ["InPerson"] = "In person", ["Written"] = "Signed form", ["JobPortal"] = "Through the job portal", ["Referrer"] = "Through the referring employee"
    };
}

/// <summary>Sources that need to know which employee is meant.</summary>
public static class SourceCodes
{
    public const string Referral = "REFERRAL";
    public const string Internal = "INTERNAL";
}

public sealed class CandidateQuery : ListQuery
{
    /// <summary>Words anywhere in the current resume.</summary>
    public string? Keywords { get; set; }
    public string? Skill { get; set; }
    public string? Designation { get; set; }
    public string? Qualification { get; set; }
    public string? Location { get; set; }
    public decimal? MinExperience { get; set; }
    public decimal? MaxExperience { get; set; }
    public int? SourceId { get; set; }
    public int? MaxNotice { get; set; }
    public decimal? MinCtc { get; set; }
    public decimal? MaxCtc { get; set; }
    public DateOnly? AvailableBy { get; set; }
    /// <summary>"active": in at least one running application. "none": in no running application.</summary>
    public string? Applications { get; set; }

    /// <summary>How many of the less common filters are in use; the page opens them when there are any.</summary>
    public int ExtraFilters => new object?[] { Skill, Designation, Qualification, Location, MinExperience, MaxExperience, MaxNotice, MinCtc, MaxCtc, AvailableBy }.Count(v => v is not null);
}

public sealed class CandidateRow
{
    public int CandidateId { get; set; }
    public string CandidateNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Mobile { get; set; }
    public string? CurrentCompany { get; set; }
    public string? CurrentDesignation { get; set; }
    public decimal? TotalExperience { get; set; }
    public string? CurrentLocation { get; set; }
    public int? NoticeDays { get; set; }
    public decimal? ExpectedCtc { get; set; }
    public string SourceName { get; set; } = "";
    public string? Skills { get; set; }
    public bool HasResume { get; set; }
    public bool HasConsent { get; set; }
    public int ActiveApplications { get; set; }
    public DateTime CreatedOn { get; set; }
}

public sealed class CandidateForm : IValidatableObject
{
    public int CandidateId { get; set; }
    public int RowVersion { get; set; }
    public int ProfileVersion { get; set; }

    [Display(Name = "Full name"), Required(ErrorMessage = "Enter the full name."), StringLength(150)] public string? FullName { get; set; }
    [Display(Name = "Email"), StringLength(254), EmailAddress(ErrorMessage = "Enter a valid email address.")] public string? Email { get; set; }
    [Display(Name = "Mobile number"), StringLength(20)] public string? Mobile { get; set; }
    [Display(Name = "Current company"), StringLength(150)] public string? CurrentCompany { get; set; }
    [Display(Name = "Current designation"), StringLength(150)] public string? CurrentDesignation { get; set; }
    [Display(Name = "Total experience (years)"), Range(0, 60, ErrorMessage = "Enter 0 to 60 years.")] public decimal? TotalExperience { get; set; }
    [Display(Name = "Relevant experience (years)"), Range(0, 60, ErrorMessage = "Enter 0 to 60 years.")] public decimal? RelevantExperience { get; set; }
    [Display(Name = "Education"), StringLength(300)] public string? Education { get; set; }
    [Display(Name = "Qualifications and certificates"), StringLength(300)] public string? Qualification { get; set; }
    [Display(Name = "Skills"), StringLength(1000)] public string? Skills { get; set; }
    [Display(Name = "Current location"), StringLength(100)] public string? CurrentLocation { get; set; }
    [Display(Name = "Preferred location"), StringLength(100)] public string? PreferredLocation { get; set; }
    [Display(Name = "Current CTC (₹ a year)"), Range(0, 999_999_999, ErrorMessage = "Enter a yearly amount in rupees.")] public decimal? CurrentCtc { get; set; }
    [Display(Name = "Expected CTC (₹ a year)"), Range(0, 999_999_999, ErrorMessage = "Enter a yearly amount in rupees.")] public decimal? ExpectedCtc { get; set; }
    [Display(Name = "Notice period (days)"), Range(0, 365, ErrorMessage = "Enter 0 to 365 days.")] public int? NoticeDays { get; set; }
    [Display(Name = "Available from")] public DateOnly? AvailableFrom { get; set; }
    [Display(Name = "Source"), Required(ErrorMessage = "Choose where the candidate came from.")] public int? SourceId { get; set; }
    public int? SourceEmployeeId { get; set; }
    public string? SourceEmployeeLabel { get; set; }

    // Only when registering.
    [Display(Name = "Consent received")] public string? ConsentMethod { get; set; }
    [Display(Name = "Consent date")] public DateOnly? ConsentDate { get; set; }
    [Display(Name = "Add to job")] public int? JobId { get; set; }

    /// <summary>The answer to a duplicate warning: "Use" the existing person, or keep a "Separate" record.</summary>
    public string? DuplicateChoice { get; set; }
    [Display(Name = "Why is this a different person?"), StringLength(500)] public string? SeparateReason { get; set; }

    public bool CanSeeCtc { get; set; } // Set by the service

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (RelevantExperience > TotalExperience) yield return new ValidationResult("Relevant experience cannot be more than the total.", [nameof(RelevantExperience)]);
        if (RelevantExperience is not null && TotalExperience is null) yield return new ValidationResult("Enter the total experience too.", [nameof(TotalExperience)]);
        if (ConsentDate is not null && ConsentMethod is null) yield return new ValidationResult("Choose how the consent was received.", [nameof(ConsentMethod)]);
    }
}

/// <summary>Someone already in RMS with the same email or mobile. A person known only to another company stays unnamed.</summary>
public sealed class DuplicateMatch
{
    public int CandidateId { get; set; }
    public string CandidateNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public bool SameEmail { get; set; }
    public bool SameMobile { get; set; }
    /// <summary>Known to the selected company.</summary>
    public bool IsHere { get; set; }

    public string MatchedOn => SameEmail && SameMobile ? "Both" : SameEmail ? "Email" : "Mobile";
    public string MatchedText => MatchedOn switch { "Both" => "email address and mobile number", "Email" => "email address", _ => "mobile number" };
}

/// <summary>The save stopped because the person may exist already. The form shows the choices.</summary>
public sealed class DuplicateFoundException(IReadOnlyList<DuplicateMatch> matches) : BusinessRuleException("This person may already be registered. Choose below how to continue.")
{
    public IReadOnlyList<DuplicateMatch> Matches { get; } = matches;
}

public sealed class CandidateDetail
{
    public int CandidateId { get; set; }
    public int? MergedIntoId { get; set; }
    public int CompanyId { get; set; }
    public string CandidateNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Mobile { get; set; }
    public string? CurrentCompany { get; set; }
    public string? CurrentDesignation { get; set; }
    public decimal? TotalExperience { get; set; }
    public decimal? RelevantExperience { get; set; }
    public string? Education { get; set; }
    public string? Qualification { get; set; }
    public string? CurrentLocation { get; set; }
    public string? PreferredLocation { get; set; }
    public decimal? CurrentCtc { get; set; }
    public decimal? ExpectedCtc { get; set; }
    public int? NoticeDays { get; set; }
    public DateOnly? AvailableFrom { get; set; }
    public string SourceName { get; set; } = "";
    public string? SourceEmployeeName { get; set; }
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";

    // Filled in by the service.
    public List<string> Skills { get; set; } = [];
    public List<ResumeRow> Resumes { get; set; } = [];
    public List<ConsentRow> Consents { get; set; } = [];
    public List<CandidateApplicationRow> Applications { get; set; } = [];
    public List<TimelineEvent> Timeline { get; set; } = [];
    public bool CanSeeCtc { get; set; }
    public bool CanManage { get; set; }
    public bool HasOpenDuplicate { get; set; }

    public ResumeRow? Resume => Resumes.FirstOrDefault(r => r.IsCurrent);
    public ConsentRow? Consent => Consents.FirstOrDefault(c => c.WithdrawnOn is null);

    /// <summary>What recruiters will need before this person can move far.</summary>
    public List<string> Missing
    {
        get
        {
            var missing = new List<string>();
            if (Consent is null) missing.Add(Consents.Count > 0 ? "Consent was withdrawn. Applications cannot move to interviews." : "Consent is not recorded. It is needed before interviews.");
            if (Resume is null) missing.Add("No resume is uploaded.");
            if (Email is null) missing.Add("No email address.");
            if (Mobile is null) missing.Add("No mobile number.");
            if (TotalExperience is null) missing.Add("Total experience is not filled in.");
            if (NoticeDays is null) missing.Add("Notice period is not filled in.");
            return missing;
        }
    }
}

public sealed class ResumeRow
{
    public int ResumeId { get; set; }
    public int VersionNo { get; set; }
    public Guid FileId { get; set; }
    public bool IsCurrent { get; set; }
    public bool HasText { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime UploadedOn { get; set; }
    public string UploadedByName { get; set; } = "";
    public bool IsPdf => ContentType == "application/pdf";
    public string SizeText => SizeBytes < 1024 * 1024 ? $"{Math.Max(1, SizeBytes / 1024)} KB" : $"{SizeBytes / 1048576m:0.0} MB";
}

public sealed class ConsentRow
{
    public int ConsentId { get; set; }
    public int VersionNo { get; set; }
    public string Method { get; set; } = "";
    public DateOnly GivenOn { get; set; }
    public string RecordedByName { get; set; } = "";
    public DateTime? WithdrawnOn { get; set; }
    public string? WithdrawnReason { get; set; }
}

public sealed class CandidateApplicationRow
{
    public int ApplicationId { get; set; }
    public string ApplicationNo { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string JobNo { get; set; } = "";
    public string Pipeline { get; set; } = "";
    public string? ClosingReason { get; set; }
    public DateTime AppliedOn { get; set; }
    public bool CanOpen { get; set; }
}

public sealed class ConsentForm
{
    public int CandidateId { get; set; }
    [Display(Name = "Consent received"), Required(ErrorMessage = "Choose how the consent was received.")] public string? Method { get; set; }
    [Display(Name = "Date"), Required(ErrorMessage = "Enter the date.")] public DateOnly? GivenOn { get; set; }
}

/// <summary>One line of an activity timeline.</summary>
public sealed class TimelineEvent
{
    public long EventId { get; set; }
    public string EventType { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
    public string? ApplicationNo { get; set; }
    public string UserName { get; set; } = "";
    public DateTime CreatedOn { get; set; }
}

public sealed class DuplicateRow
{
    public int DuplicateId { get; set; }
    public string MatchedOn { get; set; } = "";
    public string Reason { get; set; } = "";
    public string ReportedBy { get; set; } = "";
    public DateTime CreatedOn { get; set; }
    public int FirstCandidateId { get; set; }
    public int SecondCandidateId { get; set; }
    public DuplicatePerson First { get; set; } = new();
    public DuplicatePerson Second { get; set; } = new();
}

public sealed class DuplicatePerson
{
    public int CandidateId { get; set; }
    public string CandidateNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Mobile { get; set; }
    public string? CurrentCompany { get; set; }
    public string? CurrentDesignation { get; set; }
    public bool IsHere { get; set; }
    public int Applications { get; set; }
    public DateTime CreatedOn { get; set; }
}

public sealed class DuplicateDecisionForm
{
    public int DuplicateId { get; set; }
    /// <summary>The record that stays when merging. Empty: they are different people.</summary>
    public int? KeepCandidateId { get; set; }
    [Display(Name = "Note"), StringLength(500)] public string? Note { get; set; }
}
