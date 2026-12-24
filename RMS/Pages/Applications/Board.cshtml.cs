using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Applications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.ApplicationsView, Permissions.JobsRecruit, Permissions.RequisitionsRaise)]
public sealed class ApplicationBoardModel(ApplicationService applications) : RmsPageModel
{
    public ApplicationQuery Query { get; private set; } = new();
    public List<BoardColumn> Columns { get; private set; } = [];
    public List<SelectOption> Jobs { get; private set; } = [];
    public List<SelectOption> Recruiters { get; private set; } = [];

    public async Task OnGetAsync([FromQuery] ApplicationQuery query, CancellationToken ct)
    {
        Columns = await applications.BoardAsync(Query = query, ct);
        Jobs = await applications.JobFilterAsync(query.JobId, ct);
        Recruiters = await applications.RecruiterFilterAsync(ct);
    }
}