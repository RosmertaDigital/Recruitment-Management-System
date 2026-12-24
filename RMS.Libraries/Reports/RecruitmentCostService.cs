using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Reports;

/// <summary>
/// Recruitment costs that HR records, for one job or for the company as a whole. Amounts never reach the audit log.
/// Somebody limited to departments sees the costs of the jobs in them, and none of the company as a whole.
/// </summary>
public sealed class RecruitmentCostService(DapperRepository database, AuditService audit, CurrentUser current)
{
    public const string Entity = "Recruitment cost";
    private const string JobJoin = "LEFT JOIN job j ON j.job_id = x.job_id LEFT JOIN requisition r ON r.requisition_id = j.requisition_id";
    private const string ScopeSql = "x.company_id = @CompanyId AND (@Scope::int[] IS NULL OR r.department_id = ANY(@Scope))";

    private int[]? Scope(string permission)
    {
        current.Demand(permission, current.CompanyId);
        return current.Access.DepartmentScope(permission, current.CompanyId);
    }

    // ---------------------------------------------------------------- reading
    public async Task<(PageResult<CostRow> Page, decimal Total)> ListAsync(CostQuery query, CancellationToken ct = default)
    {
        const string from = $"""
            FROM recruitment_cost x JOIN cost_type_master t USING (cost_type_id) JOIN user_master u ON u.user_id = x.created_by_user_id LEFT JOIN user_master w ON w.user_id = x.removed_by_user_id LEFT JOIN recruitment_source_master s ON s.recruitment_source_id = x.recruitment_source_id {JobJoin}
            WHERE {ScopeSql} AND (x.removed_on IS NOT NULL) = @Removed AND (@CostTypeId::int IS NULL OR x.cost_type_id = @CostTypeId) AND (@IsJob::boolean IS NULL OR (x.job_id IS NOT NULL) = @IsJob)
              AND (@Pattern::text IS NULL OR concat_ws(' ', x.description, t.cost_type_name, j.job_no, j.job_title) ILIKE @Pattern)
            """;
        var args = new
        {
            current.CompanyId, Scope = Scope(Permissions.CostsView), query.Removed, query.CostTypeId, IsJob = query.For switch { "job" => true, "company" => false, _ => (bool?)null }, query.Pattern, query.Limit, query.Offset
        };
        var (count, total) = await database.QuerySingleOrDefaultAsync<(long, decimal)>("SELECT count(*), coalesce(sum(x.amount), 0) " + from, args, ct);
        var rows = await database.QueryAsync<CostRow>($"SELECT x.*, t.cost_type_name, s.recruitment_source_name, j.job_no, j.job_title, u.full_name AS created_by_name, w.full_name AS removed_by_name {from} ORDER BY x.cost_date DESC, x.cost_id DESC LIMIT @Limit OFFSET @Offset", args, ct);
        return (PageResult<CostRow>.Create(rows, count, query), total);
    }

    public async Task<CostForm> FormAsync(int id, CancellationToken ct = default)
    {
        var scope = Scope(Permissions.CostsManage);
        if (id == 0) return new CostForm { CostDate = IndianTimeZone.Today };
        var form = await database.QuerySingleOrDefaultAsync<CostForm>($"SELECT x.*, j.job_no || ' · ' || j.job_title AS job_label FROM recruitment_cost x {JobJoin} WHERE x.cost_id = @id AND x.removed_on IS NULL AND {ScopeSql}", new { id, current.CompanyId, Scope = scope }, ct) ?? throw new RecordNotFoundException();
        form.Amount = Money.Plain(form.Amount);
        return form;
    }

    /// <summary>Types and sources for the form. A value that is in use stays available after it was deactivated.</summary>
    public async Task<(List<SelectOption> Types, List<SelectOption> Sources)> OptionsAsync(CostForm? form = null, CancellationToken ct = default)
    {
        Scope(Permissions.CostsView);
        var args = new { current.CompanyId, form?.CostTypeId, form?.RecruitmentSourceId };
        return (await database.QueryAsync<SelectOption>("SELECT cost_type_id AS id, cost_type_name AS name FROM cost_type_master WHERE (is_active OR cost_type_id = @CostTypeId) AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY lower(cost_type_name)", args, ct),
            await database.QueryAsync<SelectOption>("SELECT recruitment_source_id AS id, recruitment_source_name AS name FROM recruitment_source_master WHERE (is_active OR recruitment_source_id = @RecruitmentSourceId) AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY lower(recruitment_source_name)", args, ct));
    }

    /// <summary>Jobs for the type-ahead, including closed ones: an invoice often comes later.</summary>
    public async Task<List<SelectOption>> JobsAsync(string? term, CancellationToken ct = default)
    {
        var scope = Scope(Permissions.CostsManage);
        if (ListQuery.ToPattern(term) is not { } pattern) return [];
        return await database.QueryAsync<SelectOption>("""
            SELECT j.job_id AS id, j.job_no || ' · ' || j.job_title AS name, d.department_name AS detail FROM job j JOIN requisition r USING (requisition_id) JOIN department_master d ON d.department_id = r.department_id
            WHERE j.company_id = @CompanyId AND (@Scope::int[] IS NULL OR r.department_id = ANY(@Scope)) AND concat_ws(' ', j.job_no, j.job_title, d.department_name) ILIKE @pattern ORDER BY j.job_id DESC LIMIT 10
            """, new { current.CompanyId, Scope = scope, pattern }, ct);
    }

