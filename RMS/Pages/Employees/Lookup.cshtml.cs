using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.EmployeeMaster;

namespace RMS.Pages;

/// <summary>JSON for the employee picker. The service returns only people the user may view.</summary>
public sealed class EmployeeLookupModel(EmployeeMasterService employees) : RmsPageModel
{
    public async Task<IActionResult> OnGetAsync(string? q, CancellationToken ct) => new JsonResult(await employees.LookupAsync(q, ct));
}
