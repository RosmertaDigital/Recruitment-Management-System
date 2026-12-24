using RMS.Libraries.Applications;
using RMS.Libraries.Interviews;
using RMS.Libraries.Jobs;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.ApplicationsView, Permissions.JobsRecruit)]
public sealed class RecruitmentModel(RecruitmentDashboardService dashboard, InterviewService interviews, JobService jobs) : RmsPageModel
{
    public RecruitmentCounts Counts { get; private set; } = new();
    public List<IndexModel.Tile> Tiles { get; private set; } = [];
    public List<FunnelStep> Funnel { get; private set; } = [];
    public List<RecruiterLoad> Workload { get; private set; } = [];
    public List<CalendarEntry> Upcoming { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var c = Counts = await dashboard.CountsAsync(ct);
        if (jobs.CanList) Tiles.Add(new("Open jobs", "briefcase", (int)(await jobs.ListAsync(new JobQuery { State = JobStatus.Open, PageSize = 10 }, ct)).Total, "/Jobs?State=Open"));
        Tiles.AddRange([
            new("Active candidates", "users", c.ActiveCandidates, "/Applications"), new("New applications", "inbox", c.NewApplications, "/Applications?Stage=Applied"),
            new("In screening", "clipboard-check", c.Screening, "/Applications/Board"), new("Interviews in 7 days", "calendar", c.UpcomingInterviews, "/Applications?InterviewState=Upcoming"),
            new("Feedback pending", "list-checks", c.FeedbackPending, "/Applications?Stage=FeedbackPending"), new("Final selection", "badge-check", c.FinalSelection, "/Applications?Stage=FinalSelection"),
            new("Selected", "circle-check", c.Selected, "/Applications?Stage=Selected"),
            new("Offers in progress", "send", c.OffersInProgress, "/Applications?Stage=Selected"), new("Expected joiners", "user-check", c.ExpectedJoiners, "/Joining")]);
        Funnel = await dashboard.FunnelAsync(ct);
        Workload = await dashboard.WorkloadAsync(ct);
        Upcoming = (await interviews.CalendarAsync(IndianTimeZone.Today, IndianTimeZone.Today.AddDays(7), false, ct)).Where(i => i.Status == "Scheduled" && !i.HasStarted).Take(6).ToList();
    }
}