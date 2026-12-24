using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Candidates;
using RMS.Libraries.Interviews;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Applications;

public static class ApplicationStatus
{
    public const string Applied = "Applied";
    public const string ResumeScreening = "ResumeScreening";
    public const string Clarification = "Clarification";
    public const string HrScreening = "HrScreening";
    public const string Interview = "Interview";
    public const string FinalSelection = "FinalSelection";
    public const string Selected = "Selected";
    public const string Joined = "Joined";
    public const string Backup = "Backup";
    public const string OnHold = "OnHold";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";

    // Shown in the pipeline while the status is Interview. They follow from the interviews and are never stored.
    public const string Shortlisted = "Shortlisted";
    public const string InterviewScheduled = "InterviewScheduled";
    public const string InterviewInProgress = "InterviewInProgress";
    public const string FeedbackPending = "FeedbackPending";

    // Shown while the status is Selected. They follow from the salary proposal, the approvals and the letters.
    public const string Documentation = "Documentation";
    public const string SalaryApproval = "SalaryApproval";
    public const string ManagementApproval = "ManagementApproval";
    public const string OfferPreparation = "OfferPreparation";
    public const string LoiReleased = "LoiReleased";
    public const string LoiAccepted = "LoiAccepted";
    public const string OfferReleased = "OfferReleased";
    public const string JoiningPending = "JoiningPending";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Display = new Dictionary<string, (string, string)>
    {
        [Applied] = ("Applied", "neutral"), [ResumeScreening] = ("Resume screening", "warning"), [Clarification] = ("Clarification needed", "warning"), [HrScreening] = ("HR screening", "warning"),
        [Interview] = ("Interviews", "warning"), [Shortlisted] = ("Shortlisted", "warning"), [InterviewScheduled] = ("Interview scheduled", "warning"), [InterviewInProgress] = ("Interview in progress", "warning"),
        [FeedbackPending] = ("Feedback pending", "warning"), [FinalSelection] = ("Final selection", "warning"), [Selected] = ("Selected", "success"), [Backup] = ("Backup candidate", "neutral"),
        [Documentation] = ("Selected: documentation", "success"), [SalaryApproval] = ("Salary approval", "success"), [ManagementApproval] = ("Management approval", "success"), [OfferPreparation] = ("Offer preparation", "success"),
        [LoiReleased] = ("LOI released", "success"), [LoiAccepted] = ("LOI accepted", "success"), [OfferReleased] = ("Offer released", "success"), [JoiningPending] = ("Joining pending", "success"),
        [Joined] = ("Joined", "success"), [OnHold] = ("On hold", "neutral"), [Rejected] = ("Rejected", "danger"), [Withdrawn] = ("Withdrawn", "neutral")
    };

    /// <summary>Columns of the board, in order. Clarification is a card in the screening column with its own badge.</summary>
    public static readonly string[] Board = [Applied, ResumeScreening, HrScreening, Shortlisted, InterviewScheduled, InterviewInProgress, FeedbackPending, FinalSelection, Selected, Backup, OnHold];

    /// <summary>Every value a pipeline filter accepts.</summary>
    public static readonly string[] Pipeline = [Applied, ResumeScreening, Clarification, HrScreening, Shortlisted, InterviewScheduled, InterviewInProgress, FeedbackPending, FinalSelection, Selected,
        Documentation, SalaryApproval, ManagementApproval, OfferPreparation, LoiReleased, LoiAccepted, OfferReleased, JoiningPending, Joined, Backup, OnHold, Rejected, Withdrawn];

    /// <summary>The stages between selection and joining, in order. Selected means any of them.</summary>
    public static readonly string[] AfterSelection = [Documentation, SalaryApproval, ManagementApproval, OfferPreparation, LoiReleased, LoiAccepted, OfferReleased, JoiningPending];

    /// <summary>The board column a stage belongs to, for a stage named x.pipeline.</summary>
    public const string ColumnSql = """
        CASE WHEN x.pipeline = 'Clarification' THEN 'ResumeScreening'
             WHEN x.pipeline IN ('Documentation', 'SalaryApproval', 'ManagementApproval', 'OfferPreparation', 'LoiReleased', 'LoiAccepted', 'OfferReleased', 'JoiningPending') THEN 'Selected' ELSE x.pipeline END
        """;

