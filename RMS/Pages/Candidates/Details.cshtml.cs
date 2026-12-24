using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Applications;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;
using RMS.Pages.Shared;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.CandidatesView)]
[RequestSizeLimit(FileStore.MaxBytes + 1024 * 1024)]
public sealed class CandidateDetailsModel(CandidateService candidates, ApplicationService applications, OrganizationMasterService masters) : RmsPageModel
{
    public CandidateDetail Detail { get; private set; } = new();
    public ConsentForm Consent { get; private set; } = new();
    public AddApplicationForm Application { get; private set; } = new();
    public List<SelectOption> Jobs { get; private set; } = [];
    public List<SelectOption> Sources { get; private set; } = [];
    public bool CanAdd => applications.CanAdd;
    public bool CanAllowEarly => Current.Can(Permissions.ApplicationsOverride);
    public string EmployeeSources => string.Join('|', Sources.Where(s => s.Detail is SourceCodes.Referral or SourceCodes.Internal).Select(s => s.Id));

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        Detail = await candidates.DetailAsync(id, ct);
        if (Detail.MergedIntoId is not { } kept) return Page();
        Toast("This record was merged. You are looking at the one that was kept.");
        return RedirectToPage(new { id = kept });
    }

    // ---------------------------------------------------------------- resume
    public async Task<IActionResult> OnGetPreviewAsync(int id, int resumeId, CancellationToken ct)
    {
        var resume = (await candidates.DetailAsync(id, ct)).Resumes.FirstOrDefault(r => r.ResumeId == resumeId) ?? throw new RecordNotFoundException();
        return Partial("_ResumePreview", new ResumePreviewModel(resume.IsPdf ? Url.Page(null, "Resume", new { id, resumeId, inline = true }) : null, Url.Page(null, "Resume", new { id, resumeId })!, resume.FileName,
            resume.IsPdf ? null : await candidates.ResumeTextAsync(id, resumeId, ct)));
    }

    public async Task<IActionResult> OnGetResumeAsync(int id, int resumeId, bool inline, CancellationToken ct)
    {
        var (content, file) = await candidates.OpenResumeAsync(id, resumeId, ct);
        return Document(content, file, inline);
    }

    public Task<IActionResult> OnPostUploadAsync(int id, IFormFile? file) => ActAsync(
        () => candidates.UploadResumeAsync(id, ToUpload(file) ?? throw new BusinessRuleException("Choose a file first.")), "Resume uploaded.", new { id });

    // ---------------------------------------------------------------- consent and notes
    public IActionResult OnGetConsentForm(int id)
    {
        Consent = new ConsentForm { CandidateId = id, GivenOn = IndianTimeZone.Today };
        return PagePartial("_ConsentForm");
    }

    public Task<IActionResult> OnPostConsentAsync(int id, [Bind(Prefix = "Consent")] ConsentForm form)
    {
        form.CandidateId = id;
        Consent = form;
        return SaveDrawerAsync("_ConsentForm", async () => { await candidates.RecordConsentAsync(form); return "Consent recorded."; }, prefix: "Consent");
    }

    public IActionResult OnGetWithdrawForm() => Partial("_ReasonForm", WithdrawDrawer());
    private static ReasonDrawerModel WithdrawDrawer(string? reason = null) => new("WithdrawConsent", "Applications of this person cannot move to interviews or selection afterwards. Withdraw or reject open applications as well.", "Record withdrawal", "danger", Reason: reason);

    public async Task<IActionResult> OnPostWithdrawConsentAsync(int id, [Bind(Prefix = "Form.Reason")] string? reason)
    {
        try { await candidates.WithdrawConsentAsync(id, reason); Toast("Withdrawal of consent recorded."); return new JsonResult(new { redirect = (string?)null }); }
        catch (BusinessRuleException ex) { AddError(ex); }
        var result = Partial("_ReasonForm", WithdrawDrawer(reason));
        result.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return result;
    }

    public Task<IActionResult> OnPostNoteAsync(int id, string? note) => ActAsync(() => candidates.AddNoteAsync(id, note), "Note added.", new { id });

    // ---------------------------------------------------------------- applications
    public async Task<IActionResult> OnGetApplyFormAsync(int id, CancellationToken ct)
    {
        var form = await candidates.GetFormAsync(id, ct);
        Application = new AddApplicationForm { CandidateId = id, SourceId = form.SourceId, SourceEmployeeId = form.SourceEmployeeId, SourceEmployeeLabel = form.SourceEmployeeLabel };
        await LoadOptionsAsync(ct);
        return PagePartial("_ApplyForm");
    }

    public async Task<IActionResult> OnPostApplyAsync(int id, [Bind(Prefix = "Application")] AddApplicationForm form, CancellationToken ct)
    {
        form.CandidateId = id;
        Application = form;
        await LoadOptionsAsync(ct);
        var applicationId = 0;
        return await SaveDrawerAsync("_ApplyForm", async () => { applicationId = await applications.AddAsync(form); return "Application added."; }, () => Url.Page("/Applications/Details", new { id = applicationId }), "Application");
    }

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        Jobs = await applications.OpenJobsAsync(ct);
        Sources = await masters.OptionsAsync("recruitment-sources", Application.SourceId, ct);
    }
}