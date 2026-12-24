using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.Notifications;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Joining;

/// <summary>
/// From the accepted offer letter to the first working day. HR confirms every joining by hand. The position is filled,
/// the application ends and the requisition is brought up to date in one transaction, so the counts can never disagree.
/// </summary>
public sealed class JoiningService(DapperRepository database, ApplicationAccess access, ApplicationFlowService flow, VacancyService vacancies, AuditService audit, NotificationService notifications, CurrentUser current)
{
    public const string Entity = "Joining";
    private const string OpenDocumentsSql = "FROM application_document x JOIN document_type_master t USING (document_type_id) WHERE x.application_id = @id AND x.is_required AND x.status NOT IN ('Verified', 'Waived')";

    // ---------------------------------------------------------------- called by the offer
    /// <summary>The candidate accepted the offer letter.</summary>
    internal static async Task StartAsync(NpgsqlTransaction tx, ApplicationScope scope, int letterId, DateOnly date, int userId)
    {
        var db = tx.Connection!;
        var id = await db.QuerySingleAsync<int>("""
            INSERT INTO joining (company_id, application_id, letter_id, offered_date, joining_date, date_confirmed_on, created_by_user_id)
            VALUES (@CompanyId, @ApplicationId, @letterId, @date, @date, now(), @userId) RETURNING joining_id
            """, new { scope.CompanyId, scope.ApplicationId, letterId, date, userId }, tx);
        await db.ExecuteAsync("""
            INSERT INTO joining_item (joining_id, line_no, item_name, responsible)
            SELECT @id, row_number() OVER (ORDER BY joining_task_id), joining_task_name, responsible FROM joining_task_master WHERE is_active AND (company_id IS NULL OR company_id = @CompanyId)
            """, new { id, scope.CompanyId }, tx);
    }

    /// <summary>The offer letter ended before the candidate joined. A no-show has already ended by itself.</summary>
    internal static Task EndAsync(NpgsqlTransaction tx, int applicationId, string reason, int userId) => tx.Connection!.ExecuteAsync("""
        UPDATE joining SET status = 'Cancelled', ended_reason = @reason, updated_on = now(), updated_by_user_id = @userId, row_version = row_version + 1 WHERE application_id = @applicationId AND status = 'Planned'
        """, new { applicationId, reason, userId }, tx);

    // ---------------------------------------------------------------- reading
    public async Task<JoiningPage> PageAsync(int id, CancellationToken ct = default)
    {
        var scope = await access.ReachAsync(id, ct);
        if (!scope.CanSeeJoining) throw new RecordNotFoundException();
        var rows = await database.QueryAsync<JoiningRow>("""
            SELECT g.*, e.employee_name || ' (' || e.employee_code || ')' AS employee_label, u.full_name AS handed_over_by_name
            FROM joining g LEFT JOIN employee_master e USING (employee_id) LEFT JOIN user_master u ON u.user_id = g.handed_over_by_user_id WHERE g.application_id = @id ORDER BY g.joining_id DESC
            """, new { id }, ct);
        if (rows.Count == 0) throw new RecordNotFoundException();
        var newest = rows[0];
        return new JoiningPage
        {
            Scope = scope, Joining = newest, Earlier = rows[1..],
            Position = (await database.QuerySingleOrDefaultAsync<JoiningPosition>("""
                SELECT s.designation_name, d.department_name, y.grade_code, l.location_name, t.employment_type_name, w.employee_name AS manager_name, r.requisition_no
                FROM requisition r JOIN designation_master s USING (designation_id) JOIN department_master d ON d.department_id = r.department_id JOIN employee_master w ON w.employee_id = coalesce(r.position_manager_id, r.requester_employee_id)
                LEFT JOIN grade_master y ON y.grade_id = r.grade_id LEFT JOIN location_master l ON l.location_id = r.location_id LEFT JOIN employment_type_master t ON t.employment_type_id = r.employment_type_id
                WHERE r.requisition_id = @RequisitionId
                """, new { scope.RequisitionId }, ct))!,
            Items = await database.QueryAsync<JoiningItemRow>("SELECT i.*, u.full_name AS done_by_name FROM joining_item i LEFT JOIN user_master u ON u.user_id = i.done_by_user_id WHERE i.joining_id = @JoiningId ORDER BY i.line_no", new { newest.JoiningId }, ct),
            Deferrals = await database.QueryAsync<DeferralRow>("SELECT f.*, u.full_name AS created_by_name FROM joining_deferral f JOIN user_master u ON u.user_id = f.created_by_user_id WHERE f.joining_id = @JoiningId ORDER BY f.deferral_id DESC", new { newest.JoiningId }, ct),
            OpenDocuments = await database.QueryAsync<OpenDocument>($"SELECT t.document_type_name AS type_name, x.status {OpenDocumentsSql} ORDER BY x.application_document_id", new { id }, ct),
            Activity = (await CandidateTimeline.ForApplicationAsync(database, id, ct)).Where(e => e.EventType == CandidateTimeline.Joining).ToList()
        };
    }

