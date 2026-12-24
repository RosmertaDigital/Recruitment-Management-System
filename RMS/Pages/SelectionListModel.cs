using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Offers;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Pages.Shared;
using RMS.Security;

namespace RMS.Pages;

/// <summary>The lists of selected candidates: documents, salary, letters, verification and joining.</summary>
public abstract class SelectionListModel(AfterSelectionService selection, SelectionList list) : RmsPageModel
{
    public SelectionQuery Query { get; private set; } = new();
    public PageResult<SelectionRowItem> Items { get; private set; } = null!;
    public SelectionToolbarModel Toolbar => new(Query, list);
    public EmptyModel Empty => Query.Search is not null || Query.Show is not null ? new("search", "Nothing matches", "Try a different search or filter.") : list == SelectionList.Joining ? new("user-check", "Nobody is expected at the moment", "Candidates appear here when they accept the offer letter.") : new("user-check", "Nobody is selected at the moment", "Candidates appear here once HR confirms their selection.");

    public async Task OnGetAsync([FromQuery] SelectionQuery query, CancellationToken ct) => Items = await selection.ListAsync(list, Query = query, ct);
}

[RequirePermission(Permissions.DocumentsView, Permissions.DocumentsManage, Permissions.DocumentsVerify, Permissions.JobsRecruit)]
public sealed class DocumentsModel(AfterSelectionService selection) : SelectionListModel(selection, SelectionList.Documents);

[RequirePermission(Permissions.CompensationView, Permissions.CompensationManage)]
public sealed class CompensationModel(AfterSelectionService selection) : SelectionListModel(selection, SelectionList.Compensation);

[RequirePermission(Permissions.OffersView, Permissions.OffersManage)]
public sealed class OffersModel(AfterSelectionService selection) : SelectionListModel(selection, SelectionList.Offers);

[RequirePermission(Permissions.BgvView, Permissions.BgvManage, Permissions.BgvException)]
public sealed class VerificationListModel(AfterSelectionService selection) : SelectionListModel(selection, SelectionList.Verification);

[RequirePermission(Permissions.JoiningView, Permissions.JoiningManage, Permissions.JobsRecruit)]
public sealed class JoiningModel(AfterSelectionService selection) : SelectionListModel(selection, SelectionList.Joining);
