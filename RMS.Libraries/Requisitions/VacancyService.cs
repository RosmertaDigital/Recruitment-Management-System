using Dapper;
using Npgsql;
using RMS.Libraries.Audit;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Requisitions;

/// <summary>
/// The only code that changes a vacancy. Each approved position is a row in exactly one state, and
/// every change first locks the requisition, so two people acting together cannot fill one position twice.
/// Offers (Phase 4) call Reserve and Release, joining calls Fill, each in its own transaction.
/// </summary>
public sealed class VacancyService(AuditService audit, NotificationService notifications)
{
    public static Task LockAsync(NpgsqlTransaction tx, int requisitionId) =>
        tx.Connection!.ExecuteAsync("SELECT 1 FROM requisition WHERE requisition_id = @requisitionId FOR UPDATE", new { requisitionId }, tx);

    public static Task<VacancyCounts> CountsAsync(NpgsqlTransaction tx, int requisitionId) =>
        tx.Connection!.QuerySingleAsync<VacancyCounts>(CountsSql, new { requisitionId }, tx);

    internal const string CountsSql = """
        SELECT count(*) FILTER (WHERE status = 'Open')::int AS open, count(*) FILTER (WHERE status = 'Reserved')::int AS reserved,
               count(*) FILTER (WHERE status = 'Filled')::int AS filled, count(*) FILTER (WHERE status = 'Closed')::int AS closed
        FROM vacancy WHERE requisition_id = @requisitionId
        """;

    /// <summary>Adds approved positions, numbered after the existing ones.</summary>
    internal static Task AddAsync(NpgsqlTransaction tx, int companyId, int requisitionId, int count) =>
        tx.Connection!.ExecuteAsync("""
            INSERT INTO vacancy (company_id, requisition_id, vacancy_no)
            SELECT @companyId, @requisitionId, n + (SELECT coalesce(max(vacancy_no), 0) FROM vacancy WHERE requisition_id = @requisitionId) FROM generate_series(1, @count) n
            """, new { companyId, requisitionId, count }, tx);

    /// <summary>A candidate accepted an offer. Refused when every approved position is already taken.</summary>
    public async Task<int> ReserveAsync(NpgsqlTransaction tx, int requisitionId)
    {
        await LockAsync(tx, requisitionId);
        var status = await tx.Connection!.QuerySingleOrDefaultAsync<string>("SELECT status FROM requisition WHERE requisition_id = @requisitionId", new { requisitionId }, tx);
        if (status is not (RequisitionStatus.Approved or RequisitionStatus.PartlyClosed)) throw new BusinessRuleException("This requisition is not open for hiring.");
        return await tx.Connection!.QuerySingleOrDefaultAsync<int?>("""
            UPDATE vacancy SET status = 'Reserved', status_on = now()
            WHERE vacancy_id = (SELECT min(vacancy_id) FROM vacancy WHERE requisition_id = @requisitionId AND status = 'Open') RETURNING vacancy_id
            """, new { requisitionId }, tx) ?? throw new BusinessRuleException("All approved vacancies are already taken. Ask for an amendment to hire more people.");
    }

    /// <summary>The candidate withdrew or did not join, so the position is open again.</summary>
    public Task ReleaseAsync(NpgsqlTransaction tx, int vacancyId) => MoveAsync(tx, vacancyId, "Open", "This vacancy is not reserved.");

    /// <summary>The candidate joined.</summary>
    public Task FillAsync(NpgsqlTransaction tx, int vacancyId) => MoveAsync(tx, vacancyId, "Filled", "Only a vacancy with an accepted offer can be filled.");

    private async Task MoveAsync(NpgsqlTransaction tx, int vacancyId, string to, string error)
    {
        var db = tx.Connection!;
        var requisitionId = await db.QuerySingleOrDefaultAsync<int?>("SELECT requisition_id FROM vacancy WHERE vacancy_id = @vacancyId", new { vacancyId }, tx) ?? throw new RecordNotFoundException();
        await LockAsync(tx, requisitionId);
        var moved = await db.ExecuteAsync("UPDATE vacancy SET status = @to, status_on = now() WHERE vacancy_id = @vacancyId AND status = 'Reserved'", new { vacancyId, to }, tx);
        if (moved == 0) throw new BusinessRuleException(error);
        await RefreshStatusAsync(tx, requisitionId);
    }

