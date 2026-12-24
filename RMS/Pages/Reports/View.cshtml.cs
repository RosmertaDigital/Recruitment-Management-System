using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Reports;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.ReportsView)]
public sealed class ReportViewModel(ReportService reports, OrganizationMasterService masters) : RmsPageModel
{
    public ReportDefinition Definition { get; private set; } = null!;
    public ReportQuery Query { get; private set; } = new();
    public ReportResult? Result { get; private set; }
    public List<SelectOption> Departments { get; private set; } = [];
    public string CompanyNames { get; private set; } = "";
    public bool HasMore { get; private set; }

    public async Task OnGetAsync(string report, [FromQuery] ReportQuery query, CancellationToken ct)
    {
        (Definition, Query) = (ReportDefinitions.Find(report) ?? throw new RecordNotFoundException(), query);
        Departments = await ReportFilterModel.DepartmentsAsync(masters, reports.Scope(Definition), ct);
        (CompanyNames, HasMore) = (reports.CompanyNames(query, Definition), reports.CompaniesFor(Definition).Count > 1);
        if (!query.IsBackwards) Result = await reports.RunAsync(report, query, ct);
    }

    public async Task<IActionResult> OnGetExcelAsync(string report, [FromQuery] ReportQuery query, CancellationToken ct)
    {
        var definition = ReportDefinitions.Find(report) ?? throw new RecordNotFoundException();
        var department = !query.All && query.DepartmentId is { } id ? (await ReportFilterModel.DepartmentsAsync(masters, reports.Scope(definition), ct)).FirstOrDefault(d => d.Id == id)?.Name ?? throw new RecordNotFoundException() : null;
        var (name, content) = await reports.ExportAsync(report, query, department);
        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
    }
}

/// <summary>Model of _ReportFilter: period, companies and department above a report.</summary>
public sealed record ReportFilterModel(ReportQuery Query, List<SelectOption> Departments, bool HasPeriod, string Period, bool HasMore)
{
    /// <summary>The same choice for another report or page.</summary>
    public static object Route(ReportQuery query, string? report = null) =>
        new { report, From = query.From?.ToString("yyyy-MM-dd"), To = query.To?.ToString("yyyy-MM-dd"), DepartmentId = query.All ? null : query.DepartmentId, All = query.All ? "true" : null };

    /// <summary>Inactive departments too, because reports look back.</summary>
    public static async Task<List<SelectOption>> DepartmentsAsync(OrganizationMasterService masters, int[]? scope, CancellationToken ct) =>
        (await masters.OptionsAsync("departments", null, ct)).Where(d => scope is null || scope.Contains(d.Id)).ToList();
}
