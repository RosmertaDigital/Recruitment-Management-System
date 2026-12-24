using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Interviews;

public static class InterviewNames
{
    public static readonly IReadOnlyDictionary<string, string> RoundTypes = new Dictionary<string, string> { ["Technical"] = "Technical", ["Managerial"] = "Managerial", ["HR"] = "HR" };
    public static readonly IReadOnlyDictionary<string, string> Modes = new Dictionary<string, string> { ["Online"] = "Online", ["InPerson"] = "In person", ["Phone"] = "Phone" };
    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Recommendations = new Dictionary<string, (string, string)>
    {
        ["StrongYes"] = ("Strongly recommend", "success"), ["Yes"] = ("Recommend", "success"), ["Unsure"] = ("Not sure", "warning"), ["No"] = ("Do not recommend", "danger")
    };
    public static readonly string[] Ratings = ["", "1 Poor", "2 Below average", "3 Average", "4 Good", "5 Excellent"];

    /// <summary>In progress and feedback pending follow from the clock; the database only knows Scheduled.</summary>
    public static (string Text, string Kind) Status(string status, DateTime startsAt, DateTime endsAt) => status switch
    {
        "Completed" => ("Completed", "success"),
        "Cancelled" => ("Cancelled", "neutral"),
        "NoShow" => ("No show", "danger"),
        _ => endsAt <= DateTime.UtcNow ? ("Feedback pending", "warning") : startsAt <= DateTime.UtcNow ? ("In progress", "warning") : ("Scheduled", "neutral")
    };
}

/// <summary>A round of one application with its interviews, newest first.</summary>
public sealed class RoundRow
{
    public int RoundId { get; set; }
    public int ApplicationId { get; set; }
    public int LineNo { get; set; }
    public string RoundName { get; set; } = "";
    public string RoundType { get; set; } = "";
    public bool IsMandatory { get; set; }
    public bool IsAdditional { get; set; }
    public int DurationMinutes { get; set; }
    public List<InterviewRow> Interviews { get; set; } = [];

    public InterviewRow? Live => Interviews.FirstOrDefault(i => i.Status is "Scheduled" or "Completed");
    public bool IsDone => Live?.Status == "Completed";
}

public class InterviewRow
{
    public int InterviewId { get; set; }
    public int ApplicationId { get; set; }
    public int CompanyId { get; set; }
    public int RoundId { get; set; }
    public string RoundName { get; set; } = "";
    public string RoundType { get; set; } = "";
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string Mode { get; set; } = "";
    public string? Place { get; set; }
    public string? Instructions { get; set; }
    public string Status { get; set; } = "";
    public int RowVersion { get; set; }
    public List<PanelRow> Panel { get; set; } = [];
    public List<InterviewChangeRow> Changes { get; set; } = [];

    public (string Text, string Kind) Display => InterviewNames.Status(Status, StartsAt, EndsAt);
    public bool HasStarted => StartsAt <= DateTime.UtcNow;
    public DateTime LocalStart => IndianTimeZone.FromUtc(StartsAt);
    public DateTime LocalEnd => IndianTimeZone.FromUtc(EndsAt);
    public string When => $"{LocalStart:ddd, dd MMM yyyy, h:mm tt} to {LocalEnd:h:mm tt}";
    public bool IsLink => Uri.TryCreate(Place, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps;
}

public sealed class PanelRow
{
    public int InterviewId { get; set; }
    public int InterviewerId { get; set; }
    public int EmployeeId { get; set; }
    public string EmployeeName { get; set; } = "";
    public bool IsMandatory { get; set; }
    public int? FeedbackId { get; set; }
    public string? Recommendation { get; set; }
    public string? Strengths { get; set; }
    public string? Concerns { get; set; }
    public string? Comments { get; set; }
    public DateTime? SubmittedOn { get; set; }
    /// <summary>The reader is on this panel and must give their own feedback before reading this.</summary>
    public bool IsHidden { get; set; }
    public List<ScoreRow> Scores { get; set; } = [];
}

public sealed class ScoreRow
{
    public int FeedbackId { get; set; }
    public string CriterionName { get; set; } = "";
    public int Rating { get; set; }
}

public sealed class InterviewChangeRow
{
    public int InterviewId { get; set; }
    public string ChangeType { get; set; } = "";
    public string? AbsentParty { get; set; }
    public DateTime OldStartsAt { get; set; }
    public DateTime? NewStartsAt { get; set; }
    public string Reason { get; set; } = "";
    public string UserName { get; set; } = "";
    public DateTime CreatedOn { get; set; }

