using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared.Security;

namespace RMS.Extensions;

/// <summary>Shown when the user holds any of the permissions. None listed: shown to everyone.</summary>
public sealed record NavigationItem(string Text, string Icon, string Url, params string[] AnyOf);
public sealed record NavigationGroup(string? Title, NavigationItem[] Items);

/// <summary>
/// The sidebar. Each phase adds its modules here when they work; there are no links to unfinished pages.
/// Hiding a link is a courtesy. Pages and services enforce the permission themselves.
/// </summary>
public static class NavigationMenu
{
    private static readonly NavigationGroup[] All =
    [
        new(null, [new("Dashboard", "layout-dashboard", "/"), new("My approvals", "clipboard-check", "/Approvals")]),
        new("Hiring",
        [
            new("Requisitions", "clipboard-list", "/Requisitions", Permissions.RequisitionsRaise, Permissions.RequisitionsView, Permissions.RequisitionsManage),
            new("Job openings", "briefcase", "/Jobs", Permissions.JobsView, Permissions.JobsRecruit),
            new("Internal openings", "megaphone", "/Jobs/Internal"),
            new("Approvals in progress", "list-checks", "/Approvals/Open", Permissions.ApprovalsView),
            new("Budget tracking", "indian-rupee", "/Requisitions/Budget", Permissions.BudgetsView)
        ]),
        new("Candidates",
        [
            new("Recruitment overview", "funnel", "/Recruitment", Permissions.ApplicationsView, Permissions.JobsRecruit),
            new("Applications", "list-checks", "/Applications", Permissions.ApplicationsView, Permissions.JobsRecruit, Permissions.RequisitionsRaise),
            new("Pipeline board", "kanban", "/Applications/Board", Permissions.ApplicationsView, Permissions.JobsRecruit, Permissions.RequisitionsRaise),
            new("Candidates", "users", "/Candidates", Permissions.CandidatesView),
            new("Interviews", "calendar", "/Interviews"),
            new("Interview set-up", "clipboard-check", "/Interviews/Setup", Permissions.InterviewSetupView),
            new("My referrals", "user-plus", "/Referrals")
        ]),
        new("After selection",
        [
            new("Documents", "file-text", "/Documents", Permissions.DocumentsView, Permissions.DocumentsManage, Permissions.DocumentsVerify, Permissions.JobsRecruit),
            new("Salary proposals", "indian-rupee", "/Compensation", Permissions.CompensationView, Permissions.CompensationManage),
            new("Offers and LOI", "send", "/Offers", Permissions.OffersView, Permissions.OffersManage),
            new("Letter templates", "file-pen-line", "/Offers/Templates", Permissions.LetterTemplatesView),
            new("Background verification", "shield-check", "/Verification", Permissions.BgvView, Permissions.BgvManage, Permissions.BgvException)
        ]),
        new("Joining",
        [
            new("Joining", "user-check", "/Joining", Permissions.JoiningView, Permissions.JoiningManage, Permissions.JobsRecruit),
            new("Handover to HRMS", "clipboard-check", "/Joining/Handover", Permissions.JoiningManage)
        ]),
        new("Reports and MIS",
        [
            new("Reports and MIS", "chart-column", "/Reports", Permissions.ReportsView),
            new("Recruitment costs", "wallet", "/Reports/Costs", Permissions.CostsView)
        ]),
        new("People",
        [
            new("Employees", "users", "/Employees", Permissions.EmployeesView),
            new("Reporting hierarchy", "git-fork", "/Employees/Hierarchy", Permissions.EmployeesView)
        ]),
        new("Organization",
        [
            new("Companies", "building-2", "/Masters/Companies", Permissions.CompaniesView),
            .. MasterDefinitions.All.Select(m => new NavigationItem(m.Plural, m.Icon, $"/Masters/{m.Slug}", m.ViewPermission))
        ]),
        new("Administration",
        [
            new("Users", "user-cog", "/Administration/Users", Permissions.UsersView),
            new("Approval workflows", "workflow", "/Approvals/Workflows", Permissions.WorkflowsView),
            new("Privacy notice", "lock", "/Administration/PrivacyNotice", Permissions.PrivacyView),
            new("Roles", "shield-check", "/Administration/Roles", Permissions.RolesView),
            new("Audit trail", "scroll-text", "/Administration/Audit", Permissions.AuditView)
        ])
    ];

    public static IEnumerable<NavigationGroup> For(CurrentUser user) => All
        .Select(g => g with { Items = g.Items.Where(i => i.AnyOf.Length == 0 || (user.Company is not null && i.AnyOf.Any(user.Can))).ToArray() })
        .Where(g => g.Items.Length > 0);

    /// <summary>The longest matching address wins, so /Employees/Hierarchy does not also highlight Employees.</summary>
    public static string? CurrentUrl(IEnumerable<NavigationGroup> groups, PathString path) => groups.SelectMany(g => g.Items)
        .Where(i => i.Url == "/" ? path == "/" || path == "/Index" : path.StartsWithSegments(i.Url, StringComparison.OrdinalIgnoreCase))
        .MaxBy(i => i.Url.Length)?.Url;
}
