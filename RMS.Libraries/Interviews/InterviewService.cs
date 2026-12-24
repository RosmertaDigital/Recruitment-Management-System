using System.Text;
using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Interviews;

/// <summary>Scheduling, the calendar and feedback. Recruiters schedule; only a panel member gives feedback.</summary>
public sealed class InterviewService(DapperRepository database, ApplicationAccess access, CandidateService candidates, AuditService audit, NotificationService notifications, CurrentUser current)
{
    private const string Entity = "Interview";

    private const string PanelUsersSql = "SELECT u.user_id FROM interview_panel p JOIN interviewer w USING (interviewer_id) JOIN user_master u USING (employee_id) WHERE p.interview_id = @InterviewId";

    // ---------------------------------------------------------------- scheduling
    public async Task<(ApplicationScope Scope, ScheduleForm Form, RoundRow Round)> GetScheduleAsync(int applicationId, int? roundId, int interviewId, CancellationToken ct = default)
    {
        var scope = await access.FindAsync(applicationId, ct);
        DemandSchedule(scope);
        var rounds = (await InterviewReader.RoundsAsync(database, [applicationId], null, ct))[applicationId].ToList();
        if (interviewId != 0)
        {
            var round = rounds.FirstOrDefault(r => r.Live?.InterviewId == interviewId) ?? throw new RecordNotFoundException();
            var i = round.Live!;
            if (i.Status != "Scheduled") throw new BusinessRuleException("Only a scheduled interview can be changed.");
            return (scope, new ScheduleForm
            {
                ApplicationId = applicationId, InterviewId = interviewId, RowVersion = i.RowVersion, RoundId = round.RoundId, Date = DateOnly.FromDateTime(i.LocalStart), StartTime = TimeOnly.FromDateTime(i.LocalStart),
                DurationMinutes = (int)(i.EndsAt - i.StartsAt).TotalMinutes, Mode = i.Mode, Place = i.Place, Instructions = i.Instructions,
                InterviewerIds = [.. i.Panel.Select(p => p.InterviewerId)], OptionalIds = [.. i.Panel.Where(p => !p.IsMandatory).Select(p => p.InterviewerId)]
            }, round);
        }
        // Without a choice, the first round that still needs an interview.
        var next = (roundId is { } id ? rounds.FirstOrDefault(r => r.RoundId == id) ?? throw new RecordNotFoundException() : rounds.FirstOrDefault(r => r.Live is null))
            ?? throw new BusinessRuleException("Every round already has an interview. Add another round first.");
        if (next.Live is not null) throw new BusinessRuleException("This round already has an interview.");
        return (scope, new ScheduleForm { ApplicationId = applicationId, RoundId = next.RoundId, DurationMinutes = next.DurationMinutes, Mode = "Online" }, next);
    }

    private static void DemandSchedule(ApplicationScope scope)
    {
        ApplicationAccess.DemandWork(scope);
        if (!ApplicationRules.Can(scope.Status, ApplicationAction.Schedule)) throw new BusinessRuleException("Interviews can only be arranged while the application is in the interview stage.");
        if (scope.JobStatus != "Open") throw new BusinessRuleException("The job is not open. Open it again before arranging interviews.");
    }

    /// <summary>Interviewers of the company who take this kind of round. Without a login they could not give feedback, so they are shown but cannot be chosen.</summary>
    public Task<List<InterviewerOption>> InterviewersAsync(ApplicationScope scope, string roundType, CancellationToken ct = default) => database.QueryAsync<InterviewerOption>($"""
        SELECT w.interviewer_id, w.employee_id, w.takes_technical, w.takes_managerial, w.takes_hr, e.employee_name, g.designation_name, {HasLoginSql} AS has_login
        FROM interviewer w JOIN employee_master e USING (employee_id) JOIN designation_master g USING (designation_id)
        WHERE w.company_id = @CompanyId AND w.is_active AND e.is_active AND {TakesSql} ORDER BY e.employee_name
        """, new { scope.CompanyId, roundType }, ct);

    private const string HasLoginSql = "EXISTS (SELECT 1 FROM user_master u WHERE u.employee_id = w.employee_id AND u.is_active)";
    private const string TakesSql = "CASE @roundType WHEN 'Technical' THEN w.takes_technical WHEN 'Managerial' THEN w.takes_managerial ELSE w.takes_hr END";

