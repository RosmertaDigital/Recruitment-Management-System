using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Candidates;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.CandidatesResolve)]
public sealed class CandidateDuplicatesModel(CandidateDuplicateService duplicates) : RmsPageModel
{
    public List<DuplicateRow> Items { get; private set; } = [];
    public async Task OnGetAsync(CancellationToken ct) => Items = await duplicates.ListAsync(ct);

    public Task<IActionResult> OnPostAsync([Bind(Prefix = "Form")] DuplicateDecisionForm form) =>
        ActAsync(() => duplicates.DecideAsync(form), form.KeepCandidateId is null ? "Recorded as different people." : "The records are merged.");
}