using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Notifications;

public sealed class NotificationRow
{
    public long NotificationId { get; set; }
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public string? LinkUrl { get; set; }
    public DateTime CreatedOn { get; set; }
    public DateTime? ReadOn { get; set; }
}

/// <summary>In-app notifications. Later phases call SendAsync from their own transactions.</summary>
public sealed class NotificationService(DapperRepository database, CurrentUser current)
{
    public Task SendAsync(NpgsqlTransaction tx, IEnumerable<int> userIds, string category, string title, string message, string? linkUrl = null) =>
        tx.Connection!.ExecuteAsync("""
            INSERT INTO notification (user_id, category, title, message, link_url)
            SELECT user_id, @category, @title, @message, @linkUrl
            FROM user_master WHERE user_id = ANY(@Ids) AND is_active
            """, new { Ids = userIds.Distinct().ToArray(), category, title, message, linkUrl }, tx);

    // Every statement below is keyed by the current user, so nobody can read or clear another person's items.
    public Task<int> UnreadCountAsync(CancellationToken ct = default) =>
        database.QuerySingleOrDefaultAsync<int>("SELECT count(*) FROM notification WHERE user_id = @UserId AND read_on IS NULL", new { current.UserId }, ct);

    public async Task<PageResult<NotificationRow>> ListAsync(ListQuery query, bool unreadOnly = false, CancellationToken ct = default)
    {
        const string from = "FROM notification WHERE user_id = @UserId AND (NOT @unreadOnly OR read_on IS NULL)";
        var args = new { current.UserId, unreadOnly, query.Limit, query.Offset };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<NotificationRow>("SELECT * " + from + " ORDER BY notification_id DESC LIMIT @Limit OFFSET @Offset", args, ct);
        return PageResult<NotificationRow>.Create(rows, total, query);
    }

    /// <summary>Marks one item read and returns its link, or null when it has none.</summary>
    public Task<string?> OpenAsync(long id) =>
        database.QuerySingleOrDefaultAsync<string?>("""
            UPDATE notification SET read_on = coalesce(read_on, now())
            WHERE notification_id = @id AND user_id = @UserId RETURNING link_url
            """, new { id, current.UserId });

    public Task MarkAllReadAsync() =>
        database.ExecuteAsync("UPDATE notification SET read_on = now() WHERE user_id = @UserId AND read_on IS NULL", new { current.UserId });
}
