using System.Text.Json;
using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Audit;

public sealed class AuditService(DapperRepository database, CurrentUser current)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Written in the caller's transaction: a change and its audit record succeed or fail together.</summary>
    public Task WriteAsync(NpgsqlTransaction tx, string action, string entityType, object? entityId, string? entityName,
        int? companyId = null, AuditChanges? changes = null, int? actorId = null, string? actorName = null) =>
        tx.Connection!.ExecuteAsync("""
            INSERT INTO audit_log (user_id, user_name, company_id, action, entity_type, entity_id, entity_name, changes, ip_address, correlation_id)
            VALUES (@UserId, @UserName, @CompanyId, @Action, @EntityType, @EntityId, @EntityName, @Changes::jsonb, @IpAddress, @CorrelationId)
            """,
            new
            {
                UserId = actorId ?? (current.IsAuthenticated ? current.UserId : (int?)null),
                UserName = actorName ?? (current.IsAuthenticated ? current.FullName : "System"),
                CompanyId = companyId,
                Action = action,
                EntityType = entityType,
                EntityId = entityId?.ToString(),
                EntityName = entityName,
                Changes = changes is { Count: > 0 } ? JsonSerializer.Serialize<List<AuditChange>>(changes, Json) : null,
                current.IpAddress,
                current.CorrelationId
            }, tx);

    /// <summary>Events of the selected company. Group-level events need group-wide audit access.</summary>
    public async Task<PageResult<AuditRow>> ListAsync(AuditQuery query, CancellationToken ct = default)
    {
        current.Demand(Permissions.AuditView, current.CompanyId);
        const string from = """
            FROM audit_log a LEFT JOIN company_master c USING (company_id)
            WHERE (a.company_id = @CompanyId OR (@IncludeGroup AND a.company_id IS NULL))
              AND (@EntityType::text IS NULL OR a.entity_type = @EntityType)
              AND (@Since::timestamptz IS NULL OR a.occurred_on >= @Since)
              AND (@Until::timestamptz IS NULL OR a.occurred_on < @Until)
              AND (NOT @ChangesOnly OR a.action NOT IN ('Signed in', 'Signed out', 'Sign-in failed', 'Account locked', 'Password changed'))
              AND (@Pattern::text IS NULL OR concat_ws(' ', a.user_name, a.action, a.entity_type, a.entity_name) ILIKE @Pattern)
            """;
        var args = new
        {
            current.CompanyId,
            IncludeGroup = current.Access.HasGroupWide(Permissions.AuditView),
            EntityType = string.IsNullOrWhiteSpace(query.EntityType) ? null : query.EntityType,
            Since = query.FromDate is { } start ? IndianTimeZone.ToUtc(start) : (DateTime?)null,
            Until = query.ToDate is { } end ? IndianTimeZone.ToUtc(end.AddDays(1)) : (DateTime?)null,
            query.ChangesOnly, query.Pattern, query.Limit, query.Offset
        };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<AuditRow>(
            "SELECT a.*, c.company_code " + from + " ORDER BY a.audit_id DESC LIMIT @Limit OFFSET @Offset", args, ct);
        return PageResult<AuditRow>.Create(rows, total, query);
    }

    /// <summary>
    /// The activity list of one record, newest first. Anyone who may open the record may see it, so the
    /// caller checks access to the record; the audit permission is not needed.
    /// </summary>
    public Task<List<AuditRow>> HistoryAsync(string entityType, int[] entityIds, CancellationToken ct = default) =>
        database.QueryAsync<AuditRow>("""
            SELECT audit_id, occurred_on, user_name, action, entity_type, entity_name, changes FROM audit_log
            WHERE entity_type = @entityType AND entity_id = ANY(@Ids) ORDER BY audit_id DESC LIMIT 200
            """, new { entityType, Ids = entityIds.Select(i => i.ToString()).ToArray() }, ct);

    public static readonly string[] EntityTypes =
    [
        "Company", "Business unit", "Cost centre", "Department", "Designation", "Employee grade",
        "Location", "Employment type", "Job description", "Recruitment source", "Employee", "User", "Role",
        "Requisition", "Requisition amendment", "Job", "Approval workflow", "Candidate", "Candidate import", "Application", "Interview", "Interviewer", "Interview template",
        "Skill", "Closing reason", "Scorecard criterion", "Privacy notice", "Document type", "Salary component", "Verification check",
        "Candidate document", "Upload link", "Salary proposal", "Hiring approval", "Letter", "Letter template", "Background verification",
        "Joining", "Checklist item", "Cost type", "Recruitment cost", "Report"
    ];
}
