using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Approvals;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.ApprovalsView)]
public sealed class OpenApprovalsModel(ApprovalService approvals) : RmsPageModel
{
    public ListQuery Query { get; private set; } = new();
    public PageResult<OpenApprovalRow> Items { get; private set; } = null!;
    [BindProperty] public ReassignForm Form { get; set; } = new();
    public bool CanReassign => approvals.CanReassign;

    public async Task OnGetAsync([FromQuery] ListQuery query, CancellationToken ct) => Items = await approvals.OpenAsync(Query = query, ct);

    public IActionResult OnGetForm(int id)
    {
        if (!CanReassign) throw new ForbiddenException();
        Form = new ReassignForm { TaskId = id };
        return PagePartial("_ReassignForm");
    }

    public Task<IActionResult> OnPostReassignAsync() => SaveDrawerAsync("_ReassignForm", async () =>
    {
        await approvals.ReassignAsync(Form);
        return "Approver changed.";
    });
}
