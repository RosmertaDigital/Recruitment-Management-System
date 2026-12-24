using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Approvals;
using RMS.Libraries.Compensation;

namespace RMS.Pages;

/// <summary>Salary and management approval of one candidate. Approvers open it without a salary permission, so the service decides.</summary>
public sealed class CompensationDetailsModel(SalaryService salaries, HiringApprovalService hirings, ApprovalService approvals) : RmsPageModel
{
    public CompensationPage Detail { get; private set; } = null!;
    public NegotiationForm Talk { get; private set; } = new();
    public HiringForm Hiring { get; private set; } = new();

    public async Task OnGetAsync(int id, CancellationToken ct) => Detail = await salaries.PageAsync(id, ct);

    public async Task<IActionResult> OnGetResumeAsync(int id, CancellationToken ct)
    {
        var (content, file) = await salaries.OpenResumeAsync(id, ct);
        return Document(content, file, true);
    }

    public Task<IActionResult> OnPostDecideAsync(int id, ApprovalDecision decision, [Bind(Prefix = "Decision")] DecisionForm form) => DecideAsync(approvals, id, decision, form);
    public Task<IActionResult> OnPostCancelSalaryAsync(int id) => ActAsync(() => salaries.CancelAsync(id), "Salary proposal taken back.", new { id });
    public Task<IActionResult> OnPostCancelHiringAsync(int id) => ActAsync(() => hirings.CancelAsync(id), "Request to management taken back.", new { id });

    public IActionResult OnGetTalkForm() => PagePartial("_TalkForm");

    public Task<IActionResult> OnPostTalkAsync(int id, [Bind(Prefix = "Talk")] NegotiationForm form)
    {
        (form.ApplicationId, Talk) = (id, form);
        return SaveDrawerAsync("_TalkForm", async () => { await salaries.AddNegotiationAsync(form); return "Added to the negotiation."; }, prefix: "Talk");
    }

    public async Task<IActionResult> OnGetHiringFormAsync(int id, CancellationToken ct)
    {
        Hiring = await hirings.FormAsync(id, ct);
        return PagePartial("_HiringForm");
    }

    public Task<IActionResult> OnPostHiringAsync(int id, [Bind(Prefix = "Hiring")] HiringForm form)
    {
        (form.ApplicationId, Hiring) = (id, form);
        return SaveDrawerAsync("_HiringForm", async () => { await hirings.SubmitAsync(form); return "Sent to management."; }, prefix: "Hiring");
    }
}
