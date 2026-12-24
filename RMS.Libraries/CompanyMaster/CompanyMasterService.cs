using Dapper;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.CompanyMaster;

public sealed class CompanyMasterService(DapperRepository database, AuditService audit, CurrentUser current)
{
    private const string Entity = "Company";

    private int[] ViewableIds => current.Access.Grants
        .Where(g => g.CompanyId is not null && g.Permissions.Contains(Permissions.CompaniesView))
        .Select(g => g.CompanyId!.Value).Distinct().ToArray();

    /// <summary>Only companies the user may view; group-wide users see all of them.</summary>
    public Task<List<CompanyRow>> ListAsync(ListQuery query, CancellationToken ct = default)
    {
        if (!current.Access.HasAnywhere(Permissions.CompaniesView)) throw new ForbiddenException();
        return database.QueryAsync<CompanyRow>("""
            SELECT c.company_id, c.company_code, c.company_name, c.is_active, c.row_version,
                   (SELECT count(*) FROM department_master d WHERE d.company_id = c.company_id AND d.is_active) AS department_count,
                   (SELECT count(*) FROM employee_master e WHERE e.company_id = c.company_id AND e.is_active) AS employee_count,
                   (SELECT count(DISTINCT a.user_id) FROM user_role_assignment a JOIN user_master u USING (user_id)
                     WHERE (a.company_id = c.company_id OR a.company_id IS NULL) AND u.is_active) AS user_count
            FROM company_master c
            WHERE (@IsGroup OR c.company_id = ANY(@Ids))
              AND (@IsActive::boolean IS NULL OR c.is_active = @IsActive)
              AND (@Pattern::text IS NULL OR concat_ws(' ', c.company_code, c.company_name) ILIKE @Pattern)
            ORDER BY c.company_name
            """, new { IsGroup = current.Access.HasGroupWide(Permissions.CompaniesView), Ids = ViewableIds, query.IsActive, query.Pattern }, ct);
    }

    public async Task<CompanyForm> GetAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.CompaniesManage, id);
        return await database.QuerySingleOrDefaultAsync<CompanyForm>(
            "SELECT company_id AS id, company_code AS code, company_name AS name, is_active, row_version FROM company_master WHERE company_id = @id", new { id }, ct)
            ?? throw new RecordNotFoundException();
    }

    public Task<int> SaveAsync(CompanyForm form)
    {
        var (code, name) = (TextRules.Code(form.Code)!, TextRules.Clean(form.Name)!);
        if (form.Id == 0)
        {
            current.DemandGroupWide(Permissions.CompaniesManage, "Adding a company needs group-wide access.");
            return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
            {
                var id = await tx.Connection!.QuerySingleAsync<int>("""
                    INSERT INTO company_master (company_code, company_name, created_by_user_id) VALUES (@code, @name, @UserId) RETURNING company_id
                    """, new { code, name, current.UserId }, tx);
                await audit.WriteAsync(tx, AuditActions.Created, Entity, id, name, id, new AuditChanges().Add("Code", null, code).Add("Name", null, name));
                return id;
            }));
        }

        current.Demand(Permissions.CompaniesManage, form.Id);
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var old = await db.QuerySingleOrDefaultAsync<CompanyRow>("SELECT * FROM company_master WHERE company_id = @Id FOR UPDATE", new { form.Id }, tx)
                ?? throw new RecordNotFoundException();
            if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
            if (old.IsActive != form.IsActive)
                current.DemandGroupWide(Permissions.CompaniesManage, "Activating or deactivating a company needs group-wide access.");
            if (old.IsActive && !form.IsActive)
            {
                var employees = await db.ExecuteScalarAsync<int>("SELECT count(*) FROM employee_master WHERE company_id = @Id AND is_active", new { form.Id }, tx);
                if (employees > 0) throw new BusinessRuleException($"This company still has {employees} active employee(s), so it cannot be deactivated.", "IsActive");
            }
            var changes = new AuditChanges().Add("Code", old.CompanyCode, code).Add("Name", old.CompanyName, name).Add("Active", old.IsActive, form.IsActive);
            if (changes.Count == 0) return form.Id;
            await db.ExecuteAsync("""
                UPDATE company_master SET company_code = @code, company_name = @name, is_active = @IsActive,
                       updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                WHERE company_id = @Id
                """, new { code, name, form.IsActive, current.UserId, form.Id }, tx);
            await audit.WriteAsync(tx, AuditActions.Updated, Entity, form.Id, name, form.Id, changes);
            return form.Id;
        }));
    }
}
