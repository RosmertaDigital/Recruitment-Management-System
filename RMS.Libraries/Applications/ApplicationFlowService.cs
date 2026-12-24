using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.Notifications;
using RMS.Libraries.Offers;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Applications;

/// <summary>
/// The only code that changes the stage of an application. Buttons and the board both end here, so a
/// dragged card passes exactly the same checks.
/// </summary>
public sealed class ApplicationFlowService(DapperRepository database, ApplicationAccess access, AuditService audit, NotificationService notifications, AfterSelectionService afterSelection, CurrentUser current)
{
    // ---------------------------------------------------------------- preparing a form
    /// <summary>Checks that the action is possible now, before its form is shown.</summary>
    public async Task<ApplicationScope> PrepareAsync(int id, string action, CancellationToken ct = default)
    {
        var scope = await access.FindAsync(id, ct);
        Demand(scope, action);
        var pending = await database.QuerySingleOrDefaultAsync<bool>("SELECT EXISTS (SELECT 1 FROM application_selection WHERE application_id = @id AND status = 'Pending')", new { id }, ct);
        if (action == ApplicationAction.Recommend && pending) throw new BusinessRuleException("A recommendation is already waiting for HR.");
        if (action == ApplicationAction.Decide && !pending) throw new BusinessRuleException("The hiring manager or department head has to recommend first.");
        return scope;
    }

    /// <summary>The action behind dropping a card on a column.</summary>
    public async Task<string> ActionForDropAsync(int id, string column, CancellationToken ct = default)
    {
        _ = await access.FindAsync(id, ct);
        var (pipeline, pending) = await database.QuerySingleOrDefaultAsync<(string, bool)>($"""
            SELECT {ApplicationStatus.PipelineSql}, EXISTS (SELECT 1 FROM application_selection z WHERE z.application_id = a.application_id AND z.status = 'Pending') FROM application a WHERE a.application_id = @id
            """, new { id }, ct);
        return ApplicationRules.ActionForDrop(ApplicationStatus.AfterSelection.Contains(pipeline) ? ApplicationStatus.Selected : pipeline, column, pending)
            ?? throw new BusinessRuleException($"{Text(pipeline)} cannot move to {(ApplicationStatus.Display.ContainsKey(column) ? Text(column) : "this column")} directly. Complete the steps in between.");
    }

    /// <summary>Reasons of the application's company. usedFor is "Rejected" or "Withdrawn".</summary>
    public Task<List<SelectOption>> ReasonsAsync(ApplicationScope scope, string usedFor, CancellationToken ct = default) => database.QueryAsync<SelectOption>("""
        SELECT closing_reason_id AS id, closing_reason_name AS name FROM closing_reason_master WHERE used_for = @usedFor AND is_active AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY closing_reason_id
        """, new { usedFor, scope.CompanyId }, ct);

    /// <summary>HR screening starts from what the candidate said when they were registered.</summary>
    public async Task<ScreeningForm> ScreeningFormAsync(ApplicationScope scope, bool isResume, CancellationToken ct = default)
    {
        var form = await database.QuerySingleOrDefaultAsync<ScreeningForm>("""
            SELECT p.relevant_experience, p.expected_ctc, p.notice_days, p.preferred_location AS location_preference, p.available_from FROM candidate_profile p WHERE p.candidate_id = @CandidateId AND p.company_id = @CompanyId
            """, new { scope.CandidateId, scope.CompanyId }, ct) ?? new ScreeningForm();
        (form.ApplicationId, form.RowVersion, form.Type, form.CanSeeCtc) = (scope.ApplicationId, scope.RowVersion, isResume ? "Resume" : "HR", scope.CanSeeCtc);
        (form.RelevantExperience, form.ExpectedCtc) = (Money.Plain(form.RelevantExperience), scope.CanSeeCtc ? Money.Plain(form.ExpectedCtc) : null);
        return form;
    }

    private static string Text(string status) => ApplicationStatus.Display[status].Text;

    private static void Demand(ApplicationScope scope, string action)
    {
        if (!ApplicationRules.Can(scope.Status, action)) throw new BusinessRuleException($"This is not possible while the application is in {Text(scope.Status).ToLowerInvariant()}. Reload the page to see what changed.");
        if (!ApplicationActions.IsAllowed(scope, action)) throw new ForbiddenException(action == ApplicationAction.Recommend ? "The hiring manager or department head recommends." : "You do not have permission to do this.");
        if (ApplicationRules.NeedsOpenJob(action) && scope.JobStatus != "Open") throw new BusinessRuleException("The job is not open. Open it again before moving candidates forward.");
    }

