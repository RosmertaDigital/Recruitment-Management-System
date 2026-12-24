using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Applications;
using RMS.Libraries.CandidateDocuments;

namespace RMS.Libraries.Verification;

public static class VerificationStatus
{
    public const string InProgress = "InProgress";
    public const string Clear = "Clear";
    public const string Discrepancy = "Discrepancy";
    public const string Exception = "Exception";
    public const string Stopped = "Stopped";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Display = new Dictionary<string, (string, string)>
    {
        [InProgress] = ("In progress", "warning"), [Clear] = ("Clear", "success"), [Discrepancy] = ("Discrepancy found", "danger"), [Exception] = ("Accepted with exception", "warning"), [Stopped] = ("Stopped", "neutral")
    };

    /// <summary>For people without access to the verification: never whether something was found.</summary>
    public static (string Text, string Kind) Public(string? status) => status switch { null => ("Not started", "neutral"), InProgress => ("In progress", "warning"), Stopped => ("Stopped", "neutral"), _ => ("Completed", "info") };

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Items = new Dictionary<string, (string, string)>
    {
        ["Pending"] = ("Not started", "neutral"), ["InProgress"] = ("In progress", "warning"), ["NeedsInformation"] = ("Needs information", "warning"), ["Clear"] = ("Clear", "success"), ["Discrepancy"] = ("Discrepancy", "danger"), ["NotPossible"] = ("Not possible", "neutral")
    };

    public static bool IsFinal(string item) => item is "Clear" or "Discrepancy" or "NotPossible";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Decisions = new Dictionary<string, (string, string)>
    {
        ["Clear"] = ("Clear", "success"), ["Discrepancy"] = ("Discrepancy found", "danger"), ["Exception"] = ("Accepted with exception", "warning"), ["Reopened"] = ("Reopened", "neutral")
    };

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> References = new Dictionary<string, (string, string)> { ["Pending"] = ("To contact", "warning"), ["Completed"] = ("Completed", "success"), ["NotReachable"] = ("Not reachable", "neutral") };
    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Outcomes = new Dictionary<string, (string, string)> { ["Positive"] = ("Positive", "success"), ["Mixed"] = ("Mixed", "warning"), ["Negative"] = ("Negative", "danger") };
}

public sealed class BackgroundCheckRow
{
    public int BackgroundCheckId { get; set; }
    public string Status { get; set; } = "";
    public string? Agency { get; set; }
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
    public int RowVersion { get; set; }
    public List<CheckItemRow> Items { get; set; } = [];
    public List<DecisionRow> Decisions { get; set; } = [];
}

public sealed class CheckItemRow
{
    public int ItemId { get; set; }
    public string CheckName { get; set; } = "";
    public string Status { get; set; } = "";
    public int RowVersion { get; set; }
    public List<FindingRow> Findings { get; set; } = [];
}

public sealed class FindingRow
{
    public int ItemId { get; set; }
    public string Status { get; set; } = "";
    public string Comments { get; set; } = "";
    public Guid? FileId { get; set; }
    public string? FileName { get; set; }
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
}

public sealed class DecisionRow
{
    public string Decision { get; set; } = "";
    public string Comments { get; set; } = "";
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
}

public sealed class ReferenceRow
{
    public int ReferenceCheckId { get; set; }
    public string RefereeName { get; set; } = "";
    public string Organization { get; set; } = "";
    public string Relationship { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Outcome { get; set; }
    public string? Comments { get; set; }
    public DateTime? CheckedOn { get; set; }
    public string? CheckedByName { get; set; }
    public int RowVersion { get; set; }
}

public sealed class VerificationPage
{
    public required ApplicationScope Scope { get; init; }
    public BackgroundCheckRow? Check { get; init; }
    public required List<ReferenceRow> References { get; init; }
    /// <summary>Only the documents this reader may open.</summary>
    public required List<DocumentRow> Documents { get; init; }

    public bool IsOpen => Scope.Status is ApplicationStatus.Selected or ApplicationStatus.Joined;
    public bool CanWork => IsOpen && Scope.CanManageBgv && Check?.Status == VerificationStatus.InProgress;
    public bool CanStart => IsOpen && Scope.CanManageBgv && Check is null;
    public bool CanReopen => IsOpen && Scope.CanManageBgv && Check is { Status: not VerificationStatus.InProgress };
    public bool CanAccept => IsOpen && Scope.CanAcceptBgv && Check?.Status == VerificationStatus.Discrepancy;
}

public sealed class FindingForm
{
    public int ApplicationId { get; set; }
    public int ItemId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Status"), Required(ErrorMessage = "Choose the status.")] public string? Status { get; set; }
    [Display(Name = "What was checked and found"), Required(ErrorMessage = "Write what was checked and found."), StringLength(2000)] public string? Comments { get; set; }
    [Display(Name = "Ask the candidate for")] public int? DocumentTypeId { get; set; }
}

public sealed class CheckDecisionForm
{
    public int ApplicationId { get; set; }
    public int RowVersion { get; set; }
    /// <summary>"Complete", "Exception" or "Reopen".</summary>
    public string Action { get; set; } = "";
    [Display(Name = "Comments"), Required(ErrorMessage = "Write a comment."), StringLength(2000)] public string? Comments { get; set; }
}

public sealed class ReferenceForm
{
    public int ApplicationId { get; set; }
    [Display(Name = "Name"), Required(ErrorMessage = "Enter the name."), StringLength(150)] public string? RefereeName { get; set; }
    [Display(Name = "Company"), Required(ErrorMessage = "Enter the company."), StringLength(150)] public string? Organization { get; set; }
    [Display(Name = "Relationship to the candidate"), Required(ErrorMessage = "Enter the relationship."), StringLength(100)] public string? Relationship { get; set; }
    [Display(Name = "Phone or e-mail"), Required(ErrorMessage = "Enter how to reach them."), StringLength(200)] public string? Contact { get; set; }
}

public sealed class ReferenceResultForm
{
    public int ApplicationId { get; set; }
    public int ReferenceCheckId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Result"), Required(ErrorMessage = "Choose the result.")] public string? Status { get; set; }
    [Display(Name = "Impression")] public string? Outcome { get; set; }
    [Display(Name = "What was said"), Required(ErrorMessage = "Write what was said, or how you tried to reach them."), StringLength(2000)] public string? Comments { get; set; }
}
