using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Jobs;
using RMS.Libraries.Shared;

namespace RMS.Pages;

/// <summary>For everyone in the company, whatever their role.</summary>
public sealed class InternalOpeningsModel(JobService jobs) : RmsPageModel
{
    public ListQuery Query { get; private set; } = new();
    public PageResult<InternalOpening>? Items { get; private set; }

    public async Task OnGetAsync([FromQuery] ListQuery query, CancellationToken ct)
    {
        Query = query;
        if (Current.Company is not null) Items = await jobs.InternalAsync(query, ct);
    }
}