    /// <summary>Joinings of the days, for the calendar. Whoever may open the application sees them.</summary>
    public Task<List<JoiningEntry>> CalendarAsync(DateOnly from, DateOnly to, CancellationToken ct = default) => database.QueryAsync<JoiningEntry>($"""
        SELECT g.application_id, c.full_name, s.designation_name, g.status, coalesce(g.joined_on, g.joining_date) AS day,
               (@CanSee AND (@JoiningScope::int[] IS NULL OR r.department_id = ANY(@JoiningScope))) OR (@CanRecruit AND EXISTS (SELECT 1 FROM job_recruiter jr WHERE jr.job_id = a.job_id AND jr.user_id = @UserId)) AS can_open
        FROM joining g JOIN application a USING (application_id) JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN requisition r USING (requisition_id)
        JOIN department_master d ON d.department_id = r.department_id JOIN designation_master s ON s.designation_id = r.designation_id
        WHERE g.company_id = @CompanyId AND g.status IN ('Planned', 'Joined') AND coalesce(g.joined_on, g.joining_date) BETWEEN @from AND @to
          AND ({ApplicationAccess.ListSql} OR (@CanSee AND (@JoiningScope::int[] IS NULL OR r.department_id = ANY(@JoiningScope))))
        ORDER BY day, c.full_name LIMIT 500
        """, ApplicationAccess.ListArgs(current, new { from, to, CanSee = current.Can(Permissions.JoiningView), JoiningScope = current.Access.DepartmentScope(Permissions.JoiningView, current.CompanyId) }), ct);

    public async Task<List<SelectOption>> NoShowReasonsAsync(int id, CancellationToken ct = default) =>
        await flow.ReasonsAsync((await PageAsync(id, ct)).Scope, ApplicationStatus.Withdrawn, ct);