    public static string Column(string pipeline) => pipeline == Clarification ? ResumeScreening : AfterSelection.Contains(pipeline) ? Selected : pipeline;

    /// <summary>The stored statuses behind a pipeline filter; null for all. The database finds these with an index before it works out any stage.</summary>
    public static string[]? StatusesOf(string? stage) => stage switch
    {
        null or "Active" => [Applied, ResumeScreening, Clarification, HrScreening, Interview, FinalSelection, Selected, Backup, OnHold],
        "All" => null,
        Shortlisted or InterviewScheduled or InterviewInProgress or FeedbackPending => [Interview],
        _ => [AfterSelection.Contains(stage) ? Selected : stage]
    };

    /// <summary>A stage that is worked out and not stored.</summary>
    public static bool IsDerived(string? stage) => stage is Shortlisted or InterviewScheduled or InterviewInProgress or FeedbackPending || AfterSelection.Contains(stage);

    public static bool IsClosed(string status) => status is Rejected or Withdrawn;

    /// <summary>Nothing more happens in recruitment: rejected, withdrawn or joined.</summary>
    public static bool IsEnded(string status) => IsClosed(status) || status == Joined;

    /// <summary>The pipeline stage of application a, worked out from its status, its live interviews, and after selection from the salary, the approvals and the letters.</summary>
    public const string PipelineSql = """
        CASE a.status WHEN 'Interview' THEN coalesce((
            SELECT CASE WHEN bool_or(i.starts_at <= now() AND i.ends_at > now()) THEN 'InterviewInProgress' WHEN bool_or(i.ends_at <= now()) THEN 'FeedbackPending' WHEN count(*) > 0 THEN 'InterviewScheduled' END
            FROM interview i WHERE i.application_id = a.application_id AND i.status = 'Scheduled'), 'Shortlisted')
        WHEN 'Selected' THEN CASE
            WHEN EXISTS (SELECT 1 FROM offer_letter o WHERE o.application_id = a.application_id AND o.letter_type = 'Offer' AND o.status = 'Accepted') THEN 'JoiningPending'
            WHEN EXISTS (SELECT 1 FROM offer_letter o WHERE o.application_id = a.application_id AND o.letter_type = 'Offer' AND o.status IN ('Released', 'Negotiation')) THEN 'OfferReleased'
            WHEN EXISTS (SELECT 1 FROM salary_proposal p WHERE p.application_id = a.application_id AND p.status = 'Pending') THEN 'SalaryApproval'
            WHEN EXISTS (SELECT 1 FROM offer_letter o WHERE o.application_id = a.application_id AND o.letter_type = 'LOI' AND o.status = 'Accepted') THEN 'LoiAccepted'
            WHEN EXISTS (SELECT 1 FROM offer_letter o WHERE o.application_id = a.application_id AND o.letter_type = 'LOI' AND o.status IN ('Released', 'Negotiation')) THEN 'LoiReleased'
            WHEN EXISTS (SELECT 1 FROM hiring_approval h WHERE h.application_id = a.application_id AND h.status = 'Approved') THEN 'OfferPreparation'
            WHEN EXISTS (SELECT 1 FROM salary_proposal p WHERE p.application_id = a.application_id AND p.status = 'Approved') THEN 'ManagementApproval'
            ELSE 'Documentation' END
        ELSE a.status END
        """;
}

/// <summary>Something a person can do with an application.</summary>
public static class ApplicationAction
{
    public const string Start = "Start";
    public const string ScreenResume = "ScreenResume";
    public const string InformationReceived = "InformationReceived";
    public const string ScreenHr = "ScreenHr";
    public const string Schedule = "Schedule";
    public const string Finalise = "Finalise";
    public const string Recommend = "Recommend";
    public const string Decide = "Decide";
    public const string Promote = "Promote";
    public const string Hold = "Hold";
    public const string Resume = "Resume";
    public const string Reject = "Reject";
    public const string Withdraw = "Withdraw";
    public const string Reopen = "Reopen";
}

