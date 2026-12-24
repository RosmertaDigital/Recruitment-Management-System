using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Login;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.UserMaster;

/// <summary>
/// User administration. The rule that prevents privilege escalation: an administrator can only
/// grant, remove, or act on access that they hold themselves, in the companies where they hold it.
/// </summary>
public sealed class UserMasterService(DapperRepository database, PasswordService passwords, AuditService audit, NotificationService notifications, CurrentUser current)
{
    private const string Entity = "User";
    private const long AccessLock = 7_265_732; // Serializes access changes so the last administrator check is reliable.

    private static readonly Dictionary<string, string> Sorts = new()
    {
        ["name"] = "lower(u.full_name)", ["username"] = "lower(u.user_name)", ["lastlogin"] = "u.last_login_on"
    };

    /// <summary>Users with access to the selected company. Group administrators also see users without any access.</summary>
    public async Task<PageResult<UserRow>> ListAsync(UserQuery query, CancellationToken ct = default)
    {
        current.Demand(Permissions.UsersView, current.CompanyId);
        const string from = """
            FROM user_master u
            WHERE (EXISTS (SELECT 1 FROM user_role_assignment a WHERE a.user_id = u.user_id AND (a.company_id = @CompanyId OR a.company_id IS NULL)
                             AND (@RoleId::int IS NULL OR a.role_id = @RoleId))
                   OR (@IsGroup AND @RoleId::int IS NULL AND NOT EXISTS (SELECT 1 FROM user_role_assignment a WHERE a.user_id = u.user_id)))
              AND (@IsActive::boolean IS NULL OR u.is_active = @IsActive)
              AND (@Pattern::text IS NULL OR concat_ws(' ', u.full_name, u.user_name, u.email) ILIKE @Pattern)
            """;
        var args = new { current.CompanyId, query.RoleId, IsGroup = current.Access.HasGroupWide(Permissions.UsersView), query.IsActive, query.Pattern, query.Limit, query.Offset };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<UserRow>($"""
            SELECT u.user_id, u.user_name, u.full_name, u.email, u.last_login_on, u.is_active, coalesce(u.locked_until > now(), false) AS is_locked,
                   (SELECT string_agg(DISTINCT r.role_name, ', ') FROM user_role_assignment a JOIN role_master r USING (role_id)
                     WHERE a.user_id = u.user_id AND (a.company_id = @CompanyId OR a.company_id IS NULL)) AS roles
            {from} ORDER BY {query.OrderBy(Sorts, "name")}, u.user_id LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<UserRow>.Create(rows, total, query);
    }

    public Task<List<SelectOption>> RolesAsync(CancellationToken ct = default) =>
        database.QueryAsync<SelectOption>("SELECT role_id AS id, role_name AS name, description AS detail FROM role_master WHERE is_active ORDER BY role_name", ct: ct);

    /// <summary>Departments an administrator can limit a role to, in the companies where they manage users.</summary>
    public Task<List<DepartmentOption>> DepartmentsAsync(int[] companyIds, CancellationToken ct = default)
    {
        foreach (var id in companyIds) current.Demand(Permissions.UsersManage, id);
        return database.QueryAsync<DepartmentOption>("""
            SELECT company_id, department_id, department_name FROM department_master WHERE company_id = ANY(@companyIds) AND is_active ORDER BY department_name
            """, new { companyIds }, ct);
    }

    /// <summary>Roles whose every permission the signed-in user already holds at that scope.</summary>
    public async Task<List<SelectOption>> GrantableRolesAsync(int? companyId, CancellationToken ct = default)
    {
        var permissions = await RolePermissionsAsync(ct);
        return (await RolesAsync(ct)).Where(r => current.Access.HoldsAll(permissions[r.Id], companyId)).ToList();
    }

    private async Task<Dictionary<int, string[]>> RolePermissionsAsync(CancellationToken ct = default) =>
        (await database.QueryAsync<(int RoleId, string[] Permissions)>(RolePermissionsSql, ct: ct)).ToDictionary(r => r.RoleId, r => r.Permissions);

    private const string RolePermissionsSql = """
        SELECT r.role_id, CASE WHEN r.is_super_admin THEN ARRAY(SELECT permission_code::text FROM permission_master)
                               ELSE ARRAY(SELECT permission_code::text FROM role_permission p WHERE p.role_id = r.role_id) END
        FROM role_master r WHERE r.is_active
        """;

    public async Task<UserDetail> GetAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.UsersView, current.CompanyId);
        var user = await database.QuerySingleOrDefaultAsync<UserDetail>("""
            SELECT u.*, coalesce(u.locked_until > now(), false) AS is_locked, e.employee_name || ' (' || e.employee_code || ')' AS employee_label
            FROM user_master u LEFT JOIN employee_master e USING (employee_id) WHERE u.user_id = @id
            """, new { id }, ct) ?? throw new RecordNotFoundException();
        var all = await database.QueryAsync<AssignmentRow>(AssignmentSql, new { id }, ct);

        var isVisible = current.Access.HasGroupWide(Permissions.UsersView)
            || all.Any(a => a.CompanyId is null || current.Access.Has(Permissions.UsersView, a.CompanyId));
        if (!isVisible) throw new RecordNotFoundException();

        user.IsSelf = id == current.UserId;
        user.CanAdminister = CanAdminister(id, all);
        foreach (var a in all) a.CanRemove = !user.IsSelf && CanChange(a);
        // Access in companies the viewer cannot administer stays hidden.
        user.Assignments = all.Where(a => a.CompanyId is null || current.Access.Has(Permissions.UsersView, a.CompanyId)).ToList();
        return user;
    }

    private const string AssignmentSql = """
        SELECT a.assignment_id, a.user_id, a.company_id, c.company_code, c.company_name, r.role_name, a.all_departments,
               (SELECT string_agg(d.department_name, ', ' ORDER BY d.department_name) FROM user_role_department s JOIN department_master d USING (department_id)
                 WHERE s.assignment_id = a.assignment_id) AS departments,
               CASE WHEN r.is_super_admin THEN ARRAY(SELECT permission_code::text FROM permission_master)
                    ELSE ARRAY(SELECT permission_code::text FROM role_permission p WHERE p.role_id = r.role_id) END AS permissions
        FROM user_role_assignment a JOIN role_master r USING (role_id) LEFT JOIN company_master c USING (company_id)
        WHERE a.user_id = @id ORDER BY a.company_id NULLS FIRST, r.role_name
        """;

    private bool CanChange(AssignmentRow a) =>
        (a.CompanyId is null ? current.Access.HasGroupWide(Permissions.UsersManage) : current.Access.Has(Permissions.UsersManage, a.CompanyId))
        && current.Access.HoldsAll(a.Permissions, a.CompanyId);

    /// <summary>The account itself belongs to every company it reaches, so authority over all of its access is required.</summary>
    private bool CanAdminister(int userId, IReadOnlyCollection<AssignmentRow> assignments) =>
        userId == current.UserId ? current.Can(Permissions.UsersManage)
        : assignments.Count == 0 ? current.Access.HasGroupWide(Permissions.UsersManage)
        : assignments.All(CanChange);

    public async Task<UserForm> GetFormAsync(int id, CancellationToken ct = default)
    {
        var user = await GetAsync(id, ct);
        if (!user.CanAdminister) throw new ForbiddenException("This user has access that you cannot administer.");
        return new UserForm { UserId = id, RowVersion = user.RowVersion, FullName = user.FullName, UserName = user.UserName, Email = user.Email, EmployeeId = user.EmployeeId, EmployeeLabel = user.EmployeeLabel };
    }

    public async Task<TemporaryPassword> CreateAsync(UserForm form)
    {
        var companyId = current.CompanyId;
        current.Demand(Permissions.UsersManage, companyId);
        if (form.RoleId is null) throw new BusinessRuleException("Choose a role.", nameof(form.RoleId));
        var password = PasswordService.CreateTemporary();
        var id = await DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            await DemandEmployeeAsync(tx, form.EmployeeId, null);
            var userId = await InsertUserAsync(tx, form, passwords.Hash(password), current.UserId);
            await audit.WriteAsync(tx, AuditActions.Created, Entity, userId, form.FullName, companyId,
                new AuditChanges().Add("User name", null, form.UserName).Add("Email", null, form.Email));
            await GrantAsync(tx, userId, form.FullName!, new AssignmentForm { UserId = userId, CompanyId = companyId, RoleId = form.RoleId });
            await notifications.SendAsync(tx, [userId], "Account", "Welcome to RMS", "Your account is ready. Review your profile to see the companies and roles you have.", "/Account/Profile");
            return userId;
        }));
        return new TemporaryPassword(id, form.UserName!, password);
    }

    private static Task<int> InsertUserAsync(NpgsqlTransaction tx, UserForm form, string passwordHash, int? actorId)
    {
        form.FullName = TextRules.Clean(form.FullName);
        form.UserName = form.UserName!.Trim();
        form.Email = form.Email!.Trim().ToLowerInvariant();
        return tx.Connection!.QuerySingleAsync<int>("""
            INSERT INTO user_master (user_name, full_name, email, password_hash, employee_id, created_by_user_id)
            VALUES (@UserName, @FullName, @Email, @passwordHash, @EmployeeId, @actorId) RETURNING user_id
            """, new { form.UserName, form.FullName, form.Email, passwordHash, form.EmployeeId, actorId }, tx);
    }

    private async Task DemandEmployeeAsync(NpgsqlTransaction tx, int? employeeId, int? oldEmployeeId)
    {
        if (employeeId is null || employeeId == oldEmployeeId) return;
        var companyId = await tx.Connection!.QuerySingleOrDefaultAsync<int?>("SELECT company_id FROM employee_master WHERE employee_id = @employeeId AND is_active", new { employeeId }, tx);
        if (companyId is null || !current.Access.Has(Permissions.EmployeesView, companyId))
            throw new BusinessRuleException("Choose an active employee.", "EmployeeId");
    }

    public Task UpdateAsync(UserForm form) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var old = await LockForAdministrationAsync(tx, form.UserId);
        if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
        await DemandEmployeeAsync(tx, form.EmployeeId, old.EmployeeId);
        var (name, userName, email) = (TextRules.Clean(form.FullName)!, form.UserName!.Trim(), form.Email!.Trim().ToLowerInvariant());
        var employee = form.EmployeeId is null ? null : await tx.Connection!.QuerySingleAsync<string>(
            "SELECT employee_name || ' (' || employee_code || ')' FROM employee_master WHERE employee_id = @EmployeeId", new { form.EmployeeId }, tx);
        var changes = new AuditChanges().Add("Full name", old.FullName, name).Add("User name", old.UserName, userName)
            .Add("Email", old.Email, email).Add("Linked employee", old.EmployeeLabel, employee);
        if (changes.Count == 0) return true;
        await tx.Connection!.ExecuteAsync("""
            UPDATE user_master SET full_name = @name, user_name = @userName, email = @email, employee_id = @EmployeeId,
                   updated_on = now(), updated_by_user_id = @ActorId, row_version = row_version + 1 WHERE user_id = @UserId
            """, new { name, userName, email, form.EmployeeId, ActorId = current.UserId, form.UserId }, tx);
        await audit.WriteAsync(tx, AuditActions.Updated, Entity, form.UserId, name, changes: changes);
        return true;
    }));

    /// <summary>Also unlocks the account and ends its sessions.</summary>
    public async Task<TemporaryPassword> ResetPasswordAsync(int userId)
    {
        if (userId == current.UserId) throw new BusinessRuleException("Use Change password to change your own password.");
        var password = PasswordService.CreateTemporary();
        var userName = await database.InTransactionAsync(async tx =>
        {
            var user = await LockForAdministrationAsync(tx, userId);
            await tx.Connection!.ExecuteAsync("""
                UPDATE user_master SET password_hash = @Hash, must_change_password = true, failed_login_count = 0, locked_until = NULL,
                       updated_on = now(), updated_by_user_id = @ActorId, row_version = row_version + 1 WHERE user_id = @userId
                """, new { userId, Hash = passwords.Hash(password), ActorId = current.UserId }, tx);
            await LoginService.RevokeSessionsAsync(tx, userId);
            await audit.WriteAsync(tx, AuditActions.PasswordReset, Entity, userId, user.FullName);
            return user.UserName;
        });
        return new TemporaryPassword(userId, userName, password);
    }

    public Task SetActiveAsync(int userId, bool isActive) => database.InTransactionAsync(async tx =>
    {
        if (userId == current.UserId) throw new BusinessRuleException("You cannot deactivate your own account.");
        var user = await LockForAdministrationAsync(tx, userId);
        if (user.IsActive == isActive) return;
        await tx.Connection!.ExecuteAsync("""
            UPDATE user_master SET is_active = @isActive, updated_on = now(), updated_by_user_id = @ActorId, row_version = row_version + 1 WHERE user_id = @userId
            """, new { userId, isActive, ActorId = current.UserId }, tx);
        if (!isActive)
        {
            await LoginService.RevokeSessionsAsync(tx, userId);
            await DemandAdministratorRemainsAsync(tx);
        }
        await audit.WriteAsync(tx, isActive ? AuditActions.Activated : AuditActions.Deactivated, Entity, userId, user.FullName);
    });

    public Task AddAccessAsync(AssignmentForm form) => database.InTransactionAsync(async tx =>
    {
        if (form.UserId == current.UserId) throw new BusinessRuleException("You cannot change your own access. Ask another administrator.");
        await GetAsync(form.UserId); // A user the administrator cannot see is not found.
        await tx.Connection!.ExecuteAsync("SELECT pg_advisory_xact_lock(@AccessLock)", new { AccessLock }, tx);
        var name = await tx.Connection!.QuerySingleOrDefaultAsync<string>("SELECT full_name FROM user_master WHERE user_id = @UserId", new { form.UserId }, tx) ?? throw new RecordNotFoundException();
        await GrantAsync(tx, form.UserId, name, form);
    });

    private async Task GrantAsync(NpgsqlTransaction tx, int userId, string userFullName, AssignmentForm form)
    {
        var db = tx.Connection!;
        int? companyId = form.CompanyId == 0 ? null : form.CompanyId;
        if (companyId is { } id) current.Demand(Permissions.UsersManage, id);
        else current.DemandGroupWide(Permissions.UsersManage, "Giving access to every company needs group-wide access.");

        var role = await db.QuerySingleOrDefaultAsync<(int RoleId, string[] Permissions)?>(RolePermissionsSql + " AND r.role_id = @RoleId", new { form.RoleId }, tx)
            ?? throw new BusinessRuleException("Choose an active role.", nameof(form.RoleId));
        if (!current.Access.HoldsAll(role.Permissions, companyId))
            throw new BusinessRuleException("This role includes permissions that you do not have here, so you cannot assign it.", nameof(form.RoleId));

        var allDepartments = companyId is null || form.AllDepartments;
        var departments = allDepartments ? [] : (await db.QueryAsync<(int Id, string Name)>(
            "SELECT department_id, department_name FROM department_master WHERE company_id = @companyId AND department_id = ANY(@DepartmentIds) AND is_active",
            new { companyId, form.DepartmentIds }, tx)).ToList();
        if (!allDepartments && departments.Count == 0)
            throw new BusinessRuleException("Choose at least one department, or allow all departments.", nameof(form.DepartmentIds));

        var assignmentId = await db.QuerySingleOrDefaultAsync<int?>("""
            INSERT INTO user_role_assignment (user_id, company_id, role_id, all_departments, created_by_user_id)
            VALUES (@userId, @companyId, @RoleId, @allDepartments, @ActorId) ON CONFLICT DO NOTHING RETURNING assignment_id
            """, new { userId, companyId, form.RoleId, allDepartments, ActorId = current.UserId }, tx)
            ?? throw new BusinessRuleException("The user already has this role here. Remove it first to change its departments.", nameof(form.RoleId));
        await db.ExecuteAsync("INSERT INTO user_role_department (assignment_id, company_id, department_id) SELECT @assignmentId, @companyId, unnest(@Ids)",
            new { assignmentId, companyId, Ids = departments.Select(d => d.Id).ToArray() }, tx);

        var added = (await db.QueryAsync<AssignmentRow>(AssignmentSql, new { id = userId }, tx)).Single(a => a.AssignmentId == assignmentId);
        await audit.WriteAsync(tx, AuditActions.AccessGranted, Entity, userId, userFullName, companyId, Describe(added, granted: true));
        await notifications.SendAsync(tx, [userId], "Access", "You have new access", $"You are now {added.RoleName} in {added.CompanyName ?? "all companies"}.", "/Account/Profile");
    }

    private static AuditChanges Describe(AssignmentRow a, bool granted)
    {
        var scope = a.AllDepartments ? "All departments" : a.Departments;
        var changes = new AuditChanges();
        foreach (var (field, value) in new[] { ("Role", a.RoleName), ("Company", a.CompanyName ?? "All companies"), ("Departments", scope) })
            changes.Add(field, granted ? null : value, granted ? value : null);
        return changes;
    }

    public Task RemoveAccessAsync(int userId, int assignmentId) => database.InTransactionAsync(async tx =>
    {
        if (userId == current.UserId) throw new BusinessRuleException("You cannot change your own access. Ask another administrator.");
        await tx.Connection!.ExecuteAsync("SELECT pg_advisory_xact_lock(@AccessLock)", new { AccessLock }, tx);
        var assignment = (await tx.Connection!.QueryAsync<AssignmentRow>(AssignmentSql, new { id = userId }, tx)).SingleOrDefault(a => a.AssignmentId == assignmentId)
            ?? throw new RecordNotFoundException();
        if (!CanChange(assignment)) throw new ForbiddenException("You cannot remove access that you do not hold yourself.");
        var name = await tx.Connection!.QuerySingleAsync<string>("SELECT full_name FROM user_master WHERE user_id = @userId", new { userId }, tx);
        await tx.Connection!.ExecuteAsync("DELETE FROM user_role_assignment WHERE assignment_id = @assignmentId", new { assignmentId }, tx);
        await DemandAdministratorRemainsAsync(tx);
        await audit.WriteAsync(tx, AuditActions.AccessRemoved, Entity, userId, name, assignment.CompanyId, Describe(assignment, granted: false));
        await notifications.SendAsync(tx, [userId], "Access", "Your access changed", $"You are no longer {assignment.RoleName} in {assignment.CompanyName ?? "all companies"}.", "/Account/Profile");
    });

    private async Task<UserDetail> LockForAdministrationAsync(NpgsqlTransaction tx, int userId)
    {
        await tx.Connection!.ExecuteAsync("SELECT pg_advisory_xact_lock(@AccessLock)", new { AccessLock }, tx);
        var user = await tx.Connection!.QuerySingleOrDefaultAsync<UserDetail>("""
            SELECT u.*, e.employee_name || ' (' || e.employee_code || ')' AS employee_label
            FROM user_master u LEFT JOIN employee_master e USING (employee_id) WHERE u.user_id = @userId FOR UPDATE OF u
            """, new { userId }, tx) ?? throw new RecordNotFoundException();
        var assignments = (await tx.Connection!.QueryAsync<AssignmentRow>(AssignmentSql, new { id = userId }, tx)).AsList();
        if (!CanAdminister(userId, assignments)) throw new ForbiddenException("This user has access that you cannot administer.");
        return user;
    }

    private static async Task DemandAdministratorRemainsAsync(NpgsqlTransaction tx)
    {
        var remains = await tx.Connection!.ExecuteScalarAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM user_role_assignment a JOIN role_master r USING (role_id) JOIN user_master u USING (user_id)
                           WHERE r.is_super_admin AND a.company_id IS NULL AND u.is_active)
            """, transaction: tx);
        if (!remains) throw new BusinessRuleException("At least one active Super Administrator for all companies must remain.");
    }

    /// <summary>For "RMS --create-admin". Runs from the server's command line, so there is no signed-in user.</summary>
    public async Task<TemporaryPassword> CreateFirstAdministratorAsync(string userName, string email, string fullName)
    {
        var password = PasswordService.CreateTemporary();
        var id = await DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var userId = await InsertUserAsync(tx, new UserForm { UserName = userName, Email = email, FullName = fullName }, passwords.Hash(password), null);
            await tx.Connection!.ExecuteAsync("INSERT INTO user_role_assignment (user_id, role_id) SELECT @userId, role_id FROM role_master WHERE is_super_admin", new { userId }, tx);
            await audit.WriteAsync(tx, AuditActions.Created, Entity, userId, fullName, changes: new AuditChanges().Add("Role", null, "Super Administrator").Add("Created from", null, "Server command line"));
            return userId;
        }));
        return new TemporaryPassword(id, userName, password);
    }
}
