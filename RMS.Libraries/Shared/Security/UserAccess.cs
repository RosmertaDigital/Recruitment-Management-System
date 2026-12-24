namespace RMS.Libraries.Shared.Security;

/// <summary>One role held in one company, or in every company when CompanyId is null.</summary>
public sealed class AccessGrant
{
    public int? CompanyId { get; set; }
    public string RoleName { get; set; } = "";
    public bool AllDepartments { get; set; } = true;
    public int[] DepartmentIds { get; set; } = [];
    public string[] Permissions { get; set; } = [];

    public bool Covers(int? companyId) => CompanyId is null || CompanyId == companyId;
}

/// <summary>Every authorization answer comes from here. No database or web dependency, so it is fully unit tested.</summary>
public sealed class UserAccess(IReadOnlyList<AccessGrant> grants)
{
    public static readonly UserAccess None = new([]);

    public IReadOnlyList<AccessGrant> Grants { get; } = grants;

    public bool Has(string permission, int? companyId) =>
        Grants.Any(g => g.Covers(companyId) && g.Permissions.Contains(permission));

    /// <summary>Held for all companies. Needed to change anything the whole group shares.</summary>
    public bool HasGroupWide(string permission) =>
        Grants.Any(g => g.CompanyId is null && g.Permissions.Contains(permission));

    public bool HasAnywhere(string permission) => Grants.Any(g => g.Permissions.Contains(permission));

    /// <summary>
    /// Departments in which the permission applies: null means all, an empty array means none.
    /// </summary>
    public int[]? DepartmentScope(string permission, int companyId)
    {
        var matching = Grants.Where(g => g.Covers(companyId) && g.Permissions.Contains(permission)).ToList();
        if (matching.Any(g => g.AllDepartments)) return null;
        return matching.SelectMany(g => g.DepartmentIds).Distinct().ToArray();
    }

    /// <summary>The permission applies to this department of this company.</summary>
    public bool Covers(string permission, int companyId, int departmentId) =>
        Has(permission, companyId) && (DepartmentScope(permission, companyId) is not { } scope || scope.Contains(departmentId));

    /// <summary>
    /// True when this user already holds every given permission at that scope, across all departments.
    /// Administrators may only hand out, or take away, access that they hold themselves.
    /// </summary>
    public bool HoldsAll(IEnumerable<string> permissions, int? companyId) =>
        permissions.All(p => companyId is null
            ? HasGroupWide(p)
            : Grants.Any(g => g.Covers(companyId) && g.AllDepartments && g.Permissions.Contains(p)));
}
