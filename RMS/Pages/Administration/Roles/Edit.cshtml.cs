using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.RoleMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.RolesView)]
public sealed class RoleEditModel(RoleMasterService roles) : RmsPageModel
{
    [BindProperty] public RoleForm Form { get; set; } = new();
    public IEnumerable<IGrouping<string, PermissionRow>> Modules { get; private set; } = [];
    public bool CanEdit => roles.CanManage && !Form.IsSuperAdmin;
    public string Title => Form.Name ?? "Role";

    public async Task OnGetAsync(int? id, CancellationToken ct)
    {
        if (id is { } value) Form = await roles.GetAsync(value, ct);
        else if (!roles.CanManage) throw new ForbiddenException();
        Modules = (await roles.PermissionsAsync(ct)).GroupBy(p => p.ModuleName);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            try
            {
                await roles.SaveAsync(Form);
                Toast($"{Form.Name} saved.");
                return RedirectToPage("Index");
            }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        Modules = (await roles.PermissionsAsync(ct)).GroupBy(p => p.ModuleName);
        return Page();
    }
}
