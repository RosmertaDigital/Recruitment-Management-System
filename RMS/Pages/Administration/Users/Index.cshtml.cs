using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.UserMaster;
using RMS.Security;

namespace RMS.Pages;

/// <summary>The user form is used by both the list (add) and the detail page (edit).</summary>
public abstract class UserFormPageModel : RmsPageModel
{
    [BindProperty] public UserForm Form { get; set; } = new();
    public IEnumerable<SelectListItem> RoleOptions { get; protected set; } = [];
}

[RequirePermission(Permissions.UsersView)]
public sealed class UsersModel(UserMasterService users) : UserFormPageModel
{
    public UserQuery Query { get; private set; } = new();
    public PageResult<UserRow> Items { get; private set; } = null!;
    public List<SelectOption> Roles { get; private set; } = [];
    public bool CanManage => Current.Can(Permissions.UsersManage);

    public async Task OnGetAsync([FromQuery] UserQuery query, CancellationToken ct)
    {
        Items = await users.ListAsync(Query = query, ct);
        Roles = await users.RolesAsync(ct);
    }

    public async Task<IActionResult> OnGetFormAsync(CancellationToken ct)
    {
        Current.Demand(Permissions.UsersManage, Current.CompanyId);
        await LoadRolesAsync(ct);
        return PagePartial("_UserForm");
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken ct)
    {
        Current.Demand(Permissions.UsersManage, Current.CompanyId);
        await LoadRolesAsync(ct);
        TemporaryPassword? created = null;
        return await SaveDrawerAsync("_UserForm", async () =>
        {
            created = await users.CreateAsync(Form);
            TempData[UserDetailsModel.PasswordKey] = created.Password;
            return $"{Form.FullName} added.";
        }, () => Url.Page("Details", new { id = created!.UserId }));
    }

    private async Task LoadRolesAsync(CancellationToken ct) =>
        RoleOptions = (await users.GrantableRolesAsync(Current.CompanyId, ct)).Select(r => new SelectListItem(r.Name, r.Id.ToString()));
}
