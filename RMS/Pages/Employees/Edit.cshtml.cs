using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.Joining;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.EmployeesManage)]
public sealed class EmployeeEditModel(EmployeeMasterService employees, OrganizationMasterService masters, JoiningService joinings) : RmsPageModel
{
    private readonly Dictionary<string, List<SelectOption>> _options = [];

    [BindProperty] public EmployeeForm Form { get; set; } = new();
    public string Title => Form.Name ?? "Edit employee";

    public IEnumerable<SelectListItem> Options(string slug) =>
        _options[slug].Select(o => new SelectListItem(o.IsActive ? o.Name : $"{o.Name} (inactive)", o.Id.ToString()));

    /// <summary>joiningId: a new colleague whose joining was confirmed. The form starts with what recruitment knows.</summary>
    public async Task OnGetAsync(int? id, int? joiningId, CancellationToken ct)
    {
        if (id is { } value) Form = await employees.GetAsync(value, ct);
        else if (joiningId is { } joining) Form = await joinings.EmployeeFormAsync(joining, ct);
        await LoadOptionsAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            try
            {
                await employees.SaveAsync(Form);
                Toast($"{Form.Name} saved.");
                return RedirectToPage(Form.JoiningId is null ? "/Employees/Index" : "/Joining/Handover");
            }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        await LoadOptionsAsync(ct);
        return Page();
    }

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        foreach (var (slug, currentId) in new (string, int?)[]
        {
            ("departments", Form.DepartmentId), ("designations", Form.DesignationId), ("grades", Form.GradeId), ("locations", Form.LocationId),
            ("employment-types", Form.EmploymentTypeId), ("business-units", Form.BusinessUnitId), ("cost-centres", Form.CostCentreId)
        })
            _options[slug] = await masters.OptionsAsync(slug, currentId, ct);
        if (employees.ManageScope is { } scope) _options["departments"].RemoveAll(d => !scope.Contains(d.Id));
    }
}
