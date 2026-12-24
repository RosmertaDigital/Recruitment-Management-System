using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Jobs;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.JobsView, Permissions.JobsRecruit)]
public sealed class JobsModel(JobService jobs) : RmsPageModel
{
    public JobQuery Query { get; private set; } = new();
    public PageResult<JobRow> Items { get; private set; } = null!;
    public bool CanManage => jobs.CanManage;
    public bool SeesAll => Current.Can(Permissions.JobsView);
    public async Task OnGetAsync([FromQuery] JobQuery query, CancellationToken ct) => Items = await jobs.ListAsync(Query = query, ct);
}
