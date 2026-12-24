using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Requisitions;

public static class RequisitionStatus
{
    public const string Draft = "Draft";
    public const string Pending = "Pending";
    public const string Clarification = "Clarification";
    public const string Approved = "Approved";
    public const string PartlyClosed = "PartlyClosed";
    public const string Closed = "Closed";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";

    /// <summary>Text and colour of every status, in lifecycle order.</summary>
    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Display = new Dictionary<string, (string, string)>
    {
        [Draft] = ("Draft", "neutral"), [Pending] = ("Pending approval", "warning"), [Clarification] = ("Clarification needed", "warning"),
        [Approved] = ("Approved", "success"), [PartlyClosed] = ("Partially closed", "success"), [Closed] = ("Closed", "neutral"),
        [Rejected] = ("Rejected", "danger"), [Cancelled] = ("Cancelled", "neutral")
    };
}

public static class HiringTypes
{
    public const string New = "New";
    public const string Replacement = "Replacement";
    public static string Text(string type) => type == New ? "New position" : "Replacement";
}

public sealed class RequisitionQuery : ListQuery
{
    public string? State { get; set; }
    public int? DepartmentId { get; set; }
    public string? HiringType { get; set; }

    /// <summary>Only the ones I raised or asked for.</summary>
    public bool Mine { get; set; }
}

public sealed class RequisitionRow
{
    public int RequisitionId { get; set; }
    public string? RequisitionNo { get; set; }
    public string DesignationName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string? LocationName { get; set; }
    public string HiringType { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string Status { get; set; } = "";
    public int Vacancies { get; set; }
    public int OpenCount { get; set; }
    public DateTime CreatedOn { get; set; }
    public DateTime? FirstSubmittedOn { get; set; }
    public string? PendingWith { get; set; }
}

public sealed class RequisitionForm : IValidatableObject
{
    public int RequisitionId { get; set; }
    public int RowVersion { get; set; }

    [Display(Name = "Hiring type"), Required(ErrorMessage = "Choose new position or replacement.")]
    [RegularExpression("New|Replacement", ErrorMessage = "Choose new position or replacement.")]
    public string? HiringType { get; set; } = HiringTypes.New;

    [Display(Name = "Requested by")] public int? RequesterEmployeeId { get; set; }
    public string? RequesterLabel { get; set; }

    [Display(Name = "Employee being replaced")] public int? ReplacedEmployeeId { get; set; }
    public string? ReplacedLabel { get; set; }
    [Display(Name = "Last working date")] public DateOnly? LastWorkingDate { get; set; }

    [Display(Name = "Department"), Required(ErrorMessage = "Choose a department.")] public int? DepartmentId { get; set; }
    [Display(Name = "Designation"), Required(ErrorMessage = "Choose a designation.")] public int? DesignationId { get; set; }
    [Display(Name = "Grade")] public int? GradeId { get; set; }
    [Display(Name = "Location")] public int? LocationId { get; set; }
    [Display(Name = "Employment type")] public int? EmploymentTypeId { get; set; }
    [Display(Name = "Business unit")] public int? BusinessUnitId { get; set; }
    [Display(Name = "Cost centre")] public int? CostCentreId { get; set; }
    [Display(Name = "Will report to")] public int? PositionManagerId { get; set; }
    public string? PositionManagerLabel { get; set; }

    [Display(Name = "Number of vacancies"), Range(1, 500, ErrorMessage = "Enter 1 to 500."), Required(ErrorMessage = "Enter the number of vacancies.")]
    public int? Vacancies { get; set; } = 1;

    [Display(Name = "Budgeted CTC per vacancy (₹ a year)"), Range(1, 999_999_999, ErrorMessage = "Enter a yearly amount in rupees, such as 1200000.")]
    public decimal? BudgetCtc { get; set; }

    [Display(Name = "Minimum experience (years)"), Range(0, 60, ErrorMessage = "Enter 0 to 60 years.")] public decimal? MinExperience { get; set; }
    [Display(Name = "Maximum experience (years)"), Range(0, 60, ErrorMessage = "Enter 0 to 60 years.")] public decimal? MaxExperience { get; set; }
    [Display(Name = "Qualification"), StringLength(300)] public string? Qualification { get; set; }
    [Display(Name = "Skills"), StringLength(500)] public string? Skills { get; set; }
    [Display(Name = "Standard job description")] public int? JobDescriptionId { get; set; }
    [Display(Name = "Job description"), StringLength(8000)] public string? JobDescription { get; set; }
    [Display(Name = "Why is this hire needed?"), StringLength(2000)] public string? Justification { get; set; }

