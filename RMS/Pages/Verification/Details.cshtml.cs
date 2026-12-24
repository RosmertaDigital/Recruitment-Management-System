using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.CandidateDocuments;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Verification;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.BgvView, Permissions.BgvManage, Permissions.BgvException)]
public sealed class VerificationDetailsModel(VerificationService verification, DocumentService documents) : RmsPageModel
{
    public VerificationPage Detail { get; private set; } = null!;

    // Drawer forms
    public FindingForm Finding { get; private set; } = new();
    public CheckDecisionForm Result { get; private set; } = new();
    public ReferenceForm Reference { get; private set; } = new();
    public ReferenceResultForm Outcome { get; private set; } = new();
    public CheckItemRow Item { get; private set; } = new();
    public ReferenceRow Referee { get; private set; } = new();
    public List<SelectOption> Options { get; private set; } = [];

    public async Task OnGetAsync(int id, CancellationToken ct) => Detail = await verification.PageAsync(id, ct);

    public async Task<IActionResult> OnGetFileAsync(int id, Guid fileId, CancellationToken ct)
    {
        var (content, file) = await verification.OpenFileAsync(id, fileId, ct);
        return Document(content, file, true);
    }

    /// <summary>A document of the candidate. The documents service decides whether this reader may open it.</summary>
    public async Task<IActionResult> OnGetDocumentAsync(int id, Guid fileId, CancellationToken ct)
    {
        var (content, file) = await documents.OpenAsync(id, fileId, ct);
        return Document(content, file, true);
    }

    // ---------------------------------------------------------------- checks
    public Task<IActionResult> OnPostStartAsync(int id, string? agency) => ActAsync(() => verification.StartAsync(id, agency), "Background verification started.", new { id });

    public async Task<IActionResult> OnGetCheckFormAsync(int id, CancellationToken ct)
    {
        Options = await verification.ChecksAsync(id, ct);
        return PagePartial("_CheckForm");
    }

    public async Task<IActionResult> OnPostCheckAsync(int id, [Bind(Prefix = "Form.CheckId")] int? checkId, CancellationToken ct)
    {
        Options = await verification.ChecksAsync(id, ct);
        return await SaveDrawerAsync("_CheckForm", async () => { await verification.AddCheckAsync(id, checkId); return "Check added."; });
    }

    private async Task LoadItemAsync(int id, int itemId, CancellationToken ct)
    {
        Detail = await verification.PageAsync(id, ct);
        Item = Detail.Check?.Items.FirstOrDefault(i => i.ItemId == itemId) ?? throw new RecordNotFoundException();
        Options = await verification.DocumentTypesAsync(id, ct);
    }

    public async Task<IActionResult> OnGetFindingFormAsync(int id, int itemId, CancellationToken ct)
    {
        await LoadItemAsync(id, itemId, ct);
        Finding = new FindingForm { ItemId = itemId, RowVersion = Item.RowVersion };
        return PagePartial("_FindingForm");
    }

    public async Task<IActionResult> OnPostFindingAsync(int id, [Bind(Prefix = "Finding")] FindingForm form, [Bind(Prefix = "Finding.File")] IFormFile? file, CancellationToken ct)
    {
        await LoadItemAsync(id, form.ItemId, ct);
        (form.ApplicationId, Finding) = (id, form);
        return await SaveDrawerAsync("_FindingForm", async () => { await verification.AddFindingAsync(form, ToUpload(file)); return "Check updated."; }, prefix: "Finding");
    }

    public async Task<IActionResult> OnGetResultFormAsync(int id, string what, CancellationToken ct)
    {
        Detail = await verification.PageAsync(id, ct);
        Result = new CheckDecisionForm { Action = what, RowVersion = Detail.Check?.RowVersion ?? throw new RecordNotFoundException() };
        return PagePartial("_ResultForm");
    }

    public Task<IActionResult> OnPostResultAsync(int id, [Bind(Prefix = "Result")] CheckDecisionForm form)
    {
        (form.ApplicationId, Result) = (id, form);
        return SaveDrawerAsync("_ResultForm", async () => { await verification.DecideAsync(form); return form.Action == "Reopen" ? "Verification reopened." : form.Action == "Exception" ? "Exception recorded." : "Verification completed."; }, prefix: "Result");
    }

    // ---------------------------------------------------------------- references
    public IActionResult OnGetReferenceForm() => PagePartial("_ReferenceForm");

    public Task<IActionResult> OnPostReferenceAsync(int id, [Bind(Prefix = "Reference")] ReferenceForm form)
    {
        (form.ApplicationId, Reference) = (id, form);
        return SaveDrawerAsync("_ReferenceForm", async () => { await verification.AddReferenceAsync(form); return "Reference added."; }, prefix: "Reference");
    }

    private async Task LoadRefereeAsync(int id, int referenceId, CancellationToken ct) =>
        Referee = (Detail = await verification.PageAsync(id, ct)).References.FirstOrDefault(r => r.ReferenceCheckId == referenceId) ?? throw new RecordNotFoundException();

    public async Task<IActionResult> OnGetOutcomeFormAsync(int id, int referenceId, CancellationToken ct)
    {
        await LoadRefereeAsync(id, referenceId, ct);
        Outcome = new ReferenceResultForm { ReferenceCheckId = referenceId, RowVersion = Referee.RowVersion };
        return PagePartial("_OutcomeForm");
    }

    public async Task<IActionResult> OnPostOutcomeAsync(int id, [Bind(Prefix = "Outcome")] ReferenceResultForm form, CancellationToken ct)
    {
        await LoadRefereeAsync(id, form.ReferenceCheckId, ct);
        (form.ApplicationId, Outcome) = (id, form);
        return await SaveDrawerAsync("_OutcomeForm", async () => { await verification.CompleteReferenceAsync(form); return "Reference saved."; }, prefix: "Outcome");
    }
}