    private async Task<ApplicationScope> LockAsync(NpgsqlTransaction tx, int id, int rowVersion, string action)
    {
        var scope = await access.LockAsync(tx, id);
        if (scope.RowVersion != rowVersion) throw new StaleRecordException();
        Demand(scope, action);
        return scope;
    }

    // ---------------------------------------------------------------- screening
    public Task ScreenAsync(ScreeningForm form) => database.InTransactionAsync(async tx =>
    {
        var db = tx.Connection!;
        var scope = await LockAsync(tx, form.ApplicationId, form.RowVersion, form.IsResume ? ApplicationAction.ScreenResume : ApplicationAction.ScreenHr);
        var outcomes = form.IsResume ? ScreeningRow.ResumeOutcomes : ScreeningRow.HrOutcomes;
        if (form.Outcome is null || !outcomes.TryGetValue(form.Outcome, out var outcome)) throw new BusinessRuleException("Choose the outcome.", nameof(form.Outcome));
        if (!scope.CanSeeCtc) (form.ExpectedCtc, form.CtcFit) = (null, null);
        var comments = TextRules.Multiline(form.Comments) ?? throw new BusinessRuleException("Write a comment.", nameof(form.Comments));

        // A resume screening keeps how the resume fits, an HR screening what the candidate said.
        var args = new
        {
            form.ApplicationId, Type = form.IsResume ? "Resume" : "HR", form.Outcome, comments, current.UserId,
            Education = form.IsResume ? Fit(form.EducationFit) : null, Experience = form.IsResume ? Fit(form.ExperienceFit) : null, Skills = form.IsResume ? Fit(form.SkillsFit) : null, Industry = form.IsResume ? Fit(form.IndustryFit) : null,
            Ctc = form.IsResume ? Fit(form.CtcFit) : null, Notice = form.IsResume ? Fit(form.NoticeFit) : null, Location = form.IsResume ? Fit(form.LocationFit) : null,
            form.RelevantExperience, Technical = form.IsResume ? form.TechnicalRating : null, Communication = form.IsResume ? null : form.CommunicationRating,
            Interest = form.IsResume ? null : TextRules.Clean(form.CareerInterest), Change = form.IsResume ? null : TextRules.Clean(form.ChangeReason), Expected = form.IsResume ? null : form.ExpectedCtc,
            Days = form.IsResume ? null : form.NoticeDays, Prefers = form.IsResume ? null : TextRules.Clean(form.LocationPreference), Available = form.IsResume ? null : form.AvailableFrom, scope.CandidateId, scope.CompanyId
        };
        await db.ExecuteAsync("""
            INSERT INTO application_screening (application_id, screening_type, outcome, education_fit, experience_fit, skills_fit, industry_fit, ctc_fit, notice_fit, location_fit, relevant_experience, technical_rating,
                                               communication_rating, career_interest, change_reason, expected_ctc, notice_days, location_preference, available_from, comments, created_by_user_id)
            VALUES (@ApplicationId, @Type, @Outcome, @Education, @Experience, @Skills, @Industry, @Ctc, @Notice, @Location, @RelevantExperience, @Technical,
                    @Communication, @Interest, @Change, @Expected, @Days, @Prefers, @Available, @comments, @UserId)
            """, args, tx);
        if (!form.IsResume) // What the candidate says now is newer than what was registered.
            await db.ExecuteAsync("""
                UPDATE candidate_profile SET expected_ctc = coalesce(@Expected, expected_ctc), notice_days = coalesce(@Days, notice_days), preferred_location = coalesce(@Prefers, preferred_location),
                       available_from = coalesce(@Available, available_from), updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                WHERE candidate_id = @CandidateId AND company_id = @CompanyId
                """, args, tx);

        var to = form.Outcome switch
        {
            "Passed" => form.IsResume ? ApplicationStatus.HrScreening : ApplicationStatus.Interview,
            "Clarification" => ApplicationStatus.Clarification, "OnHold" => ApplicationStatus.OnHold, "NotInterested" => ApplicationStatus.Withdrawn, _ => ApplicationStatus.Rejected
        };
        await MoveAsync(tx, scope, to, $"{(form.IsResume ? "Resume" : "HR")} screening: {outcome.Text.ToLowerInvariant()}", CandidateTimeline.Screening, comments, form.ReasonId);
    });

