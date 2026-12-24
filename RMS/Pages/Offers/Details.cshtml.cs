using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Approvals;
using RMS.Libraries.Offers;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Time;
using RMS.Pages.Shared;

namespace RMS.Pages;

/// <summary>LOI and offer letter of one candidate. Whoever authorizes letters opens it without an offers permission, so the service decides.</summary>
public sealed class OfferDetailsModel(OfferService offers, ApprovalService approvals) : RmsPageModel
{
    public OfferPage Detail { get; private set; } = null!;
    public LetterForm Letter { get; private set; } = new();
    public LetterAnswerForm Answer { get; private set; } = new();
    public LetterActionForm Act { get; private set; } = new();
    public LetterRow Chosen { get; private set; } = null!;
    public List<SelectOption> Templates { get; private set; } = [];

    public async Task OnGetAsync(int id, CancellationToken ct) => Detail = await offers.PageAsync(id, ct);

    private async Task LoadAsync(int id, int letterId, CancellationToken ct)
    {
        Detail = await offers.PageAsync(id, ct);
        Chosen = Detail.Letters.FirstOrDefault(l => l.LetterId == letterId) ?? throw new RecordNotFoundException();
    }

    public async Task<IActionResult> OnGetPreviewAsync(int id, Guid fileId, CancellationToken ct)
    {
        var (content, file) = await offers.OpenAsync(id, fileId, ct);
        await content.DisposeAsync();
        return FilePreview(file.FileName, file.ContentType != "application/pdf", inline => Url.Page(null, "File", new { id, fileId, inline }));
    }

    public async Task<IActionResult> OnGetFileAsync(int id, Guid fileId, bool inline, CancellationToken ct)
    {
        var (content, file) = await offers.OpenAsync(id, fileId, ct);
        return Document(content, file, inline);
    }

    // ---------------------------------------------------------------- preparing
    public async Task<IActionResult> OnGetLetterFormAsync(int id, int letterId, CancellationToken ct)
    {
        Letter = await offers.FormAsync(id, letterId, ct);
        Templates = await offers.TemplatesAsync(id, Letter.LetterType, ct);
        if (Templates.Count > 0) Letter.TemplateId = Templates[0].Id;
        return PagePartial("_LetterForm");
    }

    public async Task<IActionResult> OnPostLetterAsync(int id, [Bind(Prefix = "Letter")] LetterForm form, [Bind(Prefix = "Letter.File")] IFormFile? file, CancellationToken ct)
    {
        (form.ApplicationId, Letter) = (id, form);
        Templates = await offers.TemplatesAsync(id, form.LetterType, ct);
        return await SaveDrawerAsync("_LetterForm", async () => { await offers.PrepareAsync(form, ToUpload(file)); return "Draft saved. Check it, then send it for approval."; }, prefix: "Letter");
    }

    // ---------------------------------------------------------------- authorization, release and answer
    public Task<IActionResult> OnPostDecideAsync(int id, ApprovalDecision decision, [Bind(Prefix = "Decision")] DecisionForm form) => DecideAsync(approvals, id, decision, form);

    public Task<IActionResult> OnPostSubmitAsync(int id, [Bind(Prefix = "Act")] LetterActionForm form)
    {
        form.ApplicationId = id;
        return ActAsync(() => offers.SubmitAsync(form), "Sent for approval.", new { id });
    }

    public Task<IActionResult> OnPostReleaseAsync(int id, [Bind(Prefix = "Act")] LetterActionForm form)
    {
        form.ApplicationId = id;
        return ActAsync(() => offers.ReleaseAsync(form), "Released. Download the letter and send it to the candidate.", new { id });
    }

    public async Task<IActionResult> OnGetAnswerFormAsync(int id, int letterId, CancellationToken ct)
    {
        await LoadAsync(id, letterId, ct);
        Answer = new LetterAnswerForm { LetterId = letterId, RowVersion = Chosen.RowVersion, RespondedOn = IndianTimeZone.Today };
        return PagePartial("_AnswerForm");
    }

    public async Task<IActionResult> OnPostAnswerAsync(int id, [Bind(Prefix = "Answer")] LetterAnswerForm form, [Bind(Prefix = "Answer.File")] IFormFile? file, CancellationToken ct)
    {
        await LoadAsync(id, form.LetterId, ct);
        (form.ApplicationId, Answer) = (id, form);
        return await SaveDrawerAsync("_AnswerForm", async () => { await offers.AnswerAsync(form, ToUpload(file)); return "Answer recorded."; }, prefix: "Answer");
    }

    public async Task<IActionResult> OnGetWithdrawFormAsync(int id, int letterId, CancellationToken ct)
    {
        await LoadAsync(id, letterId, ct);
        Act = new LetterActionForm { LetterId = letterId, RowVersion = Chosen.RowVersion };
        return PagePartial("_WithdrawForm");
    }

    public async Task<IActionResult> OnPostWithdrawAsync(int id, [Bind(Prefix = "Act")] LetterActionForm form, CancellationToken ct)
    {
        await LoadAsync(id, form.LetterId, ct);
        (form.ApplicationId, Act) = (id, form);
        return await SaveDrawerAsync("_WithdrawForm", async () => { await offers.WithdrawAsync(form); return "Letter withdrawn."; }, prefix: "Act");
    }
}
