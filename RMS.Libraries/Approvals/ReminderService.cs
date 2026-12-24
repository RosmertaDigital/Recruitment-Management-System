using Dapper;
using Microsoft.Extensions.Options;
using RMS.Dapper;
using RMS.Libraries.Candidates;
using RMS.Libraries.Notifications;
using RMS.Libraries.Offers;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Approvals;

/// <summary>The "Reminders" section.</summary>
public sealed class ReminderSettings
{
    /// <summary>How often the site looks for overdue work. 0 turns it off.</summary>
    public int CheckEveryMinutes { get; set; } = 60;

    /// <summary>An approved requisition with open vacancies is brought back for review this often.</summary>
    public int UnfilledReviewDays { get; set; } = 45;
}

public sealed record ReminderResult(int Reminders, int Escalations, int UnfilledReviews, int FeedbackReminders = 0, int ExpiredLetters = 0, int JoiningReminders = 0);

/// <summary>
/// Reminds approvers, escalates late approvals, asks HR to review unfilled requisitions and ends letters without an answer. What was
/// sent is stored on the record, so a restart or a second server never sends it twice.
/// </summary>
public sealed class ReminderService(DapperRepository database, NotificationService notifications, IOptions<ReminderSettings> settings, IOptions<RecruitmentSettings> recruitment)
{
    private const long ReminderLock = 7_265_734;

    private sealed class DueTask
    {
        public int TaskId { get; set; }
        public int CompanyId { get; set; }
        public int DepartmentId { get; set; }
        public string DocumentTitle { get; set; } = "";
        public string DocumentUrl { get; set; } = "";
        public string StepName { get; set; } = "";
        public string Approver { get; set; } = "";
        public int WaitingDays { get; set; }
        public int? EscalationRoleId { get; set; }
    }

    private sealed class DueFeedback
    {
        public int InterviewId { get; set; }
        public int InterviewerId { get; set; }
        public int UserId { get; set; }
        public string FullName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public string RoundName { get; set; } = "";
    }

    private sealed class DueJoining
    {
        public int JoiningId { get; set; }
        public int ApplicationId { get; set; }
        public int CompanyId { get; set; }
        public int DepartmentId { get; set; }
        public int? RecruiterUserId { get; set; }
        public string FullName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public DateOnly JoiningDate { get; set; }
        public int Missing { get; set; }
    }

    private sealed class Unfilled
    {
        public int RequisitionId { get; set; }
        public int CompanyId { get; set; }
        public int DepartmentId { get; set; }
        public string RequisitionNo { get; set; } = "";
        public int OpenCount { get; set; }
        public int? RequesterUserId { get; set; }
    }