    /// <summary>Closes or reopens positions. The caller holds the requisition lock.</summary>
    internal async Task MoveManyAsync(NpgsqlTransaction tx, int requisitionId, int count, bool close, string reason, int userId)
    {
        var (from, to) = close ? ("Open", "Closed") : ("Closed", "Open");
        var moved = await tx.Connection!.ExecuteAsync("""
            UPDATE vacancy SET status = @to, status_on = now()
            WHERE vacancy_id IN (SELECT vacancy_id FROM vacancy WHERE requisition_id = @requisitionId AND status = @from ORDER BY vacancy_no DESC LIMIT @count)
            """, new { requisitionId, from, to, count }, tx);
        if (moved != count)
            throw new BusinessRuleException(moved == 0 ? $"There are no {from.ToLowerInvariant()} vacancies." : $"Only {moved} vacanc{(moved == 1 ? "y is" : "ies are")} {from.ToLowerInvariant()}.", "Vacancies");
        await tx.Connection!.ExecuteAsync("INSERT INTO requisition_closure (requisition_id, action, vacancies, reason, created_by_user_id) VALUES (@requisitionId, @Action, @count, @reason, @userId)",
            new { requisitionId, Action = close ? "Closed" : "Reopened", count, reason, userId }, tx);
        await RefreshStatusAsync(tx, requisitionId);
    }

    /// <summary>Keeps the requisition status in step with its positions, and closes the job when nothing is left to fill.</summary>
    internal async Task RefreshStatusAsync(NpgsqlTransaction tx, int requisitionId)
    {
        var db = tx.Connection!;
        var status = RequisitionRules.StatusOf(await CountsAsync(tx, requisitionId));
        var changed = await db.QuerySingleOrDefaultAsync<(int CompanyId, string No, string Old)?>("""
            UPDATE requisition r SET status = @status, updated_on = now(), row_version = r.row_version + 1
            FROM (SELECT requisition_id, status FROM requisition WHERE requisition_id = @requisitionId) o
            WHERE r.requisition_id = o.requisition_id AND r.status <> @status RETURNING r.company_id, r.requisition_no, o.status
            """, new { requisitionId, status }, tx);
        if (changed is not { } change) return;
        await audit.WriteAsync(tx, AuditActions.StatusChanged, "Requisition", requisitionId, change.No, change.CompanyId,
            new AuditChanges().Add("Status", RequisitionStatus.Display[change.Old].Text, RequisitionStatus.Display[status].Text));
        if (status == RequisitionStatus.Closed) await EndJobAsync(tx, requisitionId, "Closed", "All vacancies are filled or closed.");
    }

    /// <summary>Closes or cancels the live job of a requisition that has ended, and tells its recruiters.</summary>
    internal async Task EndJobAsync(NpgsqlTransaction tx, int requisitionId, string status, string reason)
    {
        var db = tx.Connection!;
        // A draft job was never open, so it is cancelled rather than closed.
        var job = await db.QuerySingleOrDefaultAsync<(int Id, int CompanyId, string No, string Status)?>("""
            UPDATE job SET status = CASE WHEN status = 'Draft' THEN 'Cancelled' ELSE @status END, status_reason = @reason, closed_on = now(), updated_on = now(), row_version = row_version + 1
            WHERE requisition_id = @requisitionId AND status IN ('Draft', 'Open', 'OnHold') RETURNING job_id, company_id, job_no, status
            """, new { requisitionId, status, reason }, tx);
        if (job is not { } ended) return;
        await audit.WriteAsync(tx, ended.Status == "Closed" ? AuditActions.Closed : AuditActions.Cancelled, "Job", ended.Id, ended.No, ended.CompanyId, new AuditChanges().Add("Reason", null, reason));
        var recruiters = await db.QueryAsync<int>("SELECT user_id FROM job_recruiter WHERE job_id = @Id", new { ended.Id }, tx);
        await notifications.SendAsync(tx, recruiters, "Job", $"Job {ended.Status.ToLowerInvariant()}", $"{ended.No}: {reason}", $"/Jobs/Details/{ended.Id}");
    }
}
