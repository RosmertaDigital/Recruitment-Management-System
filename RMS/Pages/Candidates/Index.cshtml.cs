using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Candidates;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.CandidatesView)]
public sealed class CandidatesModel(CandidateService candidates, CandidateDuplicateService duplicates, OrganizationMasterService masters) : RmsPageModel
{
    public CandidateQuery Query { get; private set; } = new();
    public PageResult<CandidateRow> Items { get; private set; } = null!;
    public List<SelectOption> Sources { get; private set; } = [];
    public int OpenDuplicates { get; private set; }
    public bool CanManage => candidates.CanManage;
    public bool CanSeeCtc => candidates.CanSeeCtc;
    public bool IsFiltered => Query.Search is not null || Query.Keywords is not null || Query.SourceId is not null || Query.Applications is not null || Query.ExtraFilters > 0;

    public async Task OnGetAsync([FromQuery] CandidateQuery query, CancellationToken ct)
    {
        Items = await candidates.ListAsync(Query = query, ct);
        Sources = await masters.OptionsAsync("recruitment-sources", query.SourceId, ct);
        OpenDuplicates = await duplicates.OpenCountAsync(ct);
    }
}