using RMS.Dapper;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Dashboard;

public sealed class DashboardCounts
{
    public int DepartmentsWithoutHead { get; set; }
    public int EmployeesWithoutManager { get; set; }
    public int EmployeesWithInactiveManager { get; set; }
    public int UsersNeverSignedIn { get; set; }
}

public sealed record DepartmentHeadcount(string DepartmentName, int Employees);

/// <summary>Counts are only computed for modules the user may view; the page hides the rest.</summary>
public sealed class DashboardService(DapperRepository database, CurrentUser current)
{
    private int[]? Scope => current.Access.DepartmentScope(Permissions.EmployeesView, current.CompanyId);

    public async Task<DashboardCounts> CountsAsync(CancellationToken ct = default) =>
        (await database.QuerySingleOrDefaultAsync<DashboardCounts>("""
            WITH staff AS (
                SELECT e.*, m.is_active AS manager_active FROM employee_master e LEFT JOIN employee_master m ON m.employee_id = e.reporting_manager_id
                WHERE @Staff AND e.company_id = @CompanyId AND e.is_active AND (@Scope::int[] IS NULL OR e.department_id = ANY(@Scope))),
            active_users AS (
                SELECT DISTINCT u.user_id, u.last_login_on FROM user_master u JOIN user_role_assignment a USING (user_id)
                WHERE @User AND u.is_active AND (a.company_id = @CompanyId OR a.company_id IS NULL))
            SELECT (SELECT count(*) FROM staff WHERE reporting_manager_id IS NULL) AS employees_without_manager,
                   (SELECT count(*) FROM staff WHERE NOT manager_active) AS employees_with_inactive_manager,
                   (SELECT count(*) FROM department_master d LEFT JOIN employee_master h ON h.employee_id = d.head_employee_id
                     WHERE @Department AND d.company_id = @CompanyId AND d.is_active AND h.is_active IS NOT TRUE) AS departments_without_head,
                   (SELECT count(*) FROM active_users WHERE last_login_on IS NULL) AS users_never_signed_in
            """, new
        {
            current.CompanyId, Scope,
            Staff = current.Can(Permissions.EmployeesView), Department = current.Can(Permissions.DepartmentsView),
            User = current.Can(Permissions.UsersView)
        }, ct))!;

    public Task<List<DepartmentHeadcount>> HeadcountAsync(CancellationToken ct = default)
    {
        current.Demand(Permissions.EmployeesView, current.CompanyId);
        return database.QueryAsync<DepartmentHeadcount>("""
            SELECT d.department_name, count(*)::int AS employees
            FROM employee_master e JOIN department_master d USING (department_id)
            WHERE e.company_id = @CompanyId AND e.is_active AND (@Scope::int[] IS NULL OR e.department_id = ANY(@Scope))
            GROUP BY d.department_id, d.department_name ORDER BY count(*) DESC, d.department_name LIMIT 8
            """, new { current.CompanyId, Scope }, ct);
    }
}