/// <summary>Which action is possible in which stage. Pure, so every rule is unit tested. Anything not listed is refused.</summary>
public static class ApplicationRules
{
    private static readonly string[] Stops = [ApplicationAction.Hold, ApplicationAction.Reject, ApplicationAction.Withdraw];

    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [ApplicationStatus.Applied] = [ApplicationAction.Start, .. Stops],
        [ApplicationStatus.ResumeScreening] = [ApplicationAction.ScreenResume, .. Stops],
        [ApplicationStatus.Clarification] = [ApplicationAction.InformationReceived, .. Stops],
        [ApplicationStatus.HrScreening] = [ApplicationAction.ScreenHr, .. Stops],
        [ApplicationStatus.Interview] = [ApplicationAction.Schedule, ApplicationAction.Finalise, .. Stops],
        [ApplicationStatus.FinalSelection] = [ApplicationAction.Recommend, ApplicationAction.Decide, .. Stops],
        [ApplicationStatus.Selected] = Stops,
        [ApplicationStatus.Backup] = [ApplicationAction.Promote, .. Stops],
        [ApplicationStatus.OnHold] = [ApplicationAction.Resume, ApplicationAction.Reject, ApplicationAction.Withdraw],
        [ApplicationStatus.Rejected] = [ApplicationAction.Reopen],
        [ApplicationStatus.Withdrawn] = [ApplicationAction.Reopen]
    };

    public static bool Can(string status, string action) => Allowed.TryGetValue(status, out var actions) && actions.Contains(action);

    /// <summary>Stopping is always possible. Everything that moves hiring forward needs an open job.</summary>
    public static bool NeedsOpenJob(string action) => !Stops.Contains(action);

    /// <summary>
    /// What dropping a card on a column means, or null when that is not a valid move. The drop only opens
    /// the same form as the button on the application, so it can never skip a check.
    /// </summary>
    public static string? ActionForDrop(string pipeline, string column, bool hasRecommendation) => (pipeline, column) switch
    {
        (ApplicationStatus.Applied, ApplicationStatus.ResumeScreening) => ApplicationAction.Start,
        (ApplicationStatus.Clarification, ApplicationStatus.ResumeScreening) => ApplicationAction.InformationReceived,
        (ApplicationStatus.ResumeScreening, ApplicationStatus.HrScreening) => ApplicationAction.ScreenResume,
        (ApplicationStatus.HrScreening, ApplicationStatus.Shortlisted) => ApplicationAction.ScreenHr,
        (ApplicationStatus.Shortlisted, ApplicationStatus.InterviewScheduled) => ApplicationAction.Schedule,
        (ApplicationStatus.Shortlisted or ApplicationStatus.InterviewScheduled or ApplicationStatus.FeedbackPending, ApplicationStatus.FinalSelection) => ApplicationAction.Finalise,
        (ApplicationStatus.FinalSelection, ApplicationStatus.Selected or ApplicationStatus.Backup) => hasRecommendation ? ApplicationAction.Decide : ApplicationAction.Recommend,
        (ApplicationStatus.Backup, ApplicationStatus.Selected) => ApplicationAction.Promote,
        (ApplicationStatus.Rejected or ApplicationStatus.Withdrawn or ApplicationStatus.OnHold, ApplicationStatus.OnHold) => null,
        (_, ApplicationStatus.OnHold) => ApplicationAction.Hold,
        (ApplicationStatus.OnHold, _) => ApplicationAction.Resume,
        _ => null
    };
}

// ---------------------------------------------------------------- lists
public sealed class ApplicationQuery : ListQuery
{
    public int? JobId { get; set; }
    public string? Requisition { get; set; }
    /// <summary>A pipeline stage. Empty: everything that has not ended. "All": everything.</summary>
    public string? Stage { get; set; }
    public int? RecruiterId { get; set; }
    public int? SourceId { get; set; }
    public DateOnly? AppliedFrom { get; set; }
    public DateOnly? AppliedTo { get; set; }
    public string? Skill { get; set; }
    public decimal? MinExperience { get; set; }
    public decimal? MaxExperience { get; set; }
    public int? MaxNotice { get; set; }
    public decimal? MinCtc { get; set; }
    public decimal? MaxCtc { get; set; }
    /// <summary>"Upcoming", "Feedback", "Completed" or "NoShow".</summary>
    public string? InterviewState { get; set; }
    /// <summary>Only applications nobody touched for the number of days in the settings.</summary>
    public bool Overdue { get; set; }