    // The attached file. Read from the database, never from the form.
    public Guid? JdFileId { get; set; }
    public string? JdFileName { get; set; }
    [Display(Name = "Remove the attached file")] public bool RemoveFile { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (MaxExperience < MinExperience) yield return new ValidationResult("The maximum cannot be less than the minimum.", [nameof(MaxExperience)]);
    }
}

public static class RequisitionRules
{
    /// <summary>What still has to be filled in before approval can start, by form field.</summary>
    public static List<(string Field, string Message)> Missing(RequisitionForm f, bool hasFile)
    {
        var missing = new List<(string, string)>();
        void Need(bool ok, string field, string message) { if (!ok) missing.Add((field, message)); }
        if (f.HiringType == HiringTypes.Replacement)
        {
            Need(f.ReplacedEmployeeId is not null, nameof(f.ReplacedEmployeeId), "Choose the employee being replaced.");
            Need(f.LastWorkingDate is not null || f.ReplacedEmployeeId is null, nameof(f.LastWorkingDate), "Enter their last working date.");
        }
        Need(f.LocationId is not null, nameof(f.LocationId), "Choose a location.");
        Need(f.EmploymentTypeId is not null, nameof(f.EmploymentTypeId), "Choose an employment type.");
        Need(f.BudgetCtc is not null, nameof(f.BudgetCtc), "Enter the budgeted CTC.");
        Need(f.MinExperience is not null, nameof(f.MinExperience), "Enter the minimum experience. Use 0 for freshers.");
        Need(TextRules.Clean(f.Qualification) is not null, nameof(f.Qualification), "Enter the qualification.");
        Need(TextRules.Clean(f.Skills) is not null, nameof(f.Skills), "Enter the skills.");
        Need(hasFile || TextRules.Multiline(f.JobDescription) is not null, nameof(f.JobDescription), "Write the job description, choose a standard one, or attach a file.");
        Need(TextRules.Multiline(f.Justification) is not null, nameof(f.Justification), "Explain why this hire is needed.");
        return missing;
    }

    /// <summary>Whole days between leaving and raising. Zero or negative: raised on or before the last working date.</summary>
    public static int? DaysAfterLastWorkingDate(string hiringType, DateOnly? lastWorkingDate, DateOnly raisedOn) =>
        hiringType == HiringTypes.Replacement && lastWorkingDate is { } last ? raisedOn.DayNumber - last.DayNumber : null;

