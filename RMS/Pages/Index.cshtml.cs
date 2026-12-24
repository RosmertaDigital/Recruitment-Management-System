using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.Dashboard;
using RMS.Libraries.Interviews;
using RMS.Libraries.Jobs;
using RMS.Libraries.Offers;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Pages;

public sealed class IndexModel(DashboardService dashboard, AuditService audit, ApprovalService approvals, RequisitionService requisitions, JobService jobs, ApplicationService applications, InterviewService interviews, AfterSelectionService selection) : RmsPageModel
{
    public sealed record Tile(string Label, string Icon, int Value, string Url);
    public sealed record Check(string Open, string Done, string Why, int Count, string Url);

    public DashboardCounts? Counts { get; private set; }
    public List<Tile> Tiles { get; } = [];
    /// <summary>Work that waits for somebody with the permissions of the reader. Nothing waiting: not shown.</summary>
    public List<Tile> Work { get; } = [];
    public List<Check> Checks { get; } = [];
    public List<InboxRow> Waiting { get; private set; } = [];
    public List<CalendarEntry> FeedbackDue { get; private set; } = [];
    public List<DepartmentHeadcount> Headcount { get; private set; } = [];
    public IReadOnlyList<AuditRow> Activity { get; private set; } = [];

    public string Greeting => IndianTimeZone.FromUtc(DateTime.UtcNow).Hour switch { < 12 => "Good morning", < 17 => "Good afternoon", _ => "Good evening" };

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (Current.Company is null) return;
        var c = Counts = await dashboard.CountsAsync(ct);

        var inbox = await approvals.InboxAsync(new InboxQuery { PageSize = 10 }, ct);
        Waiting = inbox.Items.Take(5).ToList();
        Tiles.Add(new("Waiting for my approval", "clipboard-check", (int)inbox.Total, "/Approvals"));
        if (requisitions.CanList)
        {
            Tiles.Add(new("Requisitions in approval", "clipboard-list", (int)(await requisitions.ListAsync(new RequisitionQuery { State = RequisitionStatus.Pending, PageSize = 10 }, ct)).Total, "/Requisitions?State=Pending"));
            Tiles.Add(new("Open vacancies", "users", await requisitions.OpenVacancyCountAsync(ct), "/Requisitions?State=Hiring"));
        }
        if (jobs.CanList) Tiles.Add(new("Open jobs", "briefcase", (int)(await jobs.ListAsync(new JobQuery { State = JobStatus.Open, PageSize = 10 }, ct)).Total, "/Jobs?State=Open"));
        if (applications.CanList) Tiles.Add(new("Applications in progress", "list-checks", (int)(await applications.ListAsync(new ApplicationQuery { PageSize = 10 }, ct)).Total, "/Applications"));
        FeedbackDue = await interviews.MyOpenFeedbackAsync(ct);
        await LoadWorkAsync(ct);

        if (Current.Can(Permissions.EmployeesView))
        {
            Checks.Add(new("Employees without a reporting manager", "Every employee has a reporting manager", "The reporting manager is the first approver. The top of the hierarchy has none.", c.EmployeesWithoutManager, "/Employees?Issue=no-manager"));
            Checks.Add(new("Employees whose manager has left", "No one reports to a former employee", "Their approvals would have nowhere to go.", c.EmployeesWithInactiveManager, "/Employees?Issue=inactive-manager"));
            Headcount = await dashboard.HeadcountAsync(ct);
        }
        if (Current.Can(Permissions.DepartmentsView))
        {
            Checks.Insert(0, new("Departments without an active head", "Every department has a head", "The department head approves its requisitions.", c.DepartmentsWithoutHead, "/Masters/departments"));
        }
        if (Current.Can(Permissions.UsersView))
        {
            Checks.Add(new("Users who have never signed in", "Every user has signed in", "They may still need their temporary password.", c.UsersNeverSignedIn, "/Administration/Users?Sort=lastlogin&Desc=true"));
        }
        if (Current.Can(Permissions.AuditView))
            Activity = (await audit.ListAsync(new AuditQuery { ChangesOnly = true, PageSize = 10 }, ct)).Items.Take(6).ToList();
    }

    /// <summary>What each role has to do next: the hiring manager recommends, the recruiter screens, HR verifies, proposes, releases and confirms.</summary>
    private async Task LoadWorkAsync(CancellationToken ct)
    {
        async Task AddAsync(bool applies, string label, string icon, string url, Func<Task<int>> count)
        {
            if (applies && await count() is var n and > 0) Work.Add(new(label, icon, n, url));
        }
        Task ListAsync(string permission, SelectionList list, string show, string label, string icon, string url) =>
            AddAsync(Current.Can(permission), label, icon, $"{url}?Show={show}", () => selection.CountAsync(list, show, ct));

        await AddAsync(applications.CanList, "Recommendation or decision due", "badge-check", "/Applications?Stage=FinalSelection", async () => (int)(await applications.ListAsync(new ApplicationQuery { Stage = ApplicationStatus.FinalSelection, PageSize = 10 }, ct)).Total);
        await AddAsync(Current.Can(Permissions.JobsRecruit), "New applications to screen", "inbox", "/Applications?Stage=Applied", async () => (int)(await applications.ListAsync(new ApplicationQuery { Stage = ApplicationStatus.Applied, PageSize = 10 }, ct)).Total);
        await ListAsync(Permissions.DocumentsVerify, SelectionList.Documents, "verify", "Documents to verify", "file-text", "/Documents");
        await ListAsync(Permissions.CompensationManage, SelectionList.Compensation, "propose", "Salaries to propose", "indian-rupee", "/Compensation");
        await ListAsync(Permissions.CompensationManage, SelectionList.Compensation, "send", "Hires to send to management", "send", "/Compensation");
        await ListAsync(Permissions.OffersManage, SelectionList.Offers, "prepare", "Letters to prepare or release", "file-pen-line", "/Offers");
        await ListAsync(Permissions.OffersManage, SelectionList.Offers, "expired", "Letters without an answer in time", "clock", "/Offers");
        await ListAsync(Permissions.BgvManage, SelectionList.Verification, "attention", "Verification findings to decide", "shield-check", "/Verification");
        await ListAsync(Permissions.JoiningManage, SelectionList.Joining, "due", "Joinings to confirm now", "user-check", "/Joining");
        await ListAsync(Permissions.JoiningManage, SelectionList.Joining, "employee", "Joiners without an employee record", "user-plus", "/Joining");
        await AddAsync(selection.CanList(SelectionList.Joining), "Joining in the next 7 days", "calendar", "/Joining?Show=week", () => selection.CountAsync(SelectionList.Joining, "week", ct));
    }
}
