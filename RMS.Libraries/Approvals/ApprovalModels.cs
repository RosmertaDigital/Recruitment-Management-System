using System.ComponentModel.DataAnnotations;
using System.Globalization;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Approvals;

public enum ApprovalDecision { Approve, Reject, SendBack }

public static class ApproverTypes
{
    public const string ReportingManager = "ReportingManager";
    public const string DepartmentHead = "DepartmentHead";
    public const string Role = "Role";

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [ReportingManager] = "Requester's reporting manager",
        [DepartmentHead] = "Head of the department",
        [Role] = "Anyone with a role"
    };
}

/// <summary>
/// Something a condition can ask about a document. Choices make it a list; otherwise it is a number. With a Master
/// ("company" or "grade") the choices are the codes of that master, filled in by WorkflowService.
/// </summary>
public sealed record ApprovalFact(string Code, string Label, IReadOnlyDictionary<string, string>? Choices = null, string? Master = null);

/// <summary>A kind of approval that administrators can configure, and what its conditions may use.</summary>
public sealed record ApprovalWorkflowType(string Code, string Name, string Summary, ApprovalFact[] Facts);

public static class ApprovalWorkflowTypes
{
    public const string Requisition = "Requisition";
    public const string Salary = "Salary";
    public const string Hiring = "Hiring";
    public const string Letter = "Letter";

    private static readonly ApprovalFact[] SalaryFacts =
    [
        new("company", "Company", Master: "company"),
        new("grade", "Grade", Master: "grade"),
        new("grade_band", "Grade band", new Dictionary<string, string> { ["E"] = "E band", ["M"] = "M band" }),
        new("ctc", "CTC a year (₹)"),
        new("percent_of_budget", "CTC in percent of the budget"),
        new("increase_percent", "Increase over the current CTC in percent"),
        new("buyout_amount", "Notice period buyout (₹)")
    ];

    public static readonly ApprovalWorkflowType[] All =
    [
        new(Requisition, "Requisition", "Used for new requisitions and for amendments to approved ones, in every company.",
        [
            new("hiring_type", "Hiring type", new Dictionary<string, string> { ["New"] = "New position", ["Replacement"] = "Replacement" }),
            new("days_after_lwd", "Days after the last working date"),
            new("vacancies", "Number of vacancies"),
            new("budget_per_vacancy", "Budget per vacancy (₹)"),
            new("total_budget", "Total budget (₹)")
        ]),
        new(Salary, "Salary", "Used for the first salary proposal of a candidate and for every increase of the CTC or the notice period buyout.", SalaryFacts),
        new(Hiring, "Management hiring approval", "Used before a candidate gets a letter, and again after an increase of the salary.", SalaryFacts),
        new(Letter, "Letter authorization", "Used for every version of an LOI or offer letter before it can be released.",
            [new("letter_type", "Letter", new Dictionary<string, string> { ["LOI"] = "LOI", ["Offer"] = "Offer letter" }), new("source", "Made from", new Dictionary<string, string> { ["Generated"] = "A template", ["Uploaded"] = "An uploaded file" }), .. SalaryFacts])
    ];

    public static ApprovalWorkflowType Find(string? code) => All.FirstOrDefault(t => t.Code == code) ?? throw new RecordNotFoundException();
}

public sealed class WorkflowCondition
{
    public int StepId { get; set; }
    public string FactCode { get; set; } = "";
    public string Operator { get; set; } = "=";
    public string ComparedValue { get; set; } = "";
}

public sealed class WorkflowStep
{
    public int StepId { get; set; }
    public int WorkflowId { get; set; }
    public int LineNo { get; set; }
    public int StepNo { get; set; }
    public string StepName { get; set; } = "";
    public string ApproverType { get; set; } = "";
    public int? ApproverRoleId { get; set; }
    public string? ApproverRoleName { get; set; }
    public bool MatchAll { get; set; }
    public int? ReminderDays { get; set; }
    public int? EscalationDays { get; set; }
    public int? EscalationRoleId { get; set; }
    public string? EscalationRoleName { get; set; }
    public List<WorkflowCondition> Conditions { get; set; } = [];
}

