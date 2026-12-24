using Microsoft.Extensions.Options;
using RMS.Dapper;
using RMS.Libraries.Candidates;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Applications;

public sealed class RecruitmentCounts
{
    public int ActiveCandidates { get; set; }
    public int NewApplications { get; set; }
    public int Screening { get; set; }
    public int UpcomingInterviews { get; set; }
    public int FeedbackPending { get; set; }
    public int FinalSelection { get; set; }
    public int Selected { get; set; }
    public int OffersInProgress { get; set; }
    public int ExpectedJoiners { get; set; }
    public int Overdue { get; set; }
    public int Unassigned { get; set; }
}

public sealed class RecruiterLoad
{
    public int UserId { get; set; }
    public string FullName { get; set; } = "";
    public int OpenJobs { get; set; }
    public int Active { get; set; }
    public int Screening { get; set; }
    public int Interviews { get; set; }
    public int Overdue { get; set; }
}

public sealed record FunnelStep(string Name, int Count);

/// <summary>The ATS overview. Every figure counts only applications the user can open.</summary>
public sealed class RecruitmentDashboardService(DapperRepository database, ApplicationService applications, IOptions<RecruitmentSettings> settings, CurrentUser current)
{
    public const int FunnelDays = 90;

    private const string VisibleSql = $"""
        WITH visible AS (
            SELECT a.application_id, a.candidate_id, a.recruiter_user_id, a.applied_on, a.status, {ApplicationStatus.PipelineSql} AS pipeline,
                   a.status IN ('Applied', 'ResumeScreening', 'Clarification', 'HrScreening', 'FinalSelection') AND a.status_on < now() - make_interval(days => @OverdueDays) AS is_overdue
            FROM application a JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) JOIN department_master d ON d.department_id = r.department_id
            WHERE a.company_id = @CompanyId AND {ApplicationAccess.ListSql})
        """;

    private object Args => ApplicationAccess.ListArgs(current, new { settings.Value.OverdueDays, FunnelDays });

    private void Demand()
    {
        _ = current.CompanyId;
        if (!applications.CanList) throw new ForbiddenException();
    }

    public async Task<RecruitmentCounts> CountsAsync(CancellationToken ct = default)
    {
        Demand();
        return (await database.QuerySingleOrDefaultAsync<RecruitmentCounts>(VisibleSql + """

            SELECT count(DISTINCT candidate_id) FILTER (WHERE status NOT IN ('Rejected', 'Withdrawn', 'Joined'))::int AS active_candidates, count(*) FILTER (WHERE status = 'Applied')::int AS new_applications,
                   count(*) FILTER (WHERE status IN ('ResumeScreening', 'Clarification', 'HrScreening'))::int AS screening, count(*) FILTER (WHERE pipeline = 'FeedbackPending')::int AS feedback_pending,
                   count(*) FILTER (WHERE status = 'FinalSelection')::int AS final_selection, count(*) FILTER (WHERE status = 'Selected')::int AS selected,
                   count(*) FILTER (WHERE status = 'Selected' AND pipeline <> 'JoiningPending' AND EXISTS (SELECT 1 FROM offer_letter o WHERE o.application_id = visible.application_id AND o.status NOT IN ('Declined', 'Withdrawn')))::int AS offers_in_progress,
                   count(*) FILTER (WHERE pipeline = 'JoiningPending')::int AS expected_joiners, count(*) FILTER (WHERE is_overdue)::int AS overdue,
                   count(*) FILTER (WHERE recruiter_user_id IS NULL AND status NOT IN ('Rejected', 'Withdrawn', 'Joined'))::int AS unassigned,
                   (SELECT count(*) FROM interview i JOIN visible v USING (application_id) WHERE i.status = 'Scheduled' AND i.starts_at BETWEEN now() AND now() + interval '7 days')::int AS upcoming_interviews
            FROM visible
            """, Args, ct))!;
    }

    /// <summary>How far the applications of the last 90 days came, including those that ended since.</summary>
    public async Task<List<FunnelStep>> FunnelAsync(CancellationToken ct = default)
    {
        Demand();
        var reached = (await database.QueryAsync<(int Step, int Count)>(VisibleSql + """
            , furthest AS (
                SELECT v.application_id, max(CASE e.to_status WHEN 'Applied' THEN 1 WHEN 'ResumeScreening' THEN 2 WHEN 'Clarification' THEN 2 WHEN 'HrScreening' THEN 3 WHEN 'Interview' THEN 4 WHEN 'FinalSelection' THEN 5 WHEN 'Backup' THEN 5 WHEN 'Selected' THEN 6 WHEN 'Joined' THEN 7 END) AS step
                FROM visible v JOIN candidate_event e USING (application_id) WHERE v.applied_on > now() - make_interval(days => @FunnelDays) GROUP BY v.application_id)
            SELECT n, count(f.application_id)::int FROM generate_series(1, 7) n LEFT JOIN furthest f ON f.step >= n GROUP BY n ORDER BY n
            """, Args, ct)).ToDictionary(r => r.Step, r => r.Count);
        string[] names = ["Applied", "Resume screening", "HR screening", "Interviews", "Final selection", "Selected", "Joined"];
        return names.Select((name, i) => new FunnelStep(name, reached.GetValueOrDefault(i + 1))).ToList();
    }

    /// <summary>Work of each recruiter. Only for those who see all applications; nobody compares colleagues otherwise.</summary>
    public Task<List<RecruiterLoad>> WorkloadAsync(CancellationToken ct = default) => !current.Can(Permissions.ApplicationsView) ? Task.FromResult(new List<RecruiterLoad>()) : database.QueryAsync<RecruiterLoad>(VisibleSql + """

        SELECT u.user_id, u.full_name, (SELECT count(*) FROM job_recruiter x JOIN job j USING (job_id) WHERE x.user_id = u.user_id AND j.company_id = @CompanyId AND j.status = 'Open')::int AS open_jobs,
               count(v.*) FILTER (WHERE v.status NOT IN ('Rejected', 'Withdrawn', 'Joined'))::int AS active, count(v.*) FILTER (WHERE v.status IN ('Applied', 'ResumeScreening', 'Clarification', 'HrScreening'))::int AS screening,
               count(v.*) FILTER (WHERE v.status = 'Interview')::int AS interviews, count(v.*) FILTER (WHERE v.is_overdue)::int AS overdue
        FROM user_master u LEFT JOIN visible v ON v.recruiter_user_id = u.user_id
        WHERE EXISTS (SELECT 1 FROM job_recruiter x JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) WHERE x.user_id = u.user_id AND j.company_id = @CompanyId AND j.status = 'Open' AND (@ViewScope::int[] IS NULL OR r.department_id = ANY(@ViewScope)))
           OR v.application_id IS NOT NULL
        GROUP BY u.user_id, u.full_name HAVING count(v.*) FILTER (WHERE v.status NOT IN ('Rejected', 'Withdrawn', 'Joined')) > 0 OR u.is_active ORDER BY active DESC, u.full_name LIMIT 20
        """, Args, ct);
}
