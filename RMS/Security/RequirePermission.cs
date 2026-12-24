using Microsoft.AspNetCore.Authorization;
using RMS.Libraries.Shared.Security;

namespace RMS.Security;

/// <summary>
/// [RequirePermission(Permissions.EmployeesView)] on a PageModel. Checks the selected company and is
/// the first gate only: services check again, for the exact company and department being changed.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequirePermissionAttribute(params string[] anyOf) : AuthorizeAttribute, IAuthorizationRequirement, IAuthorizationRequirementData
{
    /// <summary>One of these is enough.</summary>
    public string[] AnyOf { get; } = anyOf;
    public IEnumerable<IAuthorizationRequirement> GetRequirements() => [this];
}

public sealed class RequirePermissionHandler(CurrentUser current) : AuthorizationHandler<RequirePermissionAttribute>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RequirePermissionAttribute requirement)
    {
        if (current.IsAuthenticated && current.Company is not null && requirement.AnyOf.Any(current.Can)) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