    /// <summary>The status that follows from what happened to the positions.</summary>
    public static string StatusOf(VacancyCounts counts) =>
        counts.Open + counts.Reserved == 0 ? RequisitionStatus.Closed
        : counts.Closed + counts.Filled > 0 ? RequisitionStatus.PartlyClosed
        : RequisitionStatus.Approved;
}

public sealed class VacancyCounts
{
    public int Open { get; set; }
    public int Reserved { get; set; }
    public int Filled { get; set; }
    public int Closed { get; set; }
    public int Approved => Open + Reserved + Filled + Closed;
}

public sealed class RequisitionDetail
{
    public int RequisitionId { get; set; }
    public int CompanyId { get; set; }
    public string CompanyName { get; set; } = "";
    public int DepartmentId { get; set; }
    public string? RequisitionNo { get; set; }
    public string HiringType { get; set; } = "";
    public string Status { get; set; } = "";
    public int RequesterEmployeeId { get; set; }
    public string RequesterName { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public int CreatedByUserId { get; set; }
    public int? CreatorEmployeeId { get; set; }
    public string DepartmentName { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string? BusinessUnitName { get; set; }
    public string? CostCentreName { get; set; }
    public string? GradeName { get; set; }
    public string? LocationName { get; set; }
    public string? EmploymentTypeName { get; set; }
    public string? PositionManagerName { get; set; }
    public string? ReplacedEmployeeName { get; set; }
    public DateOnly? LastWorkingDate { get; set; }
    public int Vacancies { get; set; }
    public decimal? BudgetCtc { get; set; }
    public decimal? MinExperience { get; set; }
    public decimal? MaxExperience { get; set; }
    public string? Qualification { get; set; }
    public string? Skills { get; set; }
    public string? JobDescription { get; set; }
    public Guid? JdFileId { get; set; }
    public string? JdFileName { get; set; }
    public string? Justification { get; set; }
    public DateTime CreatedOn { get; set; }
    public DateTime? FirstSubmittedOn { get; set; }
    public DateTime? ApprovedOn { get; set; }
    public int RowVersion { get; set; }
    public int? JobId { get; set; }
    public string? JobNo { get; set; }
    public string? JobStatus { get; set; }

    // Filled in by the service.
    public VacancyCounts Counts { get; set; } = new();
    public List<ApprovalRound> Rounds { get; set; } = [];
    public List<AmendmentRow> Amendments { get; set; } = [];
    public List<AuditRow> History { get; set; } = [];
    public List<string> Missing { get; set; } = [];
    public int? MyTaskId { get; set; }
    public string? MyTaskFor { get; set; }
    public bool CanSeeBudget { get; set; }
    public bool CanEdit { get; set; }
    public bool CanCancel { get; set; }
    public bool CanAmend { get; set; }
    public bool CanClose { get; set; }
    public bool CanReopen { get; set; }
    public bool CanCreateJob { get; set; }
    public bool CanOpenJob { get; set; }

    public string Title => RequisitionNo ?? "Draft requisition";
    public AmendmentRow? LiveAmendment => Amendments.FirstOrDefault(a => a.Status is "Pending" or "Clarification");
}

public sealed class VacancyChangeForm
{
    public int RequisitionId { get; set; }
    [Display(Name = "Number of vacancies"), Required(ErrorMessage = "Enter how many."), Range(1, 500, ErrorMessage = "Enter 1 or more.")] public int? Vacancies { get; set; }
    [Display(Name = "Reason"), Required(ErrorMessage = "Enter the reason."), StringLength(500)] public string? Reason { get; set; }
}

public sealed class ReasonForm
{
    public int Id { get; set; }
    [Display(Name = "Reason"), Required(ErrorMessage = "Enter the reason."), StringLength(500)] public string? Reason { get; set; }
}

// ---------------------------------------------------------------- amendments
public sealed class AmendmentForm
{
    public int RequisitionId { get; set; }
    public int AmendmentId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Number of vacancies"), Required(ErrorMessage = "Enter the number of vacancies."), Range(1, 500, ErrorMessage = "Enter 1 to 500.")] public int? Vacancies { get; set; }
    [Display(Name = "Budgeted CTC per vacancy (₹ a year)"), Required(ErrorMessage = "Enter the budgeted CTC."), Range(1, 999_999_999, ErrorMessage = "Enter a yearly amount in rupees.")] public decimal? BudgetCtc { get; set; }
    [Display(Name = "Grade")] public int? GradeId { get; set; }
    [Display(Name = "Location"), Required(ErrorMessage = "Choose a location.")] public int? LocationId { get; set; }
    [Display(Name = "Employment type"), Required(ErrorMessage = "Choose an employment type.")] public int? EmploymentTypeId { get; set; }
    [Display(Name = "Why is this change needed?"), Required(ErrorMessage = "Enter the reason."), StringLength(1000)] public string? Reason { get; set; }

    // For display.
    public bool IsReplacement { get; set; }
    public int CurrentVacancies { get; set; }
}

public sealed class AmendmentRow
{
    public int AmendmentId { get; set; }
    public int RequisitionId { get; set; }
    public int AmendmentNo { get; set; }
    public string Status { get; set; } = "";
    public string Reason { get; set; } = "";
    public int OldVacancies { get; set; }
    public int NewVacancies { get; set; }
    public decimal OldBudgetCtc { get; set; }
    public decimal NewBudgetCtc { get; set; }
    public string? OldGrade { get; set; }
    public string? NewGrade { get; set; }
    public string OldLocation { get; set; } = "";
    public string NewLocation { get; set; } = "";
    public string OldEmploymentType { get; set; } = "";
    public string NewEmploymentType { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public DateTime CreatedOn { get; set; }
    public List<ApprovalRound> Rounds { get; set; } = [];

    public IEnumerable<(string Label, string From, string To)> Changes(bool withBudget)
    {
        if (OldVacancies != NewVacancies) yield return ("Vacancies", OldVacancies.ToString(), NewVacancies.ToString());
        if (OldBudgetCtc != NewBudgetCtc) yield return ("Budgeted CTC per vacancy", withBudget ? Money.Format(OldBudgetCtc) : "Hidden", withBudget ? Money.Format(NewBudgetCtc) : "Hidden");
        if (OldGrade != NewGrade) yield return ("Grade", OldGrade ?? "Not set", NewGrade ?? "Not set");
        if (OldLocation != NewLocation) yield return ("Location", OldLocation, NewLocation);
        if (OldEmploymentType != NewEmploymentType) yield return ("Employment type", OldEmploymentType, NewEmploymentType);
    }
}

// ---------------------------------------------------------------- budget
public sealed class BudgetRow
{
    public string DepartmentName { get; set; } = "";
    public int Vacancies { get; set; }
    public decimal Approved { get; set; }
    public decimal Filled { get; set; }
    public decimal Reserved { get; set; }
    public decimal OpenAmount { get; set; }
    public decimal Closed { get; set; }
    public decimal Awaiting { get; set; }
}