public sealed class WorkflowVersion
{
    public int WorkflowId { get; set; }
    public string WorkflowCode { get; set; } = "";
    public int VersionNo { get; set; }
    public bool IsCurrent { get; set; }
    public string ChangeNote { get; set; } = "";
    public DateTime CreatedOn { get; set; }
    public string? CreatedByName { get; set; }
    public int RequestCount { get; set; }
    public List<WorkflowStep> Steps { get; set; } = [];
}

/// <summary>Decides which steps a document needs. Pure, so every rule is unit tested without a database.</summary>
public static class ApprovalRules
{
    /// <summary>A step without conditions always applies. A fact the document does not have never matches.</summary>
    public static bool Applies(WorkflowStep step, IReadOnlyDictionary<string, object?> facts)
    {
        if (step.Conditions.Count == 0) return true;
        return step.MatchAll ? step.Conditions.All(c => Matches(c, facts)) : step.Conditions.Any(c => Matches(c, facts));
    }

    private static bool Matches(WorkflowCondition condition, IReadOnlyDictionary<string, object?> facts)
    {
        if (!facts.TryGetValue(condition.FactCode, out var actual) || actual is null) return false;
        if (actual is string text)
        {
            var same = string.Equals(text, condition.ComparedValue, StringComparison.OrdinalIgnoreCase);
            return condition.Operator switch { "=" => same, "<>" => !same, _ => false };
        }
        var compared = Convert.ToDecimal(actual, CultureInfo.InvariantCulture).CompareTo(decimal.Parse(condition.ComparedValue, CultureInfo.InvariantCulture));
        return condition.Operator switch
        {
            "=" => compared == 0, "<>" => compared != 0, ">" => compared > 0, ">=" => compared >= 0, "<" => compared < 0, "<=" => compared <= 0,
            _ => false
        };
    }

    /// <summary>"Hiring type is New position, or Days after the last working date is more than 30".</summary>
    public static string Describe(ApprovalWorkflowType type, WorkflowStep step)
    {
        if (step.Conditions.Count == 0) return "Always";
        return string.Join(step.MatchAll ? ", and " : ", or ", step.Conditions.Select(c =>
        {
            var fact = type.Facts.FirstOrDefault(f => f.Code == c.FactCode);
            var value = fact?.Choices?.GetValueOrDefault(c.ComparedValue) ?? c.ComparedValue;
            return $"{fact?.Label ?? c.FactCode} {OperatorLabels[c.Operator]} {value}";
        }));
    }

    public static readonly IReadOnlyDictionary<string, string> OperatorLabels = new Dictionary<string, string>
    {
        ["="] = "is", ["<>"] = "is not", [">"] = "is more than", [">="] = "is at least", ["<"] = "is less than", ["<="] = "is at most"
    };
}

/// <summary>What a module hands to the engine when it asks for approval.</summary>
public sealed record ApprovalSubmission(string WorkflowCode, string DocumentType, int DocumentId, string Title, string Url,
    int CompanyId, int DepartmentId, int RequesterEmployeeId, IReadOnlyDictionary<string, object?> Facts);

/// <summary>The end of a request, given to the module that owns the document, inside the same transaction.</summary>
public sealed record ApprovalOutcome(int RequestId, int DocumentId, string Status, string DecidedBy, string? Comments);

public sealed class ApprovalRequestRow
{
    public int RequestId { get; set; }
    public int CompanyId { get; set; }
    public int DepartmentId { get; set; }
    public string DocumentType { get; set; } = "";
    public int DocumentId { get; set; }
    public string DocumentTitle { get; set; } = "";
    public string DocumentUrl { get; set; } = "";
    public string Status { get; set; } = "";
    public int RequesterEmployeeId { get; set; }
    public int SubmittedByUserId { get; set; }
}

public sealed class ApprovalTaskRow
{
    public int TaskId { get; set; }
    public int RequestId { get; set; }
    public int StepNo { get; set; }
    public string StepName { get; set; } = "";
    public int? ApproverEmployeeId { get; set; }
    public int? ApproverRoleId { get; set; }
    public string Status { get; set; } = "";
}

