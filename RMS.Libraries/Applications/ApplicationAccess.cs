using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Applications;

/// <summary>
/// Who reaches an application: HR by permission and department, a recruiter through the jobs assigned to
/// them, and the hiring manager and department head of the requisition. An interviewer does not: they
/// get the interview page, which shows only what an interview needs.
/// </summary>
public sealed class ApplicationAccess(DapperRepository database, CurrentUser current)
{
    /// <summary>For lists. Expects application a, job j, requisition r and department d, and the values of ListArgs.</summary>
    public const string ListSql = """
        ((@CanViewAll AND (@ViewScope::int[] IS NULL OR r.department_id = ANY(@ViewScope)))
          OR (@CanRecruit AND EXISTS (SELECT 1 FROM job_recruiter jr WHERE jr.job_id = a.job_id AND jr.user_id = @UserId))
          OR r.requester_employee_id = @EmployeeId OR d.head_employee_id = @EmployeeId)
        """;

    public static DynamicParameters ListArgs(CurrentUser current, object? more = null)
    {
        var args = new DynamicParameters(new
        {
            current.CompanyId, current.UserId, current.EmployeeId, CanViewAll = current.Can(Permissions.ApplicationsView), CanRecruit = current.Can(Permissions.JobsRecruit),
            ViewScope = current.Access.DepartmentScope(Permissions.ApplicationsView, current.CompanyId)
        });
        if (more is not null) args.AddDynamicParams(more);
        return args;
    }

    private const string ScopeSql = """
        SELECT a.application_id, a.application_no, a.company_id, a.candidate_id, a.job_id, a.recruiter_user_id, a.status, a.paused_from, a.row_version, c.candidate_no, c.full_name,
               j.job_no, j.job_title, j.status AS job_status, r.requisition_id, r.department_id, r.requester_employee_id, r.designation_id, r.grade_id, r.budget_ctc, a.vacancy_id, d.head_employee_id,
               EXISTS (SELECT 1 FROM job_recruiter x WHERE x.job_id = a.job_id AND x.user_id = @UserId) AS is_job_recruiter
        FROM application a JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) JOIN department_master d ON d.department_id = r.department_id
        WHERE a.application_id = @id
        """;

    public async Task<ApplicationScope> FindAsync(int id, CancellationToken ct = default) =>
        Check(await ReachAsync(id, ct));

    /// <summary>
    /// For the work after selection, which has readers of its own such as approvers and verifiers. It only says who may do
    /// what: the caller must check one of the flags and answer with "not found" when it is not set.
    /// </summary>
    internal async Task<ApplicationScope> ReachAsync(int id, CancellationToken ct = default) =>
        Describe(await database.QuerySingleOrDefaultAsync<ApplicationScope>(ScopeSql, new { id, current.UserId }, ct));

    /// <summary>ReachAsync with the application locked.</summary>
    internal async Task<ApplicationScope> ReachAsync(NpgsqlTransaction tx, int id) =>
        Describe(await tx.Connection!.QuerySingleOrDefaultAsync<ApplicationScope>(ScopeSql + " FOR UPDATE OF a", new { id, current.UserId }, tx));

    /// <summary>Locks the application, so two people cannot move it at the same moment.</summary>
    public async Task<ApplicationScope> LockAsync(NpgsqlTransaction tx, int id) =>
        Check(await ReachAsync(tx, id));

    private static ApplicationScope Check(ApplicationScope scope) => scope.CanRead ? scope : throw new RecordNotFoundException();

