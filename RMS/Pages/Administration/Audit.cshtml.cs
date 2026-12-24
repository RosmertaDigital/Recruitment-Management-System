using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.AuditView)]
public sealed class AuditModel(AuditService audit) : RmsPageModel
{
    public AuditQuery Query { get; private set; } = new();
    public PageResult<AuditRow> Items { get; private set; } = null!;
    public async Task OnGetAsync([FromQuery] AuditQuery query, CancellationToken ct) => Items = await audit.ListAsync(Query = query, ct);
}
