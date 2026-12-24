using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Applications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.ApplicationsView, Permissions.JobsRecruit, Permissions.RequisitionsRaise)]
public sealed class CompareModel(ApplicationService applications) : RmsPageModel
{
    public List<ComparedCandidate> Items { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int[] ids, CancellationToken ct)
    {
        try { Items = await applications.CompareAsync(ids, ct); return Page(); }
        catch (BusinessRuleException ex) { Toast(ex.Message, "error"); return RedirectToPage("/Applications/Index"); }
    }
}