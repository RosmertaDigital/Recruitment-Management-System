using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.UserMaster;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.UsersView)]
public sealed class UserDetailsModel(UserMasterService users) : UserFormPageModel
{
    public const string PasswordKey = "TemporaryPassword";

    [BindProperty(SupportsGet = true)] public int Id { get; set; }
    [BindProperty] public AssignmentForm Access { get; set; } = new();

    public UserDetail Detail { get; private set; } = null!;
    public string? TemporaryPassword { get; private set; }
    public IEnumerable<SelectListItem> CompanyOptions { get; private set; } = [];
    public List<DepartmentOption> DepartmentOptions { get; private set; } = [];
    public bool CanGrant => Current.Access.HasAnywhere(Permissions.UsersManage);

    public async Task OnGetAsync(CancellationToken ct)
    {
        Detail = await users.GetAsync(Id, ct);
        TemporaryPassword = TempData[PasswordKey] as string; // Reading it also removes it.
    }

    public async Task<IActionResult> OnGetFormAsync(CancellationToken ct)
    {
        Form = await users.GetFormAsync(Id, ct);
        return PagePartial("_UserForm");
    }

    public Task<IActionResult> OnPostSaveAsync()
    {
        KeepErrorsOf(nameof(Form));
        Form.UserId = Id;
        return SaveDrawerAsync("_UserForm", async () => { await users.UpdateAsync(Form); return $"{Form.FullName} saved."; });
    }

    public async Task<IActionResult> OnPostResetPasswordAsync()
    {
        try
        {
            TempData[PasswordKey] = (await users.ResetPasswordAsync(Id)).Password;
            Toast("Password reset.");
        }
        catch (BusinessRuleException ex) { Toast(ex.Message, "error"); }
        return RedirectToPage(new { Id });
    }

    public Task<IActionResult> OnPostActiveAsync(bool isActive) =>
        ActAsync(() => users.SetActiveAsync(Id, isActive), isActive ? "User activated." : "User deactivated and signed out.", new { Id });

    public async Task<IActionResult> OnGetAccessFormAsync(CancellationToken ct)
    {
        await users.GetAsync(Id, ct);
        Access.CompanyId = Current.Can(Permissions.UsersManage) ? Current.CompanyId : null;
        await LoadAccessOptionsAsync(ct);
        return PagePartial("_AccessForm");
    }

    public async Task<IActionResult> OnPostAccessAsync(CancellationToken ct)
    {
        KeepErrorsOf(nameof(Access));
        Access.UserId = Id;
        await LoadAccessOptionsAsync(ct);
        try
        {
            if (ModelState.IsValid) { await users.AddAccessAsync(Access); Toast("Access given."); return new JsonResult(new { redirect = (string?)null }); }
        }
        catch (BusinessRuleException ex) { AddError(ex, nameof(Access)); }
        var result = PagePartial("_AccessForm");
        result.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return result;
    }

    public Task<IActionResult> OnPostRemoveAccessAsync(int assignmentId) =>
        ActAsync(() => users.RemoveAccessAsync(Id, assignmentId), "Access removed.", new { Id });

    private async Task LoadAccessOptionsAsync(CancellationToken ct)
    {
        var companies = Current.Companies.Where(c => Current.Access.Has(Permissions.UsersManage, c.CompanyId)).ToList();
        CompanyOptions = companies.Select(c => new SelectListItem(c.CompanyName, c.CompanyId.ToString()));
        if (Current.Access.HasGroupWide(Permissions.UsersManage)) CompanyOptions = CompanyOptions.Prepend(new SelectListItem("All companies, including new ones", "0"));
        RoleOptions = (await users.RolesAsync(ct)).Select(r => new SelectListItem(r.Name, r.Id.ToString()));
        DepartmentOptions = await users.DepartmentsAsync(companies.Select(c => c.CompanyId).ToArray(), ct);
    }

    /// <summary>This page binds two forms but each request posts one, so ignore the other's "required" errors.</summary>
    private void KeepErrorsOf(string prefix)
    {
        foreach (var key in ModelState.Keys.Where(k => !k.StartsWith(prefix + ".", StringComparison.Ordinal)).ToList()) ModelState.Remove(key);
    }
}
