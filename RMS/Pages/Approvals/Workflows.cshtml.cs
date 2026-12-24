using RMS.Libraries.Approvals;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.WorkflowsView)]
public sealed class WorkflowsModel(WorkflowService workflows) : RmsPageModel
{
    public List<(ApprovalWorkflowType Type, List<WorkflowVersion> Versions)> Workflows { get; } = [];
    public bool CanManage => workflows.CanManage;

    public async Task OnGetAsync(CancellationToken ct)
    {
        foreach (var type in ApprovalWorkflowTypes.All) Workflows.Add((await workflows.TypeAsync(type.Code, ct), await workflows.VersionsAsync(type.Code, ct)));
    }
}
