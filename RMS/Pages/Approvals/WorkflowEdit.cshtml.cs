using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Approvals;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

/// <summary>Model of _WorkflowStepForm. Key is the row's position, or a placeholder in the template for new rows.</summary>
public sealed record WorkflowStepModel(WorkflowEditModel Page, string Key, WorkflowStepForm Step);

[RequirePermission(Permissions.WorkflowsManage)]
public sealed class WorkflowEditModel(WorkflowService workflows) : RmsPageModel
{
    [BindProperty(SupportsGet = true)] public string Code { get; set; } = "";
    [BindProperty] public WorkflowForm Form { get; set; } = new();
    public ApprovalWorkflowType Type { get; private set; } = null!;
    public List<SelectOption> Roles { get; private set; } = [];

    /// <summary>Shows "New position" instead of the stored key.</summary>
    public string? ShowValue(WorkflowConditionForm c) => c.ComparedValue is { } value ? Type.Facts.FirstOrDefault(f => f.Code == c.FactCode)?.Choices?.GetValueOrDefault(value) ?? value : null;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Type = await workflows.TypeAsync(Code, ct);
        Form = await workflows.GetFormAsync(Code, ct);
        Roles = await workflows.RolesAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        Type = await workflows.TypeAsync(Code, ct);
        if (ModelState.IsValid)
        {
            try
            {
                var version = await workflows.PublishAsync(Code, Form);
                Toast($"Version {version} is in use.");
                return RedirectToPage("/Approvals/Workflows");
            }
            catch (BusinessRuleException ex) { ModelState.Clear(); AddError(ex); }
        }
        else RenumberErrors();
        Roles = await workflows.RolesAsync(ct);
        return Page();
    }

    /// <summary>Added rows were posted under temporary keys, but are shown again as 0, 1, 2.</summary>
    private void RenumberErrors()
    {
        var keys = Request.Form["Form.Steps.Index"].ToArray();
        var errors = ModelState.Where(e => e.Value!.Errors.Count > 0).SelectMany(e => e.Value!.Errors.Select(x => (e.Key, x.ErrorMessage))).ToList();
        ModelState.Clear();
        foreach (var (key, message) in errors)
        {
            var name = key;
            for (var i = 0; i < keys.Length; i++) if (name.StartsWith($"Form.Steps[{keys[i]}]", StringComparison.Ordinal)) { name = $"Form.Steps[{i}]" + name[$"Form.Steps[{keys[i]}]".Length..]; break; }
            ModelState.AddModelError(name, message);
        }
    }
}
