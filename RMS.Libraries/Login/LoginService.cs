using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Login;

/// <summary>
/// Sign-in and server-side sessions. Sessions are kept in PostgreSQL so
/// an IIS recycle does not sign everyone out and an administrator can end a session at once.
/// </summary>
public sealed class LoginService(DapperRepository database, PasswordService passwords, AuditService audit, CurrentUser current, IOptions<SecuritySettings> options)
{
    private readonly SecuritySettings _settings = options.Value;

    public Task<LoginResult> SignInAsync(string userName, string password, string? userAgent) =>
        database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            // The row lock makes parallel guesses count one by one.
            var user = await db.QuerySingleOrDefaultAsync<LoginAccount>("""
                SELECT user_id, user_name, full_name, password_hash, is_active, failed_login_count,
                       coalesce(locked_until > now(), false) AS is_locked
                FROM user_master WHERE lower(user_name) = lower(@userName) FOR UPDATE
                """, new { userName = userName.Trim() }, tx);

            // Unknown, inactive, locked and wrong password all look the same to the caller.
            if (user is null || !user.IsActive || user.IsLocked)
            {
                passwords.VerifyDecoy(password);
                await audit.WriteAsync(tx, AuditActions.SignInFailed, "User", user?.UserId, user?.FullName ?? "Unknown user name",
                    actorId: user?.UserId, actorName: user?.FullName ?? "Unknown");
                return new LoginResult(false);
            }

            if (!passwords.Verify(user.PasswordHash, password))
            {
                var isLocking = user.FailedLoginCount + 1 >= _settings.MaxFailedLogins;
                await db.ExecuteAsync("""
                    UPDATE user_master
                    SET failed_login_count = CASE WHEN @isLocking THEN 0 ELSE failed_login_count + 1 END,
                        locked_until = CASE WHEN @isLocking THEN now() + make_interval(mins => @LockoutMinutes) END
                    WHERE user_id = @UserId
                    """, new { user.UserId, isLocking, _settings.LockoutMinutes }, tx);
                await audit.WriteAsync(tx, isLocking ? AuditActions.AccountLocked : AuditActions.SignInFailed, "User",
                    user.UserId, user.FullName, actorId: user.UserId, actorName: user.FullName);
                return new LoginResult(false);
            }

