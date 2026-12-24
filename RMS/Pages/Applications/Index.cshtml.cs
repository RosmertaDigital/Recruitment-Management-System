using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Applications;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.ApplicationsView, Permissions.JobsRecruit, Permissions.RequisitionsRaise)]
public sealed class ApplicationsModel(ApplicationService applications, OrganizationMasterService masters) : RmsPageModel
{
    public ApplicationQuery Query { get; private set; } = new();
    public PageResult<ApplicationRow> Items { get; private set; } = null!;
    public List<SelectOption> Jobs { get; private set; } = [];
    public List<SelectOption> Recruiters { get; private set; } = [];
    public List<SelectOption> Sources { get; private set; } = [];
    public bool CanAdd => applications.CanAdd;
    public bool CanSeeCtc => applications.CanSeeCtc;
    public bool IsFiltered => Query.Search is not null || Query.JobId is not null || Query.Stage is not null || Query.RecruiterId is not null || Query.Overdue || Query.ExtraFilters > 0;

    public async Task OnGetAsync([FromQuery] ApplicationQuery query, CancellationToken ct)
    {
        Items = await applications.ListAsync(Query = query, ct);
        Jobs = await applications.JobFilterAsync(query.JobId, ct);
        Recruiters = await applications.RecruiterFilterAsync(ct);
        Sources = await masters.OptionsAsync("recruitment-sources", query.SourceId, ct);
    }
}