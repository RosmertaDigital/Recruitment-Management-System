using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Offers;

public static class LetterStatus
{
    public const string Draft = "Draft";
    public const string PendingApproval = "PendingApproval";
    public const string Approved = "Approved";
    public const string Released = "Released";
    public const string Accepted = "Accepted";
    public const string Declined = "Declined";
    public const string Negotiation = "Negotiation";
    public const string Expired = "Expired";
    public const string Withdrawn = "Withdrawn";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Display = new Dictionary<string, (string, string)>
    {
        [Draft] = ("Draft", "neutral"), [PendingApproval] = ("Pending approval", "warning"), [Approved] = ("Approved", "success"), [Released] = ("Released", "info"), [Accepted] = ("Accepted", "success"),
        [Declined] = ("Declined", "danger"), [Negotiation] = ("Negotiation", "warning"), [Expired] = ("Expired", "neutral"), [Withdrawn] = ("Withdrawn", "neutral")
    };

    public static bool IsLive(string status) => status is not (Declined or Withdrawn);
    /// <summary>A new version starts over as a draft, so it always needs authorization again.</summary>
    public static bool CanRevise(string status) => status is Draft or Approved or Negotiation or Expired;
    /// <summary>An answer given in time can still be recorded after the letter expired.</summary>
    public static bool CanAnswer(string status) => status is Released or Expired;
}

public static class LetterTypes
{
    public const string Loi = "LOI";
    public const string Offer = "Offer";
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string> { [Loi] = "LOI", [Offer] = "Offer letter" };
}

public sealed class LetterRow
{
    public int LetterId { get; set; }
    public string LetterType { get; set; } = "";
    public string LetterNo { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime StatusOn { get; set; }
    public string? StatusReason { get; set; }
    public int VersionNo { get; set; }
    public int RowVersion { get; set; }
    public List<LetterVersionRow> Versions { get; set; } = [];
    public List<ApprovalRound> Approvals { get; set; } = [];
    public int? TaskId { get; set; }

    public string TypeName => LetterTypes.Names[LetterType];
    public bool IsLive => LetterStatus.IsLive(Status);
    public LetterVersionRow Current => Versions.First(v => v.VersionNo == VersionNo);
}

public sealed class LetterVersionRow
{
    public int LetterId { get; set; }
    public int VersionNo { get; set; }
    public string Source { get; set; } = "";
    public string? TemplateName { get; set; }
    public Guid FileId { get; set; }
    public decimal ProposedCtc { get; set; }
    public int RevisionNo { get; set; }
    public DateOnly JoiningDate { get; set; }
    public DateOnly ValidUntil { get; set; }
    public string? ChangeNote { get; set; }
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
    public DateTime? ReleasedOn { get; set; }
    public string? ReleasedByName { get; set; }
    public string? Response { get; set; }
    public DateOnly? RespondedOn { get; set; }
    public string? ResponseNote { get; set; }
    public string? ResponseByName { get; set; }
    public Guid? SignedFileId { get; set; }
}

public sealed class OfferPage
{
    public required ApplicationScope Scope { get; init; }
    public required List<LetterRow> Letters { get; init; }
    public required List<AuditRow> Activity { get; init; }
    /// <summary>What has to happen before a letter can be prepared, or null.</summary>
    public string? Waiting { get; init; }
    public decimal? ApprovedCtc { get; init; }
    public DateOnly? JoiningDate { get; init; }
    public bool HasVacancy { get; init; }

    public bool IsOpen => Scope.Status == ApplicationStatus.Selected;
    public LetterRow? Live(string type) => Letters.FirstOrDefault(l => l.LetterType == type && l.IsLive);
    public bool CanAct => Scope.CanManageOffers && IsOpen;
    /// <summary>Confirmed (P-08): the LOI first, and the offer letter only after the candidate accepted it.</summary>
    public string? NextType => !CanAct || Waiting is not null ? null : Live(LetterTypes.Loi) is not { } loi ? LetterTypes.Loi
        : loi.Status == LetterStatus.Accepted && Live(LetterTypes.Offer) is null ? LetterTypes.Offer : null;
}

/// <summary>A new letter, or a new version of one (LetterId above 0).</summary>
public sealed class LetterForm
{
    public int ApplicationId { get; set; }
    public int LetterId { get; set; }
    public int RowVersion { get; set; }
    public string LetterType { get; set; } = "";
    [Display(Name = "Prepare from"), Required(ErrorMessage = "Choose how the letter is made.")] public string? Source { get; set; } = "Generated";
    [Display(Name = "Template")] public int? TemplateId { get; set; }
    [Display(Name = "Answer expected by"), Required(ErrorMessage = "Enter the last day for the answer.")] public DateOnly? ValidUntil { get; set; }
    [Display(Name = "What changed"), StringLength(500)] public string? ChangeNote { get; set; }
    public string TypeName => LetterTypes.Names.GetValueOrDefault(LetterType, "Letter");
}

public sealed class LetterActionForm
{
    public int ApplicationId { get; set; }
    public int LetterId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Reason"), StringLength(500)] public string? Reason { get; set; }
}

public sealed class LetterAnswerForm
{
    public int ApplicationId { get; set; }
    public int LetterId { get; set; }
    public int RowVersion { get; set; }
    /// <summary>"Accepted", "Declined" or "Negotiation".</summary>
    [Display(Name = "Answer"), Required(ErrorMessage = "Choose the answer.")] public string? Response { get; set; }
    [Display(Name = "Answered on"), Required(ErrorMessage = "Enter the date.")] public DateOnly? RespondedOn { get; set; }
    [Display(Name = "What the candidate said"), StringLength(1000)] public string? Note { get; set; }
    [Display(Name = "Candidate asks for, a year (₹)"), Range(1, 999_999_999, ErrorMessage = "Enter an amount above 0.")] public decimal? AskedCtc { get; set; }
}

// ---------------------------------------------------------------- templates
public sealed class LetterTemplateRow
{
    public int TemplateId { get; set; }
    public int? CompanyId { get; set; }
    public string LetterType { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public string SignatoryName { get; set; } = "";
    public string SignatoryTitle { get; set; } = "";
    public bool IsActive { get; set; }
    public int Letters { get; set; }
    public DateTime? UpdatedOn { get; set; }
}

public sealed class LetterTemplateForm
{
    public int TemplateId { get; set; }
    public int? CompanyId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Letter"), Required(ErrorMessage = "Choose the letter.")] public string? LetterType { get; set; }
    [Display(Name = "Template name"), Required(ErrorMessage = "Enter a name."), StringLength(150)] public string? TemplateName { get; set; }
    [Display(Name = "Text of the letter"), Required(ErrorMessage = "Write the letter."), StringLength(20000)] public string? Body { get; set; }
    [Display(Name = "Signed by"), Required(ErrorMessage = "Enter who signs."), StringLength(150)] public string? SignatoryName { get; set; }
    [Display(Name = "Their title"), Required(ErrorMessage = "Enter the title."), StringLength(150)] public string? SignatoryTitle { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
}