    public Task<ReminderResult> RunAsync(CancellationToken ct = default) => database.InTransactionAsync(async tx =>
    {
        var db = tx.Connection!;
        if (!await db.ExecuteScalarAsync<bool>("SELECT pg_try_advisory_xact_lock(@ReminderLock)", new { ReminderLock }, tx)) return new ReminderResult(0, 0, 0);

        const string due = """
            SELECT t.task_id, r.company_id, r.department_id, r.document_title, r.document_url, t.step_name, s.escalation_role_id,
                   coalesce(e.employee_name, l.role_name) AS approver, extract(day FROM now() - t.activated_on)::int AS waiting_days
            FROM approval_task t JOIN approval_request r USING (request_id) JOIN approval_workflow_step s USING (step_id)
            LEFT JOIN employee_master e ON e.employee_id = t.approver_employee_id LEFT JOIN role_master l ON l.role_id = t.approver_role_id
            WHERE t.status = 'Pending'
            """;
        // SKIP LOCKED: a task being decided this moment needs no reminder.
        var reminders = (await db.QueryAsync<DueTask>(due + " AND coalesce(t.last_reminded_on, t.activated_on) <= now() - make_interval(days => s.reminder_days) ORDER BY t.task_id FOR UPDATE OF t SKIP LOCKED", transaction: tx)).AsList();
        foreach (var task in reminders)
        {
            var users = await db.QueryAsync<int>($"SELECT u.user_id FROM user_master u, approval_task t JOIN approval_request r USING (request_id) WHERE t.task_id = @TaskId AND {ApprovalEngine.CanActSql}", new { task.TaskId }, tx);
            await notifications.SendAsync(tx, users, ApprovalEngine.Category, "Approval reminder", $"{task.DocumentTitle} has waited {Days(task.WaitingDays)} for your decision.", task.DocumentUrl);
            await db.ExecuteAsync("UPDATE approval_task SET last_reminded_on = now(), reminder_count = reminder_count + 1 WHERE task_id = @TaskId", new { task.TaskId }, tx);
        }

        var escalations = (await db.QueryAsync<DueTask>(due + " AND t.escalated_on IS NULL AND t.activated_on <= now() - make_interval(days => s.escalation_days) ORDER BY t.task_id FOR UPDATE OF t SKIP LOCKED", transaction: tx)).AsList();
        foreach (var task in escalations)
        {
            var users = await db.QueryAsync<int>("SELECT user_id FROM user_master WHERE user_holds_role(user_id, @EscalationRoleId, @CompanyId, @DepartmentId)", new { task.EscalationRoleId, task.CompanyId, task.DepartmentId }, tx);
            await notifications.SendAsync(tx, users, ApprovalEngine.Category, "Approval is late", $"{task.DocumentTitle} has waited {Days(task.WaitingDays)} for {task.Approver} ({task.StepName}).", task.DocumentUrl);
            await db.ExecuteAsync("UPDATE approval_task SET escalated_on = now() WHERE task_id = @TaskId", new { task.TaskId }, tx);
        }

        var unfilled = (await db.QueryAsync<Unfilled>("""
            SELECT r.requisition_id, r.company_id, r.department_id, r.requisition_no,
                   (SELECT count(*) FROM vacancy v WHERE v.requisition_id = r.requisition_id AND v.status = 'Open')::int AS open_count,
                   (SELECT user_id FROM user_master u WHERE u.employee_id = r.requester_employee_id) AS requester_user_id
            FROM requisition r
            WHERE r.status IN ('Approved', 'PartlyClosed') AND coalesce(r.unfilled_reminded_on, r.approved_on) <= now() - make_interval(days => @UnfilledReviewDays)
              AND EXISTS (SELECT 1 FROM vacancy v WHERE v.requisition_id = r.requisition_id AND v.status = 'Open')
            ORDER BY r.requisition_id FOR UPDATE OF r SKIP LOCKED
            """, new { settings.Value.UnfilledReviewDays }, tx)).AsList();
        foreach (var item in unfilled)
        {
            var users = (await db.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.RequisitionsManage, item.CompanyId, item.DepartmentId }, tx)).ToList();
            if (item.RequesterUserId is { } requester) users.Add(requester);
            await notifications.SendAsync(tx, users, "Requisition", "Review an unfilled requisition",
                $"{item.RequisitionNo} still has {item.OpenCount} open vacanc{(item.OpenCount == 1 ? "y" : "ies")}. Keep hiring, or close what is no longer needed.", $"/Requisitions/Details/{item.RequisitionId}");
            await db.ExecuteAsync("UPDATE requisition SET unfilled_reminded_on = now() WHERE requisition_id = @RequisitionId", new { item.RequisitionId }, tx);
        }
        var feedback = recruitment.Value.FeedbackReminderDays <= 0 ? [] : (await db.QueryAsync<DueFeedback>("""
            SELECT p.interview_id, p.interviewer_id, u.user_id, c.full_name, j.job_title, o.round_name
            FROM interview_panel p JOIN interview i USING (interview_id) JOIN interviewer w USING (interviewer_id) JOIN user_master u USING (employee_id) JOIN application_round o USING (round_id)
            JOIN application a ON a.application_id = i.application_id JOIN candidate c USING (candidate_id) JOIN job j USING (job_id)
            WHERE i.status = 'Scheduled' AND p.is_mandatory AND a.status = 'Interview' AND coalesce(p.last_reminded_on, i.ends_at) <= now() - make_interval(days => @FeedbackReminderDays)
              AND NOT EXISTS (SELECT 1 FROM interview_feedback f WHERE f.interview_id = p.interview_id AND f.interviewer_id = p.interviewer_id)
            ORDER BY p.interview_id, p.interviewer_id FOR UPDATE OF p SKIP LOCKED
            """, new { recruitment.Value.FeedbackReminderDays }, tx)).AsList();
        foreach (var item in feedback)
        {
            await notifications.SendAsync(tx, [item.UserId], "Interview", "Your interview feedback is missing", $"{item.FullName} for {item.JobTitle}: {item.RoundName}", $"/Interviews/Feedback/{item.InterviewId}");
            await db.ExecuteAsync("UPDATE interview_panel SET last_reminded_on = now() WHERE interview_id = @InterviewId AND interviewer_id = @InterviewerId", new { item.InterviewId, item.InterviewerId }, tx);
        }

