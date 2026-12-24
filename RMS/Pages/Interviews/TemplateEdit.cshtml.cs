using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Interviews;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

public sealed record TemplateRoundModel(string Key, TemplateRoundForm Round);

[RequirePermission(Permissions.InterviewSetupManage)]
public sealed class TemplateEditModel(InterviewSetupService setup) : RmsPageModel
{
    [BindProperty] public TemplateForm Form { get; set; } = new();
    public List<SelectOption> Designations { get; private set; } = [];
    public List<SelectOption> Grades { get; private set; } = [];

    public async Task OnGetAsync(int? id, CancellationToken ct)
    {
        Form = await setup.GetTemplateAsync(id ?? 0, ct);
        await LoadOptionsAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(int? id, CancellationToken ct)
    {
        Form.TemplateId = id ?? 0;
        if (ModelState.IsValid)
        {
            try
            {
                await setup.SaveTemplateAsync(Form);
                Toast("Template saved. Applications that already have rounds keep them.");
                return RedirectToPage("/Interviews/Setup", new { id = (int?)null });
            }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        await LoadOptionsAsync(ct);
        return Page();
    }

    /// <summary>The keys the form was posted with, so messages find their rows again.</summary>
    public IEnumerable<TemplateRoundModel> Rounds()
    {
        var keys = Request.HasFormContentType ? Request.Form["Form.Rounds.Index"].ToArray() : [];
        return Form.Rounds.Select((r, n) => new TemplateRoundModel(keys.Length == Form.Rounds.Count ? keys[n]! : n.ToString(), r));
    }

    private async Task LoadOptionsAsync(CancellationToken ct) =>
        (Designations, Grades) = (await setup.OptionsAsync(false, Form.DesignationId, ct), await setup.OptionsAsync(true, Form.GradeId, ct));
}