using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Joining;
using RMS.Libraries.Reports;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.JoiningManage)]
public sealed class HandoverModel(JoiningService joinings) : RmsPageModel
{
    public HandoverQuery Query { get; private set; } = new();
    public PageResult<NewJoinerRow> Items { get; private set; } = null!;

    public async Task OnGetAsync([FromQuery] HandoverQuery query, CancellationToken ct) => Items = await joinings.HandoverAsync(Query = query, ct);

    public async Task<IActionResult> OnGetFileAsync([FromQuery] HandoverQuery query)
    {
        var rows = await joinings.HandoverFileAsync(query);
        var content = ReportService.Sheet("New joiners",
            ["Company", "Employee code", "Name", "E-mail", "Mobile", "Date of joining", "Department code", "Department", "Designation code", "Designation", "Grade", "Location code", "Location", "Employment type", "Business unit", "Cost centre", "Reporting manager code", "Reporting manager", "Hiring type", "Replaces employee", "Requisition", "Application", "Source"],
            rows.Select(x => new object?[] { x.CompanyCode, x.EmployeeCode, x.FullName, x.Email, x.Mobile, x.JoinedOn, x.DepartmentCode, x.DepartmentName, x.DesignationCode, x.DesignationName, x.GradeCode, x.LocationCode, x.LocationName, x.EmploymentTypeCode, x.BusinessUnitCode, x.CostCentreCode, x.ReportingManagerCode, x.ReportingManagerName, x.HiringType, x.ReplacedEmployeeCode, x.RequisitionNo, x.ApplicationNo, x.RecruitmentSourceName }));
        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"new-joiners-{Current.Company!.CompanyCode}-{IndianTimeZone.Today:yyyy-MM-dd}.xlsx");
    }

    public Task<IActionResult> OnPostDoneAsync(int joiningId) => ActAsync(() => joinings.MarkHandedOverAsync(joiningId), "Marked as entered in HRMS.");
}
