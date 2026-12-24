using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.RequisitionsRaise, Permissions.RequisitionsView, Permissions.RequisitionsManage)]
public sealed class RequisitionsModel(RequisitionService requisitions, OrganizationMasterService masters) : RmsPageModel
{
    public RequisitionQuery Query { get; private set; } = new();
    public PageResult<RequisitionRow> Items { get; private set; } = null!;
    public List<SelectOption> Departments { get; private set; } = [];
    public bool CanRaise => requisitions.CanRaise;
    public bool IsFiltered => Query.Search is not null || Query.State is not null || Query.DepartmentId is not null || Query.HiringType is not null || Query.Mine;

    public async Task OnGetAsync([FromQuery] RequisitionQuery query, CancellationToken ct)
    {
        Items = await requisitions.ListAsync(Query = query, ct);
        Departments = await masters.OptionsAsync("departments", query.DepartmentId, ct);
    }
}
