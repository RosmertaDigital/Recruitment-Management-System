using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.EmployeesView)]
public sealed class EmployeesModel(EmployeeMasterService employees, OrganizationMasterService masters) : RmsPageModel
{
    public EmployeeQuery Query { get; private set; } = new();
    public PageResult<EmployeeRow> Items { get; private set; } = null!;
    public List<SelectOption> Departments { get; private set; } = [];
    public List<SelectOption> Locations { get; private set; } = [];
    public bool CanManage => Current.Can(Permissions.EmployeesManage);
    public bool IsFiltered => Query.Search is not null || Query.DepartmentId is not null || Query.LocationId is not null || Query.Issue is not null || Query.Status != "active";

    public string? IssueText => Query.Issue switch
    {
        "no-manager" => "employees without a reporting manager.",
        "inactive-manager" => "employees whose reporting manager is no longer active.",
        _ => null
    };

    public async Task OnGetAsync([FromQuery] EmployeeQuery query, CancellationToken ct)
    {
        Items = await employees.ListAsync(Query = query, ct);
        var scope = Current.Access.DepartmentScope(Permissions.EmployeesView, Current.CompanyId);
        Departments = (await masters.OptionsAsync("departments", query.DepartmentId, ct)).Where(d => scope is null || scope.Contains(d.Id)).ToList();
        Locations = await masters.OptionsAsync("locations", query.LocationId, ct);
    }
}
