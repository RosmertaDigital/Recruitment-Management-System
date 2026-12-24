using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Candidates;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.Jobs;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.UserMaster;

namespace RMS.Libraries.Search;

public sealed record SearchHit(string Title, string Detail, string Url);
public sealed record SearchGroup(string Name, string Icon, IReadOnlyList<SearchHit> Hits, long Total, string AllUrl);

/// <summary>Search across the selected company. It reuses each module's own list, so it can never show more than the module does.</summary>
public sealed class SearchService(EmployeeMasterService employees, UserMasterService users, OrganizationMasterService masters, RequisitionService requisitions, JobService jobs, CandidateService candidates, ApplicationService applications, CurrentUser current)
{
    public async Task<List<SearchGroup>> SearchAsync(string? term, CancellationToken ct = default)
    {
        var groups = new List<SearchGroup>();
        term = term?.Trim();
        if (term is null || term.Length < 2 || current.Company is null) return groups;
        var q = Uri.EscapeDataString(term);

        if (requisitions.CanList)
        {
            var page = await requisitions.ListAsync(new RequisitionQuery { Search = term, PageSize = 10 }, ct);
            Add("Requisitions", "clipboard-list", page, r => new($"{r.RequisitionNo ?? "Draft"} · {r.DesignationName}", $"{r.DepartmentName} · {RequisitionStatus.Display[r.Status].Text}", $"/Requisitions/Details/{r.RequisitionId}"), $"/Requisitions?Search={q}");
        }
        if (jobs.CanList)
        {
            var page = await jobs.ListAsync(new JobQuery { Search = term, PageSize = 10 }, ct);
            Add("Job openings", "briefcase", page, j => new(j.JobTitle, $"{j.JobNo} · {JobStatus.Display[j.Status].Text}", $"/Jobs/Details/{j.JobId}"), $"/Jobs?Search={q}");
        }
        if (candidates.CanList)
        {
            var page = await candidates.ListAsync(new CandidateQuery { Search = term, PageSize = 10 }, ct);
            Add("Candidates", "users", page, c => new(c.FullName, string.Join(" · ", new[] { c.CandidateNo, c.CurrentDesignation }.OfType<string>()), $"/Candidates/Details/{c.CandidateId}"), $"/Candidates?Search={q}");
        }
        if (applications.CanList)
        {
            var page = await applications.ListAsync(new ApplicationQuery { Search = term, Stage = "All", PageSize = 10 }, ct);
            Add("Applications", "list-checks", page, a => new($"{a.FullName}, {a.JobTitle}", $"{a.ApplicationNo} · {ApplicationStatus.Display[a.Pipeline].Text}", $"/Applications/Details/{a.ApplicationId}"), $"/Applications?Search={q}&Stage=All");
        }
        if (current.Can(Permissions.EmployeesView))
        {
            var page = await employees.ListAsync(new EmployeeQuery { Search = term, Status = "all", PageSize = 10 }, ct);
            Add("Employees", "users", page, e => new(e.EmployeeName, $"{e.EmployeeCode} · {e.DesignationName}", $"/Employees?Search={Uri.EscapeDataString(e.EmployeeCode)}&Status=all"), $"/Employees?Search={q}&Status=all");
        }
        if (current.Can(Permissions.UsersView))
        {
            var page = await users.ListAsync(new UserQuery { Search = term, Status = "all", PageSize = 10 }, ct);
            Add("Users", "user-cog", page, u => new(u.FullName, $"{u.UserName} · {u.Roles}", $"/Administration/Users/Details/{u.UserId}"), $"/Administration/Users?Search={q}&Status=all");
        }
        foreach (var master in MasterDefinitions.All.Where(m => current.Can(m.ViewPermission)))
        {
            var page = await masters.ListAsync(master, new ListQuery { Search = term, Status = "all", PageSize = 10 }, ct);
            Add(master.Plural, master.Icon, page, m => new(m.Name, m.Code, $"/Masters/{master.Slug}?Search={Uri.EscapeDataString(m.Code)}&Status=all"), $"/Masters/{master.Slug}?Search={q}&Status=all");
        }
        return groups;

        void Add<T>(string name, string icon, PageResult<T> page, Func<T, SearchHit> map, string url)
        {
            if (page.Total > 0) groups.Add(new SearchGroup(name, icon, page.Items.Take(5).Select(map).ToList(), page.Total, url));
        }
    }
}
