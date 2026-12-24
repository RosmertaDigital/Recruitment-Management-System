using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Interviews;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.InterviewSetupView)]
public sealed class InterviewSetupModel(InterviewSetupService setup) : RmsPageModel
{
    public ListQuery Query { get; private set; } = new();
    public PageResult<InterviewerRow> Items { get; private set; } = null!;
    public List<TemplateRow> Templates { get; private set; } = [];
    public InterviewerForm Form { get; private set; } = new();
    public bool CanManage => setup.CanManage;
    public bool CanEdit(TemplateRow row) => setup.CanEdit(row.CompanyId);

    public async Task OnGetAsync([FromQuery] ListQuery query, CancellationToken ct)
    {
        Items = await setup.InterviewersAsync(Query = query, ct);
        Templates = await setup.TemplatesAsync(ct);
    }

    public async Task<IActionResult> OnGetFormAsync(int interviewerId, CancellationToken ct)
    {
        Form = await setup.GetInterviewerAsync(interviewerId, ct);
        return PagePartial("_InterviewerForm");
    }

    public Task<IActionResult> OnPostAsync([Bind(Prefix = "Form")] InterviewerForm form)
    {
        Form = form;
        return SaveDrawerAsync("_InterviewerForm", async () => { await setup.SaveInterviewerAsync(form); return "Interviewer saved."; });
    }
}