namespace RMS.Libraries.Shared.Security;

/// <summary>Who to notify about work that belongs to a permission rather than to a named person.</summary>
public static class PermissionHolders
{
    /// <summary>
    /// Users with @Permission in @CompanyId for @DepartmentId. Super Administrators are left out: they
    /// hold everything, and would be told about every event in the group.
    /// </summary>
    public const string Sql = """
        SELECT DISTINCT u.user_id FROM user_master u JOIN user_role_assignment a USING (user_id) JOIN role_master r USING (role_id) JOIN role_permission p USING (role_id)
        WHERE p.permission_code = @Permission AND u.is_active AND r.is_active AND (a.company_id IS NULL OR a.company_id = @CompanyId)
          AND (a.all_departments OR EXISTS (SELECT 1 FROM user_role_department d WHERE d.assignment_id = a.assignment_id AND d.department_id = @DepartmentId))
        """;
}