    public string Text => ChangeType switch
    {
        "Rescheduled" => $"Moved from {IndianTimeZone.Format(OldStartsAt)}",
        "NoShow" => AbsentParty == "Interviewer" ? "The interviewer did not come" : "The candidate did not come",
        _ => "Cancelled"
    };
}

// ---------------------------------------------------------------- scheduling
public sealed class ScheduleForm : IValidatableObject
{
    public int ApplicationId { get; set; }
    public int InterviewId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Round"), Required(ErrorMessage = "Choose the round.")] public int? RoundId { get; set; }
    [Display(Name = "Date"), Required(ErrorMessage = "Enter the date.")] public DateOnly? Date { get; set; }
    [Display(Name = "Start time"), Required(ErrorMessage = "Enter the start time.")] public TimeOnly? StartTime { get; set; }
    [Display(Name = "Duration (minutes)"), Required(ErrorMessage = "Enter the duration."), Range(10, 480, ErrorMessage = "Enter 10 to 480 minutes.")] public int? DurationMinutes { get; set; }
    [Display(Name = "How"), Required(ErrorMessage = "Choose how the interview takes place.")] public string? Mode { get; set; }
    [Display(Name = "Meeting link or address"), StringLength(500)] public string? Place { get; set; }
    [Display(Name = "Notes for the panel"), StringLength(1000)] public string? Instructions { get; set; }
    public int[] InterviewerIds { get; set; } = [];
    /// <summary>Members whose feedback is welcome but not needed.</summary>
    public int[] OptionalIds { get; set; } = [];
    [Display(Name = "Reason for the change"), StringLength(500)] public string? Reason { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Mode is not null && !InterviewNames.Modes.ContainsKey(Mode)) yield return new ValidationResult("Choose how the interview takes place.", [nameof(Mode)]);
        if (Mode == "Online" && !(Uri.TryCreate(Place?.Trim(), UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)) yield return new ValidationResult("Enter the meeting link. It starts with https://", [nameof(Place)]);
        if (Mode == "InPerson" && string.IsNullOrWhiteSpace(Place)) yield return new ValidationResult("Enter where the interview takes place.", [nameof(Place)]);
        if (InterviewerIds.Length == 0) yield return new ValidationResult("Choose at least one interviewer.", [nameof(InterviewerIds)]);
        else if (InterviewerIds.All(OptionalIds.Contains)) yield return new ValidationResult("At least one interviewer must give feedback.", [nameof(InterviewerIds)]);
    }
}

public sealed class InterviewerOption
{
    public int InterviewerId { get; set; }
    public int EmployeeId { get; set; }
    public string EmployeeName { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public bool TakesTechnical { get; set; }
    public bool TakesManagerial { get; set; }
    public bool TakesHr { get; set; }
    public bool HasLogin { get; set; }
    public string Types => string.Join(", ", new[] { TakesTechnical ? "Technical" : null, TakesManagerial ? "Managerial" : null, TakesHr ? "HR" : null }.OfType<string>());
}

public sealed class RoundForm
{
    public int ApplicationId { get; set; }
    [Display(Name = "Round name"), Required(ErrorMessage = "Enter a name."), StringLength(100)] public string? RoundName { get; set; }
    [Display(Name = "Type"), Required(ErrorMessage = "Choose the type.")] public string? RoundType { get; set; }
    [Display(Name = "Duration (minutes)"), Range(10, 480, ErrorMessage = "Enter 10 to 480 minutes.")] public int DurationMinutes { get; set; } = 45;
    [Display(Name = "Mandatory")] public bool IsMandatory { get; set; } = true;
}

public sealed class InterviewStopForm
{
    public int InterviewId { get; set; }
    /// <summary>"Cancelled" or "NoShow".</summary>
    public string Type { get; set; } = "";
    [Display(Name = "Who did not come?")] public string? AbsentParty { get; set; }
    [Display(Name = "Reason"), Required(ErrorMessage = "Enter the reason."), StringLength(500)] public string? Reason { get; set; }
}

/// <summary>A stretch of time in which an interviewer cannot be booked.</summary>
public sealed class BusyTime
{
    public int UnavailableId { get; set; }
    public int InterviewerId { get; set; }
    public string EmployeeName { get; set; } = "";
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    /// <summary>"Interview", or the note of a time marked as not available.</summary>
    public string Reason { get; set; } = "";
    public string Times => $"{IndianTimeZone.FromUtc(StartsAt):h:mm tt} to {IndianTimeZone.FromUtc(EndsAt):h:mm tt}";
}

public sealed class BusyForm : IValidatableObject
{
    [Display(Name = "From"), Required(ErrorMessage = "Enter the date.")] public DateOnly? FromDate { get; set; }
    [Display(Name = "Time"), Required(ErrorMessage = "Enter the time.")] public TimeOnly? FromTime { get; set; }
    [Display(Name = "To"), Required(ErrorMessage = "Enter the date.")] public DateOnly? ToDate { get; set; }
    [Display(Name = "Time"), Required(ErrorMessage = "Enter the time.")] public TimeOnly? ToTime { get; set; }
    [Display(Name = "Note"), StringLength(200)] public string? Note { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (FromDate is { } a && ToDate is { } b && FromTime is { } c && ToTime is { } d && b.ToDateTime(d) <= a.ToDateTime(c)) yield return new ValidationResult("The end must be after the start.", [nameof(ToDate)]);
        if (FromDate is { } start && ToDate is { } end && end.DayNumber - start.DayNumber > 60) yield return new ValidationResult("Enter at most 60 days at a time.", [nameof(ToDate)]);
    }
}

// ---------------------------------------------------------------- calendar
public sealed class CalendarEntry : InterviewRow
{
    public string FullName { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string JobNo { get; set; } = "";
    public string? PanelNames { get; set; }
    public bool IsMine { get; set; }
    /// <summary>The reader may open the application; an interviewer opens the interview instead.</summary>
    public bool CanOpen { get; set; }
    public bool NeedsMyFeedback { get; set; }
}

// ---------------------------------------------------------------- feedback
/// <summary>What an interviewer sees: the person, the resume and the job. No contact details, CTC or earlier opinions.</summary>
public sealed class FeedbackPage
{
    public required CalendarEntry Interview { get; init; }
    public required Candidates.CandidateDetail Candidate { get; init; }
    public required string ApplicationNo { get; init; }
    public string? JobDescription { get; init; }
    public string RequiredSkills { get; init; } = "";
    public string RequiredQualification { get; init; } = "";
    public required List<SelectOption> Criteria { get; init; }
    public PanelRow? Mine { get; init; }
    public bool CanSubmit { get; init; }
}

public sealed class FeedbackForm
{
    public int InterviewId { get; set; }
    /// <summary>Criterion id to rating.</summary>
    public Dictionary<int, int?> Ratings { get; set; } = [];
    [Display(Name = "Recommendation"), Required(ErrorMessage = "Choose your recommendation.")] public string? Recommendation { get; set; }
    [Display(Name = "Strengths"), StringLength(1000)] public string? Strengths { get; set; }
    [Display(Name = "Concerns"), StringLength(1000)] public string? Concerns { get; set; }
    [Display(Name = "Comments"), Required(ErrorMessage = "Explain your recommendation."), StringLength(2000)] public string? Comments { get; set; }
}

// ---------------------------------------------------------------- set-up
public sealed class InterviewerRow
{
    public int InterviewerId { get; set; }
    public string EmployeeName { get; set; } = "";
    public string EmployeeCode { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public bool TakesTechnical { get; set; }
    public bool TakesManagerial { get; set; }
    public bool TakesHr { get; set; }
    public bool HasLogin { get; set; }
    public bool IsActive { get; set; }
    public int Upcoming { get; set; }
    public int FeedbackDue { get; set; }
    public string Types => string.Join(", ", new[] { TakesTechnical ? "Technical" : null, TakesManagerial ? "Managerial" : null, TakesHr ? "HR" : null }.OfType<string>());
}

public sealed class InterviewerForm : IValidatableObject
{
    public int InterviewerId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Employee"), Required(ErrorMessage = "Choose the employee.")] public int? EmployeeId { get; set; }
    public string? EmployeeLabel { get; set; }
    [Display(Name = "Technical interviews")] public bool TakesTechnical { get; set; }
    [Display(Name = "Managerial interviews")] public bool TakesManagerial { get; set; }
    [Display(Name = "HR interviews")] public bool TakesHr { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (!TakesTechnical && !TakesManagerial && !TakesHr) yield return new ValidationResult("Choose at least one kind of interview.", [nameof(TakesTechnical)]);
    }
}

public sealed class TemplateRow
{
    public int TemplateId { get; set; }
    public int? CompanyId { get; set; }
    public string TemplateName { get; set; } = "";
    public string? DesignationName { get; set; }
    public string? GradeName { get; set; }
    public bool IsActive { get; set; }
    public List<TemplateRoundForm> Rounds { get; set; } = [];
    public string UsedFor => (DesignationName, GradeName) switch
    {
        (null, null) => "Every position without a template of its own", ({ } d, null) => d, (null, { } g) => $"Grade {g}", var (d, g) => $"{d}, grade {g}"
    };
}

public sealed class TemplateForm
{
    public int TemplateId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Name"), Required(ErrorMessage = "Enter a name."), StringLength(150)] public string? TemplateName { get; set; }
    [Display(Name = "Designation")] public int? DesignationId { get; set; }
    [Display(Name = "Grade")] public int? GradeId { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public List<TemplateRoundForm> Rounds { get; set; } = [];
}

public sealed class TemplateRoundForm
{
    public int TemplateId { get; set; }
    [Display(Name = "Round name"), Required(ErrorMessage = "Enter a name."), StringLength(100)] public string? RoundName { get; set; }
    [Display(Name = "Type"), Required(ErrorMessage = "Choose the type.")] public string? RoundType { get; set; }
    [Display(Name = "Mandatory")] public bool IsMandatory { get; set; } = true;
    [Display(Name = "Minutes"), Range(10, 480, ErrorMessage = "Enter 10 to 480 minutes.")] public int DurationMinutes { get; set; } = 45;
}
