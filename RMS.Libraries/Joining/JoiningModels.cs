using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Applications;
using RMS.Libraries.Candidates;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Joining;

public static class JoiningStatus
{
    public const string Planned = "Planned";
    public const string Joined = "Joined";
    public const string NoShow = "NoShow";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Display = new Dictionary<string, (string, string)>
    {
        [Planned] = ("Expected", "info"), [Joined] = ("Joined", "success"), [NoShow] = ("Did not join", "danger"), [Cancelled] = ("Cancelled", "neutral")
    };
}

public sealed class JoiningRow
{
    public int JoiningId { get; set; }
    public string Status { get; set; } = "";
    public DateOnly OfferedDate { get; set; }
    public DateOnly JoiningDate { get; set; }
    public DateTime? DateConfirmedOn { get; set; }
    public DateOnly? JoinedOn { get; set; }
    public string? OverrideReason { get; set; }
    public string? EndedReason { get; set; }
    public int? EmployeeId { get; set; }
    public string? EmployeeLabel { get; set; }
    public DateTime? HandedOverOn { get; set; }
    public string? HandedOverByName { get; set; }
    public int RowVersion { get; set; }
}

public sealed class JoiningItemRow
{
    public int LineNo { get; set; }
    public string ItemName { get; set; } = "";
    public string? Responsible { get; set; }
    public DateTime? DoneOn { get; set; }
    public string? DoneByName { get; set; }
}

public sealed class DeferralRow
{
    public DateOnly OldDate { get; set; }
    public DateOnly NewDate { get; set; }
    public string AskedBy { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
}

/// <summary>A required document that is not verified yet.</summary>
public sealed class OpenDocument
{
    public string TypeName { get; set; } = "";
    public string Status { get; set; } = "";
}

/// <summary>The position the candidate joins, as approved in the requisition.</summary>
public sealed class JoiningPosition
{
    public string DesignationName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string? GradeCode { get; set; }
    public string? LocationName { get; set; }
    public string? EmploymentTypeName { get; set; }
    public string ManagerName { get; set; } = "";
    public string? RequisitionNo { get; set; }
}

public sealed class JoiningPage
{
    public required ApplicationScope Scope { get; init; }
    public required JoiningRow Joining { get; init; }
    public required JoiningPosition Position { get; init; }
    public required List<JoiningRow> Earlier { get; init; }
    public required List<JoiningItemRow> Items { get; init; }
    public required List<DeferralRow> Deferrals { get; init; }
    public required List<OpenDocument> OpenDocuments { get; init; }
    public required List<TimelineEvent> Activity { get; init; }

    public bool IsOpen => Joining.Status == JoiningStatus.Planned && Scope.Status == ApplicationStatus.Selected;
    public bool CanAct => IsOpen && Scope.CanManageJoining;
    /// <summary>Confirmed by the business: missing documents stop the joining, unless somebody authorized gives a reason.</summary>
    public bool IsBlocked => OpenDocuments.Count > 0;
}

public sealed class DeferForm
{
    public int JoiningId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "New joining date"), Required(ErrorMessage = "Enter the new date.")] public DateOnly? NewDate { get; set; }
    [Display(Name = "Who asked for the change"), Required(ErrorMessage = "Choose who asked.")] public string? AskedBy { get; set; }
    [Display(Name = "Reason"), Required(ErrorMessage = "Enter the reason."), StringLength(500)] public string? Reason { get; set; }
}

public sealed class ConfirmJoiningForm
{
    public int JoiningId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "First working day"), Required(ErrorMessage = "Enter the day the person joined.")] public DateOnly? JoinedOn { get; set; }
    [Display(Name = "Confirm although documents are missing")] public bool Override { get; set; }
    [Display(Name = "Reason"), StringLength(500)] public string? OverrideReason { get; set; }
    [Display(Name = "Notes"), StringLength(1000)] public string? Note { get; set; }
}

public sealed class NoShowForm
{
    public int JoiningId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Reason"), Required(ErrorMessage = "Choose the reason.")] public int? ReasonId { get; set; }
    [Display(Name = "What happened"), Required(ErrorMessage = "Write what happened."), StringLength(500)] public string? Note { get; set; }
}

/// <summary>A joining in the calendar.</summary>
public sealed class JoiningEntry
{
    public int ApplicationId { get; set; }
    public string FullName { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string Status { get; set; } = "";
    public DateOnly Day { get; set; }
    public bool CanOpen { get; set; }
}

/// <summary>One row of the view hrms_new_joiner.</summary>
public sealed class NewJoinerRow
{
    public int JoiningId { get; set; }
    public int ApplicationId { get; set; }
    public string CompanyCode { get; set; } = "";
    public string ApplicationNo { get; set; } = "";
    public string? EmployeeCode { get; set; }
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Mobile { get; set; }
    public DateOnly JoinedOn { get; set; }
    public string DepartmentCode { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string DesignationCode { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string? GradeCode { get; set; }
    public string? LocationCode { get; set; }
    public string? LocationName { get; set; }
    public string? EmploymentTypeCode { get; set; }
    public string? BusinessUnitCode { get; set; }
    public string? CostCentreCode { get; set; }
    public string ReportingManagerCode { get; set; } = "";
    public string ReportingManagerName { get; set; } = "";
    public string? RequisitionNo { get; set; }
    public string HiringType { get; set; } = "";
    public string? ReplacedEmployeeCode { get; set; }
    public string RecruitmentSourceName { get; set; } = "";
    public DateTime? HandedOverOn { get; set; }

    /// <summary>What HRMS will ask for and RMS does not know yet.</summary>
    public string[] Missing => new[]
    {
        (EmployeeCode, "employee code"), (GradeCode, "grade"), (LocationCode, "location"), (EmploymentTypeCode, "employment type"), (Mobile, "mobile number"), (Email, "e-mail")
    }.Where(x => string.IsNullOrEmpty(x.Item1)).Select(x => x.Item2).ToArray();
}

public sealed class HandoverQuery : ListQuery
{
    /// <summary>"done" shows joiners already entered in HRMS.</summary>
    public string? Show { get; set; }
}
