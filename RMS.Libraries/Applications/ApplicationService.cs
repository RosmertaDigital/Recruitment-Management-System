using Dapper;
using Microsoft.Extensions.Options;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.Interviews;
using RMS.Libraries.Notifications;
using RMS.Libraries.Offers;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Applications;

/// <summary>Reads applications as a table, a board, a workspace and a comparison, and adds them. ApplicationFlowService moves them.</summary>
public sealed class ApplicationService(DapperRepository database, ApplicationAccess access, ApplicationStarter starter, CandidateService candidates, AuditService audit, NotificationService notifications,
    AfterSelectionService afterSelection, IOptions<RecruitmentSettings> settings, CurrentUser current)
{
    public const int CardsPerColumn = 50;

    /// <summary>Hiring managers have no permission of their own here: they reach the applications of their requisitions.</summary>
    public bool CanList => current.Can(Permissions.ApplicationsView) || current.Can(Permissions.JobsRecruit) || (current.Company is not null && current.Can(Permissions.RequisitionsRaise));
    public bool CanAdd => current.Can(Permissions.CandidatesManage) && (current.Can(Permissions.ApplicationsManage) || current.Can(Permissions.JobsRecruit));
    public bool CanSeeCtc => current.Can(Permissions.CandidatesCtc);

    // ---------------------------------------------------------------- list and board
    private static readonly Dictionary<string, string> Sorts = new()
    {
        ["newest"] = "a.application_id", ["name"] = "lower(c.full_name)", ["job"] = "lower(j.job_title)", ["applied"] = "a.applied_on", ["stage"] = "a.status_on", ["experience"] = "p.total_experience", ["rating"] = "average_rating"
    };

    private const string RowColumns = $"""
        a.application_id, a.application_no, a.candidate_id, a.job_id, a.applied_on, a.status_on, c.candidate_no, c.full_name, j.job_no, j.job_title, p.current_designation, p.current_company, p.total_experience, p.notice_days, p.expected_ctc,
        s.recruitment_source_name AS source_name, u.full_name AS recruiter_name, {ApplicationStatus.PipelineSql} AS pipeline, a.status = 'Selected' AS is_selected,
        (SELECT min(i.starts_at) FROM interview i WHERE i.application_id = a.application_id AND i.status = 'Scheduled' AND i.ends_at > now()) AS next_interview,
        (SELECT round(avg(x.rating), 1) FROM interview i JOIN interview_feedback f USING (interview_id) JOIN interview_feedback_score x USING (feedback_id) WHERE i.application_id = a.application_id) AS average_rating,
        (SELECT count(*) FROM interview i WHERE i.application_id = a.application_id AND i.status = 'Completed')::int AS rounds_done, (SELECT count(*) FROM application_round o WHERE o.application_id = a.application_id)::int AS rounds_total,
        a.status IN ('Applied', 'ResumeScreening', 'Clarification', 'HrScreening', 'FinalSelection') AND a.status_on < now() - make_interval(days => @OverdueDays) AS is_overdue,
        EXISTS (SELECT 1 FROM application_selection z WHERE z.application_id = a.application_id AND z.status = 'Pending') AS has_recommendation
        """;

    private const string FromSql = $"""
        FROM application a JOIN candidate c USING (candidate_id) JOIN candidate_profile p ON p.candidate_id = a.candidate_id AND p.company_id = a.company_id JOIN job j USING (job_id) JOIN requisition r USING (requisition_id)
        JOIN department_master d ON d.department_id = r.department_id JOIN recruitment_source_master s ON s.recruitment_source_id = a.recruitment_source_id LEFT JOIN user_master u ON u.user_id = a.recruiter_user_id
        WHERE a.company_id = @CompanyId AND (@Statuses::text[] IS NULL OR a.status = ANY(@Statuses)) AND {ApplicationAccess.ListSql}
          AND (@Pattern::text IS NULL OR concat_ws(' ', a.application_no, c.full_name, c.candidate_no, c.email, c.mobile, j.job_no, j.job_title) ILIKE @Pattern)
          AND (@JobId::int IS NULL OR a.job_id = @JobId) AND (@Requisition::text IS NULL OR r.requisition_no ILIKE @Requisition)
          AND (@RecruiterId::int IS NULL OR a.recruiter_user_id = @RecruiterId) AND (@SourceId::int IS NULL OR a.recruitment_source_id = @SourceId)
          AND (@AppliedFrom::timestamptz IS NULL OR a.applied_on >= @AppliedFrom) AND (@AppliedTo::timestamptz IS NULL OR a.applied_on < @AppliedTo)
          AND (@Skill::text IS NULL OR EXISTS (SELECT 1 FROM candidate_skill k JOIN skill_master m USING (skill_id) WHERE k.candidate_id = a.candidate_id AND k.company_id = a.company_id AND m.skill_name ILIKE @Skill))
          AND (@MinExperience::numeric IS NULL OR p.total_experience >= @MinExperience) AND (@MaxExperience::numeric IS NULL OR p.total_experience <= @MaxExperience) AND (@MaxNotice::int IS NULL OR p.notice_days <= @MaxNotice)
          AND (@MinCtc::numeric IS NULL OR p.expected_ctc >= @MinCtc) AND (@MaxCtc::numeric IS NULL OR p.expected_ctc <= @MaxCtc)
          AND (@InterviewState::text IS NULL OR EXISTS (SELECT 1 FROM interview i WHERE i.application_id = a.application_id AND CASE @InterviewState
                WHEN 'Upcoming' THEN i.status = 'Scheduled' AND i.ends_at > now() WHEN 'Feedback' THEN i.status = 'Scheduled' AND i.ends_at <= now() ELSE i.status = @InterviewState END))
          AND (NOT @Overdue OR (a.status IN ('Applied', 'ResumeScreening', 'Clarification', 'HrScreening', 'FinalSelection') AND a.status_on < now() - make_interval(days => @OverdueDays)))
        """;

    private DynamicParameters Args(ApplicationQuery query)
    {
        if (!CanSeeCtc) (query.MinCtc, query.MaxCtc) = (null, null);
        var stage = ApplicationStatus.Pipeline.Contains(query.Stage) || query.Stage is "All" or "Active" ? query.Stage : null;
        return ApplicationAccess.ListArgs(current, new
        {
            query.Pattern, query.JobId, Requisition = ListQuery.ToPattern(query.Requisition), query.RecruiterId, query.SourceId, Skill = ListQuery.ToPattern(query.Skill), query.MinExperience, query.MaxExperience, query.MaxNotice,
            AppliedFrom = query.AppliedFrom is { } from ? Shared.Time.IndianTimeZone.ToUtc(from) : (DateTime?)null, AppliedTo = query.AppliedTo is { } to ? Shared.Time.IndianTimeZone.ToUtc(to.AddDays(1)) : (DateTime?)null,
            query.MinCtc, query.MaxCtc, InterviewState = query.InterviewState is "Upcoming" or "Feedback" or "Completed" or "NoShow" ? query.InterviewState : null, query.Overdue, settings.Value.OverdueDays,
            Stage = stage, Statuses = ApplicationStatus.StatusesOf(stage), IsDerived = ApplicationStatus.IsDerived(stage), query.Limit, query.Offset
        });
    }

    /// <summary>Only a stage that is worked out needs this; the others are found by status. Comparing every stage made PostgreSQL expect a few rows where there were thousands.</summary>
    private const string StageSql = "(NOT @IsDerived OR x.pipeline = @Stage)";

    public async Task<PageResult<ApplicationRow>> ListAsync(ApplicationQuery query, CancellationToken ct = default)
    {
        _ = current.CompanyId;
        if (!CanList) throw new ForbiddenException();
        var args = Args(query);
        var total = await database.QuerySingleOrDefaultAsync<long>($"SELECT count(*) FROM (SELECT {ApplicationStatus.PipelineSql} AS pipeline, a.status = 'Selected' AS is_selected {FromSql}) x WHERE {StageSql}", args, ct);
        if (string.IsNullOrEmpty(query.Sort)) query.Desc = true;
        // The sort column must exist outside the inner query, so it travels with it under a fixed name.
        var sort = query.Sort == "rating" ? "0" : query.OrderBy(Sorts, "newest").Split(' ')[0];
        var rows = await database.QueryAsync<ApplicationRow>($"""
            SELECT x.* FROM (SELECT {RowColumns}, {sort} AS sort_key {FromSql}) x WHERE {StageSql}
            ORDER BY {(query.Sort == "rating" ? "x.average_rating" : "x.sort_key")} {(query.Desc ? "DESC" : "ASC")} NULLS LAST, x.application_id DESC LIMIT @Limit OFFSET @Offset
            """, args, ct);
        if (!CanSeeCtc) rows.ForEach(r => r.ExpectedCtc = null);
        return PageResult<ApplicationRow>.Create(rows, total, query);
    }

    /// <summary>Every column with its newest cards. Busy columns show the first 50 and the full count.</summary>
    public async Task<List<BoardColumn>> BoardAsync(ApplicationQuery query, CancellationToken ct = default)
    {
        _ = current.CompanyId;
        if (!CanList) throw new ForbiddenException();
        query.Stage = null;
        var rows = await database.QueryAsync<(string Column, int Total, int ApplicationId)>($"""
            SELECT stage, total::int, application_id FROM (
                SELECT {ApplicationStatus.ColumnSql} AS stage, x.application_id,
                       count(*) OVER w AS total, row_number() OVER (w ORDER BY x.status_on DESC, x.application_id DESC) AS place
                FROM (SELECT a.application_id, a.status_on, {ApplicationStatus.PipelineSql} AS pipeline, a.status = 'Selected' AS is_selected {FromSql}) x WHERE {StageSql}
                WINDOW w AS (PARTITION BY {ApplicationStatus.ColumnSql})) y WHERE place <= {CardsPerColumn}
            """, Args(query), ct);
        var cards = (await database.QueryAsync<ApplicationRow>($"SELECT {RowColumns} {FromSql} AND a.application_id = ANY(@Ids) ORDER BY a.status_on DESC, a.application_id DESC",
            WithIds(Args(query), rows.Select(r => r.ApplicationId).ToArray()), ct)).ToLookup(c => ApplicationStatus.Column(c.Pipeline));
        var totals = rows.GroupBy(r => r.Column).ToDictionary(g => g.Key, g => g.First().Total);
        foreach (var card in cards.SelectMany(c => c)) card.ExpectedCtc = null; // Cards are seen over the shoulder.
        return ApplicationStatus.Board.Select(stage => new BoardColumn { Stage = stage, Cards = [.. cards[stage]], Total = totals.GetValueOrDefault(stage) }).ToList();
    }

    private static DynamicParameters WithIds(DynamicParameters args, int[] ids)
    {
        args.Add("Ids", ids);
        return args;
    }

    /// <summary>Jobs that have applications this user can see, for the filter. Jobs that closed over a year ago are found by searching for their number.</summary>
    public Task<List<SelectOption>> JobFilterAsync(int? selected = null, CancellationToken ct = default) => !CanList ? Task.FromResult(new List<SelectOption>()) : database.QueryAsync<SelectOption>($"""
        SELECT j.job_id AS id, j.job_title || ' (' || j.job_no || ')' AS name FROM job j JOIN requisition r USING (requisition_id) JOIN department_master d ON d.department_id = r.department_id
        WHERE j.company_id = @CompanyId AND (j.status NOT IN ('Closed', 'Cancelled') OR coalesce(j.closed_on, j.updated_on, j.created_on) > now() - interval '1 year' OR j.job_id = @selected)
          AND EXISTS (SELECT 1 FROM application a WHERE a.job_id = j.job_id AND {ApplicationAccess.ListSql}) ORDER BY name
        """, ApplicationAccess.ListArgs(current, new { selected }), ct);

    public Task<List<SelectOption>> RecruiterFilterAsync(CancellationToken ct = default) => !CanList ? Task.FromResult(new List<SelectOption>()) : database.QueryAsync<SelectOption>($"""
        SELECT DISTINCT u.user_id AS id, u.full_name AS name FROM application a JOIN user_master u ON u.user_id = a.recruiter_user_id JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) JOIN department_master d ON d.department_id = r.department_id
        WHERE a.company_id = @CompanyId AND {ApplicationAccess.ListSql} ORDER BY name
        """, ApplicationAccess.ListArgs(current), ct);

    // ---------------------------------------------------------------- adding
    /// <summary>Open jobs to which this user may add candidates.</summary>
    public Task<List<SelectOption>> OpenJobsAsync(CancellationToken ct = default) => !CanAdd ? Task.FromResult(new List<SelectOption>()) : database.QueryAsync<SelectOption>("""
        SELECT j.job_id AS id, j.job_title || ' (' || j.job_no || ')' AS name FROM job j JOIN requisition r USING (requisition_id)
        WHERE j.company_id = @CompanyId AND j.status = 'Open' AND ((@CanManage AND (@Scope::int[] IS NULL OR r.department_id = ANY(@Scope)))
              OR (@CanRecruit AND EXISTS (SELECT 1 FROM job_recruiter x WHERE x.job_id = j.job_id AND x.user_id = @UserId))) ORDER BY 2
        """, new
    {
        current.CompanyId, current.UserId, CanManage = current.Can(Permissions.ApplicationsManage), CanRecruit = current.Can(Permissions.JobsRecruit), Scope = current.Access.DepartmentScope(Permissions.ApplicationsManage, current.CompanyId)
    }, ct);

    public async Task<int> AddAsync(AddApplicationForm form)
    {
        if (!CanAdd) throw new ForbiddenException();
        _ = await candidates.GetFormAsync(form.CandidateId); // Checks that this user reaches the candidate.
        return await DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(tx => starter.StartAsync(tx, new NewApplication(form.JobId!.Value, form.CandidateId, form.SourceId!.Value, form.SourceEmployeeId, EarlyReason: form.EarlyReason))));
    }

    // ---------------------------------------------------------------- workspace
    private sealed class HeaderRow
    {
        public string Pipeline { get; set; } = "";
        public DateTime StatusOn { get; set; }
        public DateTime AppliedOn { get; set; }
        public string? StatusNote { get; set; }
        public string? ClosingReason { get; set; }
        public string SourceName { get; set; } = "";
        public string? SourceEmployeeName { get; set; }
        public string? RecruiterName { get; set; }
        public string DepartmentName { get; set; } = "";
        public string RequesterName { get; set; } = "";
        public string? HeadName { get; set; }
        public string Qualification { get; set; } = "";
        public string Skills { get; set; } = "";
        public decimal MinExperience { get; set; }
        public decimal? MaxExperience { get; set; }
        public string Recruiters { get; set; } = "";
    }

    public async Task<ApplicationDetail> DetailAsync(int id, CancellationToken ct = default) => await LoadAsync(await access.FindAsync(id, ct), true, ct);

    private async Task<ApplicationDetail> LoadAsync(ApplicationScope scope, bool withTimeline, CancellationToken ct)
    {
        var id = scope.ApplicationId;
        var h = (await database.QuerySingleOrDefaultAsync<HeaderRow>($"""
            SELECT {ApplicationStatus.PipelineSql} AS pipeline, a.status_on, a.applied_on, a.status_note, z.closing_reason_name AS closing_reason, s.recruitment_source_name AS source_name, w.employee_name AS source_employee_name, u.full_name AS recruiter_name,
                   d.department_name, q.employee_name AS requester_name, e.employee_name AS head_name, j.qualification, j.skills, j.min_experience, j.max_experience,
                   coalesce((SELECT string_agg(ru.full_name, ', ' ORDER BY ru.full_name) FROM job_recruiter jr JOIN user_master ru USING (user_id) WHERE jr.job_id = a.job_id), '') AS recruiters
            FROM application a JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) JOIN department_master d ON d.department_id = r.department_id JOIN employee_master q ON q.employee_id = r.requester_employee_id
            JOIN recruitment_source_master s ON s.recruitment_source_id = a.recruitment_source_id LEFT JOIN employee_master w ON w.employee_id = a.source_employee_id LEFT JOIN employee_master e ON e.employee_id = d.head_employee_id
            LEFT JOIN user_master u ON u.user_id = a.recruiter_user_id LEFT JOIN closing_reason_master z ON z.closing_reason_id = a.closing_reason_id
            WHERE a.application_id = @id
            """, new { id }, ct))!;
        var person = (await CandidateService.LoadProfileAsync(database, scope.CandidateId, scope.CompanyId, ct))!;
        if (!scope.CanSeeCtc) (person.CurrentCtc, person.ExpectedCtc) = (null, null);
        if (!scope.CanSeeContact) (person.Email, person.Mobile) = (null, null);
        person.CanSeeCtc = scope.CanSeeCtc;

        var d = new ApplicationDetail
        {
            Scope = scope, Candidate = person, Pipeline = h.Pipeline, StatusOn = h.StatusOn, AppliedOn = h.AppliedOn, StatusNote = h.StatusNote, ClosingReason = h.ClosingReason, SourceName = h.SourceName,
            SourceEmployeeName = h.SourceEmployeeName, RecruiterName = h.RecruiterName, DepartmentName = h.DepartmentName, RequesterName = h.RequesterName, HeadName = h.HeadName,
            RequiredQualification = h.Qualification, RequiredSkills = h.Skills, RequiredMinExperience = h.MinExperience, RequiredMaxExperience = h.MaxExperience,
            Screenings = await database.QueryAsync<ScreeningRow>("SELECT s.*, u.full_name AS created_by_name FROM application_screening s JOIN user_master u ON u.user_id = s.created_by_user_id WHERE s.application_id = @id ORDER BY s.screening_id DESC", new { id }, ct),
            Rounds = [.. (await InterviewReader.RoundsAsync(database, [id], current.EmployeeId, ct))[id]],
            Selections = await database.QueryAsync<SelectionRow>("""
                SELECT s.*, u.full_name AS recommended_by_name, x.full_name AS decided_by_name FROM application_selection s JOIN user_master u ON u.user_id = s.recommended_by_user_id
                LEFT JOIN user_master x ON x.user_id = s.decided_by_user_id WHERE s.application_id = @id ORDER BY s.selection_id DESC
                """, new { id }, ct),
            Timeline = withTimeline ? await CandidateTimeline.ForApplicationAsync(database, id, ct) : []
        };
        if (!scope.CanSeeCtc) foreach (var s in d.Screenings) (s.ExpectedCtc, s.CtcFit) = (null, null);
        if (withTimeline) d.AfterSelection = await afterSelection.SummaryAsync(scope, ct);
        d.Actions = AvailableActions(d);
        d.Missing = Missing(d);
        (d.NextStep, d.Responsible) = Next(d, h.RecruiterName ?? (h.Recruiters.Length > 0 ? h.Recruiters : "HR"));
        return d;
    }

    /// <summary>What this user may start now. The flow service checks everything again when it happens.</summary>
    private HashSet<string> AvailableActions(ApplicationDetail d)
    {
        var s = d.Scope;
        if (s.CompanyId != current.Company?.CompanyId && !s.IsHiringManager) return [];
        return ApplicationActions.For(s, d.Pending is not null).Where(a => s.JobStatus == "Open" || !ApplicationRules.NeedsOpenJob(a)).ToHashSet();
    }

    private static List<string> Missing(ApplicationDetail d)
    {
        var missing = new List<string>();
        if (ApplicationStatus.IsEnded(d.Scope.Status)) return missing;
        if (d.Scope.JobStatus != "Open") missing.Add("The job is not open. Applications can only be stopped until it is opened again.");
        if (d.Candidate.Consent is null) missing.Add("Consent is not recorded. It is needed before interviews.");
        if (d.Candidate.Resume is null) missing.Add("No resume is uploaded.");
        if (d.Scope.Status == ApplicationStatus.Interview)
        {
            foreach (var round in d.Rounds.Where(r => r.IsMandatory && !r.IsDone))
                missing.Add(round.Live is null ? $"{round.RoundName} is not scheduled." : round.Live.EndsAt > DateTime.UtcNow ? $"{round.RoundName} is on {round.Live.When}."
                    : $"{round.RoundName}: feedback from {string.Join(", ", round.Live.Panel.Where(p => p.IsMandatory && p.FeedbackId is null).Select(p => p.EmployeeName))} is missing.");
            if (d.Rounds.Count == 0) missing.Add("No interview round is set up. Add one.");
        }
        return missing;
    }

    private static (string Step, string Who) Next(ApplicationDetail d, string recruiter)
    {
        var managers = d.HeadName is null || d.HeadName == d.RequesterName ? d.RequesterName : $"{d.RequesterName} or {d.HeadName}";
        return d.Scope.Status switch
        {
            ApplicationStatus.Applied => ("Start screening", recruiter),
            ApplicationStatus.ResumeScreening => ("Screen the resume", recruiter),
            ApplicationStatus.Clarification => ("Get the missing information from the candidate", recruiter),
            ApplicationStatus.HrScreening => ("Speak with the candidate and complete HR screening", recruiter),
            ApplicationStatus.Interview when d.Rounds.FirstOrDefault(r => r.Live is { Status: "Scheduled" } live && live.EndsAt <= DateTime.UtcNow) is { Live: { } late } =>
                ("Submit interview feedback", string.Join(", ", late.Panel.Where(p => p.FeedbackId is null).Select(p => p.EmployeeName))),
            ApplicationStatus.Interview when d.Rounds.FirstOrDefault(r => r.Live is { Status: "Scheduled" }) is { } next => ($"{next.RoundName} on {next.Live!.When}", string.Join(", ", next.Live.Panel.Select(p => p.EmployeeName))),
            ApplicationStatus.Interview when d.Rounds.FirstOrDefault(r => r.IsMandatory && !r.IsDone) is { } open => ($"Schedule {open.RoundName.ToLowerInvariant()}", recruiter),
            ApplicationStatus.Interview => ("Move to final selection, or add another round", recruiter),
            ApplicationStatus.FinalSelection => d.Pending is null ? ("Recommend a decision", managers) : ("Confirm or return the recommendation", "HR"),
            ApplicationStatus.Selected => d.Pipeline switch
            {
                ApplicationStatus.SalaryApproval => ("Approve the proposed salary", "The approvers"), ApplicationStatus.ManagementApproval => ("Approve the hire", "HR and management"),
                ApplicationStatus.OfferPreparation => ("Prepare and release the LOI", "HR"), ApplicationStatus.LoiReleased => ("Get the answer to the LOI", "HR"), ApplicationStatus.LoiAccepted => ("Prepare and release the offer letter", "HR"),
                ApplicationStatus.OfferReleased => ("Get the answer to the offer letter", "HR"), ApplicationStatus.JoiningPending => (d.AfterSelection?.JoiningDate is { } day ? $"Joining on {day:dd MMM yyyy}. Complete the documents and the checklist" : "Complete the documents before joining", "HR"), _ => ("Collect the documents and propose the salary", "HR")
            },
            ApplicationStatus.Backup => ("Kept in reserve", "HR"),
            ApplicationStatus.OnHold => ("Resume when hiring can continue", recruiter),
            _ => ("", "")
        };
    }

    public async Task<(Stream Content, StoredFile File)> OpenResumeAsync(int id, int? resumeId, CancellationToken ct = default)
    {
        var scope = await access.FindAsync(id, ct);
        return await candidates.OpenResumeAsync(scope.CandidateId, scope.CompanyId, resumeId, ct);
    }

    public async Task<string?> ResumeTextAsync(int id, int resumeId, CancellationToken ct = default)
    {
        var scope = await access.FindAsync(id, ct);
        return await candidates.ResumeTextAsync(scope.CandidateId, scope.CompanyId, resumeId, ct);
    }

    // ---------------------------------------------------------------- small changes
    public async Task<List<SelectOption>> RecruiterOptionsAsync(int id, CancellationToken ct = default)
    {
        var scope = await access.FindAsync(id, ct);
        ApplicationAccess.DemandWork(scope);
        return await database.QueryAsync<SelectOption>("SELECT u.user_id AS id, u.full_name AS name FROM job_recruiter JOIN user_master u USING (user_id) WHERE job_id = @JobId AND u.is_active ORDER BY u.full_name", new { scope.JobId }, ct);
    }

    public Task AssignAsync(int id, int? userId) => database.InTransactionAsync(async tx =>
    {
        var db = tx.Connection!;
        var scope = await access.LockAsync(tx, id);
        ApplicationAccess.DemandWork(scope);
        if (userId == scope.RecruiterUserId) return;
        var name = await db.QuerySingleOrDefaultAsync<string?>("SELECT u.full_name FROM job_recruiter JOIN user_master u USING (user_id) WHERE job_id = @JobId AND u.user_id = @userId AND u.is_active", new { scope.JobId, userId }, tx)
            ?? throw new BusinessRuleException("Choose a recruiter of this job.", "UserId");
        await db.ExecuteAsync("UPDATE application SET recruiter_user_id = @userId, updated_on = now(), updated_by_user_id = @Me, row_version = row_version + 1 WHERE application_id = @id", new { id, userId, Me = current.UserId }, tx);
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Assignment, $"Assigned to {name}");
        await audit.WriteAsync(tx, AuditActions.Reassigned, ApplicationStarter.Entity, id, scope.Title, scope.CompanyId, new AuditChanges().Add("Recruiter", null, name));
        await notifications.SendAsync(tx, new[] { userId!.Value }.Where(u => u != current.UserId), ApplicationStarter.Entity, "Application assigned to you", $"{scope.FullName} · {scope.JobTitle}", scope.Url);
    });

    /// <summary>Recruiters and hiring managers can both write notes; everybody who reads the application sees them.</summary>
    public Task AddNoteAsync(int id, string? note)
    {
        var text = TextRules.Multiline(note) ?? throw new BusinessRuleException("Write the note.", "Note");
        if (text.Length > 2000) throw new BusinessRuleException("Use at most 2,000 characters.", "Note");
        return database.InTransactionAsync(async tx =>
        {
            var scope = await access.LockAsync(tx, id);
            if (!scope.CanWork && !scope.IsHiringManager) throw new ForbiddenException();
            await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Note, "Note", text);
        });
    }

    // ---------------------------------------------------------------- comparison
    /// <summary>Two to four applications for the same job, side by side.</summary>
    public async Task<List<ComparedCandidate>> CompareAsync(int[] ids, CancellationToken ct = default)
    {
        ids = ids.Distinct().ToArray();
        if (ids.Length is < 2 or > 4) throw new BusinessRuleException("Choose two to four candidates to compare.");
        var result = new List<ComparedCandidate>();
        foreach (var id in ids)
        {
            var d = await LoadAsync(await access.FindAsync(id, ct), false, ct);
            if (result.Count > 0 && result[0].Detail.Scope.JobId != d.Scope.JobId) throw new BusinessRuleException("Only candidates for the same job can be compared.");
            var feedback = d.Rounds.SelectMany(r => r.Interviews).SelectMany(i => i.Panel).Where(p => p.FeedbackId is not null && !p.IsHidden).ToList();
            var scores = feedback.SelectMany(f => f.Scores).ToList();
            result.Add(new ComparedCandidate
            {
                Detail = d, AverageRating = scores.Count == 0 ? null : Math.Round((decimal)scores.Average(s => s.Rating), 1),
                Ratings = scores.GroupBy(s => s.CriterionName).ToDictionary(g => g.Key, g => Math.Round((decimal)g.Average(s => s.Rating), 1)),
                Recommendations = feedback.GroupBy(f => f.Recommendation!).ToDictionary(g => g.Key, g => g.Count())
            });
        }
        return result;
    }
}

