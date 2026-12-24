using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Compensation;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.CompensationManage)]
public sealed class SalaryEditModel(SalaryService salaries) : RmsPageModel
{
    [BindProperty] public SalaryForm Form { get; set; } = new();
    public CompensationPage Detail { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        try { Form = await salaries.FormAsync(id, ct); }
        catch (BusinessRuleException ex) { Toast(ex.Message, "error"); return RedirectToPage("/Compensation/Details", new { id }); }
        Detail = await salaries.PageAsync(id, ct);
        return Page();
    }

    /// <summary>Divides the CTC. The other fields may still be empty, so only this rule is checked.</summary>
    public async Task<IActionResult> OnPostCalculateAsync(int id, CancellationToken ct)
    {
        Form.ApplicationId = id;
        ModelState.Clear();
        try { await salaries.CalculateAsync(Form, ct); }
        catch (BusinessRuleException ex) { AddError(ex); await salaries.RefillAsync(Form, ct); }
        Detail = await salaries.PageAsync(id, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id, CancellationToken ct)
    {
        Form.ApplicationId = id;
        if (ModelState.IsValid)
        {
            try
            {
                Toast(await salaries.SubmitAsync(Form) ? "Salary sent for approval." : "Salary saved. It is not an increase, so it needs no new approval.");
                return RedirectToPage("/Compensation/Details", new { id });
            }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        await salaries.RefillAsync(Form, ct);
        Detail = await salaries.PageAsync(id, ct);
        return Page();
    }
}