    private ApplicationScope Describe(ApplicationScope? found)
    {
        var s = found ?? throw new RecordNotFoundException();
        var access = current.Access;
        s.CanWork = access.Covers(Permissions.ApplicationsManage, s.CompanyId, s.DepartmentId) || (s.IsJobRecruiter && access.Has(Permissions.JobsRecruit, s.CompanyId));
        s.IsHiringManager = current.EmployeeId is { } employee && (employee == s.RequesterEmployeeId || employee == s.HeadEmployeeId);
        s.CanSelect = access.Covers(Permissions.ApplicationsSelect, s.CompanyId, s.DepartmentId);
        s.CanOverride = access.Covers(Permissions.ApplicationsOverride, s.CompanyId, s.DepartmentId);
        s.CanRead = s.CanWork || s.IsHiringManager || access.Covers(Permissions.ApplicationsView, s.CompanyId, s.DepartmentId);
        s.CanSeeCtc = access.Covers(Permissions.CandidatesCtc, s.CompanyId, s.DepartmentId);
        s.CanSeeContact = s.CanWork || access.Has(Permissions.CandidatesView, s.CompanyId);

        bool Has(string permission) => access.Covers(permission, s.CompanyId, s.DepartmentId);
        // A recruiter collects the documents of their own jobs, but opens identity, salary and bank documents only with the extra permission.
        var isRecruiter = s.IsJobRecruiter && access.Has(Permissions.JobsRecruit, s.CompanyId);
        s.CanManageDocuments = Has(Permissions.DocumentsManage) || isRecruiter;
        s.CanVerifyDocuments = Has(Permissions.DocumentsVerify);
        s.CanSeeDocuments = s.CanManageDocuments || s.CanVerifyDocuments || Has(Permissions.DocumentsView);
        s.CanSeeConfidential = Has(Permissions.DocumentsConfidential);
        s.CanManageSalary = Has(Permissions.CompensationManage);
        s.CanSeeSalary = s.CanManageSalary || Has(Permissions.CompensationView);
        s.CanManageOffers = Has(Permissions.OffersManage);
        s.CanSeeOffers = s.CanManageOffers || Has(Permissions.OffersView);
        s.CanManageBgv = Has(Permissions.BgvManage);
        s.CanAcceptBgv = Has(Permissions.BgvException);
        s.CanSeeBgv = s.CanManageBgv || s.CanAcceptBgv || Has(Permissions.BgvView);
        s.CanManageJoining = Has(Permissions.JoiningManage);
        s.CanOverrideJoining = Has(Permissions.JoiningOverride);
        s.CanSeeJoining = s.CanManageJoining || isRecruiter || Has(Permissions.JoiningView);
        return s;
    }

    /// <summary>Documents, salary and letters move only while the candidate is selected.</summary>
    internal static void DemandSelected(ApplicationScope scope)
    {
        if (scope.Status != ApplicationStatus.Selected) throw new BusinessRuleException($"This is possible only while the candidate is selected. The application is now: {ApplicationStatus.Display[scope.Status].Text.ToLowerInvariant()}.");
    }

    /// <summary>Documents and verification can still be completed after the first working day.</summary>
    internal static void DemandSelectedOrJoined(ApplicationScope scope)
    {
        if (scope.Status != ApplicationStatus.Joined) DemandSelected(scope);
    }

    public static void DemandWork(ApplicationScope scope)
    {
        if (!scope.CanWork) throw new ForbiddenException();
    }

    /// <summary>People to tell about an application: its recruiter, or everybody who recruits for the job.</summary>
    public static async Task<List<int>> RecruitersAsync(NpgsqlTransaction tx, ApplicationScope scope) => scope.RecruiterUserId is { } one ? [one]
        : (await tx.Connection!.QueryAsync<int>("SELECT user_id FROM job_recruiter WHERE job_id = @JobId", new { scope.JobId }, tx)).AsList();

    public static async Task<List<int>> HiringManagersAsync(NpgsqlTransaction tx, ApplicationScope scope) =>
        (await tx.Connection!.QueryAsync<int>("SELECT user_id FROM user_master WHERE is_active AND employee_id = ANY(@Ids)", new { Ids = new[] { scope.RequesterEmployeeId, scope.HeadEmployeeId ?? 0 } }, tx)).AsList();
}
