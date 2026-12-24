using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;

namespace RMS.Pages;

public sealed class NotificationsModel(NotificationService notifications) : RmsPageModel
{
    public PageResult<NotificationRow> Items { get; private set; } = null!;
    public int UnreadCount { get; private set; }

    public async Task OnGetAsync([FromQuery] ListQuery query, CancellationToken ct)
    {
        Items = await notifications.ListAsync(query, ct: ct);
        UnreadCount = await notifications.UnreadCountAsync(ct);
    }

    /// <summary>Polled by the bell.</summary>
    public async Task<IActionResult> OnGetCountAsync(CancellationToken ct) => new JsonResult(new { unread = await notifications.UnreadCountAsync(ct) });

    /// <summary>Contents of the bell menu.</summary>
    public async Task<IActionResult> OnGetRecentAsync(CancellationToken ct)
    {
        Items = await notifications.ListAsync(new ListQuery { PageSize = 10 }, ct: ct);
        return PagePartial("_NotificationItems");
    }

    public async Task<IActionResult> OnPostOpenAsync(long id)
    {
        var link = await notifications.OpenAsync(id);
        return link is not null && Url.IsLocalUrl(link) ? LocalRedirect("~" + link) : RedirectToPage();
    }

    public Task<IActionResult> OnPostReadAllAsync() => ActAsync(notifications.MarkAllReadAsync, "All notifications marked as read.");
}
