using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.CandidateDocuments;
using RMS.Libraries.Shared;

namespace RMS.Pages;

/// <summary>A recruiter reaches this through the job, without a documents permission, so the service decides.</summary>
public sealed class DocumentDetailsModel(DocumentService documents) : RmsPageModel
{
    private const string LinkKey = "UploadLink";

    public DocumentsPage Detail { get; private set; } = null!;
    public string? NewLink { get; private set; }

    // Drawer forms
    public DocumentRequestForm Ask { get; private set; } = new();
    public DocumentReviewForm Review { get; private set; } = new();
    public DocumentWaiveForm Waive { get; private set; } = new();
    public DocumentRow Chosen { get; private set; } = new();
    public List<SelectOption> Types { get; private set; } = [];

    public async Task OnGetAsync(int id, CancellationToken ct)
    {
        Detail = await documents.PageAsync(id, ct);
        if (TempData[LinkKey] is string token) NewLink = Url.Page("/Upload", null, new { token }, Request.Scheme);
    }

    private async Task LoadAsync(int id, int documentId, CancellationToken ct)
    {
        Detail = await documents.PageAsync(id, ct);
        Chosen = Detail.Documents.FirstOrDefault(d => d.ApplicationDocumentId == documentId) ?? throw new RecordNotFoundException();
    }

    // ---------------------------------------------------------------- the list
    public Task<IActionResult> OnPostStartAsync(int id) => ActAsync(() => documents.StartAsync(id), "The usual documents are on the list.", new { id });

    public async Task<IActionResult> OnGetAskFormAsync(int id, CancellationToken ct)
    {
        Types = await documents.TypesAsync(id, ct);
        return PagePartial("_AskForm");
    }

    public async Task<IActionResult> OnPostAskAsync(int id, [Bind(Prefix = "Ask")] DocumentRequestForm form, CancellationToken ct)
    {
        (form.ApplicationId, Ask, Types) = (id, form, await documents.TypesAsync(id, ct));
        return await SaveDrawerAsync("_AskForm", async () => { await documents.RequestAsync(form); return "Document added to the list."; }, prefix: "Ask");
    }

    public async Task<IActionResult> OnGetWaiveFormAsync(int id, int documentId, CancellationToken ct)
    {
        await LoadAsync(id, documentId, ct);
        Waive = new DocumentWaiveForm { DocumentId = documentId, RowVersion = Chosen.RowVersion };
        return PagePartial("_WaiveForm");
    }

    public async Task<IActionResult> OnPostWaiveAsync(int id, [Bind(Prefix = "Waive")] DocumentWaiveForm form, CancellationToken ct)
    {
        await LoadAsync(id, form.DocumentId, ct);
        (form.ApplicationId, Waive) = (id, form);
        return await SaveDrawerAsync("_WaiveForm", async () => { await documents.WaiveAsync(form); return "Marked as not needed."; }, prefix: "Waive");
    }

    public Task<IActionResult> OnPostRestoreAsync(int id, int documentId, int rowVersion) => ActAsync(() => documents.RestoreAsync(id, documentId, rowVersion), "The document is needed again.", new { id });

    // ---------------------------------------------------------------- files
    public async Task<IActionResult> OnGetUploadFormAsync(int id, int documentId, CancellationToken ct)
    {
        await LoadAsync(id, documentId, ct);
        return PagePartial("_UploadForm");
    }

    public async Task<IActionResult> OnPostUploadAsync(int id, int documentId, [Bind(Prefix = "Form.File")] List<IFormFile>? files, CancellationToken ct)
    {
        await LoadAsync(id, documentId, ct);
        return await SaveDrawerAsync("_UploadForm", async () => { await documents.UploadAsync(id, documentId, ToUploads(files)); return "Uploaded. It can be verified now."; });
    }

    public async Task<IActionResult> OnGetPreviewAsync(int id, int documentId, Guid fileId, CancellationToken ct)
    {
        await LoadAsync(id, documentId, ct);
        var file = Chosen.CanOpen ? Chosen.Submissions.SelectMany(s => s.Files).FirstOrDefault(f => f.FileId == fileId) : null;
        if (file is null) throw new RecordNotFoundException();
        return FilePreview(file.FileName, file.IsImage, inline => Url.Page(null, "File", new { id, fileId, inline }));
    }

    public async Task<IActionResult> OnGetFileAsync(int id, Guid fileId, bool inline, CancellationToken ct)
    {
        var (content, file) = await documents.OpenAsync(id, fileId, ct);
        return Document(content, file, inline);
    }

    // ---------------------------------------------------------------- verification
    public async Task<IActionResult> OnGetReviewFormAsync(int id, int documentId, CancellationToken ct)
    {
        await LoadAsync(id, documentId, ct);
        Review = new DocumentReviewForm { DocumentId = documentId, SubmissionId = Chosen.Current?.SubmissionId ?? throw new RecordNotFoundException() };
        return PagePartial("_ReviewForm");
    }

    public async Task<IActionResult> OnPostReviewAsync(int id, [Bind(Prefix = "Review")] DocumentReviewForm form, CancellationToken ct)
    {
        await LoadAsync(id, form.DocumentId, ct);
        (form.ApplicationId, Review) = (id, form);
        return await SaveDrawerAsync("_ReviewForm", async () => { await documents.ReviewAsync(form); return form.Decision == "Verify" ? "Document verified." : "Rejected. The candidate can upload it again."; }, prefix: "Review");
    }

    // ---------------------------------------------------------------- the upload link
    public async Task<IActionResult> OnPostLinkAsync(int id) => await ActAsync(async () => TempData[LinkKey] = await documents.CreateLinkAsync(id), "Upload link created.", new { id });
    public Task<IActionResult> OnPostEndLinkAsync(int id) => ActAsync(() => documents.RevokeLinkAsync(id), "The link does not work any more.", new { id });
}
