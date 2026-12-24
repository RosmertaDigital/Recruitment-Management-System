using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Reports;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

/// <summary>The MIS dashboard: the main figures, two charts and the list of reports the reader may open.</summary>
[RequirePermission(Permissions.ReportsView)]
public sealed class ReportsModel(ReportService reports, OrganizationMasterService masters) : RmsPageModel
{
    public ReportQuery Query { get; private set; } = new();
    public ReportOverview? Overview { get; private set; }
    public List<ReportResult> Highlights { get; } = [];
    public List<ReportDefinition> Reports { get; private set; } = [];
    public List<SelectOption> Departments { get; private set; } = [];
    public string? Link(string report) => Url.Page("/Reports/View", ReportFilterModel.Route(Query, report));
    public string CompanyNames { get; private set; } = "";
    /// <summary>The reader may see reports of more than one company.</summary>
    public bool HasMore { get; private set; }

    public async Task OnGetAsync([FromQuery] ReportQuery query, CancellationToken ct)
    {
        Query = query;
        Reports = reports.Available.ToList();
        Departments = await ReportFilterModel.DepartmentsAsync(masters, reports.Scope(), ct);
        (CompanyNames, HasMore) = (reports.CompanyNames(query), reports.CompaniesFor().Count > 1);
        if (query.IsBackwards) return;
        Overview = await reports.OverviewAsync(query, ct);
        foreach (var slug in new[] { query.All ? ReportDefinitions.Companies : "vacancies", "joiners", "funnel", "sources" })
            if (await reports.RunAsync(slug, query, ct) is { Chart: not null } result) Highlights.Add(result);
    }
}
