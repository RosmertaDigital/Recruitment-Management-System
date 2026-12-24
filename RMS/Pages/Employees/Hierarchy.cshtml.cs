using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.EmployeesView)]
public sealed class HierarchyModel(EmployeeMasterService employees) : RmsPageModel
{
    public List<HierarchyNode> Nodes { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct) => Nodes = await employees.HierarchyAsync(null, ct);

    /// <summary>One level at a time, loaded when a branch is opened.</summary>
    public async Task<IActionResult> OnGetReportsAsync(int managerId, CancellationToken ct)
    {
        Nodes = await employees.HierarchyAsync(managerId, ct);
        return PagePartial("_HierarchyNodes");
    }
}
