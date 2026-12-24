using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Candidates;

namespace RMS.Pages;

/// <summary>JSON for choosing who referred a candidate, or which employee becomes an interviewer. The service checks access.</summary>
public sealed class CandidateEmployeeLookupModel(CandidateService candidates) : RmsPageModel
{
    public async Task<IActionResult> OnGetAsync(string? q, CancellationToken ct) => new JsonResult(await candidates.EmployeeLookupAsync(q, ct));
}