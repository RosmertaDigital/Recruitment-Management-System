using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.CandidateDocuments;
using RMS.Libraries.Compensation;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Verification;

namespace RMS.Libraries.Offers;

/// <summary>How far each part is, for everybody who reads the application. It holds no amounts and no findings.</summary>
public sealed class SelectionSummary
{
    public int DocumentsNeeded { get; set; }
    public int DocumentsDone { get; set; }
    public int DocumentsToVerify { get; set; }
    public string? Salary { get; set; }
    public string? Hiring { get; set; }
    public string? Loi { get; set; }
    public string? Offer { get; set; }
    public string? Verification { get; set; }
    public DateOnly? JoiningDate { get; set; }
    public string? Joining { get; set; }
}

public enum SelectionList { Documents, Compensation, Offers, Verification, Joining }

public sealed class SelectionQuery : ListQuery
{
    /// <summary>One of the filters of the list.</summary>
    public string? Show { get; set; }
}

public sealed class SelectionRowItem
{
    public int ApplicationId { get; set; }
    public string ApplicationNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string Pipeline { get; set; } = "";
    public DateTime StatusOn { get; set; }

    // Documents
    public int Needed { get; set; }
    public int Done { get; set; }
    public int ToVerify { get; set; }
    public int Missing { get; set; }
    public DateTime? LinkExpiresOn { get; set; }

    // Compensation
    public decimal? ProposedCtc { get; set; }
    public decimal? BudgetCtc { get; set; }
    public string? Salary { get; set; }
    public string? Hiring { get; set; }