    // ---------------------------------------------------------------- changing
    public Task SaveAsync(CostForm form)
    {
        var companyId = current.CompanyId;
        var scope = Scope(Permissions.CostsManage);
        if (form.CostDate is not { } date || date.Year < 2000 || date > IndianTimeZone.Today) throw new BusinessRuleException("The date cannot be in the future.", nameof(form.CostDate));
        if (form.Amount is not { } amount || amount <= 0 || decimal.Round(amount, 2) != amount) throw new BusinessRuleException("Enter an amount above zero, with at most two decimals.", nameof(form.Amount));
        var description = TextRules.Clean(form.Description) ?? throw new BusinessRuleException("Describe the cost.", nameof(form.Description));
        if (form.JobId is null && scope is not null) throw new BusinessRuleException("Choose the job. Costs of the company as a whole need access to all departments.", nameof(form.JobId));
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            string? job = null;
            if (form.JobId is not null)
                job = await db.QuerySingleOrDefaultAsync<string>("SELECT j.job_no FROM job j JOIN requisition r USING (requisition_id) WHERE j.job_id = @JobId AND j.company_id = @companyId AND (@scope::int[] IS NULL OR r.department_id = ANY(@scope))", new { form.JobId, companyId, scope }, tx)
                    ?? throw new BusinessRuleException("Choose a job from the list.", nameof(form.JobId));
            var type = await db.QuerySingleOrDefaultAsync<string>("SELECT cost_type_name FROM cost_type_master WHERE cost_type_id = @CostTypeId AND (company_id IS NULL OR company_id = @companyId) AND (is_active OR EXISTS (SELECT 1 FROM recruitment_cost WHERE cost_id = @CostId AND cost_type_id = @CostTypeId))", new { form.CostTypeId, form.CostId, companyId }, tx)
                ?? throw new BusinessRuleException("Choose the type.", nameof(form.CostTypeId));
            if (form.RecruitmentSourceId is not null && !await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM recruitment_source_master WHERE recruitment_source_id = @RecruitmentSourceId AND (company_id IS NULL OR company_id = @companyId))", new { form.RecruitmentSourceId, companyId }, tx))
                throw new BusinessRuleException("Choose a source from the list.", nameof(form.RecruitmentSourceId));
            var args = new { form.CostId, companyId, form.CostTypeId, date, amount, form.JobId, form.RecruitmentSourceId, description, current.UserId };
            var changes = new AuditChanges();
            var id = form.CostId;
            if (id == 0)
                id = await db.QuerySingleAsync<int>("""
                    INSERT INTO recruitment_cost (company_id, cost_type_id, cost_date, amount, job_id, recruitment_source_id, description, created_by_user_id)
                    VALUES (@companyId, @CostTypeId, @date, @amount, @JobId, @RecruitmentSourceId, @description, @UserId) RETURNING cost_id
                    """, args, tx);
            else
            {
                var old = await LockAsync(tx, id, scope);
                if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
                if (old.Amount != amount) changes.Add("Amount", null, "Changed"); // That it changed, not the figures.
                changes.Add("Date", old.CostDate, date).Add("Description", old.Description, description);
                await db.ExecuteAsync("""
                    UPDATE recruitment_cost SET cost_type_id = @CostTypeId, cost_date = @date, amount = @amount, job_id = @JobId, recruitment_source_id = @RecruitmentSourceId, description = @description,
                           updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE cost_id = @CostId
                    """, args, tx);
            }
            await audit.WriteAsync(tx, form.CostId == 0 ? AuditActions.Created : AuditActions.Updated, Entity, id, job is null ? type : $"{type}, {job}", companyId, changes);
            return true;
        }));
    }

    /// <summary>Entered by mistake. It leaves every report but stays on record with the reason.</summary>
    public Task RemoveAsync(int id, string? reason)
    {
        var scope = Scope(Permissions.CostsManage);
        var clean = TextRules.Clean(reason) ?? throw new BusinessRuleException("Enter the reason.", "Reason");
        if (clean.Length > 500) throw new BusinessRuleException("Use at most 500 characters.", "Reason");
        return database.InTransactionAsync(async tx =>
        {
            var cost = await LockAsync(tx, id, scope);
            await tx.Connection!.ExecuteAsync("UPDATE recruitment_cost SET removed_on = now(), removed_by_user_id = @UserId, removed_reason = @clean, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE cost_id = @id", new { id, clean, current.UserId }, tx);
            await audit.WriteAsync(tx, "Removed", Entity, id, cost.Description, current.CompanyId, new AuditChanges().Add("Reason", null, clean));
        });
    }

    private async Task<CostLock> LockAsync(NpgsqlTransaction tx, int id, int[]? scope) => await tx.Connection!.QuerySingleOrDefaultAsync<CostLock>(
        $"SELECT x.row_version, x.amount, x.cost_date, x.description FROM recruitment_cost x {JobJoin} WHERE x.cost_id = @id AND x.removed_on IS NULL AND {ScopeSql} FOR UPDATE OF x", new { id, current.CompanyId, Scope = scope }, tx) ?? throw new RecordNotFoundException();

    private sealed class CostLock
    {
        public int RowVersion { get; set; }
        public decimal Amount { get; set; }
        public DateOnly CostDate { get; set; }
        public string Description { get; set; } = "";
    }
}