    private static string? Fit(string? value) => value is "Yes" or "Partly" or "No" ? value : null;

    // ---------------------------------------------------------------- everything else
    public Task ActAsync(ApplicationActionForm form) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        // These have their own forms with required fields, so they are not reachable from here.
        if (form.Action is ApplicationAction.ScreenResume or ApplicationAction.ScreenHr or ApplicationAction.Schedule) throw new RecordNotFoundException();
        var scope = await LockAsync(tx, form.ApplicationId, form.RowVersion, form.Action);
        var comments = TextRules.Multiline(form.Comments);
        switch (form.Action)
        {
            case ApplicationAction.Start:
                await MoveAsync(tx, scope, ApplicationStatus.ResumeScreening, "Screening started", CandidateTimeline.Stage, comments);
                break;
            case ApplicationAction.InformationReceived:
                await MoveAsync(tx, scope, ApplicationStatus.ResumeScreening, "Information received", CandidateTimeline.Stage, Required(comments, "Write what the candidate answered."));
                break;
            case ApplicationAction.Finalise:
                await FinaliseAsync(tx, scope, form.Override, comments);
                break;
            case ApplicationAction.Recommend:
                await RecommendAsync(tx, scope, form.Recommendation, Required(comments, "Explain your recommendation."));
                break;
            case ApplicationAction.Decide:
                await DecideAsync(tx, scope, form, comments);
                break;
            case ApplicationAction.Promote:
                await MoveAsync(tx, scope, ApplicationStatus.Selected, "Backup candidate selected", CandidateTimeline.Selection, Required(comments, "Explain why the backup candidate is selected now."));
                break;
            case ApplicationAction.Hold:
                await MoveAsync(tx, scope, ApplicationStatus.OnHold, "Put on hold", CandidateTimeline.Stage, Required(comments, "Enter the reason."));
                break;
            case ApplicationAction.Resume:
                await MoveAsync(tx, scope, scope.PausedFrom!, "Resumed", CandidateTimeline.Stage, comments);
                break;
            case ApplicationAction.Reject:
                await MoveAsync(tx, scope, ApplicationStatus.Rejected, "Rejected", CandidateTimeline.Stage, comments, form.ReasonId);
                break;
            case ApplicationAction.Withdraw:
                await MoveAsync(tx, scope, ApplicationStatus.Withdrawn, "Withdrawn", CandidateTimeline.Stage, comments, form.ReasonId);
                break;
            case ApplicationAction.Reopen:
                await MoveAsync(tx, scope, scope.PausedFrom!, "Reopened", CandidateTimeline.Override, Required(comments, "Enter the reason."));
                break;
            default:
                throw new RecordNotFoundException();
        }
        return true;
    }));

    private static string Required(string? text, string message) => text ?? throw new BusinessRuleException(message, nameof(ApplicationActionForm.Comments));

    /// <summary>
    /// Final selection needs every mandatory round completed with its feedback. An authorized person can go
    /// on without it, but only with a reason that stays in the history.
    /// </summary>
    private async Task FinaliseAsync(NpgsqlTransaction tx, ApplicationScope scope, bool overrideFeedback, string? comments)
    {
        var db = tx.Connection!;
        var rounds = (await db.QueryAsync<(string Name, bool IsMandatory, string? Status, bool Ended)>("""
            SELECT o.round_name, o.is_mandatory, i.status, coalesce(i.ends_at <= now(), false) FROM application_round o LEFT JOIN interview i ON i.round_id = o.round_id AND i.status IN ('Scheduled', 'Completed')
            WHERE o.application_id = @ApplicationId ORDER BY o.line_no
            """, new { scope.ApplicationId }, tx)).AsList();
        if (rounds.FirstOrDefault(r => r.Status == "Scheduled" && !r.Ended) is { Name: not null } ahead)
            throw new BusinessRuleException($"{ahead.Name} is still scheduled. Hold it or cancel it first.");
        var open = rounds.Where(r => r.Status != "Completed" && (r.IsMandatory || r.Status == "Scheduled")).Select(r => r.Name).ToList();
        if (open.Count == 0 && !rounds.Any(r => r.Status == "Completed")) open.Add("An interview");
        if (open.Count == 0)
        {
            await MoveAsync(tx, scope, ApplicationStatus.FinalSelection, "Interviews completed", CandidateTimeline.Stage, comments);
            return;
        }
        var missing = $"{string.Join(", ", open)} {(open.Count == 1 ? "has" : "have")} no complete feedback yet.";
        if (!overrideFeedback) throw new BusinessRuleException($"{missing}{(scope.CanOverride ? " Tick the box below to continue without it." : " An HR Manager or HR Head can continue without it.")}");
        if (!scope.CanOverride) throw new ForbiddenException("An HR Manager or HR Head can continue without the feedback.");
        await MoveAsync(tx, scope, ApplicationStatus.FinalSelection, "Continued without complete feedback", CandidateTimeline.Override, $"{missing} Reason: {Required(comments, "Enter the reason for continuing without the feedback.")}");
    }

    private async Task RecommendAsync(NpgsqlTransaction tx, ApplicationScope scope, string? recommendation, string justification)
    {
        if (recommendation is not (ApplicationStatus.Selected or ApplicationStatus.Backup or ApplicationStatus.Rejected)) throw new BusinessRuleException("Choose your recommendation.", nameof(ApplicationActionForm.Recommendation));
        await tx.Connection!.ExecuteAsync("INSERT INTO application_selection (application_id, recommendation, justification, recommended_by_user_id) VALUES (@ApplicationId, @recommendation, @justification, @UserId)",
            new { scope.ApplicationId, recommendation, justification, current.UserId }, tx);
        await TouchAsync(tx, scope);
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Selection, $"Recommendation: {SelectionRow.Text(recommendation).ToLowerInvariant()}", justification);
        await audit.WriteAsync(tx, "Recommended", ApplicationStarter.Entity, scope.ApplicationId, scope.Title, scope.CompanyId, new AuditChanges().Add("Recommendation", null, SelectionRow.Text(recommendation)));
        var hr = await tx.Connection!.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.ApplicationsSelect, scope.CompanyId, scope.DepartmentId }, tx);
        await NotifyAsync(tx, scope, hr, "Selection to confirm", $"{SelectionRow.Text(recommendation)}: {scope.FullName} for {scope.JobTitle}");
    }

    private async Task DecideAsync(NpgsqlTransaction tx, ApplicationScope scope, ApplicationActionForm form, string? comments)
    {
        var db = tx.Connection!;
        var pending = await db.QuerySingleOrDefaultAsync<(int Id, string Recommendation, int By)?>(
            "SELECT selection_id, recommendation, recommended_by_user_id FROM application_selection WHERE application_id = @ApplicationId AND status = 'Pending'", new { scope.ApplicationId }, tx)
            ?? throw new BusinessRuleException("The hiring manager or department head has to recommend first.");
        if (form.Decision is not ("Confirm" or "Return")) throw new BusinessRuleException("Choose your decision.", nameof(form.Decision));
        var confirm = form.Decision == "Confirm";
        if (!confirm) Required(comments, "Explain what should be reconsidered.");
        await db.ExecuteAsync("UPDATE application_selection SET status = @Status, decided_on = now(), decided_by_user_id = @UserId, decision_note = @comments WHERE selection_id = @Id",
            new { Status = confirm ? "Confirmed" : "Returned", current.UserId, comments, pending.Id }, tx);
        if (confirm)
        {
            var title = pending.Recommendation switch { ApplicationStatus.Selected => "Selection confirmed", ApplicationStatus.Backup => "Confirmed as backup candidate", _ => "Rejection confirmed" };
            await MoveAsync(tx, scope, pending.Recommendation, title, CandidateTimeline.Selection, comments, form.ReasonId);
        }
        else
        {
            await TouchAsync(tx, scope);
            await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Selection, "Recommendation returned", comments);
            await audit.WriteAsync(tx, "Recommendation returned", ApplicationStarter.Entity, scope.ApplicationId, scope.Title, scope.CompanyId, []);
        }
        await NotifyAsync(tx, scope, [pending.By], confirm ? "Recommendation confirmed" : "Recommendation returned", $"{scope.FullName} for {scope.JobTitle}{(confirm || comments is null ? "" : $": {Short(comments)}")}");
    }

    private Task TouchAsync(NpgsqlTransaction tx, ApplicationScope scope) => tx.Connection!.ExecuteAsync(
        "UPDATE application SET updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE application_id = @ApplicationId", new { scope.ApplicationId, current.UserId }, tx);

    private static string Short(string text) => text.Length > 200 ? text[..200] + "..." : text;

    // ---------------------------------------------------------------- the end, called by the joining service with the application locked
    internal Task JoinAsync(NpgsqlTransaction tx, ApplicationScope scope, string? note) => MoveAsync(tx, scope, ApplicationStatus.Joined, "Joined", CandidateTimeline.Joining, note);
    internal Task NotJoinedAsync(NpgsqlTransaction tx, ApplicationScope scope, int? reasonId, string note) => MoveAsync(tx, scope, ApplicationStatus.Withdrawn, "Did not join", CandidateTimeline.Joining, note, reasonId);

    // ---------------------------------------------------------------- the move itself
    /// <summary>Changes the stage with everything that belongs to it: conditions, history, audit, notifications.</summary>
    private async Task MoveAsync(NpgsqlTransaction tx, ApplicationScope scope, string to, string title, string eventType, string? note, int? reasonId = null)
    {
        var db = tx.Connection!;
        var stops = to is ApplicationStatus.OnHold or ApplicationStatus.Rejected or ApplicationStatus.Withdrawn;
        string? reason = null;
        if (ApplicationStatus.IsClosed(to))
            reason = await db.QuerySingleOrDefaultAsync<string?>("SELECT closing_reason_name FROM closing_reason_master WHERE closing_reason_id = @reasonId AND used_for = @to AND is_active AND (company_id IS NULL OR company_id = @CompanyId)", new { reasonId, to, scope.CompanyId }, tx)
                ?? throw new BusinessRuleException("Choose the reason.", nameof(ApplicationActionForm.ReasonId));
        else reasonId = null;

        if (to is ApplicationStatus.Interview or ApplicationStatus.FinalSelection or ApplicationStatus.Selected or ApplicationStatus.Backup
            && !await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM candidate_consent WHERE candidate_id = @CandidateId AND company_id = @CompanyId AND withdrawn_on IS NULL)", new { scope.CandidateId, scope.CompanyId }, tx))
            throw new BusinessRuleException("Record the candidate's consent first. It is on the candidate's page.");
        if (to == ApplicationStatus.Selected) await DemandVacancyAsync(tx, scope);

        // Coming back to a stage keeps where it was; a held application that is rejected still remembers the stage before the hold.
        await db.ExecuteAsync("""
            UPDATE application SET status = @to, status_on = now(), paused_from = @PausedFrom, closing_reason_id = @reasonId, status_note = @Note, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
            WHERE application_id = @ApplicationId
            """, new { scope.ApplicationId, to, PausedFrom = stops ? scope.PausedFrom ?? scope.Status : null, reasonId, Note = note is { Length: > 1000 } ? note[..1000] : note, current.UserId }, tx);
        if (to == ApplicationStatus.Interview) await CopyRoundsAsync(tx, scope);
        if (scope.Status == ApplicationStatus.FinalSelection)
            await db.ExecuteAsync("UPDATE application_selection SET status = 'Cancelled', decided_on = now(), decided_by_user_id = @UserId, decision_note = @title WHERE application_id = @ApplicationId AND status = 'Pending'", new { scope.ApplicationId, current.UserId, title }, tx);
        if (stops) await CancelInterviewsAsync(tx, scope, $"Application {Text(to).ToLowerInvariant()}");
        if (to == ApplicationStatus.Selected) await afterSelection.StartAsync(tx, scope);
        else if (to == ApplicationStatus.OnHold) await afterSelection.HoldAsync(tx, scope);
        else if (stops) await afterSelection.StopAsync(tx, scope, $"Application {Text(to).ToLowerInvariant()}: {reason}");

        var detail = reason is null ? note : note is null ? reason : $"{reason}. {note}";
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, eventType, title, detail is { Length: > 2000 } ? detail[..2000] : detail, scope.Status, to);
        await audit.WriteAsync(tx, AuditActions.StatusChanged, ApplicationStarter.Entity, scope.ApplicationId, scope.Title, scope.CompanyId, new AuditChanges().Add("Status", Text(scope.Status), Text(to)).Add("Reason", null, reason));

        var message = $"{scope.FullName} for {scope.JobTitle}: {Text(to).ToLowerInvariant()}";
        if (eventType == CandidateTimeline.Joining) return; // The joining service tells everybody itself.
        await NotifyAsync(tx, scope, await ApplicationAccess.RecruitersAsync(tx, scope), "Application moved", message);
        if (to == ApplicationStatus.FinalSelection) await NotifyAsync(tx, scope, await ApplicationAccess.HiringManagersAsync(tx, scope), "Your recommendation is needed", $"{scope.FullName} for {scope.JobTitle} has completed the interviews.");
        else if (to is ApplicationStatus.Selected or ApplicationStatus.Backup) await NotifyAsync(tx, scope, await ApplicationAccess.HiringManagersAsync(tx, scope), "Selection decided", message);
    }

    private Task NotifyAsync(NpgsqlTransaction tx, ApplicationScope scope, IEnumerable<int> users, string title, string message) =>
        notifications.SendAsync(tx, users.Where(u => u != current.UserId), ApplicationStarter.Entity, title, message, scope.Url);

    /// <summary>
    /// Not more people are selected than positions exist. The requisition stays locked until the end, so two
    /// people confirming at the same moment cannot both take the last position.
    /// </summary>
    private static async Task DemandVacancyAsync(NpgsqlTransaction tx, ApplicationScope scope)
    {
        await VacancyService.LockAsync(tx, scope.RequisitionId);
        var counts = await VacancyService.CountsAsync(tx, scope.RequisitionId);
        var selected = await tx.Connection!.ExecuteScalarAsync<int>("SELECT count(*) FROM application a JOIN job j USING (job_id) WHERE j.requisition_id = @RequisitionId AND a.status IN ('Selected', 'Joined') AND a.application_id <> @ApplicationId",
            new { scope.RequisitionId, scope.ApplicationId }, tx);
        var positions = counts.Open + counts.Reserved + counts.Filled;
        if (selected >= positions) throw new BusinessRuleException($"{(positions == 1 ? "The only vacancy already has" : $"All {positions} vacancies already have")} a selected candidate. Return the recommendation and keep this person as backup.");
    }

    /// <summary>The most specific active template: position and grade, position, grade, then the general one. Own company first.</summary>
    private static async Task CopyRoundsAsync(NpgsqlTransaction tx, ApplicationScope scope)
    {
        await tx.Connection!.ExecuteAsync("""
            INSERT INTO application_round (application_id, line_no, round_name, round_type, is_mandatory, duration_minutes)
            SELECT @ApplicationId, r.line_no, r.round_name, r.round_type, r.is_mandatory, r.duration_minutes FROM interview_template_round r
            WHERE r.template_id = (
                SELECT t.template_id FROM interview_template t
                WHERE t.is_active AND (t.company_id IS NULL OR t.company_id = @CompanyId) AND (t.designation_id IS NULL OR t.designation_id = @DesignationId) AND (t.grade_id IS NULL OR t.grade_id = @GradeId)
                ORDER BY t.designation_id IS NULL, t.grade_id IS NULL, t.company_id IS NULL LIMIT 1)
              AND NOT EXISTS (SELECT 1 FROM application_round x WHERE x.application_id = @ApplicationId)
            """, new { scope.ApplicationId, scope.CompanyId, scope.DesignationId, scope.GradeId }, tx);
    }

    private async Task CancelInterviewsAsync(NpgsqlTransaction tx, ApplicationScope scope, string reason)
    {
        var db = tx.Connection!;
        var cancelled = (await db.QueryAsync<(int Id, DateTime StartsAt, string Round)>("""
            UPDATE interview i SET status = 'Cancelled', updated_on = now(), updated_by_user_id = @UserId, row_version = i.row_version + 1 FROM application_round r
            WHERE r.round_id = i.round_id AND i.application_id = @ApplicationId AND i.status = 'Scheduled' AND i.starts_at > now() RETURNING i.interview_id, i.starts_at, r.round_name
            """, new { scope.ApplicationId, current.UserId }, tx)).AsList();
        foreach (var interview in cancelled)
        {
            await db.ExecuteAsync("INSERT INTO interview_change (interview_id, change_type, old_starts_at, reason, created_by_user_id) VALUES (@Id, 'Cancelled', @StartsAt, @reason, @UserId)", new { interview.Id, interview.StartsAt, reason, current.UserId }, tx);
            await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Interview, $"{interview.Round} cancelled", reason);
            var panel = await db.QueryAsync<int>("SELECT u.user_id FROM interview_panel p JOIN interviewer w USING (interviewer_id) JOIN user_master u USING (employee_id) WHERE p.interview_id = @Id", new { interview.Id }, tx);
            await notifications.SendAsync(tx, panel, "Interview", "Interview cancelled", $"{scope.FullName} for {scope.JobTitle}, {Shared.Time.IndianTimeZone.Format(interview.StartsAt)}", "/Interviews");
        }
    }
}
