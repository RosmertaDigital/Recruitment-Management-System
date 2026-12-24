using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using RMS.Libraries.Files;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.RequisitionsRaise, Permissions.RequisitionsManage)]
[RequestSizeLimit(FileStore.MaxBytes + 1024 * 1024)]
public sealed class RequisitionEditModel(RequisitionService requisitions, OrganizationMasterService masters) : RmsPageModel
{
    private readonly Dictionary<string, List<SelectOption>> _options = [];

    [BindProperty] public RequisitionForm Form { get; set; } = new();
    [BindProperty(Name = "File")] public IFormFile? Upload { get; set; }
    public bool CanRaiseForOthers => requisitions.CanRaiseForOthers;

    public IEnumerable<SelectListItem> Options(string slug) =>
        _options[slug].Select(o => new SelectListItem(o.IsActive ? o.Name : $"{o.Name} (inactive)", o.Id.ToString()));

    public async Task<IActionResult> OnGetAsync(int? id, CancellationToken ct)
    {
        try { Form = await requisitions.GetFormAsync(id ?? 0, ct); }
        catch (BusinessRuleException ex)
        {
            Toast(ex.Message, "error");
            return RedirectToPage("/Requisitions/Details", new { id });
        }
        await LoadOptionsAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnGetTemplateAsync(int id, CancellationToken ct)
    {
        var (description, qualification, skills) = await requisitions.TemplateAsync(id, ct);
        return new JsonResult(new Dictionary<string, string?> { ["JobDescription"] = description, ["Qualification"] = qualification, ["Skills"] = skills });
    }

    public Task<IActionResult> OnPostDraftAsync(CancellationToken ct) => SaveAsync(false, ct);
    public Task<IActionResult> OnPostSubmitAsync(CancellationToken ct) => SaveAsync(true, ct);

    private async Task<IActionResult> SaveAsync(bool submit, CancellationToken ct)
    {
        var requisitionId = Form.RequisitionId;
        if (ModelState.IsValid)
        {
            try
            {
                var id = await requisitions.SaveAsync(Form, Upload is null ? null : new UploadedFile(Upload.FileName, Upload.Length, Upload.OpenReadStream), submit);
                Toast(submit ? "Submitted for approval." : "Draft saved.");
                return RedirectToPage("/Requisitions/Details", new { id });
            }
            catch (IncompleteException ex) { foreach (var (field, message) in ex.Missing) ModelState.AddModelError("Form." + field, message); }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        // Nothing was saved, so the form must still say what it said when it was posted.
        Form.RequisitionId = requisitionId;
        var saved = await requisitions.GetFormAsync(requisitionId, ct);
        Form.JdFileName = saved.JdFileName;
        // Shown but never posted: someone who raises only for themselves cannot change the requester.
        if (!CanRaiseForOthers) Form.RequesterLabel = saved.RequesterLabel;
        await LoadOptionsAsync(ct);
        return Page();
    }

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        foreach (var (slug, currentId) in new (string, int?)[]
        {
            ("departments", Form.DepartmentId), ("designations", Form.DesignationId), ("grades", Form.GradeId), ("locations", Form.LocationId), ("employment-types", Form.EmploymentTypeId),
            ("business-units", Form.BusinessUnitId), ("cost-centres", Form.CostCentreId), ("job-descriptions", Form.JobDescriptionId)
        })
            _options[slug] = await masters.OptionsAsync(slug, currentId, ct);
        if (requisitions.RaiseScope is { } scope) _options["departments"].RemoveAll(d => !scope.Contains(d.Id));
    }
}