    // ---------------------------------------------------------------- before the first day
    private Task ActAsync(int id, int joiningId, int? rowVersion, Func<NpgsqlTransaction, ApplicationScope, JoiningRow, Task> act) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var scope = await access.ReachAsync(tx, id);
        if (!scope.CanSeeJoining) throw new RecordNotFoundException();
        if (!scope.CanManageJoining) throw new ForbiddenException();
        var row = await tx.Connection!.QuerySingleOrDefaultAsync<JoiningRow>("SELECT * FROM joining WHERE joining_id = @joiningId AND application_id = @id FOR UPDATE", new { joiningId, id }, tx) ?? throw new RecordNotFoundException();
        if (rowVersion is not null && row.RowVersion != rowVersion) throw new StaleRecordException();
        await act(tx, scope, row);
        return true;
    }));

    /// <summary>ActAsync for a joining that is still ahead.</summary>
    private Task PlanAsync(int id, int joiningId, int? rowVersion, Func<NpgsqlTransaction, ApplicationScope, JoiningRow, Task> act) => ActAsync(id, joiningId, rowVersion, (tx, scope, row) =>
    {
        if (row.Status != JoiningStatus.Planned) throw new BusinessRuleException($"This joining has already ended: {JoiningStatus.Display[row.Status].Text.ToLowerInvariant()}.");
        ApplicationAccess.DemandSelected(scope);
        return act(tx, scope, row);
    });

    private async Task RecordAsync(NpgsqlTransaction tx, ApplicationScope scope, JoiningRow row, string action, string title, string? detail, AuditChanges changes)
    {
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Joining, title, detail);
        await audit.WriteAsync(tx, action, Entity, row.JoiningId, scope.Title, scope.CompanyId, changes);
    }

    private async Task TellAsync(NpgsqlTransaction tx, ApplicationScope scope, string title, string message)
    {
        var people = await ApplicationAccess.RecruitersAsync(tx, scope);
        people.AddRange(await ApplicationAccess.HiringManagersAsync(tx, scope));
        await notifications.SendAsync(tx, people.Distinct().Where(u => u != current.UserId), Entity, title, message, scope.Url);
    }

    /// <summary>The candidate said again that the date holds.</summary>
    public Task ConfirmDateAsync(int id, int joiningId, int rowVersion) => PlanAsync(id, joiningId, rowVersion, async (tx, scope, row) =>
    {
        if (row.DateConfirmedOn is not null) throw new BusinessRuleException("The date is already confirmed.");
        await tx.Connection!.ExecuteAsync("UPDATE joining SET date_confirmed_on = now(), updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE joining_id = @JoiningId", new { row.JoiningId, current.UserId }, tx);
        await RecordAsync(tx, scope, row, AuditActions.Updated, $"Joining date confirmed: {row.JoiningDate:dd MMM yyyy}", null, new AuditChanges().Add("Date confirmed", null, row.JoiningDate));
    });

    public Task DeferAsync(int id, DeferForm form)
    {
        if (form.AskedBy is not ("Candidate" or "Company")) throw new BusinessRuleException("Choose who asked.", nameof(form.AskedBy));
        var reason = TextRules.Clean(form.Reason) ?? throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
        return PlanAsync(id, form.JoiningId, form.RowVersion, async (tx, scope, row) =>
        {
            if (form.NewDate is not { } date || date < IndianTimeZone.Today) throw new BusinessRuleException("The new date cannot be in the past.", nameof(form.NewDate));
            if (date == row.JoiningDate) throw new BusinessRuleException("This is the date already agreed.", nameof(form.NewDate));
            // What the candidate asked for they agree with. What we ask for, they still have to confirm.
            await tx.Connection!.ExecuteAsync("""
                INSERT INTO joining_deferral (joining_id, old_date, new_date, asked_by, reason, created_by_user_id) VALUES (@JoiningId, @JoiningDate, @date, @AskedBy, @reason, @UserId);
                UPDATE joining SET joining_date = @date, date_confirmed_on = CASE WHEN @AskedBy = 'Candidate' THEN now() END, last_reminded_on = NULL, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE joining_id = @JoiningId
                """, new { row.JoiningId, row.JoiningDate, date, form.AskedBy, reason, current.UserId }, tx);
            await RecordAsync(tx, scope, row, AuditActions.Updated, $"Joining moved to {date:dd MMM yyyy}", $"Asked for by the {form.AskedBy.ToLowerInvariant()}. {reason}", new AuditChanges().Add("Joining date", row.JoiningDate, date).Add("Reason", null, reason));
            await TellAsync(tx, scope, "Joining date moved", $"{scope.FullName} for {scope.JobTitle} joins on {date:dd MMM yyyy} instead of {row.JoiningDate:dd MMM yyyy}.");
        });
    }

    public Task SetItemAsync(int id, int joiningId, int lineNo, bool done) => PlanOrJoinedAsync(id, joiningId, async (tx, scope, row) =>
    {
        var name = await tx.Connection!.QuerySingleOrDefaultAsync<string?>("""
            UPDATE joining_item SET done_on = CASE WHEN @done THEN now() END, done_by_user_id = CASE WHEN @done THEN @UserId END WHERE joining_id = @JoiningId AND line_no = @lineNo AND (done_on IS NULL) = @done RETURNING item_name
            """, new { row.JoiningId, lineNo, done, current.UserId }, tx);
        if (name is null) return; // Somebody else was faster, and the result is the same.
        await RecordAsync(tx, scope, row, AuditActions.Updated, $"Checklist: {name}{(done ? "" : " opened again")}", null, new AuditChanges().Add(name, !done, done));
    });

    public Task AddNoteAsync(int id, int joiningId, string? note)
    {
        var text = TextRules.Multiline(note) ?? throw new BusinessRuleException("Write the note.", "Note");
        if (text.Length > 1000) throw new BusinessRuleException("Use at most 1,000 characters.", "Note");
        return ActAsync(id, joiningId, null, (tx, scope, _) => CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Joining, "Joining note", text));
    }

    /// <summary>The checklist can be finished after the first day too.</summary>
    private Task PlanOrJoinedAsync(int id, int joiningId, Func<NpgsqlTransaction, ApplicationScope, JoiningRow, Task> act) => ActAsync(id, joiningId, null, (tx, scope, row) =>
        row.Status is JoiningStatus.Planned or JoiningStatus.Joined ? act(tx, scope, row) : throw new BusinessRuleException("This joining has ended."));

    // ---------------------------------------------------------------- the first day
    /// <summary>
    /// The person came to work. The application and the joining are locked first and then the requisition, in the same order as everywhere
    /// else, so a second click finds the joining completed and a position can never be filled twice.
    /// </summary>
    public Task ConfirmAsync(int id, ConfirmJoiningForm form) => PlanAsync(id, form.JoiningId, form.RowVersion, async (tx, scope, row) =>
    {
        var db = tx.Connection!;
        var accepted = await db.QuerySingleAsync<DateOnly>("SELECT max(v.responded_on) FROM joining g JOIN offer_letter_version v USING (letter_id) WHERE g.joining_id = @JoiningId AND v.response = 'Accepted'", new { row.JoiningId }, tx);
        if (form.JoinedOn is not { } joinedOn || joinedOn > IndianTimeZone.Today || joinedOn < accepted) throw new BusinessRuleException($"Enter a day from {accepted:dd MMM yyyy}, when the offer was accepted, to today.", nameof(form.JoinedOn));

        string? reason = null;
        var open = (await db.QueryAsync<string>($"SELECT t.document_type_name {OpenDocumentsSql} ORDER BY x.application_document_id", new { id }, tx)).AsList();
        if (open.Count > 0)
        {
            var missing = $"Not verified yet: {string.Join(", ", open)}.";
            if (!scope.CanOverrideJoining) throw new BusinessRuleException($"{missing} Complete the documents first. The HR Head can confirm the joining without them.");
            if (!form.Override) throw new BusinessRuleException($"{missing} Tick the box to confirm the joining without them.", nameof(form.Override));
            reason = TextRules.Clean(form.OverrideReason) ?? throw new BusinessRuleException("Enter why the person may join without them.", nameof(form.OverrideReason));
        }
        if (scope.VacancyId is not { } vacancyId) throw new BusinessRuleException("No vacancy is reserved for this candidate.");

        await db.ExecuteAsync("""
            UPDATE joining SET status = 'Joined', joined_on = @joinedOn, override_reason = @reason, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE joining_id = @JoiningId
            """, new { row.JoiningId, joinedOn, reason, current.UserId }, tx);
        await vacancies.FillAsync(tx, vacancyId);
        await flow.JoinAsync(tx, scope, TextRules.Multiline(form.Note));
        if (reason is not null)
            await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Override, "Joined without all documents", $"Not verified: {string.Join(", ", open)}. Reason: {reason}");
        await audit.WriteAsync(tx, "Joined", Entity, row.JoiningId, scope.Title, scope.CompanyId, new AuditChanges().Add("Joined on", null, joinedOn).Add("Confirmed without documents", null, reason));
        await TellAsync(tx, scope, "Candidate joined", $"{scope.FullName} joined as {scope.JobTitle} on {joinedOn:dd MMM yyyy}.");
    });

    /// <summary>The day passed and the person did not come. The position is free again and the application ends.</summary>
    public Task NoShowAsync(int id, NoShowForm form)
    {
        var note = TextRules.Clean(form.Note) ?? throw new BusinessRuleException("Write what happened.", nameof(form.Note));
        return PlanAsync(id, form.JoiningId, form.RowVersion, async (tx, scope, row) =>
        {
            if (row.JoiningDate > IndianTimeZone.Today) throw new BusinessRuleException($"The joining date is {row.JoiningDate:dd MMM yyyy}. If the candidate has already declined, withdraw the application instead.");
            await tx.Connection!.ExecuteAsync("UPDATE joining SET status = 'NoShow', ended_reason = @note, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE joining_id = @JoiningId", new { row.JoiningId, note, current.UserId }, tx);
            await flow.NotJoinedAsync(tx, scope, form.ReasonId, note);
            await audit.WriteAsync(tx, "Did not join", Entity, row.JoiningId, scope.Title, scope.CompanyId, new AuditChanges().Add("Expected on", null, row.JoiningDate));
            await TellAsync(tx, scope, "Candidate did not join", $"{scope.FullName} did not join as {scope.JobTitle}. The vacancy is open again.");
        });
    }

    // ---------------------------------------------------------------- afterwards: employee record and HRMS
    /// <summary>An employee form filled from the requisition and the candidate. HR adds the code HRMS gives.</summary>
    public async Task<EmployeeForm> EmployeeFormAsync(int joiningId, CancellationToken ct = default)
    {
        var companyId = current.CompanyId;
        current.Demand(Permissions.EmployeesManage, companyId);
        var form = await database.QuerySingleOrDefaultAsync<EmployeeForm>("""
            SELECT g.joining_id, c.full_name AS name, c.mobile, g.joined_on AS date_of_joining, true AS is_active, r.department_id, r.designation_id, r.grade_id, r.location_id, r.employment_type_id, r.business_unit_id, r.cost_centre_id,
                   w.employee_id AS reporting_manager_id, w.employee_name || ' (' || w.employee_code || ')' AS reporting_manager_label
            FROM joining g JOIN application a USING (application_id) JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN requisition r USING (requisition_id)
            JOIN employee_master w ON w.employee_id = coalesce(r.position_manager_id, r.requester_employee_id)
            WHERE g.joining_id = @joiningId AND g.company_id = @companyId AND g.status = 'Joined' AND g.employee_id IS NULL
            """, new { joiningId, companyId }, ct) ?? throw new RecordNotFoundException();
        current.DemandDepartment(Permissions.JoiningView, companyId, form.DepartmentId!.Value);
        current.DemandDepartment(Permissions.EmployeesManage, companyId, form.DepartmentId!.Value);
        return form;
    }

    private const string HandoverSql = """
        FROM hrms_new_joiner n WHERE n.company_id = @CompanyId AND (@Scope::int[] IS NULL OR n.department_id = ANY(@Scope)) AND (n.handed_over_on IS NOT NULL) = @Done
          AND (@Pattern::text IS NULL OR concat_ws(' ', n.full_name, n.application_no, n.employee_code, n.designation_name) ILIKE @Pattern)
        """;

    private object HandoverArgs(HandoverQuery query)
    {
        current.Demand(Permissions.JoiningManage, current.CompanyId);
        return new { current.CompanyId, Scope = current.Access.DepartmentScope(Permissions.JoiningManage, current.CompanyId), Done = query.Show == "done", query.Pattern, query.Limit, query.Offset };
    }

    /// <summary>People who joined and still have to be entered in HRMS, or were entered already.</summary>
    public async Task<PageResult<NewJoinerRow>> HandoverAsync(HandoverQuery query, CancellationToken ct = default)
    {
        var args = HandoverArgs(query);
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + HandoverSql, args, ct);
        return PageResult<NewJoinerRow>.Create(await database.QueryAsync<NewJoinerRow>($"SELECT n.* {HandoverSql} ORDER BY n.joined_on DESC, n.joining_id DESC LIMIT @Limit OFFSET @Offset", args, ct), total, query);
    }

    /// <summary>All of them for a file. It contains contact data, so taking it out is recorded.</summary>
    public async Task<List<NewJoinerRow>> HandoverFileAsync(HandoverQuery query)
    {
        var rows = await database.QueryAsync<NewJoinerRow>($"SELECT n.* {HandoverSql} ORDER BY n.joined_on, n.joining_id LIMIT 5000", HandoverArgs(query));
        await database.InTransactionAsync(tx => audit.WriteAsync(tx, "Exported", Entity, null, "New joiners for HRMS", current.CompanyId, new AuditChanges().Add("Rows", null, rows.Count)));
        return rows;
    }

    public Task MarkHandedOverAsync(int joiningId) => database.InTransactionAsync(async tx =>
    {
        var companyId = current.CompanyId;
        current.Demand(Permissions.JoiningManage, companyId);
        var row = await tx.Connection!.QuerySingleOrDefaultAsync<(int DepartmentId, int ApplicationId, string Title, int? EmployeeId, DateTime? HandedOverOn)?>("""
            SELECT r.department_id, a.application_id, a.application_no || ' · ' || c.full_name, g.employee_id, g.handed_over_on
            FROM joining g JOIN application a USING (application_id) JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN requisition r USING (requisition_id)
            WHERE g.joining_id = @joiningId AND g.company_id = @companyId AND g.status = 'Joined' FOR UPDATE OF g
            """, new { joiningId, companyId }, tx) ?? throw new RecordNotFoundException();
        if (current.Access.DepartmentScope(Permissions.JoiningManage, companyId) is { } scope && !scope.Contains(row.DepartmentId)) throw new RecordNotFoundException();
        if (row.HandedOverOn is not null) return;
        // The employee code is the only thing both systems share.
        if (row.EmployeeId is null) throw new BusinessRuleException("Create the employee record first. Its code connects RMS and HRMS.");
        await tx.Connection!.ExecuteAsync("UPDATE joining SET handed_over_on = now(), handed_over_by_user_id = @UserId, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE joining_id = @joiningId", new { joiningId, current.UserId }, tx);
        await audit.WriteAsync(tx, "Handed over", Entity, joiningId, row.Title, companyId);
    });
}