/// <summary>Combines the stage rules with what the person may do.</summary>
public static class ApplicationActions
{
    public static IEnumerable<string> For(ApplicationScope s, bool hasRecommendation)
    {
        foreach (var action in new[] { ApplicationAction.Start, ApplicationAction.ScreenResume, ApplicationAction.InformationReceived, ApplicationAction.ScreenHr, ApplicationAction.Schedule, ApplicationAction.Finalise,
                     ApplicationAction.Recommend, ApplicationAction.Decide, ApplicationAction.Promote, ApplicationAction.Resume, ApplicationAction.Hold, ApplicationAction.Reject, ApplicationAction.Withdraw, ApplicationAction.Reopen })
        {
            if (!ApplicationRules.Can(s.Status, action)) continue;
            if (action == ApplicationAction.Recommend && hasRecommendation || action == ApplicationAction.Decide && !hasRecommendation) continue;
            if (IsAllowed(s, action)) yield return action;
        }
    }

    /// <summary>From final selection on, only the people who decide the selection may end it with a rejection.</summary>
    public static bool IsAllowed(ApplicationScope s, string action) => action switch
    {
        ApplicationAction.Recommend => s.IsHiringManager,
        ApplicationAction.Decide or ApplicationAction.Promote => s.CanSelect,
        ApplicationAction.Reopen => s.CanOverride,
        ApplicationAction.Reject => (s.PausedFrom ?? s.Status) is ApplicationStatus.FinalSelection or ApplicationStatus.Selected or ApplicationStatus.Backup ? s.CanSelect : s.CanWork,
        _ => s.CanWork
    };
}
