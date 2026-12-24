using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Applications;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.CandidatesManage)]
[RequestSizeLimit(FileStore.MaxBytes + 1024 * 1024)]
public sealed class CandidateEditModel(CandidateService candidates, ApplicationService applications, OrganizationMasterService masters) : RmsPageModel
{
    [BindProperty] public CandidateForm Form { get; set; } = new();
    [BindProperty(Name = "File")] public IFormFile? Upload { get; set; }
    public List<SelectOption> Sources { get; private set; } = [];
    public List<SelectOption> Jobs { get; private set; } = [];
    public IReadOnlyList<DuplicateMatch> Matches { get; private set; } = [];

    /// <summary>Sources for which the form asks for an employee.</summary>
    public string EmployeeSources => string.Join('|', Sources.Where(s => s.Detail is SourceCodes.Referral or SourceCodes.Internal).Select(s => s.Id));

    public async Task OnGetAsync(int? id, int? jobId, CancellationToken ct)
    {
        Form = await candidates.GetFormAsync(id ?? 0, ct);
        if (id is null) Form.JobId = jobId;
        await LoadOptionsAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var isNew = Form.CandidateId == 0;
        if (ModelState.IsValid)
        {
            try
            {
                var id = await candidates.SaveAsync(Form, ToUpload(Upload));
                Toast(!isNew ? "Candidate saved." : Form.DuplicateChoice == "Use" ? "Candidate added. Check the contact details, they were already known to the group." : "Candidate added.");
                return RedirectToPage("/Candidates/Details", new { id });
            }
            catch (DuplicateFoundException ex) { Matches = ex.Matches; }
            catch (DuplicateReasonException ex) { Matches = ex.Matches; AddError(ex); }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        Form.CanSeeCtc = candidates.CanSeeCtc;
        await LoadOptionsAsync(ct);
        return Page();
    }

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        Sources = await masters.OptionsAsync("recruitment-sources", Form.SourceId, ct);
        if (Form.CandidateId == 0) Jobs = await applications.OpenJobsAsync(ct);
    }
}