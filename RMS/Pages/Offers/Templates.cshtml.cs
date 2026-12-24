using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Offers;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.LetterTemplatesView)]
public sealed class LetterTemplatesModel(LetterTemplateService templates) : RmsPageModel
{
    public List<LetterTemplateRow> Items { get; private set; } = [];
    public bool CanManage => templates.CanManage;
    public bool CanEdit(LetterTemplateRow row) => templates.CanEdit(row.CompanyId);

    public async Task OnGetAsync(CancellationToken ct) => Items = await templates.ListAsync(ct);

    public async Task<IActionResult> OnGetSampleAsync(int id, CancellationToken ct) => File(await templates.SampleAsync(id, ct), "application/pdf", "Sample letter.pdf");
}

[RequirePermission(Permissions.LetterTemplatesManage)]
public sealed class LetterTemplateEditModel(LetterTemplateService templates) : RmsPageModel
{
    [BindProperty] public LetterTemplateForm Form { get; set; } = new();

    public async Task OnGetAsync(int? id, CancellationToken ct) => Form = await templates.GetAsync(id ?? 0, ct);

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        Form.TemplateId = id ?? 0;
        if (ModelState.IsValid)
        {
            try
            {
                await templates.SaveAsync(Form);
                Toast("Template saved. Letters that already exist stay as they are.");
                return RedirectToPage("/Offers/Templates", new { id = (int?)null });
            }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        return Page();
    }
}