    /// <summary>When the interviewers of a company are taken on one day. Shows no candidate, only that the time is gone.</summary>
    public async Task<List<BusyTime>> BusyAsync(int applicationId, DateOnly day, CancellationToken ct = default)
    {
        var scope = await access.FindAsync(applicationId, ct);
        ApplicationAccess.DemandWork(scope);
        return await database.QueryAsync<BusyTime>("""
            SELECT x.interviewer_id, e.employee_name, x.starts_at, x.ends_at, x.reason FROM (
                SELECT p.interviewer_id, i.starts_at, i.ends_at, 'Interview' AS reason FROM interview i JOIN interview_panel p USING (interview_id) WHERE i.status = 'Scheduled'
                UNION ALL SELECT interviewer_id, starts_at, ends_at, 'Not available' FROM interviewer_unavailable) x
            JOIN interviewer w USING (interviewer_id) JOIN employee_master e USING (employee_id)
            WHERE w.company_id = @CompanyId AND w.is_active AND x.starts_at < @Until AND x.ends_at > @From ORDER BY e.employee_name, x.starts_at
            """, new { scope.CompanyId, From = IndianTimeZone.ToUtc(day), Until = IndianTimeZone.ToUtc(day.AddDays(1)) }, ct);
    }

    /// <summary>Arranges an interview, or changes one that has not produced feedback yet.</summary>
    public Task<int> ScheduleAsync(ScheduleForm form) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var db = tx.Connection!;
        var scope = await access.LockAsync(tx, form.ApplicationId);
        DemandSchedule(scope);
        if (!await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM candidate_consent WHERE candidate_id = @CandidateId AND company_id = @CompanyId AND withdrawn_on IS NULL)", new { scope.CandidateId, scope.CompanyId }, tx))
            throw new BusinessRuleException("The candidate's consent is missing or was withdrawn. Record it on the candidate's page first.");
        var round = await db.QuerySingleOrDefaultAsync<(string Name, string Type)?>("SELECT round_name, round_type FROM application_round WHERE round_id = @RoundId AND application_id = @ApplicationId", new { form.RoundId, form.ApplicationId }, tx) ?? throw new RecordNotFoundException();

        if (form.Date < IndianTimeZone.Today) throw new BusinessRuleException("Choose today or a later date.", nameof(form.Date));
        var starts = IndianTimeZone.ToUtc(form.Date!.Value, form.StartTime!.Value);
        var ends = starts.AddMinutes(form.DurationMinutes!.Value);
        var panel = form.InterviewerIds.Distinct().Order().ToArray();
        await CheckPanelAsync(tx, scope, round.Type, panel, starts, ends, form.InterviewId);

        InterviewRow? old = null;
        if (form.InterviewId != 0)
        {
            old = await db.QuerySingleOrDefaultAsync<InterviewRow>("SELECT * FROM interview WHERE interview_id = @InterviewId AND application_id = @ApplicationId AND round_id = @RoundId FOR UPDATE", new { form.InterviewId, form.ApplicationId, form.RoundId }, tx) ?? throw new RecordNotFoundException();
            if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
            if (old.Status != "Scheduled") throw new BusinessRuleException("Only a scheduled interview can be changed.");
            if (await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM interview_feedback WHERE interview_id = @InterviewId)", new { form.InterviewId }, tx)) throw new BusinessRuleException("Feedback was already given, so this interview cannot be changed.");
        }
        var moved = old is not null && old.StartsAt != starts;
        var reason = TextRules.Clean(form.Reason);
        if (moved && reason is null) throw new BusinessRuleException("Enter why the time changes.", nameof(form.Reason));

        var args = new { form.InterviewId, scope.CompanyId, form.ApplicationId, form.RoundId, starts, ends, form.Mode, Place = TextRules.Clean(form.Place), Instructions = TextRules.Multiline(form.Instructions), current.UserId, Panel = panel, Optional = form.OptionalIds };
        var before = old is null ? [] : (await db.QueryAsync<int>(PanelUsersSql, new { form.InterviewId }, tx)).AsList();
        var id = old is null
            ? await db.QuerySingleAsync<int>("""
                INSERT INTO interview (company_id, application_id, round_id, starts_at, ends_at, mode, place, instructions, created_by_user_id)
                VALUES (@CompanyId, @ApplicationId, @RoundId, @starts, @ends, @Mode, @Place, @Instructions, @UserId) RETURNING interview_id
                """, args, tx)
            : await db.QuerySingleAsync<int>("""
                UPDATE interview SET starts_at = @starts, ends_at = @ends, mode = @Mode, place = @Place, instructions = @Instructions, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                WHERE interview_id = @InterviewId RETURNING interview_id
                """, args, tx);
        await db.ExecuteAsync("""
            DELETE FROM interview_panel WHERE interview_id = @id AND interviewer_id <> ALL(@Panel);
            INSERT INTO interview_panel (company_id, interview_id, interviewer_id, is_mandatory) SELECT @CompanyId, @id, p, p <> ALL(@Optional) FROM unnest(@Panel) p
            ON CONFLICT (interview_id, interviewer_id) DO UPDATE SET is_mandatory = excluded.is_mandatory, last_reminded_on = NULL;
            """, new { id, args.CompanyId, args.Panel, args.Optional }, tx);
        if (moved) await db.ExecuteAsync("INSERT INTO interview_change (interview_id, change_type, old_starts_at, new_starts_at, reason, created_by_user_id) VALUES (@id, 'Rescheduled', @Old, @starts, @reason, @UserId)", new { id, Old = old!.StartsAt, starts, reason, current.UserId }, tx);

