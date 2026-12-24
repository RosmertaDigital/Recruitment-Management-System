using RMS.Libraries.RoleMaster;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.RolesView)]
public sealed class RolesModel(RoleMasterService roles) : RmsPageModel
{
    public List<RoleRow> Items { get; private set; } = [];
    public bool CanManage => roles.CanManage;
    public async Task OnGetAsync(CancellationToken ct) => Items = await roles.ListAsync(ct);
}
