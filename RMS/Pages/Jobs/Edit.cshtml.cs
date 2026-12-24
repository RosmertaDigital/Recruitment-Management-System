using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Jobs;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.JobsManage)]
public sealed class JobEditModel(JobService jobs, OrganizationMasterService masters) : RmsPageModel
{
    [BindProperty] public JobForm Form { get; set; } = new();
    public List<SelectOption> Recruiters { get; private set; } = [];
    public List<SelectOption> Sources { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int? id, int? requisitionId, CancellationToken ct)
    {
        try { Form = await jobs.GetFormAsync(id ?? 0, requisitionId ?? 0, ct); }
        catch (BusinessRuleException ex)
        {
            Toast(ex.Message, "error");
            return id is null ? RedirectToPage("/Requisitions/Details", new { id = requisitionId }) : RedirectToPage("/Jobs/Details", new { id });
        }
        await LoadOptionsAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            try
            {
                var id = await jobs.SaveAsync(Form);
                Toast(Form.JobId == 0 ? "Job created. Open it when hiring can start." : "Job saved.");
                return RedirectToPage("/Jobs/Details", new { id });
            }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        var stored = await jobs.GetFormAsync(Form.JobId, Form.RequisitionId, ct);
        (Form.JobNo, Form.RequisitionNo, Form.RequisitionId, Form.BudgetCtc, Form.CanSeeSalary, Form.JdFileName) = (stored.JobNo, stored.RequisitionNo, stored.RequisitionId, stored.BudgetCtc, stored.CanSeeSalary, stored.JdFileName);
        await LoadOptionsAsync(ct);
        return Page();
    }

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        Recruiters = await jobs.RecruiterOptionsAsync(Form, ct);
        Sources = await masters.OptionsAsync("recruitment-sources", ct: ct);
        foreach (var id in Form.SourceIds.Where(id => Sources.All(s => s.Id != id)))
            Sources.AddRange((await masters.OptionsAsync("recruitment-sources", id, ct)).Where(s => s.Id == id));
    }
}