        // Once shortly before the day, and afterwards every second day until HR says what happened.
        var joinings = recruitment.Value.JoiningReminderDays <= 0 ? [] : (await db.QueryAsync<DueJoining>("""
            SELECT g.joining_id, g.application_id, g.company_id, r.department_id, a.recruiter_user_id, c.full_name, j.job_title, g.joining_date,
                   (SELECT count(*) FROM application_document d WHERE d.application_id = g.application_id AND d.is_required AND d.status NOT IN ('Verified', 'Waived'))::int AS missing
            FROM joining g JOIN application a USING (application_id) JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN requisition r USING (requisition_id)
            WHERE g.status = 'Planned' AND a.status = 'Selected'
              AND ((g.last_reminded_on IS NULL AND g.joining_date <= @Today + @JoiningReminderDays) OR (g.joining_date < @Today AND g.last_reminded_on < now() - interval '2 days'))
            ORDER BY g.joining_id FOR UPDATE OF g SKIP LOCKED
            """, new { IndianTimeZone.Today, recruitment.Value.JoiningReminderDays }, tx)).AsList();
        foreach (var item in joinings)
        {
            var users = (await db.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.JoiningManage, item.CompanyId, item.DepartmentId }, tx)).ToList();
            if (item.RecruiterUserId is { } recruiter) users.Add(recruiter);
            var (title, text) = item.JoiningDate < IndianTimeZone.Today ? ("Confirm the joining", $"{item.FullName} was expected as {item.JobTitle} on {item.JoiningDate:dd MMM yyyy}. Confirm the joining, move the date or record that the person did not come.")
                : ("A new colleague joins soon", $"{item.FullName} joins as {item.JobTitle} on {item.JoiningDate:dd MMM yyyy}.{(item.Missing == 0 ? "" : $" {item.Missing} required document{(item.Missing == 1 ? " is" : "s are")} not verified yet.")}");
            await notifications.SendAsync(tx, users.Distinct(), "Joining", title, text, $"/Joining/Details/{item.ApplicationId}");
            await db.ExecuteAsync("UPDATE joining SET last_reminded_on = now() WHERE joining_id = @JoiningId", new { item.JoiningId }, tx);
        }

        // An uploaded file nobody confirmed holds personal data, so it does not stay.
        await CandidateImportService.DiscardAsync(tx, "created_on < now() - interval '2 days'", new { });
        return new ReminderResult(reminders.Count, escalations.Count, unfilled.Count, feedback.Count, await OfferService.ExpireAsync(tx, notifications), joinings.Count);
    }, ct);

    private static string Days(int days) => days == 1 ? "1 day" : $"{days} days";
}