/// <summary>One line of an approval timeline.</summary>
public sealed class ApprovalTimelineStep
{
    public int TaskId { get; set; }
    public int RequestId { get; set; }
    public int StepNo { get; set; }
    public string StepName { get; set; } = "";
    public string Approver { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime? ActivatedOn { get; set; }
    public DateTime? DecidedOn { get; set; }
    public string? DecidedBy { get; set; }
    public string? Comments { get; set; }
    public bool IsRequester { get; set; }
    public DateTime? EscalatedOn { get; set; }
    public string? ReassignedFrom { get; set; }
}

public sealed class ApprovalRound
{
    public int RequestId { get; set; }
    public string DocumentType { get; set; } = "";
    public int DocumentId { get; set; }
    public string Status { get; set; } = "";
    public int VersionNo { get; set; }
    public DateTime SubmittedOn { get; set; }
    public string SubmittedBy { get; set; } = "";
    public DateTime? CompletedOn { get; set; }
    public List<ApprovalTimelineStep> Steps { get; set; } = [];

    public string PendingWith => string.Join(", ", Steps.Where(s => s.Status == "Pending").Select(s => s.Approver.Contains(s.StepName) ? s.Approver : $"{s.Approver} ({s.StepName})"));
}

public sealed class InboxQuery : ListQuery
{
    /// <summary>False: waiting for me. True: decided by me.</summary>
    public bool Done { get; set; }
}

public sealed class InboxRow
{
    public int TaskId { get; set; }
    public string DocumentType { get; set; } = "";
    public string DocumentTitle { get; set; } = "";
    public string DocumentUrl { get; set; } = "";
    public string CompanyCode { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string StepName { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime SubmittedOn { get; set; }
    public DateTime? ActivatedOn { get; set; }
    public DateTime? DecidedOn { get; set; }
    public string? Comments { get; set; }
}

public sealed class OpenApprovalRow
{
    public int TaskId { get; set; }
    public string DocumentTitle { get; set; } = "";
    public string DocumentUrl { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string StepName { get; set; } = "";
    public string Approver { get; set; } = "";
    public bool IsPerson { get; set; }
    public bool CanAct { get; set; }
    public DateTime ActivatedOn { get; set; }
    public DateTime? EscalatedOn { get; set; }
    public int ReminderCount { get; set; }
}

public sealed class DecisionForm
{
    public int TaskId { get; set; }
    [Display(Name = "Comments"), StringLength(1000, ErrorMessage = "Use at most 1,000 characters.")]
    public string? Comments { get; set; }
}

public sealed class ReassignForm
{
    public int TaskId { get; set; }
    [Display(Name = "New approver"), Required(ErrorMessage = "Choose the new approver.")]
    public int? EmployeeId { get; set; }
    public string? EmployeeLabel { get; set; }
    [Display(Name = "Reason"), Required(ErrorMessage = "Enter the reason."), StringLength(500)]
    public string? Reason { get; set; }
}

// ---------------------------------------------------------------- publishing a new version
public sealed class WorkflowForm
{
    public int BasedOnVersion { get; set; }
    public List<WorkflowStepForm> Steps { get; set; } = [];

    [Display(Name = "What changed and why"), Required(ErrorMessage = "Describe the change."), StringLength(300)]
    public string? ChangeNote { get; set; }
}

public sealed class WorkflowStepForm
{
    [Display(Name = "Order"), Range(1, 20, ErrorMessage = "Enter 1 to 20.")] public int StepNo { get; set; } = 1;
    [Display(Name = "Step name"), Required(ErrorMessage = "Enter a step name."), StringLength(100)] public string? StepName { get; set; }
    [Display(Name = "Approver"), Required(ErrorMessage = "Choose the approver.")] public string? ApproverType { get; set; }
    [Display(Name = "Role")] public int? ApproverRoleId { get; set; }
    [Display(Name = "Remind every (days)"), Range(1, 60, ErrorMessage = "Enter 1 to 60 days.")] public int? ReminderDays { get; set; }
    [Display(Name = "Escalate after (days)"), Range(1, 90, ErrorMessage = "Enter 1 to 90 days.")] public int? EscalationDays { get; set; }
    [Display(Name = "Escalate to")] public int? EscalationRoleId { get; set; }
    public bool MatchAll { get; set; }
    public List<WorkflowConditionForm> Conditions { get; set; } = [];
}

public sealed class WorkflowConditionForm
{
    public string? FactCode { get; set; }
    public string? Operator { get; set; }
    [StringLength(60)] public string? ComparedValue { get; set; }
}
