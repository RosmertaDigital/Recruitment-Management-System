using Dapper;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.RoleMaster;

/// <summary>Roles are shared by the group; what differs by company is who holds them.</summary>
public sealed class RoleMasterService(DapperRepository database, AuditService audit, CurrentUser current)
{
    private const string Entity = "Role";

    public bool CanManage => current.Access.HasGroupWide(Permissions.RolesManage);

    public Task<List<RoleRow>> ListAsync(CancellationToken ct = default)
    {
        current.Demand(Permissions.RolesView, current.CompanyId);
        return database.QueryAsync<RoleRow>("""
            SELECT r.*, CASE WHEN r.is_super_admin THEN (SELECT count(*) FROM permission_master)
                             ELSE (SELECT count(*) FROM role_permission p WHERE p.role_id = r.role_id) END AS permission_count,
                   (SELECT count(DISTINCT a.user_id) FROM user_role_assignment a JOIN user_master u USING (user_id)
                     WHERE a.role_id = r.role_id AND u.is_active AND (@IsGroup OR a.company_id = @CompanyId OR a.company_id IS NULL)) AS user_count
            FROM role_master r ORDER BY r.is_super_admin DESC, r.is_active DESC, r.role_name
            """, new { IsGroup = current.Access.HasGroupWide(Permissions.RolesView), current.CompanyId }, ct);
    }

    public Task<List<PermissionRow>> PermissionsAsync(CancellationToken ct = default) =>
        database.QueryAsync<PermissionRow>("SELECT * FROM permission_master ORDER BY display_order", ct: ct);

    private const string FormSql = """
        SELECT r.role_id, r.role_name AS name, r.description, r.is_super_admin, r.is_active, r.row_version,
               CASE WHEN r.is_super_admin THEN ARRAY(SELECT permission_code::text FROM permission_master)
                    ELSE ARRAY(SELECT permission_code::text FROM role_permission p WHERE p.role_id = r.role_id) END AS permissions
        FROM role_master r WHERE r.role_id = @RoleId
        """;

    public async Task<RoleForm> GetAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.RolesView, current.CompanyId);
        return await database.QuerySingleOrDefaultAsync<RoleForm>(FormSql, new { RoleId = id }, ct) ?? throw new RecordNotFoundException();
    }

    public Task<int> SaveAsync(RoleForm form)
    {
        current.DemandGroupWide(Permissions.RolesManage, "Roles apply to every company, so changing them needs group-wide access.");
        var (name, description) = (TextRules.Clean(form.Name)!, TextRules.Clean(form.Description));
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var catalog = (await db.QueryAsync<PermissionRow>("SELECT * FROM permission_master ORDER BY display_order", transaction: tx)).ToDictionary(p => p.PermissionCode);
            var wanted = form.Permissions.Distinct().ToArray();
            if (wanted.Any(p => !catalog.ContainsKey(p))) throw new BusinessRuleException("The permission list has changed. Reload the page and try again.");

            RoleForm? old = null;
            if (form.RoleId != 0)
            {
                old = await db.QuerySingleOrDefaultAsync<RoleForm>(FormSql + " FOR UPDATE OF r", new { form.RoleId }, tx) ?? throw new RecordNotFoundException();
                if (old.IsSuperAdmin) throw new BusinessRuleException("The Super Administrator role always has full access and cannot be changed.");
                if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
                if (old.IsActive && !form.IsActive)
                {
                    var holders = await db.ExecuteScalarAsync<int>("SELECT count(DISTINCT user_id) FROM user_role_assignment WHERE role_id = @RoleId", new { form.RoleId }, tx);
                    if (holders > 0) throw new BusinessRuleException($"{holders} user(s) hold this role. Remove it from them first, then deactivate it.", nameof(form.IsActive));
                }
            }

            var before = old?.Permissions ?? [];
            var (added, removed) = (wanted.Except(before).ToArray(), before.Except(wanted).ToArray());
            if (!current.Access.HoldsAll([.. added, .. removed], null))
                throw new BusinessRuleException("You can only add or remove permissions that you hold for all companies.");

            var changes = new AuditChanges().Add("Name", old?.Name, name).Add("Description", old?.Description, description);
            foreach (var code in added) changes.Add($"{catalog[code].ModuleName}: {catalog[code].PermissionName}", null, "Allowed");
            foreach (var code in removed) changes.Add($"{catalog[code].ModuleName}: {catalog[code].PermissionName}", "Allowed", null);

            var id = form.RoleId;
            if (old is null)
            {
                id = await db.QuerySingleAsync<int>("""
                    INSERT INTO role_master (role_code, role_name, description, created_by_user_id)
                    VALUES ('CUSTOM_' || upper(substr(md5(random()::text), 1, 12)), @name, @description, @UserId) RETURNING role_id
                    """, new { name, description, current.UserId }, tx);
            }
            else
            {
                changes.Add("Active", old.IsActive, form.IsActive);
                if (changes.Count == 0) return id;
                await db.ExecuteAsync("""
                    UPDATE role_master SET role_name = @name, description = @description, is_active = @IsActive,
                           updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE role_id = @id
                    """, new { id, name, description, form.IsActive, current.UserId }, tx);
            }
            await db.ExecuteAsync("""
                DELETE FROM role_permission WHERE role_id = @id AND permission_code = ANY(@removed);
                INSERT INTO role_permission (role_id, permission_code) SELECT @id, unnest(@added);
                """, new { id, added, removed }, tx);
            await audit.WriteAsync(tx, old is null ? AuditActions.Created : AuditActions.Updated, Entity, id, name, changes: changes);
            return id;
        }));
    }
}