    public int ExtraFilters => new object?[] { Requisition, SourceId, AppliedFrom, AppliedTo, Skill, MinExperience, MaxExperience, MaxNotice, MinCtc, MaxCtc, InterviewState }.Count(v => v is not null);
}

public sealed class ApplicationRow
{
    public int ApplicationId { get; set; }
    public string ApplicationNo { get; set; } = "";
    public int CandidateId { get; set; }
    public string CandidateNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? CurrentDesignation { get; set; }
    public string? CurrentCompany { get; set; }
    public decimal? TotalExperience { get; set; }
    public int? NoticeDays { get; set; }
    public decimal? ExpectedCtc { get; set; }
    public int JobId { get; set; }
    public string JobNo { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string? RecruiterName { get; set; }
    public string Pipeline { get; set; } = "";
    public DateTime AppliedOn { get; set; }
    public DateTime StatusOn { get; set; }
    public DateTime? NextInterview { get; set; }
    public decimal? AverageRating { get; set; }
    public int RoundsDone { get; set; }
    public int RoundsTotal { get; set; }
    public bool IsOverdue { get; set; }
    public bool HasRecommendation { get; set; }
}

public sealed class BoardColumn
{
    public required string Stage { get; init; }
    public required List<ApplicationRow> Cards { get; init; }
    public required int Total { get; init; }
}

public sealed record NewApplication(int JobId, int CandidateId, int SourceId, int? SourceEmployeeId, int? RecruiterUserId = null, string? EarlyReason = null, string? Note = null);

public sealed class AddApplicationForm
{
    public int CandidateId { get; set; }
    [Display(Name = "Job"), Required(ErrorMessage = "Choose the job.")] public int? JobId { get; set; }
    [Display(Name = "Source"), Required(ErrorMessage = "Choose the source.")] public int? SourceId { get; set; }
    public int? SourceEmployeeId { get; set; }
    public string? SourceEmployeeLabel { get; set; }
    [Display(Name = "Reason for an early reapplication"), StringLength(500)] public string? EarlyReason { get; set; }
}

// ---------------------------------------------------------------- one application
/// <summary>Who may do what with one application. Read from the database together with the row itself.</summary>
public sealed class ApplicationScope
{
    public int ApplicationId { get; set; }
    public string ApplicationNo { get; set; } = "";
    public int CompanyId { get; set; }
    public int CandidateId { get; set; }
    public string CandidateNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public int JobId { get; set; }
    public string JobNo { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string JobStatus { get; set; } = "";
    public int RequisitionId { get; set; }
    public int DepartmentId { get; set; }
    public int RequesterEmployeeId { get; set; }
    public int? HeadEmployeeId { get; set; }
    public int DesignationId { get; set; }
    public int? GradeId { get; set; }
    /// <summary>The approved budget of one vacancy. Shown only where the salary may be seen.</summary>
    public decimal? BudgetCtc { get; set; }
    /// <summary>The position an accepted letter reserved.</summary>
    public int? VacancyId { get; set; }
    public int? RecruiterUserId { get; set; }
    public string Status { get; set; } = "";
    public string? PausedFrom { get; set; }
    public int RowVersion { get; set; }
    public bool IsJobRecruiter { get; set; }

    // Set by ApplicationAccess.
    public bool CanWork { get; set; }
    public bool CanRead { get; set; }
    public bool IsHiringManager { get; set; }
    public bool CanSelect { get; set; }
    public bool CanOverride { get; set; }
    public bool CanSeeCtc { get; set; }
    public bool CanSeeContact { get; set; }
    public bool CanSeeDocuments { get; set; }
    public bool CanManageDocuments { get; set; }
    public bool CanVerifyDocuments { get; set; }
    public bool CanSeeConfidential { get; set; }
    public bool CanSeeSalary { get; set; }
    public bool CanManageSalary { get; set; }
    public bool CanSeeOffers { get; set; }
    public bool CanManageOffers { get; set; }
    public bool CanSeeBgv { get; set; }
    public bool CanManageBgv { get; set; }
    public bool CanAcceptBgv { get; set; }
    public bool CanSeeJoining { get; set; }
    public bool CanManageJoining { get; set; }
    public bool CanOverrideJoining { get; set; }

    public string Title => $"{ApplicationNo} · {FullName}";
    public string Url => $"/Applications/Details/{ApplicationId}";
}

public sealed class ApplicationDetail
{
    public required ApplicationScope Scope { get; init; }
    public required CandidateDetail Candidate { get; init; }
    public string Pipeline { get; set; } = "";
    /// <summary>Documents, salary, letters and verification at a glance. Null before the candidate was selected.</summary>
    public Offers.SelectionSummary? AfterSelection { get; set; }
    public DateTime StatusOn { get; set; }
    public DateTime AppliedOn { get; set; }
    public string? StatusNote { get; set; }
    public string? ClosingReason { get; set; }
    public string SourceName { get; set; } = "";
    public string? SourceEmployeeName { get; set; }
    public string? RecruiterName { get; set; }
    public string DepartmentName { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string? HeadName { get; set; }
    public string RequiredQualification { get; set; } = "";
    public string RequiredSkills { get; set; } = "";
    public decimal RequiredMinExperience { get; set; }
    public decimal? RequiredMaxExperience { get; set; }
    public List<ScreeningRow> Screenings { get; set; } = [];
    public List<RoundRow> Rounds { get; set; } = [];
    public List<SelectionRow> Selections { get; set; } = [];
    public List<TimelineEvent> Timeline { get; set; } = [];

    /// <summary>What this user can do now.</summary>
    public HashSet<string> Actions { get; set; } = [];
    public string NextStep { get; set; } = "";
    public string Responsible { get; set; } = "";
    public List<string> Missing { get; set; } = [];

    public SelectionRow? Pending => Selections.FirstOrDefault(s => s.Status == "Pending");
}

public sealed class ScreeningRow
{
    public int ScreeningId { get; set; }
    public int ApplicationId { get; set; }
    public string ScreeningType { get; set; } = "";
    public string Outcome { get; set; } = "";
    public string? EducationFit { get; set; }
    public string? ExperienceFit { get; set; }
    public string? SkillsFit { get; set; }
    public string? IndustryFit { get; set; }
    public string? CtcFit { get; set; }
    public string? NoticeFit { get; set; }
    public string? LocationFit { get; set; }
    public decimal? RelevantExperience { get; set; }
    public int? TechnicalRating { get; set; }
    public int? CommunicationRating { get; set; }
    public string? CareerInterest { get; set; }
    public string? ChangeReason { get; set; }
    public decimal? ExpectedCtc { get; set; }
    public int? NoticeDays { get; set; }
    public string? LocationPreference { get; set; }
    public DateOnly? AvailableFrom { get; set; }
    public string Comments { get; set; } = "";
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> ResumeOutcomes = new Dictionary<string, (string, string)>
    {
        ["Passed"] = ("Shortlist for HR screening", "success"), ["Clarification"] = ("Need more information", "warning"), ["OnHold"] = ("Put on hold", "neutral"), ["Rejected"] = ("Reject", "danger")
    };
    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> HrOutcomes = new Dictionary<string, (string, string)>
    {
        ["Passed"] = ("Cleared for interviews", "success"), ["OnHold"] = ("Put on hold", "neutral"), ["NotInterested"] = ("Candidate not interested", "neutral"), ["Rejected"] = ("Reject", "danger")
    };
}

public sealed class SelectionRow
{
    public int SelectionId { get; set; }
    public string Recommendation { get; set; } = "";
    public string Justification { get; set; } = "";
    public DateTime RecommendedOn { get; set; }
    public string RecommendedByName { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime? DecidedOn { get; set; }
    public string? DecidedByName { get; set; }
    public string? DecisionNote { get; set; }

    public static string Text(string recommendation) => recommendation switch { "Selected" => "Select", "Backup" => "Keep as backup", _ => "Reject" };
}

// ---------------------------------------------------------------- forms
public sealed class ScreeningForm : IValidatableObject
{
    public int ApplicationId { get; set; }
    public int RowVersion { get; set; }
    /// <summary>"Resume" or "HR".</summary>
    public string Type { get; set; } = "";
    [Display(Name = "Outcome"), Required(ErrorMessage = "Choose the outcome.")] public string? Outcome { get; set; }
    [Display(Name = "Education")] public string? EducationFit { get; set; }
    [Display(Name = "Experience")] public string? ExperienceFit { get; set; }
    [Display(Name = "Skills")] public string? SkillsFit { get; set; }
    [Display(Name = "Industry")] public string? IndustryFit { get; set; }
    [Display(Name = "Expected CTC")] public string? CtcFit { get; set; }
    [Display(Name = "Notice period")] public string? NoticeFit { get; set; }
    [Display(Name = "Location")] public string? LocationFit { get; set; }
    [Display(Name = "Relevant experience (years)"), Range(0, 60, ErrorMessage = "Enter 0 to 60 years.")] public decimal? RelevantExperience { get; set; }
    [Display(Name = "Technical suitability")] public int? TechnicalRating { get; set; }
    [Display(Name = "Communication")] public int? CommunicationRating { get; set; }
    [Display(Name = "Interest in this role"), StringLength(500)] public string? CareerInterest { get; set; }
    [Display(Name = "Reason for job change"), StringLength(500)] public string? ChangeReason { get; set; }
    [Display(Name = "Expected CTC (₹ a year)"), Range(0, 999_999_999, ErrorMessage = "Enter a yearly amount in rupees.")] public decimal? ExpectedCtc { get; set; }
    [Display(Name = "Notice period (days)"), Range(0, 365, ErrorMessage = "Enter 0 to 365 days.")] public int? NoticeDays { get; set; }
    [Display(Name = "Preferred location"), StringLength(100)] public string? LocationPreference { get; set; }
    [Display(Name = "Available from")] public DateOnly? AvailableFrom { get; set; }
    [Display(Name = "Reason")] public int? ReasonId { get; set; }
    [Display(Name = "Comments"), Required(ErrorMessage = "Write a comment."), StringLength(2000)] public string? Comments { get; set; }