    // Offers
    public string? Loi { get; set; }
    public string? Offer { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public DateOnly? JoiningDate { get; set; }

    // Verification
    public string? Verification { get; set; }
    public int ChecksDone { get; set; }
    public int Checks { get; set; }
    public int ReferencesDone { get; set; }
    public int References { get; set; }

    // Joining
    public string? Joining { get; set; }
    public bool DateConfirmed { get; set; }
    public int ItemsOpen { get; set; }
    public bool HasEmployee { get; set; }
}

/// <summary>What starts and ends together with the selection of a candidate, and the lists of selected candidates.</summary>
public sealed class AfterSelectionService(DapperRepository database, OfferService offers, NotificationService notifications, CurrentUser current)
{
    // ---------------------------------------------------------------- called when an application moves
    /// <summary>Selected, promoted, resumed or reopened. Asking for documents twice changes nothing.</summary>
    internal async Task StartAsync(NpgsqlTransaction tx, ApplicationScope scope)
    {
        await DocumentService.AskAsync(tx, scope, "Selection", current.UserId);
        if (scope.Status == ApplicationStatus.OnHold) return;
        var hr = await tx.Connection!.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.CompensationManage, scope.CompanyId, scope.DepartmentId }, tx);
        await notifications.SendAsync(tx, hr.Where(u => u != current.UserId), "Offer", "Propose the salary", $"{scope.FullName} is selected for {scope.JobTitle}.", $"/Compensation/Details/{scope.ApplicationId}");
    }

    /// <summary>On hold everything stays as it is, but nobody uploads anything meanwhile.</summary>
    internal Task HoldAsync(NpgsqlTransaction tx, ApplicationScope scope) => DocumentService.EndLinkAsync(tx, scope.ApplicationId);

    internal async Task StopAsync(NpgsqlTransaction tx, ApplicationScope scope, string reason)
    {
        await DocumentService.EndLinkAsync(tx, scope.ApplicationId);
        await SalaryService.StopAsync(tx, scope.ApplicationId);
        await HiringApprovalService.EndAsync(tx, scope.ApplicationId, [ProposalStatus.Pending, ProposalStatus.Approved], ProposalStatus.Cancelled);
        await offers.StopAsync(tx, scope, reason);
        await VerificationService.StopAsync(tx, scope.ApplicationId);
    }

    // ---------------------------------------------------------------- reading
    private const string SalarySql = "(SELECT p.status FROM salary_proposal p WHERE p.application_id = a.application_id ORDER BY p.status = 'Pending' DESC, p.status = 'Approved' DESC, p.revision_no DESC LIMIT 1)";
    private const string HiringSql = "(SELECT h.status FROM hiring_approval h WHERE h.application_id = a.application_id ORDER BY h.submission_no DESC LIMIT 1)";
    private const string LoiSql = "(SELECT o.status FROM offer_letter o WHERE o.application_id = a.application_id AND o.letter_type = 'LOI' ORDER BY o.letter_id DESC LIMIT 1)";
    private const string OfferSql = "(SELECT o.status FROM offer_letter o WHERE o.application_id = a.application_id AND o.letter_type = 'Offer' ORDER BY o.letter_id DESC LIMIT 1)";
    private const string BgvSql = "(SELECT b.status FROM background_check b WHERE b.application_id = a.application_id)";
    private const string NewestJoiningSql = "FROM joining g WHERE g.application_id = a.application_id ORDER BY g.joining_id DESC LIMIT 1)";
    // The date agreed last: in the joining, and before the offer is accepted in the approved salary.
    private const string JoiningSql = "coalesce((SELECT coalesce(g.joined_on, g.joining_date) FROM joining g WHERE g.application_id = a.application_id AND g.status IN ('Planned', 'Joined')), (SELECT p.joining_date FROM salary_proposal p WHERE p.application_id = a.application_id AND p.status = 'Approved'))";
    private const string DocumentsSql = "(SELECT count(*) FROM application_document d WHERE d.application_id = a.application_id AND ";

    /// <summary>Null before the candidate was ever selected. The caller has checked access to the application.</summary>
    internal async Task<SelectionSummary?> SummaryAsync(ApplicationScope scope, CancellationToken ct)
    {
        var s = await database.QuerySingleOrDefaultAsync<SelectionSummary>($"""
            SELECT {DocumentsSql} d.is_required AND d.status <> 'Waived')::int AS documents_needed, {DocumentsSql} d.is_required AND d.status = 'Verified')::int AS documents_done, {DocumentsSql} d.status = 'Uploaded')::int AS documents_to_verify,
                   {SalarySql} AS salary, {HiringSql} AS hiring, {LoiSql} AS loi, {OfferSql} AS offer, {BgvSql} AS verification, {JoiningSql} AS joining_date, (SELECT g.status {NewestJoiningSql} AS joining FROM application a WHERE a.application_id = @ApplicationId
            """, new { scope.ApplicationId }, ct);
        return s is null || (scope.Status != ApplicationStatus.Selected && s.DocumentsNeeded == 0 && s.Salary is null) ? null : s;
    }

    /// <summary>Filters of each list: name in the address, text, and a condition on the columns of the list.</summary>
    public static readonly IReadOnlyDictionary<SelectionList, (string Key, string Text, string Sql)[]> Filters = new Dictionary<SelectionList, (string, string, string)[]>
    {
        [SelectionList.Documents] = [("verify", "To verify", "x.to_verify > 0"), ("missing", "Documents missing", "x.missing > 0"), ("done", "Complete", "x.missing = 0 AND x.to_verify = 0")],
        [SelectionList.Compensation] =
        [
            ("propose", "Salary to propose", "coalesce(x.salary, '') NOT IN ('Pending', 'Approved')"), ("pending", "Salary waiting for approval", "x.salary = 'Pending'"),
            ("send", "Send to management", "x.salary = 'Approved' AND coalesce(x.hiring, '') NOT IN ('Pending', 'Approved')"), ("hiring", "Waiting for management", "x.hiring = 'Pending'"), ("done", "Hire approved", "x.hiring = 'Approved'")
        ],
        [SelectionList.Offers] =
        [
            ("prepare", "To prepare or release", "x.pipeline IN ('OfferPreparation', 'LoiAccepted')"), ("answer", "Waiting for an answer", "'Released' IN (x.loi, x.offer)"), ("negotiation", "Negotiation", "'Negotiation' IN (x.loi, x.offer)"),
            ("expired", "Expired", "'Expired' IN (x.loi, x.offer)"), ("joining", "Joining pending", "x.pipeline = 'JoiningPending'")
        ],
        [SelectionList.Verification] =
        [
            ("start", "Not started", "x.verification IS NULL"), ("open", "In progress", "x.verification = 'InProgress'"), ("attention", "Discrepancy found", "x.verification = 'Discrepancy'"), ("done", "Clear or accepted", "x.verification IN ('Clear', 'Exception')")
        ],
        [SelectionList.Joining] =
        [
            ("due", "To confirm now", "x.joining = 'Planned' AND x.joining_date <= @Today"), ("week", "Next 7 days", "x.joining = 'Planned' AND x.joining_date BETWEEN @Today AND @Today + 7"), ("unconfirmed", "Date not confirmed", "x.joining = 'Planned' AND NOT x.date_confirmed"),
            ("documents", "Documents missing", "x.joining = 'Planned' AND x.missing > 0"), ("joined", "Joined", "x.joining = 'Joined'"), ("employee", "Joined, no employee record", "x.joining = 'Joined' AND NOT x.has_employee"), ("noshow", "Did not join", "x.joining = 'NoShow'")
        ]
    };

    private static string Columns(SelectionList list) => list switch
    {
        SelectionList.Documents => $"""
            {DocumentsSql} d.is_required AND d.status <> 'Waived')::int AS needed, {DocumentsSql} d.is_required AND d.status = 'Verified')::int AS done, {DocumentsSql} d.status = 'Uploaded')::int AS to_verify,
            {DocumentsSql} d.is_required AND d.status IN ('Requested', 'Rejected'))::int AS missing, (SELECT l.expires_on FROM upload_link l WHERE l.application_id = a.application_id AND l.revoked_on IS NULL) AS link_expires_on
            """,
        SelectionList.Compensation => $"r.budget_ctc, (SELECT p.proposed_ctc FROM salary_proposal p WHERE p.application_id = a.application_id ORDER BY p.status = 'Pending' DESC, p.status = 'Approved' DESC, p.revision_no DESC LIMIT 1) AS proposed_ctc, {SalarySql} AS salary, {HiringSql} AS hiring, {JoiningSql} AS joining_date",
        SelectionList.Offers => $"{LoiSql} AS loi, {OfferSql} AS offer, {JoiningSql} AS joining_date, (SELECT v.valid_until FROM offer_letter o JOIN offer_letter_version v USING (letter_id, version_no) WHERE o.application_id = a.application_id AND o.status = 'Released' LIMIT 1) AS valid_until",
        SelectionList.Joining => $"""
            (SELECT g.status {NewestJoiningSql} AS joining, (SELECT coalesce(g.joined_on, g.joining_date) {NewestJoiningSql} AS joining_date, (SELECT g.date_confirmed_on IS NOT NULL {NewestJoiningSql} AS date_confirmed, (SELECT g.employee_id IS NOT NULL {NewestJoiningSql} AS has_employee,
            {DocumentsSql} d.is_required AND d.status NOT IN ('Verified', 'Waived'))::int AS missing, (SELECT count(*) FROM joining_item i WHERE i.done_on IS NULL AND i.joining_id = (SELECT g.joining_id {NewestJoiningSql})::int AS items_open
            """,
        _ => $"""
            {BgvSql} AS verification, (SELECT count(*) FROM background_check b JOIN background_check_item i USING (background_check_id) WHERE b.application_id = a.application_id)::int AS checks,
            (SELECT count(*) FROM background_check b JOIN background_check_item i USING (background_check_id) WHERE b.application_id = a.application_id AND i.status IN ('Clear', 'Discrepancy', 'NotPossible'))::int AS checks_done,
            (SELECT count(*) FROM reference_check c WHERE c.application_id = a.application_id)::int AS "references", (SELECT count(*) FROM reference_check c WHERE c.application_id = a.application_id AND c.status <> 'Pending')::int AS references_done
            """
    };

    private static string[] PermissionsOf(SelectionList list) => list switch
    {
        SelectionList.Documents => [Permissions.DocumentsView, Permissions.DocumentsManage, Permissions.DocumentsVerify], SelectionList.Compensation => [Permissions.CompensationView, Permissions.CompensationManage],
        SelectionList.Offers => [Permissions.OffersView, Permissions.OffersManage], SelectionList.Joining => [Permissions.JoiningView, Permissions.JoiningManage], _ => [Permissions.BgvView, Permissions.BgvManage, Permissions.BgvException]
    };

    /// <summary>Who belongs in the list. Documents and verification stay on it after the first day until they are complete.</summary>
    private static string Members(SelectionList list) => list switch
    {
        SelectionList.Documents => "(a.status = 'Selected' OR (a.status = 'Joined' AND EXISTS (SELECT 1 FROM application_document d WHERE d.application_id = a.application_id AND (d.status = 'Uploaded' OR (d.is_required AND d.status NOT IN ('Verified', 'Waived'))))))",
        SelectionList.Verification => "(a.status = 'Selected' OR (a.status = 'Joined' AND EXISTS (SELECT 1 FROM background_check b WHERE b.application_id = a.application_id AND b.status IN ('InProgress', 'Discrepancy'))))",
        SelectionList.Joining => "EXISTS (SELECT 1 FROM joining g WHERE g.application_id = a.application_id)",
        _ => "a.status = 'Selected'"
    };

    /// <summary>A recruiter has the documents and the joinings of the jobs assigned to them.</summary>
    private bool IsRecruiter(SelectionList list) => list is SelectionList.Documents or SelectionList.Joining && current.Can(Permissions.JobsRecruit);
    public bool CanList(SelectionList list) => PermissionsOf(list).Any(current.Can) || IsRecruiter(list);

    /// <summary>How many a filter shows, for a dashboard.</summary>
    public Task<int> CountAsync(SelectionList list, string show, CancellationToken ct = default)
    {
        var (from, args) = Source(list, new SelectionQuery { Show = show });
        return database.QuerySingleOrDefaultAsync<int>("SELECT count(*)::int " + from, args, ct);
    }

    /// <summary>One page of a list, in the selected company and the departments of the reader.</summary>
    public async Task<PageResult<SelectionRowItem>> ListAsync(SelectionList list, SelectionQuery query, CancellationToken ct = default)
    {
        var (from, args) = Source(list, query);
        var order = list != SelectionList.Joining ? "x.status_on DESC" : query.Show is "joined" or "employee" or "noshow" ? "x.joining_date DESC" : "x.joining_date";
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        return PageResult<SelectionRowItem>.Create(await database.QueryAsync<SelectionRowItem>($"SELECT x.* {from} ORDER BY {order}, x.application_id DESC LIMIT @Limit OFFSET @Offset", args, ct), total, query);
    }

    private (string From, object Args) Source(SelectionList list, SelectionQuery query)
    {
        var companyId = current.CompanyId;
        if (!CanList(list)) throw new ForbiddenException();
        // Null means every department. Holding two of the permissions for different departments adds up.
        var scopes = PermissionsOf(list).Where(current.Can).Select(p => current.Access.DepartmentScope(p, companyId)).ToList();
        var args = new
        {
            companyId, current.UserId, All = scopes.Any(s => s is null), Departments = scopes.SelectMany(s => s ?? []).Distinct().ToArray(), IsRecruiter = IsRecruiter(list), Shared.Time.IndianTimeZone.Today, query.Pattern, query.Limit, query.Offset
        };
        var filter = Filters[list].FirstOrDefault(f => f.Key == query.Show).Sql ?? (list == SelectionList.Joining ? "x.joining = 'Planned'" : "true");
        var from = $"""
            FROM (SELECT a.application_id, a.application_no, c.full_name, j.job_title, d.department_name, a.status_on, {ApplicationStatus.PipelineSql} AS pipeline, {Columns(list)}
                  FROM application a JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) JOIN department_master d ON d.department_id = r.department_id
                  WHERE a.company_id = @companyId AND {Members(list)} AND (@All OR r.department_id = ANY(@Departments) OR (@IsRecruiter AND EXISTS (SELECT 1 FROM job_recruiter x WHERE x.job_id = a.job_id AND x.user_id = @UserId)))
                    AND (@Pattern::text IS NULL OR concat_ws(' ', a.application_no, c.full_name, j.job_title, j.job_no) ILIKE @Pattern)) x WHERE {filter}
            """;
        return (from, args);
    }
}
