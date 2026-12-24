using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Reports;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Pages.Shared;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.CostsView)]
public sealed class CostsModel(RecruitmentCostService costs) : RmsPageModel
{
    public CostQuery Query { get; private set; } = new();
    public PageResult<CostRow> Items { get; private set; } = null!;
    public decimal Total { get; private set; }
    public CostForm Form { get; private set; } = new();
    public List<SelectOption> Types { get; private set; } = [];
    public List<SelectOption> Sources { get; private set; } = [];

    public async Task OnGetAsync([FromQuery] CostQuery query, CancellationToken ct)
    {
        (Items, Total) = await costs.ListAsync(Query = query, ct);
        (Types, _) = await costs.OptionsAsync(ct: ct);
    }

    public async Task<IActionResult> OnGetJobsAsync(string? q, CancellationToken ct) => new JsonResult(await costs.JobsAsync(q, ct));

    public async Task<IActionResult> OnGetFormAsync(int id, CancellationToken ct)
    {
        Form = await costs.FormAsync(id, ct);
        (Types, Sources) = await costs.OptionsAsync(Form, ct);
        return PagePartial("_CostForm");
    }

    public async Task<IActionResult> OnPostSaveAsync([Bind(Prefix = "Form")] CostForm form, CancellationToken ct)
    {
        Form = form;
        (Types, Sources) = await costs.OptionsAsync(form, ct);
        return await SaveDrawerAsync("_CostForm", async () => { await costs.SaveAsync(form); return "Cost saved."; });
    }

    private static ReasonDrawerModel RemoveDrawer(string? reason = null) => new("Remove", "The cost leaves every report. It stays on record with your reason.", "Remove cost", "danger", Reason: reason);
    public IActionResult OnGetRemoveForm(int id) => Partial("_ReasonForm", RemoveDrawer());

    public async Task<IActionResult> OnPostRemoveAsync(int id, [Bind(Prefix = "Form.Reason")] string? reason)
    {
        try { await costs.RemoveAsync(id, reason); }
        catch (BusinessRuleException ex)
        {
            AddError(ex);
            var result = Partial("_ReasonForm", RemoveDrawer(reason));
            result.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return result;
        }
        Toast("Cost removed.");
        return new JsonResult(new { redirect = (string?)null });
    }
}