        var when = IndianTimeZone.Format(starts);
        var title = old is null ? $"{round.Name} scheduled" : moved ? $"{round.Name} rescheduled" : $"{round.Name} details changed";
        await RecordAsync(tx, scope, id, title, moved ? $"{when}. {reason}" : when);
        var after = (await db.QueryAsync<int>(PanelUsersSql, new { InterviewId = id }, tx)).AsList();
        var about = $"{scope.FullName} for {scope.JobTitle}, {when}";
        await SendAsync(tx, after.Except(before), "You have an interview to take", about, id);
        await SendAsync(tx, after.Intersect(before), moved ? "Interview rescheduled" : "Interview details changed", about, id);
        await notifications.SendAsync(tx, before.Except(after).Where(u => u != current.UserId), Entity, "You are no longer needed for an interview", about, "/Interviews");
        return id;
    }));

    /// <summary>Everybody must be free. Their rows stay locked, so two recruiters cannot book one person twice at the same moment.</summary>
    private static async Task CheckPanelAsync(NpgsqlTransaction tx, ApplicationScope scope, string roundType, int[] panel, DateTime starts, DateTime ends, int exceptId)
    {
        var db = tx.Connection!;
        var field = nameof(ScheduleForm.InterviewerIds);
        var usable = (await db.QueryAsync<int>($"""
            SELECT w.interviewer_id FROM interviewer w JOIN employee_master e USING (employee_id)
            WHERE w.interviewer_id = ANY(@panel) AND w.company_id = @CompanyId AND w.is_active AND e.is_active AND {HasLoginSql} AND {TakesSql} ORDER BY w.interviewer_id FOR UPDATE OF w
            """, new { panel, scope.CompanyId, roundType }, tx)).AsList();
        if (panel.Length == 0 || usable.Count != panel.Length) throw new BusinessRuleException("Choose interviewers from the list.", field);
        var clash = await db.QuerySingleOrDefaultAsync<string?>("""
            SELECT e.employee_name || CASE WHEN x.is_interview THEN ' already has an interview' ELSE ' is not available' END FROM (
                SELECT p.interviewer_id, i.starts_at, i.ends_at, true AS is_interview FROM interview i JOIN interview_panel p USING (interview_id) WHERE i.status = 'Scheduled' AND i.interview_id <> @exceptId
                UNION ALL SELECT interviewer_id, starts_at, ends_at, false FROM interviewer_unavailable) x
            JOIN interviewer w USING (interviewer_id) JOIN employee_master e USING (employee_id)
            WHERE x.interviewer_id = ANY(@panel) AND x.starts_at < @ends AND x.ends_at > @starts ORDER BY e.employee_name LIMIT 1
            """, new { panel, starts, ends, exceptId }, tx);
        if (clash is not null) throw new BusinessRuleException($"{clash} at this time. Choose another time or another person.", field);

        await db.ExecuteAsync("SELECT 1 FROM candidate_profile WHERE candidate_id = @CandidateId AND company_id = @CompanyId FOR UPDATE", new { scope.CandidateId, scope.CompanyId }, tx);
        if (await db.ExecuteScalarAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM interview i JOIN application a USING (application_id) WHERE a.candidate_id = @CandidateId AND a.company_id = @CompanyId AND i.status = 'Scheduled' AND i.interview_id <> @exceptId AND i.starts_at < @ends AND i.ends_at > @starts)
            """, new { scope.CandidateId, scope.CompanyId, exceptId, starts, ends }, tx))
            throw new BusinessRuleException("The candidate already has another interview at this time.", nameof(ScheduleForm.StartTime));
    }

    private Task SendAsync(NpgsqlTransaction tx, IEnumerable<int> users, string title, string message, int interviewId) =>
        notifications.SendAsync(tx, users.Where(u => u != current.UserId), Entity, title, message, $"/Interviews/Feedback/{interviewId}");

    private async Task RecordAsync(NpgsqlTransaction tx, ApplicationScope scope, int interviewId, string title, string? detail, string type = CandidateTimeline.Interview)
    {
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, type, title, detail);
        await audit.WriteAsync(tx, AuditActions.Updated, Entity, interviewId, $"{scope.Title} · {title}", scope.CompanyId, []);
    }

    /// <summary>Cancels an interview, or records that somebody did not come. The round can then be arranged again.</summary>
    public Task StopAsync(int applicationId, InterviewStopForm form) => database.InTransactionAsync(async tx =>
    {
        var db = tx.Connection!;
        var scope = await access.LockAsync(tx, applicationId);
        ApplicationAccess.DemandWork(scope);
        var reason = TextRules.Clean(form.Reason) ?? throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
        if (form.Type is not ("Cancelled" or "NoShow")) throw new RecordNotFoundException();
        var noShow = form.Type == "NoShow";
        if (noShow && form.AbsentParty is not ("Candidate" or "Interviewer")) throw new BusinessRuleException("Choose who did not come.", nameof(form.AbsentParty));
        var i = await db.QuerySingleOrDefaultAsync<InterviewRow>("SELECT i.*, r.round_name FROM interview i JOIN application_round r USING (round_id) WHERE i.interview_id = @InterviewId AND i.application_id = @applicationId FOR UPDATE OF i", new { form.InterviewId, applicationId }, tx) ?? throw new RecordNotFoundException();
        if (i.Status != "Scheduled") throw new BusinessRuleException("This interview is no longer scheduled. Reload the page.");
        if (noShow && !i.HasStarted) throw new BusinessRuleException("A no-show can be recorded once the interview should have started.");
        if (await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM interview_feedback WHERE interview_id = @InterviewId)", new { form.InterviewId }, tx)) throw new BusinessRuleException("Feedback was already given, so this interview took place.");
        await db.ExecuteAsync("""
            UPDATE interview SET status = @Type, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE interview_id = @InterviewId;
            INSERT INTO interview_change (interview_id, change_type, absent_party, old_starts_at, reason, created_by_user_id) VALUES (@InterviewId, @Type, @Absent, @StartsAt, @reason, @UserId);
            """, new { form.InterviewId, form.Type, Absent = noShow ? form.AbsentParty : null, i.StartsAt, reason, current.UserId }, tx);
        var who = form.AbsentParty == "Interviewer" ? "interviewer did not come" : "candidate did not come";
        await RecordAsync(tx, scope, form.InterviewId, noShow ? $"{i.RoundName}: {who}" : $"{i.RoundName} cancelled", reason);
        var users = await db.QueryAsync<int>(PanelUsersSql, new { form.InterviewId }, tx);
        await SendAsync(tx, users, noShow ? $"No-show: {who}" : "Interview cancelled", $"{scope.FullName} for {scope.JobTitle}, {IndianTimeZone.Format(i.StartsAt)}", form.InterviewId);
    });

    // ---------------------------------------------------------------- rounds
    public Task AddRoundAsync(RoundForm form) => database.InTransactionAsync(async tx =>
    {
        var scope = await access.LockAsync(tx, form.ApplicationId);
        DemandSchedule(scope);
        if (form.RoundType is null || !InterviewNames.RoundTypes.ContainsKey(form.RoundType)) throw new BusinessRuleException("Choose the type.", nameof(form.RoundType));
        var name = TextRules.Clean(form.RoundName) ?? throw new BusinessRuleException("Enter a name.", nameof(form.RoundName));
        await tx.Connection!.ExecuteAsync("""
            INSERT INTO application_round (application_id, line_no, round_name, round_type, is_mandatory, duration_minutes, is_additional)
            VALUES (@ApplicationId, (SELECT coalesce(max(line_no), 0) + 1 FROM application_round WHERE application_id = @ApplicationId), @name, @RoundType, @IsMandatory, @DurationMinutes, true)
            """, new { form.ApplicationId, name, form.RoundType, form.IsMandatory, form.DurationMinutes }, tx);
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Interview, "Interview round added", $"{name}{(form.IsMandatory ? ", mandatory" : "")}");
    });

    /// <summary>Only a round added by hand can go again; the rounds of the template are the company's rule.</summary>
    public Task RemoveRoundAsync(int applicationId, int roundId) => database.InTransactionAsync(async tx =>
    {
        var scope = await access.LockAsync(tx, applicationId);
        DemandSchedule(scope);
        var name = await tx.Connection!.QuerySingleOrDefaultAsync<string?>("""
            DELETE FROM application_round r WHERE r.round_id = @roundId AND r.application_id = @applicationId AND r.is_additional AND NOT EXISTS (SELECT 1 FROM interview i WHERE i.round_id = r.round_id) RETURNING round_name
            """, new { roundId, applicationId }, tx) ?? throw new BusinessRuleException("Only an added round without interviews can be removed.");
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Interview, "Interview round removed", name);
    });

    // ---------------------------------------------------------------- calendar
    private const string EntrySql = $"""
        SELECT i.*, o.round_name, o.round_type, c.full_name, j.job_title, j.job_no, {ApplicationAccess.ListSql} AS can_open, me.interviewer_id IS NOT NULL AS is_mine,
               me.interviewer_id IS NOT NULL AND i.status IN ('Scheduled', 'Completed') AND i.starts_at <= now() AND NOT EXISTS (SELECT 1 FROM interview_feedback f WHERE f.interview_id = i.interview_id AND f.interviewer_id = me.interviewer_id) AS needs_my_feedback,
               (SELECT string_agg(e.employee_name, ', ' ORDER BY e.employee_name) FROM interview_panel p JOIN interviewer w USING (interviewer_id) JOIN employee_master e USING (employee_id) WHERE p.interview_id = i.interview_id) AS panel_names
        FROM interview i JOIN application_round o USING (round_id) JOIN application a ON a.application_id = i.application_id JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN requisition r USING (requisition_id)
        JOIN department_master d ON d.department_id = r.department_id
        LEFT JOIN LATERAL (SELECT w.interviewer_id FROM interview_panel p JOIN interviewer w USING (interviewer_id) WHERE p.interview_id = i.interview_id AND w.employee_id = @EmployeeId) me ON true
        """;

    private DynamicParameters EntryArgs(object more)
    {
        var args = ApplicationAccess.ListArgs(current, more);
        args.AddDynamicParams(new { SeesCalendar = current.Can(Permissions.InterviewsView), CalendarScope = current.Access.DepartmentScope(Permissions.InterviewsView, current.CompanyId) });
        return args;
    }

    /// <summary>Interviews of the selected company in a period: one's own, those of applications one can open, and all with the calendar permission.</summary>
    public Task<List<CalendarEntry>> CalendarAsync(DateOnly from, DateOnly to, bool mineOnly, CancellationToken ct = default) => database.QueryAsync<CalendarEntry>($"""
        {EntrySql} WHERE i.company_id = @CompanyId AND i.status <> 'Cancelled' AND i.starts_at >= @From AND i.starts_at < @Until
          AND (me.interviewer_id IS NOT NULL OR (NOT @mineOnly AND ({ApplicationAccess.ListSql} OR (@SeesCalendar AND (@CalendarScope::int[] IS NULL OR r.department_id = ANY(@CalendarScope))))))
        ORDER BY i.starts_at, i.interview_id LIMIT 500
        """, EntryArgs(new { From = IndianTimeZone.ToUtc(from), Until = IndianTimeZone.ToUtc(to.AddDays(1)), mineOnly }), ct);

    /// <summary>Interviews that wait for this user's feedback, oldest first.</summary>
    public Task<List<CalendarEntry>> MyOpenFeedbackAsync(CancellationToken ct = default) => current.EmployeeId is null || current.Company is null ? Task.FromResult(new List<CalendarEntry>()) : database.QueryAsync<CalendarEntry>($"""
        SELECT * FROM ({EntrySql} WHERE i.company_id = @CompanyId AND me.interviewer_id IS NOT NULL AND i.status = 'Scheduled' AND i.ends_at <= now()) x WHERE x.needs_my_feedback ORDER BY x.starts_at LIMIT 50
        """, EntryArgs(new { }), ct);

    // ---------------------------------------------------------------- own availability
    private Task<int?> MyInterviewerIdAsync(CancellationToken ct = default) => database.QuerySingleOrDefaultAsync<int?>(
        "SELECT interviewer_id FROM interviewer WHERE company_id = @CompanyId AND employee_id = @EmployeeId AND is_active", new { current.CompanyId, current.EmployeeId }, ct);

    /// <summary>Null when the user is not an interviewer of the selected company.</summary>
    public async Task<List<BusyTime>?> MyBusyAsync(CancellationToken ct = default) => await MyInterviewerIdAsync(ct) is not { } id ? null
        : await database.QueryAsync<BusyTime>("SELECT unavailable_id, interviewer_id, starts_at, ends_at, coalesce(note, '') AS reason FROM interviewer_unavailable WHERE interviewer_id = @id AND ends_at > now() ORDER BY starts_at", new { id }, ct);

    public async Task AddBusyAsync(BusyForm form)
    {
        var id = await MyInterviewerIdAsync() ?? throw new ForbiddenException("You are not an interviewer of this company.");
        var (starts, ends) = (IndianTimeZone.ToUtc(form.FromDate!.Value, form.FromTime!.Value), IndianTimeZone.ToUtc(form.ToDate!.Value, form.ToTime!.Value));
        if (ends <= DateTime.UtcNow) throw new BusinessRuleException("This time has already passed.", nameof(form.ToDate));
        await database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            await db.ExecuteAsync("SELECT 1 FROM interviewer WHERE interviewer_id = @id FOR UPDATE", new { id }, tx);
            if (await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM interview i JOIN interview_panel p USING (interview_id) WHERE p.interviewer_id = @id AND i.status = 'Scheduled' AND i.starts_at < @ends AND i.ends_at > @starts)", new { id, starts, ends }, tx))
                throw new BusinessRuleException("You have an interview in this time. Ask the recruiter to move it first.", nameof(form.FromDate));
            await db.ExecuteAsync("INSERT INTO interviewer_unavailable (interviewer_id, starts_at, ends_at, note, created_by_user_id) VALUES (@id, @starts, @ends, @Note, @UserId)", new { id, starts, ends, Note = TextRules.Clean(form.Note), current.UserId }, tx);
        });
    }

    public async Task RemoveBusyAsync(int unavailableId)
    {
        var id = await MyInterviewerIdAsync() ?? throw new ForbiddenException();
        if (await database.ExecuteAsync("DELETE FROM interviewer_unavailable WHERE unavailable_id = @unavailableId AND interviewer_id = @id", new { unavailableId, id }) == 0) throw new RecordNotFoundException();
    }

    // ---------------------------------------------------------------- feedback
    /// <summary>The interview as its panel sees it. Everybody else gets "not found".</summary>
    private async Task<CalendarEntry> FindMineAsync(int interviewId, CancellationToken ct)
    {
        var companyId = await database.QuerySingleOrDefaultAsync<int?>("SELECT i.company_id FROM interview i JOIN interview_panel p USING (interview_id) JOIN interviewer w USING (interviewer_id) WHERE i.interview_id = @interviewId AND w.employee_id = @EmployeeId", new { interviewId, current.EmployeeId }, ct);
        if (companyId is null || current.Company is null) throw new RecordNotFoundException();
        return (await database.QuerySingleOrDefaultAsync<CalendarEntry>(EntrySql + " WHERE i.interview_id = @interviewId", EntryArgs(new { interviewId }), ct))!;
    }

    private Task<List<SelectOption>> CriteriaAsync(int companyId, string roundType, CancellationToken ct = default) => database.QueryAsync<SelectOption>("""
        SELECT evaluation_criterion_id AS id, evaluation_criterion_name AS name FROM evaluation_criterion_master
        WHERE is_active AND (company_id IS NULL OR company_id = @companyId) AND (round_type IS NULL OR round_type = @roundType) ORDER BY evaluation_criterion_id
        """, new { companyId, roundType }, ct);

    public async Task<FeedbackPage> FeedbackPageAsync(int interviewId, CancellationToken ct = default)
    {
        var entry = await FindMineAsync(interviewId, ct);
        await InterviewReader.FillAsync(database, [entry], current.EmployeeId, ct);
        var info = await database.QuerySingleOrDefaultAsync<(int CandidateId, string No, string? Description, string Skills, string Qualification)>("""
            SELECT a.candidate_id, a.application_no, j.job_description, j.skills, j.qualification FROM application a JOIN job j USING (job_id) WHERE a.application_id = @ApplicationId
            """, new { entry.ApplicationId }, ct);
        var person = (await CandidateService.LoadProfileAsync(database, info.CandidateId, entry.CompanyId, ct))!;
        (person.Email, person.Mobile, person.CurrentCtc, person.ExpectedCtc) = (null, null, null, null);
        var mine = entry.Panel.First(p => p.EmployeeId == current.EmployeeId);
        return new FeedbackPage
        {
            Interview = entry, Candidate = person, ApplicationNo = info.No, JobDescription = info.Description, RequiredSkills = info.Skills, RequiredQualification = info.Qualification,
            Criteria = await CriteriaAsync(entry.CompanyId, entry.RoundType, ct), Mine = mine.FeedbackId is null ? null : mine,
            CanSubmit = mine.FeedbackId is null && entry.HasStarted && entry.Status is "Scheduled" or "Completed"
        };
    }

    public Task SubmitAsync(FeedbackForm form) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var db = tx.Connection!;
        // The row lock makes the last of several interviewers see the feedback of the others.
        var i = await db.QuerySingleOrDefaultAsync<InterviewRow>("SELECT i.*, r.round_name, r.round_type FROM interview i JOIN application_round r USING (round_id) WHERE i.interview_id = @InterviewId FOR UPDATE OF i", new { form.InterviewId }, tx) ?? throw new RecordNotFoundException();
        var interviewerId = await db.QuerySingleOrDefaultAsync<int?>("SELECT interviewer_id FROM interview_panel JOIN interviewer w USING (interviewer_id) WHERE interview_id = @InterviewId AND w.employee_id = @EmployeeId", new { form.InterviewId, current.EmployeeId }, tx) ?? throw new RecordNotFoundException();
        if (i.Status is not ("Scheduled" or "Completed")) throw new BusinessRuleException("This interview did not take place, so it needs no feedback.");
        if (!i.HasStarted) throw new BusinessRuleException("You can give feedback once the interview has started.");
        if (form.Recommendation is null || !InterviewNames.Recommendations.ContainsKey(form.Recommendation)) throw new BusinessRuleException("Choose your recommendation.", nameof(form.Recommendation));
        var comments = TextRules.Multiline(form.Comments) ?? throw new BusinessRuleException("Explain your recommendation.", nameof(form.Comments));
        var criteria = await CriteriaAsync(i.CompanyId, i.RoundType);
        var missing = criteria.Where(c => form.Ratings.GetValueOrDefault(c.Id) is not (>= 1 and <= 5)).Select(c => ($"Ratings[{c.Id}]", $"Rate {c.Name.ToLowerInvariant()}.")).ToList();
        if (missing.Count > 0) throw new IncompleteException(missing);

        var feedbackId = await db.QuerySingleAsync<int>("""
            INSERT INTO interview_feedback (interview_id, interviewer_id, recommendation, strengths, concerns, comments, submitted_by_user_id) VALUES (@InterviewId, @interviewerId, @Recommendation, @Strengths, @Concerns, @comments, @UserId) RETURNING feedback_id
            """, new { form.InterviewId, interviewerId, form.Recommendation, Strengths = TextRules.Multiline(form.Strengths), Concerns = TextRules.Multiline(form.Concerns), comments, current.UserId }, tx);
        await db.ExecuteAsync("INSERT INTO interview_feedback_score (feedback_id, evaluation_criterion_id, criterion_name, rating) VALUES (@feedbackId, @Id, @Name, @Rating)",
            criteria.Select(c => new { feedbackId, c.Id, c.Name, Rating = form.Ratings[c.Id] }), tx);

        var a = await db.QuerySingleAsync<(int CandidateId, string No, string Name, string JobTitle)>("SELECT a.candidate_id, a.application_no, c.full_name, j.job_title FROM application a JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) WHERE a.application_id = @ApplicationId", new { i.ApplicationId }, tx);
        await CandidateTimeline.WriteAsync(tx, current.UserId, a.CandidateId, i.CompanyId, i.ApplicationId, CandidateTimeline.Feedback, $"{i.RoundName}: feedback submitted");
        await audit.WriteAsync(tx, "Feedback submitted", Entity, i.InterviewId, $"{a.No} · {a.Name} · {i.RoundName}", i.CompanyId, []);
        var completed = await db.ExecuteAsync("""
            UPDATE interview i SET status = 'Completed', updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE i.interview_id = @InterviewId AND i.status = 'Scheduled'
               AND NOT EXISTS (SELECT 1 FROM interview_panel p WHERE p.interview_id = i.interview_id AND p.is_mandatory AND NOT EXISTS (SELECT 1 FROM interview_feedback f WHERE f.interview_id = p.interview_id AND f.interviewer_id = p.interviewer_id))
            """, new { form.InterviewId, current.UserId }, tx) > 0;
        if (completed)
        {
            await CandidateTimeline.WriteAsync(tx, current.UserId, a.CandidateId, i.CompanyId, i.ApplicationId, CandidateTimeline.Interview, $"{i.RoundName} completed");
            var recruiters = await db.QueryAsync<int>("""
                SELECT coalesce(a.recruiter_user_id, x.user_id) FROM application a LEFT JOIN job_recruiter x ON x.job_id = a.job_id AND a.recruiter_user_id IS NULL WHERE a.application_id = @ApplicationId AND coalesce(a.recruiter_user_id, x.user_id) IS NOT NULL
                """, new { i.ApplicationId }, tx);
            await notifications.SendAsync(tx, recruiters.Where(u => u != current.UserId), Entity, "Interview feedback is complete", $"{a.Name} for {a.JobTitle}: {i.RoundName}", $"/Applications/Details/{i.ApplicationId}");
        }
        return true;
    }));

    /// <summary>The resume for a panel member, while the interview is live or done.</summary>
    public async Task<(Stream Content, StoredFile File, string? Text)> OpenResumeAsync(int interviewId, bool withText, CancellationToken ct = default)
    {
        var entry = await FindMineAsync(interviewId, ct);
        if (entry.Status is not ("Scheduled" or "Completed")) throw new RecordNotFoundException();
        var r = await database.QuerySingleOrDefaultAsync<(int CandidateId, int ResumeId)?>("""
            SELECT a.candidate_id, r.resume_id FROM application a JOIN candidate_resume r ON r.candidate_id = a.candidate_id AND r.company_id = a.company_id AND r.is_current WHERE a.application_id = @ApplicationId
            """, new { entry.ApplicationId }, ct) ?? throw new RecordNotFoundException();
        var (content, file) = await candidates.OpenResumeAsync(r.CandidateId, entry.CompanyId, r.ResumeId, ct);
        return (content, file, withText ? await candidates.ResumeTextAsync(r.CandidateId, entry.CompanyId, r.ResumeId, ct) : null);
    }

    // ---------------------------------------------------------------- invitations
    /// <summary>A calendar file for the panel or the recruiter. It opens in Outlook without any connection to it.</summary>
    public async Task<(string FileName, string Content)> CalendarFileAsync(int interviewId, CancellationToken ct = default)
    {
        var e = await FindReadableAsync(interviewId, ct);
        var text = new StringBuilder();
        void Line(string line)
        {
            // The format allows 75 bytes in a line. 24 characters stay below that in any script.
            for (var at = 0; at < line.Length || at == 0; at += 24) text.Append(at == 0 ? "" : " ").Append(line.AsSpan(at, Math.Min(24, line.Length - at))).Append("\r\n");
        }
        Line("BEGIN:VCALENDAR"); Line("VERSION:2.0"); Line("PRODID:-//Rosmerta//RMS//EN"); Line("METHOD:PUBLISH"); Line("BEGIN:VEVENT");
        Line($"UID:interview-{e.InterviewId}@rms"); Line($"SEQUENCE:{e.RowVersion}"); Line($"DTSTAMP:{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}");
        Line($"DTSTART:{e.StartsAt:yyyyMMdd'T'HHmmss'Z'}"); Line($"DTEND:{e.EndsAt:yyyyMMdd'T'HHmmss'Z'}");
        Line($"SUMMARY:{Escape($"{e.RoundName}: {e.FullName} for {e.JobTitle}")}");
        if (e.Place is not null) Line($"LOCATION:{Escape(e.Place)}");
        Line($"DESCRIPTION:{Escape($"{InterviewNames.Modes[e.Mode]} interview. Panel: {e.PanelNames}.{(e.Instructions is null ? "" : "\n" + e.Instructions)}")}");
        if (e.Status == "Cancelled") Line("STATUS:CANCELLED");
        Line("END:VEVENT"); Line("END:VCALENDAR");
        return ($"interview-{e.InterviewId}.ics", text.ToString());

        static string Escape(string value) => value.Replace(@"\", @"\\").Replace(";", @"\;").Replace(",", @"\,").Replace("\r", "").Replace("\n", @"\n");
    }

    /// <summary>Text for the candidate, to paste into an email or a message until RMS sends email itself.</summary>
    public static string Invitation(InterviewRow i, string fullName, string jobTitle, string companyName) =>
        $"Dear {fullName},\n\nThank you for your interest in the position of {jobTitle} at {companyName}. We would like to invite you to an interview.\n\n"
        + $"Date and time: {i.When} (India time)\n"
        + i.Mode switch { "Online" => $"Meeting link: {i.Place}\n", "InPerson" => $"Address: {i.Place}\n", _ => "We will call you on your registered number.\n" }
        + "\nPlease reply to confirm, or tell us if you need another time.\n\nRegards,\nHuman Resources\n" + companyName;

    private async Task<CalendarEntry> FindReadableAsync(int interviewId, CancellationToken ct)
    {
        var entry = current.Company is null ? null : await database.QuerySingleOrDefaultAsync<CalendarEntry>(EntrySql + " WHERE i.interview_id = @interviewId", EntryArgs(new { interviewId }), ct);
        if (entry is null) throw new RecordNotFoundException();
        if (!entry.IsMine) await access.FindAsync(entry.ApplicationId, ct); // Not found when out of reach.
        return entry;
    }
}
