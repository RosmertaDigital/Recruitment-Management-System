using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Approvals;
using RMS.Libraries.Shared;

namespace RMS.Pages;

/// <summary>Personal: it only ever shows the signed-in user's own steps, so it needs no permission.</summary>
public sealed class ApprovalsModel(ApprovalService approvals) : RmsPageModel
{
    public InboxQuery Query { get; private set; } = new();
    public PageResult<InboxRow> Items { get; private set; } = null!;
    public async Task OnGetAsync([FromQuery] InboxQuery query, CancellationToken ct) => Items = await approvals.InboxAsync(Query = query, ct);
}
