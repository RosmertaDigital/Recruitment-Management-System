using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Audit;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Jobs;

public static class JobStatus
{
    public const string Draft = "Draft";
    public const string Open = "Open";
    public const string OnHold = "OnHold";
    public const string Closed = "Closed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Display = new Dictionary<string, (string, string)>
    {
        [Draft] = ("Draft", "neutral"), [Open] = ("Open", "success"), [OnHold] = ("On hold", "warning"), [Closed] = ("Closed", "neutral"), [Cancelled] = ("Cancelled", "neutral")
    };

    /// <summary>Allowed moves. Anything not listed is refused. Cancelled is final.</summary>
    private static readonly Dictionary<string, string[]> Moves = new()
    {
        [Draft] = [Open, Cancelled], [Open] = [OnHold, Closed, Cancelled], [OnHold] = [Open, Closed, Cancelled], [Closed] = [Open], [Cancelled] = []
    };

    public static bool CanMove(string from, string to) => Moves.TryGetValue(from, out var allowed) && allowed.Contains(to);

    /// <summary>Opening a new job or resuming one needs no explanation. Everything else does, including reopening.</summary>
    public static bool NeedsReason(string from, string to) => to != Open || from == Closed;
}

public sealed class JobQuery : ListQuery
{
    public string? State { get; set; }
    public int? DepartmentId { get; set; }
}

public class JobRow
{
    public int JobId { get; set; }
    public string JobNo { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string? LocationName { get; set; }
    public string Status { get; set; } = "";
    public bool IsInternal { get; set; }
    public string? Recruiters { get; set; }
    public int Approved { get; set; }
    public int Open { get; set; }
    public int Reserved { get; set; }
    public int Filled { get; set; }
    public DateTime? OpenedOn { get; set; }
    public DateTime CreatedOn { get; set; }
}

public sealed class JobForm : IValidatableObject
{
    public int JobId { get; set; }
    public int RequisitionId { get; set; }
    public int RowVersion { get; set; }

    [Display(Name = "Job title"), Required(ErrorMessage = "Enter the job title."), StringLength(150)] public string? JobTitle { get; set; }
    [Display(Name = "Job description"), StringLength(8000)] public string? JobDescription { get; set; }
    [Display(Name = "Minimum experience (years)"), Required(ErrorMessage = "Enter the minimum experience."), Range(0, 60, ErrorMessage = "Enter 0 to 60 years.")] public decimal? MinExperience { get; set; }
    [Display(Name = "Maximum experience (years)"), Range(0, 60, ErrorMessage = "Enter 0 to 60 years.")] public decimal? MaxExperience { get; set; }
    [Display(Name = "Qualification"), Required(ErrorMessage = "Enter the qualification."), StringLength(300)] public string? Qualification { get; set; }
    [Display(Name = "Skills"), Required(ErrorMessage = "Enter the skills."), StringLength(500)] public string? Skills { get; set; }
    [Display(Name = "Salary from (₹ a year)"), Range(1, 999_999_999, ErrorMessage = "Enter a yearly amount in rupees.")] public decimal? MinSalary { get; set; }
    [Display(Name = "Salary to (₹ a year)"), Range(1, 999_999_999, ErrorMessage = "Enter a yearly amount in rupees.")] public decimal? MaxSalary { get; set; }
    [Display(Name = "Show under Internal openings")] public bool IsInternal { get; set; }
    public int[] RecruiterIds { get; set; } = [];
    public int[] SourceIds { get; set; } = [];

    // For display, always set by the service.
    public string? JobNo { get; set; }
    public string RequisitionNo { get; set; } = "";
    public string Status { get; set; } = JobStatus.Draft;
    public bool CanSeeSalary { get; set; }
    public decimal? BudgetCtc { get; set; }
    public string? JdFileName { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (MaxExperience < MinExperience) yield return new ValidationResult("The maximum cannot be less than the minimum.", [nameof(MaxExperience)]);
        if (MaxSalary < MinSalary) yield return new ValidationResult("The upper amount cannot be less than the lower one.", [nameof(MaxSalary)]);
    }
}

public sealed class JobDetail
{
    public int JobId { get; set; }
    public int CompanyId { get; set; }
    public int DepartmentId { get; set; }
    public int RequisitionId { get; set; }
    public string RequisitionNo { get; set; } = "";
    public string RequisitionStatus { get; set; } = "";
    public string JobNo { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string? JobDescription { get; set; }
    public Guid? JdFileId { get; set; }
    public string? JdFileName { get; set; }
    public decimal MinExperience { get; set; }
    public decimal? MaxExperience { get; set; }
    public string Qualification { get; set; } = "";
    public string Skills { get; set; } = "";
    public decimal? MinSalary { get; set; }
    public decimal? MaxSalary { get; set; }
    public decimal BudgetCtc { get; set; }
    public bool IsInternal { get; set; }
    public string Status { get; set; } = "";
    public string? StatusReason { get; set; }
    public DateTime? OpenedOn { get; set; }
    public DateTime? ClosedOn { get; set; }
    public DateTime CreatedOn { get; set; }
    public string CompanyName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string? LocationName { get; set; }
    public string? EmploymentTypeName { get; set; }
    public string RequesterName { get; set; } = "";

    // Filled in by the service.
    public VacancyCounts Counts { get; set; } = new();
    public List<SelectOption> Recruiters { get; set; } = [];
    public List<SelectOption> Sources { get; set; } = [];
    public List<AuditRow> History { get; set; } = [];
    public bool CanSeeSalary { get; set; }
    public bool CanManage { get; set; }
    public bool CanOpenRequisition { get; set; }

    /// <summary>What stops this job from being opened.</summary>
    public List<string> Missing { get; set; } = [];
    public bool CanEdit => CanManage && Status is JobStatus.Draft or JobStatus.Open or JobStatus.OnHold;
    public bool SalaryAboveBudget => CanSeeSalary && MaxSalary > BudgetCtc;
}

public sealed class JobStatusForm
{
    public int JobId { get; set; }
    public string To { get; set; } = "";
    [Display(Name = "Reason"), StringLength(500)] public string? Reason { get; set; }
}

public sealed class InternalOpening
{
    public int JobId { get; set; }
    public string JobNo { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string? LocationName { get; set; }
    public string? EmploymentTypeName { get; set; }
    public decimal MinExperience { get; set; }
    public decimal? MaxExperience { get; set; }
    public string Qualification { get; set; } = "";
    public string Skills { get; set; } = "";
    public string JobDescription { get; set; } = "";
    public DateTime OpenedOn { get; set; }
}
