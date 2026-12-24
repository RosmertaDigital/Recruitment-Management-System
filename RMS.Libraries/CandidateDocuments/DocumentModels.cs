using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Applications;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;

namespace RMS.Libraries.CandidateDocuments;

public static class DocumentStatus
{
    public const string Requested = "Requested";
    public const string Uploaded = "Uploaded";
    public const string Verified = "Verified";
    public const string Rejected = "Rejected";
    public const string Waived = "Waived";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Display = new Dictionary<string, (string, string)>
    {
        [Requested] = ("Missing", "neutral"), [Uploaded] = ("To verify", "warning"), [Verified] = ("Verified", "success"), [Rejected] = ("Needs a new upload", "danger"), [Waived] = ("Not needed", "neutral")
    };
}

public sealed class DocumentRow
{
    public int ApplicationDocumentId { get; set; }
    public int DocumentTypeId { get; set; }
    public string TypeName { get; set; } = "";
    public string Category { get; set; } = "";
    public string AskedAt { get; set; } = "";
    public string? Instructions { get; set; }
    public bool IsRequired { get; set; }
    public string Status { get; set; } = "";
    public string? Note { get; set; }
    public string? WaivedReason { get; set; }
    public int RowVersion { get; set; }
    public List<SubmissionRow> Submissions { get; set; } = [];

    /// <summary>Set for the reader: may this person open the files?</summary>
    public bool CanOpen { get; set; }
    public bool IsConfidential => DocumentCategories.IsConfidential(Category);
    public SubmissionRow? Current => Submissions.FirstOrDefault(s => s.Status is "Pending" or "Verified");
    public bool TakesUploads => Status is DocumentStatus.Requested or DocumentStatus.Uploaded or DocumentStatus.Rejected;
}

public sealed class SubmissionRow
{
    public int SubmissionId { get; set; }
    public int ApplicationDocumentId { get; set; }
    public int SubmissionNo { get; set; }
    public string Status { get; set; } = "";
    /// <summary>Null: the candidate, through a link.</summary>
    public string? SubmittedByName { get; set; }
    public DateTime SubmittedOn { get; set; }
    public DateTime? ReviewedOn { get; set; }
    public string? ReviewedByName { get; set; }
    public string? ReviewNote { get; set; }
    public List<DocumentFileRow> Files { get; set; } = [];
}

public sealed class DocumentFileRow
{
    public int SubmissionId { get; set; }
    public Guid FileId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public bool IsImage => ContentType.StartsWith("image/", StringComparison.Ordinal);
    public bool IsPdf => ContentType == "application/pdf";
}

public sealed class UploadLinkRow
{
    public DateTime ExpiresOn { get; set; }
    public DateTime? LastUsedOn { get; set; }
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
    public bool IsExpired => ExpiresOn <= DateTime.UtcNow;
}

public sealed class DocumentsPage
{
    public required ApplicationScope Scope { get; init; }
    public required List<DocumentRow> Documents { get; init; }
    public UploadLinkRow? Link { get; init; }

    public bool IsOpen => Scope.Status is ApplicationStatus.Selected or ApplicationStatus.Joined;
    public int Needed => Documents.Count(d => d.IsRequired && d.Status != DocumentStatus.Waived);
    public int Done => Documents.Count(d => d.IsRequired && d.Status == DocumentStatus.Verified);
}

public sealed class DocumentRequestForm
{
    public int ApplicationId { get; set; }
    [Display(Name = "Document"), Required(ErrorMessage = "Choose the document.")] public int? DocumentTypeId { get; set; }
    [Display(Name = "Required")] public bool IsRequired { get; set; } = true;
    [Display(Name = "Note to the candidate"), StringLength(500)] public string? Note { get; set; }
}

public sealed class DocumentReviewForm
{
    public int ApplicationId { get; set; }
    public int DocumentId { get; set; }
    /// <summary>The submission that was on the screen: a newer one must be looked at first.</summary>
    public int SubmissionId { get; set; }
    /// <summary>"Verify" or "Reject".</summary>
    [Display(Name = "Result"), Required(ErrorMessage = "Choose the result.")] public string? Decision { get; set; }
    [Display(Name = "What is wrong"), StringLength(500)] public string? Note { get; set; }
}

public sealed class DocumentWaiveForm
{
    public int ApplicationId { get; set; }
    public int DocumentId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Reason"), Required(ErrorMessage = "Enter the reason."), StringLength(500)] public string? Reason { get; set; }
}

/// <summary>What a candidate sees behind an upload link. It never offers a file back: whoever has the link can only add.</summary>
public sealed class UploadPortal
{
    public required string FirstName { get; init; }
    public required string CompanyName { get; init; }
    public required string JobTitle { get; init; }
    public required DateTime ExpiresOn { get; init; }
    public required string? NoticeText { get; init; }
    public required List<DocumentRow> Documents { get; init; }
}
