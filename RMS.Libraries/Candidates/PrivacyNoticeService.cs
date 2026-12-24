using Dapper;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Candidates;

public sealed class PrivacyNoticeRow
{
    public int NoticeId { get; set; }
    public int VersionNo { get; set; }
    public string NoticeText { get; set; } = "";
    public DateTime PublishedOn { get; set; }
    public string? PublishedByName { get; set; }
    public int Consents { get; set; }
}

/// <summary>One notice for the whole group. A published version never changes; a new text is a new version.</summary>
public sealed class PrivacyNoticeService(DapperRepository database, AuditService audit, CurrentUser current)
{
    public bool CanPublish => current.Access.HasGroupWide(Permissions.PrivacyManage);

    public Task<List<PrivacyNoticeRow>> ListAsync(CancellationToken ct = default)
    {
        current.Demand(Permissions.PrivacyView, current.CompanyId);
        return database.QueryAsync<PrivacyNoticeRow>("""
            SELECT n.*, u.full_name AS published_by_name, (SELECT count(*) FROM candidate_consent c WHERE c.notice_id = n.notice_id AND c.company_id = @CompanyId AND c.withdrawn_on IS NULL)::int AS consents
            FROM privacy_notice n LEFT JOIN user_master u ON u.user_id = n.published_by_user_id ORDER BY n.version_no DESC
            """, new { current.CompanyId }, ct);
    }

    public Task PublishAsync(string? text)
    {
        current.DemandGroupWide(Permissions.PrivacyManage, "The privacy notice applies to every company. Changing it needs access to all companies.");
        var clean = TextRules.Multiline(text) ?? throw new BusinessRuleException("Write the notice.", "Text");
        if (clean.Length is < 100 or > 8000) throw new BusinessRuleException("Write 100 to 8,000 characters.", "Text");
        return database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            await db.ExecuteAsync("LOCK TABLE privacy_notice IN SHARE ROW EXCLUSIVE MODE", transaction: tx);
            if (await db.QuerySingleOrDefaultAsync<string>("SELECT notice_text FROM privacy_notice ORDER BY version_no DESC LIMIT 1", transaction: tx) == clean) throw new BusinessRuleException("The text has not changed.", "Text");
            var version = await db.QuerySingleAsync<int>("INSERT INTO privacy_notice (version_no, notice_text, published_by_user_id) SELECT coalesce(max(version_no), 0) + 1, @clean, @UserId FROM privacy_notice RETURNING version_no", new { clean, current.UserId }, tx);
            await audit.WriteAsync(tx, "Published", "Privacy notice", version, $"Version {version}", null, []);
        });
    }
}
