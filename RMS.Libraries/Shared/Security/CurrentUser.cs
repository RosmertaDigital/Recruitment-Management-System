namespace RMS.Libraries.Shared.Security;

public sealed class CompanyOption
{
    public int CompanyId { get; set; }
    public string CompanyCode { get; set; } = "";
    public string CompanyName { get; set; } = "";
}

/// <summary>
/// The signed-in user for this request (scoped). Loaded from the database on every request, so a
/// revoked session, role or permission takes effect immediately.
/// </summary>
public sealed class CurrentUser
{
    public bool IsAuthenticated => UserId > 0;
    public int UserId { get; set; }
    public Guid SessionId { get; set; }
    public string UserName { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public bool MustChangePassword { get; set; }
    public int? EmployeeId { get; set; }
    public UserAccess Access { get; set; } = UserAccess.None;
    public IReadOnlyList<CompanyOption> Companies { get; set; } = [];
    public CompanyOption? Company { get; set; }
    public string? IpAddress { get; set; }
    public string? CorrelationId { get; set; }

    public int CompanyId => Company?.CompanyId ?? throw new ForbiddenException("You do not have access to a company yet. Contact your administrator.");

    /// <summary>Permission in the selected company.</summary>
    public bool Can(string permission) => Access.Has(permission, Company?.CompanyId);

    public void Demand(string permission, int companyId)
    {
        if (!Access.Has(permission, companyId)) throw new ForbiddenException();
    }

    public void DemandGroupWide(string permission, string message)
    {
        if (!Access.HasGroupWide(permission)) throw new ForbiddenException(message);
    }

    /// <summary>Demands the permission for a department, or for the whole company when departmentId is null.</summary>
    public void DemandDepartment(string permission, int companyId, int departmentId)
    {
        Demand(permission, companyId);
        var scope = Access.DepartmentScope(permission, companyId);
        if (scope is not null && !scope.Contains(departmentId))
            throw new ForbiddenException("Your access does not include this department.");
    }

    public string Initials
    {
        get
        {
            var parts = FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 0 ? "?" : parts.Length == 1 ? parts[0][..1].ToUpperInvariant() : $"{parts[0][0]}{parts[^1][0]}".ToUpperInvariant();
        }
    }
}
