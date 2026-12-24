using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Candidates;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.PrivacyView)]
public sealed class PrivacyNoticeModel(PrivacyNoticeService notices) : RmsPageModel
{
    public List<PrivacyNoticeRow> Items { get; private set; } = [];
    public string? Text { get; private set; }
    public bool CanPublish => notices.CanPublish;

    public async Task OnGetAsync(CancellationToken ct) => Text = (Items = await notices.ListAsync(ct)).FirstOrDefault()?.NoticeText;

    public async Task<IActionResult> OnPostAsync([Bind(Prefix = "Form.Text")] string? text, CancellationToken ct)
    {
        try { await notices.PublishAsync(text); Toast("New version published. Consents from now on refer to it."); return RedirectToPage(); }
        catch (BusinessRuleException ex) { AddError(ex); }
        (Items, Text) = (await notices.ListAsync(ct), text);
        return Page();
    }
}