using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Applications;
using RMS.Libraries.Candidates;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.CandidatesManage)]
[RequestSizeLimit(CandidateImportService.MaxBytes + 1024 * 1024)]
public sealed class CandidateImportModel(CandidateImportService import, ApplicationService applications) : RmsPageModel
{
    public List<SelectOption> Jobs { get; private set; } = [];
    public ImportPreview? Preview { get; private set; }
    public ImportResult? Result { get; private set; }
    public int? JobId { get; private set; }

    public async Task<IActionResult> OnGetAsync(int? id, CancellationToken ct)
    {
        if (id is { } importId)
        {
            try { Preview = await import.PreviewAsync(importId, ct); return Page(); }
            catch (BusinessRuleException ex) { Toast(ex.Message, "error"); return RedirectToPage(new { id = (int?)null }); }
        }
        Jobs = await applications.OpenJobsAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnGetTemplateAsync(CancellationToken ct) =>
        File(await import.TemplateAsync(ct), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "candidates-template.xlsx");

    public async Task<IActionResult> OnPostUploadAsync(IFormFile? file, int? jobId, CancellationToken ct)
    {
        Jobs = await applications.OpenJobsAsync(ct);
        try
        {
            if (jobId is not null && Jobs.All(j => j.Id != jobId)) throw new BusinessRuleException("Choose a job from the list.");
            return RedirectToPage(new { id = await import.UploadAsync(ToUpload(file) ?? throw new BusinessRuleException("Choose a file first.", "File"), jobId) });
        }
        catch (BusinessRuleException ex) { AddError(ex); }
        JobId = jobId;
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync(int id)
    {
        try { Result = await import.ConfirmAsync(id); return Page(); }
        catch (BusinessRuleException ex) { Toast(ex.Message, "error"); return RedirectToPage(new { id = (int?)null }); }
    }

    public async Task<IActionResult> OnPostDiscardAsync(int id)
    {
        await import.DiscardAsync(id);
        Toast("The upload was discarded. Nothing was imported.");
        return RedirectToPage(new { id = (int?)null });
    }
}