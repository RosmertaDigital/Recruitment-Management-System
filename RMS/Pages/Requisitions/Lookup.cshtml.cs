using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Requisitions;

namespace RMS.Pages;

/// <summary>JSON for the people pickers of the requisition form. The service checks access.</summary>
public sealed class RequisitionLookupModel(RequisitionService requisitions) : RmsPageModel
{
    public async Task<IActionResult> OnGetAsync(string? q, bool replacement, CancellationToken ct) => new JsonResult(await requisitions.LookupAsync(q, replacement, ct));
}