    public bool IsResume => Type == "Resume";
    public bool CanSeeCtc { get; set; } // Set by the service

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Outcome is "Rejected" or "NotInterested" && ReasonId is null) yield return new ValidationResult("Choose the reason.", [nameof(ReasonId)]);
        if (TechnicalRating is < 1 or > 5) yield return new ValidationResult("Choose 1 to 5.", [nameof(TechnicalRating)]);
        if (CommunicationRating is < 1 or > 5) yield return new ValidationResult("Choose 1 to 5.", [nameof(CommunicationRating)]);
        if (Outcome != "Passed") yield break;
        if (IsResume)
        {
            foreach (var (value, name) in new[] { (EducationFit, nameof(EducationFit)), (ExperienceFit, nameof(ExperienceFit)), (SkillsFit, nameof(SkillsFit)) })
                if (value is null) yield return new ValidationResult("Needed to shortlist.", [name]);
            if (TechnicalRating is null) yield return new ValidationResult("Needed to shortlist.", [nameof(TechnicalRating)]);
        }
        else
        {
            if (CommunicationRating is null) yield return new ValidationResult("Needed to clear the candidate.", [nameof(CommunicationRating)]);
            if (NoticeDays is null) yield return new ValidationResult("Needed to clear the candidate.", [nameof(NoticeDays)]);
        }
    }
}

/// <summary>Every action that needs at most a reason and a comment.</summary>
public sealed class ApplicationActionForm
{
    public int ApplicationId { get; set; }
    public int RowVersion { get; set; }
    public string Action { get; set; } = "";
    [Display(Name = "Reason")] public int? ReasonId { get; set; }
    [Display(Name = "Comments"), StringLength(1000)] public string? Comments { get; set; }
    [Display(Name = "Recommendation")] public string? Recommendation { get; set; }
    /// <summary>HR's answer to a recommendation: "Confirm" or "Return".</summary>
    [Display(Name = "Decision")] public string? Decision { get; set; }
    [Display(Name = "Continue without the missing feedback")] public bool Override { get; set; }
}

// ---------------------------------------------------------------- comparison
public sealed class ComparedCandidate
{
    public required ApplicationDetail Detail { get; init; }
    public decimal? AverageRating { get; init; }
    /// <summary>Criterion to average rating over all interviewers.</summary>
    public required IReadOnlyDictionary<string, decimal> Ratings { get; init; }
    public required IReadOnlyDictionary<string, int> Recommendations { get; init; }
}