            var sessionId = Guid.NewGuid();
            await db.ExecuteAsync("""
                UPDATE user_master SET failed_login_count = 0, locked_until = NULL, last_login_on = now() WHERE user_id = @UserId;
                INSERT INTO user_session (session_id, user_id, selected_company_id, expires_on, ip_address, user_agent)
                VALUES (@sessionId, @UserId,
                        -- Start in the company used last time.
                        (SELECT selected_company_id FROM user_session WHERE user_id = @UserId ORDER BY created_on DESC LIMIT 1),
                        now() + make_interval(hours => @SessionHours), @IpAddress, left(@userAgent, 300));
                """, new { user.UserId, sessionId, _settings.SessionHours, current.IpAddress, userAgent }, tx);
            await audit.WriteAsync(tx, AuditActions.SignedIn, "User", user.UserId, user.FullName, actorId: user.UserId, actorName: user.FullName);
            return new LoginResult(true, user.UserId, sessionId);
        });

    /// <summary>
    /// Fills CurrentUser for this request. Returns false when the session has ended. Background
    /// requests (notification polling) pass isActivity: false so they do not keep an idle user signed in.
    /// </summary>
    public async Task<bool> LoadAsync(Guid sessionId, bool isActivity, CancellationToken ct)
    {
        var session = await database.QuerySingleOrDefaultAsync<SessionUser>("""
            SELECT u.user_id, u.user_name, u.full_name, u.email, u.must_change_password, u.employee_id,
                   s.selected_company_id, s.last_seen_on < now() - interval '1 minute' AS needs_touch
            FROM user_session s JOIN user_master u USING (user_id)
            WHERE s.session_id = @sessionId AND s.revoked_on IS NULL AND s.expires_on > now()
              AND s.last_seen_on > now() - make_interval(mins => @IdleTimeoutMinutes) AND u.is_active
            """, new { sessionId, _settings.IdleTimeoutMinutes }, ct);
        if (session is null) return false;

        var grants = await database.QueryAsync<AccessGrant>(AccessSql, new { session.UserId }, ct);
        var access = new UserAccess(grants);
        var companies = await database.QueryAsync<CompanyOption>("""
            SELECT company_id, company_code, company_name FROM company_master
            WHERE is_active AND (@IsGroup OR company_id = ANY(@Ids)) ORDER BY company_name
            """, new { IsGroup = grants.Any(g => g.CompanyId is null), Ids = grants.Where(g => g.CompanyId is not null).Select(g => g.CompanyId!.Value).ToArray() }, ct);

        current.UserId = session.UserId;
        current.SessionId = sessionId;
        current.UserName = session.UserName;
        current.FullName = session.FullName;
        current.Email = session.Email;
        current.EmployeeId = session.EmployeeId;
        current.MustChangePassword = session.MustChangePassword;
        current.Access = access;
        current.Companies = companies;
        current.Company = companies.FirstOrDefault(c => c.CompanyId == session.SelectedCompanyId) ?? companies.FirstOrDefault();

        if (isActivity && session.NeedsTouch)
            await database.ExecuteAsync("UPDATE user_session SET last_seen_on = now() WHERE session_id = @sessionId", new { sessionId }, ct);
        return true;
    }

    /// <summary>Shared with user administration, which needs the target user's grants to compare authority.</summary>
    public const string AccessSql = """
        SELECT a.company_id, r.role_name, a.all_departments,
               ARRAY(SELECT department_id FROM user_role_department d WHERE d.assignment_id = a.assignment_id) AS department_ids,
               CASE WHEN r.is_super_admin THEN ARRAY(SELECT permission_code::text FROM permission_master)
                    ELSE ARRAY(SELECT permission_code::text FROM role_permission p WHERE p.role_id = r.role_id) END AS permissions
        FROM user_role_assignment a
        JOIN role_master r USING (role_id)
        LEFT JOIN company_master c USING (company_id)
        WHERE a.user_id = @UserId AND r.is_active AND (a.company_id IS NULL OR c.is_active)
        """;

    public async Task SelectCompanyAsync(int companyId)
    {
        if (current.Companies.All(c => c.CompanyId != companyId)) throw new ForbiddenException("You do not have access to this company.");
        await database.ExecuteAsync("UPDATE user_session SET selected_company_id = @companyId WHERE session_id = @SessionId AND user_id = @UserId",
            new { companyId, current.SessionId, current.UserId });
    }

    public Task SignOutAsync() => database.InTransactionAsync(async tx =>
    {
        await tx.Connection!.ExecuteAsync("UPDATE user_session SET revoked_on = now() WHERE session_id = @SessionId AND revoked_on IS NULL", new { current.SessionId }, tx);
        await audit.WriteAsync(tx, AuditActions.SignedOut, "User", current.UserId, current.FullName);
    });

    public Task ChangePasswordAsync(string currentPassword, string newPassword) => database.InTransactionAsync(async tx =>
    {
        var db = tx.Connection!;
        var hash = await db.QuerySingleAsync<string>("SELECT password_hash FROM user_master WHERE user_id = @UserId FOR UPDATE", new { current.UserId }, tx);
        if (!passwords.Verify(hash, currentPassword)) throw new BusinessRuleException("Your current password is not correct.", "CurrentPassword");
        PasswordService.Validate(newPassword, current.UserName);
        if (passwords.Verify(hash, newPassword)) throw new BusinessRuleException("Choose a password different from the current one.", "NewPassword");
        await db.ExecuteAsync("""
            UPDATE user_master SET password_hash = @Hash, must_change_password = false, password_changed_on = now(), row_version = row_version + 1
            WHERE user_id = @UserId
            """, new { current.UserId, Hash = passwords.Hash(newPassword) }, tx);
        await RevokeSessionsAsync(tx, current.UserId, except: current.SessionId);
        await audit.WriteAsync(tx, AuditActions.PasswordChanged, "User", current.UserId, current.FullName);
    });

    public Task<List<SessionRow>> SessionsAsync(CancellationToken ct = default) => database.QueryAsync<SessionRow>("""
        SELECT * FROM user_session WHERE user_id = @UserId AND revoked_on IS NULL AND expires_on > now()
          AND last_seen_on > now() - make_interval(mins => @IdleTimeoutMinutes) ORDER BY last_seen_on DESC
        """, new { current.UserId, _settings.IdleTimeoutMinutes }, ct);

    public Task SignOutOtherSessionsAsync() => database.InTransactionAsync(tx => RevokeSessionsAsync(tx, current.UserId, except: current.SessionId));

    public static Task RevokeSessionsAsync(NpgsqlTransaction tx, int userId, Guid? except = null) =>
        tx.Connection!.ExecuteAsync("""
            UPDATE user_session SET revoked_on = now()
            WHERE user_id = @userId AND revoked_on IS NULL AND (@except::uuid IS NULL OR session_id <> @except)
            """, new { userId, except }, tx);

    private sealed class SessionUser
    {
        public int UserId { get; set; }
        public string UserName { get; set; } = "";
        public string FullName { get; set; } = "";
        public string Email { get; set; } = "";
        public bool MustChangePassword { get; set; }
        public int? EmployeeId { get; set; }
        public int? SelectedCompanyId { get; set; }
        public bool NeedsTouch { get; set; }
    }
}
