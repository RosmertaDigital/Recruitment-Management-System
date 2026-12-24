using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Search;

namespace RMS.Pages;

public sealed class SearchModel(SearchService search) : RmsPageModel
{
    public string? Q { get; private set; }
    public List<SearchGroup> Groups { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string? q, CancellationToken ct)
    {
        Q = q;
        Groups = await search.SearchAsync(q, ct);
        return Request.IsAjax() ? PagePartial("_SearchResults") : Page();
    }
}
