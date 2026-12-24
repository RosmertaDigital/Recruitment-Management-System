using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Approvals;

/// <summary>What approvers and HR do with requests: the inbox, decisions and moving a step to someone else.</summary>
public sealed class ApprovalService(DapperRepository database, ApprovalEngine engine, IEnumerable<IApprovalDocument> documents,
    AuditService audit, NotificationService notifications, CurrentUser current)
{
    // ---------------------------------------------------------------- my approvals
    /// <summary>
    /// Approvals are personal, so this covers every company: a manager may work in a different company
    /// from the people who report to them.
    /// </summary>
    public async Task<PageResult<InboxRow>> InboxAsync(InboxQuery query, CancellationToken ct = default)
    {
        const string from = $"""
            FROM approval_task t JOIN approval_request r USING (request_id) JOIN company_master c USING (company_id)
            JOIN department_master d USING (department_id) JOIN employee_master e ON e.employee_id = r.requester_employee_id
            JOIN user_master u ON u.user_id = @UserId
            WHERE CASE WHEN @Done THEN t.decided_by_user_id = @UserId AND t.status <> 'Covered' ELSE t.status = 'Pending' AND {ApprovalEngine.CanActSql} END
              AND (@Pattern::text IS NULL OR concat_ws(' ', r.document_title, e.employee_name, d.department_name) ILIKE @Pattern)
            """;
        var args = new { current.UserId, query.Done, query.Pattern, query.Limit, query.Offset };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<InboxRow>($"""
            SELECT t.task_id, r.document_type, r.document_title, r.document_url, c.company_code, d.department_name, e.employee_name AS requester_name,
                   t.step_name, t.status, r.submitted_on, t.activated_on, t.decided_on, t.comments
            {from} ORDER BY CASE WHEN @Done THEN NULL ELSE t.activated_on END, t.decided_on DESC, t.task_id LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<InboxRow>.Create(rows, total, query);
    }

    public Task DecideAsync(int taskId, ApprovalDecision decision, string? comments)
    {
        comments = TextRules.Multiline(comments);
        if (comments?.Length > 1000) throw new BusinessRuleException("Use at most 1,000 characters.", "Comments");
        if (comments is null && decision != ApprovalDecision.Approve)
            throw new BusinessRuleException(decision == ApprovalDecision.Reject ? "Enter the reason for rejecting." : "Say what needs to be clarified.", "Comments");

        return database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var (request, task) = await LockAsync(tx, taskId);
            var canAct = await db.ExecuteScalarAsync<bool>($"""
                SELECT EXISTS (SELECT 1 FROM user_master u, approval_task t JOIN approval_request r USING (request_id)
                               WHERE u.user_id = @UserId AND t.task_id = @taskId AND {ApprovalEngine.CanActSql})
                """, new { current.UserId, taskId }, tx);
            if (!canAct) throw new RecordNotFoundException();
            if (task.Status != "Pending") throw new BusinessRuleException("This step was already decided. Reload the page to see the outcome.");

            var status = decision switch { ApprovalDecision.Approve => "Approved", ApprovalDecision.Reject => "Rejected", _ => "SentBack" };
            await db.ExecuteAsync("UPDATE approval_task SET status = @status, decided_on = now(), decided_by_user_id = @UserId, comments = @comments WHERE task_id = @taskId",
                new { status, current.UserId, comments, taskId }, tx);
            await audit.WriteAsync(tx, decision switch { ApprovalDecision.Approve => AuditActions.Approved, ApprovalDecision.Reject => AuditActions.Rejected, _ => AuditActions.SentBack },
                request.DocumentType, request.DocumentId, request.DocumentTitle, request.CompanyId, new AuditChanges().Add("Step", null, task.StepName).Add("Comments", null, comments));

            if (decision == ApprovalDecision.Approve && !await engine.AdvanceAsync(tx, request.RequestId)) return;
            await db.ExecuteAsync("""
                UPDATE approval_request SET status = @status, completed_on = now() WHERE request_id = @RequestId;
                UPDATE approval_task SET status = 'Cancelled' WHERE request_id = @RequestId AND status IN ('Waiting', 'Pending');
                """, new { status, request.RequestId }, tx);
            await Handler(request).CompleteAsync(tx, new ApprovalOutcome(request.RequestId, request.DocumentId, status, current.FullName, comments));
        });
    }

    private IApprovalDocument Handler(ApprovalRequestRow request) => documents.Single(d => d.DocumentType == request.DocumentType);

    private async Task<(ApprovalRequestRow Request, ApprovalTaskRow Task)> LockAsync(NpgsqlTransaction tx, int taskId)
    {
        var db = tx.Connection!;
        const string sql = "SELECT r.* FROM approval_request r JOIN approval_task t USING (request_id) WHERE t.task_id = @taskId";
        var request = await db.QuerySingleOrDefaultAsync<ApprovalRequestRow>(sql, new { taskId }, tx) ?? throw new RecordNotFoundException();
        await Handler(request).LockAsync(tx, request.DocumentId);
        request = await db.QuerySingleAsync<ApprovalRequestRow>(sql + " FOR UPDATE OF r", new { taskId }, tx);
        var task = await db.QuerySingleAsync<ApprovalTaskRow>("SELECT * FROM approval_task WHERE task_id = @taskId", new { taskId }, tx);
        return (request, task);
    }

    // ---------------------------------------------------------------- everything in progress, for HR
    public async Task<PageResult<OpenApprovalRow>> OpenAsync(ListQuery query, CancellationToken ct = default)
    {
        current.Demand(Permissions.ApprovalsView, current.CompanyId);
        const string from = """
            FROM approval_task t JOIN approval_request r USING (request_id) JOIN department_master d USING (department_id)
            JOIN employee_master q ON q.employee_id = r.requester_employee_id
            LEFT JOIN employee_master e ON e.employee_id = t.approver_employee_id LEFT JOIN role_master l ON l.role_id = t.approver_role_id
            WHERE r.company_id = @CompanyId AND t.status = 'Pending' AND (@Scope::int[] IS NULL OR r.department_id = ANY(@Scope))
              AND (@Pattern::text IS NULL OR concat_ws(' ', r.document_title, q.employee_name, d.department_name, e.employee_name, l.role_name) ILIKE @Pattern)
            """;
        var args = new { current.CompanyId, Scope = current.Access.DepartmentScope(Permissions.ApprovalsView, current.CompanyId), query.Pattern, query.Limit, query.Offset };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<OpenApprovalRow>($"""
            SELECT t.task_id, r.document_title, r.document_url, d.department_name, q.employee_name AS requester_name, t.step_name,
                   coalesce(e.employee_name, 'Anyone with the ' || l.role_name || ' role') AS approver, t.approver_employee_id IS NOT NULL AS is_person,
                   EXISTS (SELECT 1 FROM user_master u WHERE {ApprovalEngine.CanActSql}) AS can_act, t.activated_on, t.escalated_on, t.reminder_count
            {from} ORDER BY t.activated_on, t.task_id LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<OpenApprovalRow>.Create(rows, total, query);
    }

    public bool CanReassign => current.Can(Permissions.ApprovalsManage);

    /// <summary>Moves a step to another person, for example when the approver has left. The original approver stays in the history.</summary>
    public Task ReassignAsync(ReassignForm form)
    {
        var reason = TextRules.Clean(form.Reason) ?? throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
        return database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var (request, task) = await LockAsync(tx, form.TaskId);
            if (request.CompanyId != current.CompanyId) throw new RecordNotFoundException();
            current.DemandDepartment(Permissions.ApprovalsManage, request.CompanyId, request.DepartmentId);
            if (task.Status != "Pending") throw new BusinessRuleException("This step was already decided.");
            if (task.ApproverEmployeeId is not { } from) throw new BusinessRuleException("This step belongs to a role. Give the role to another person instead.");

            const string field = nameof(form.EmployeeId);
            var person = await db.QuerySingleOrDefaultAsync<(int CompanyId, string Name, int? UserId)?>("""
                SELECT e.company_id, e.employee_name, (SELECT user_id FROM user_master u WHERE u.employee_id = e.employee_id AND u.is_active)
                FROM employee_master e WHERE e.employee_id = @EmployeeId AND e.is_active
                """, new { form.EmployeeId }, tx);
            if (person is null || !current.Access.Has(Permissions.EmployeesView, person.Value.CompanyId)) throw new BusinessRuleException("Choose an active employee.", field);
            if (person.Value.UserId is not { } userId) throw new BusinessRuleException($"{person.Value.Name} has no RMS login. Ask your administrator to add one.", field);
            if (form.EmployeeId == from) throw new BusinessRuleException("This person is already the approver.", field);
            // Otherwise one person could move an approval to themselves and then grant it.
            if (userId == current.UserId) throw new BusinessRuleException("You cannot move an approval to yourself.", field);
            if (form.EmployeeId == request.RequesterEmployeeId || userId == request.SubmittedByUserId)
                throw new BusinessRuleException("The person who raised this request cannot be made its approver.", field);

            await db.ExecuteAsync("""
                INSERT INTO approval_reassignment (task_id, from_employee_id, to_employee_id, reason, reassigned_by_user_id) VALUES (@TaskId, @from, @EmployeeId, @reason, @UserId);
                UPDATE approval_task SET approver_employee_id = @EmployeeId, activated_on = now(), last_reminded_on = NULL, escalated_on = NULL WHERE task_id = @TaskId;
                """, new { form.TaskId, from, form.EmployeeId, reason, current.UserId }, tx);
            var oldName = await db.QuerySingleAsync<string>("SELECT employee_name FROM employee_master WHERE employee_id = @from", new { from }, tx);
            await audit.WriteAsync(tx, AuditActions.Reassigned, request.DocumentType, request.DocumentId, request.DocumentTitle, request.CompanyId,
                new AuditChanges().Add($"Approver, {task.StepName}", oldName, person.Value.Name).Add("Reason", null, reason));
            await notifications.SendAsync(tx, [userId], ApprovalEngine.Category, "Approval needed", $"{request.DocumentTitle} was moved to you for a decision.", request.DocumentUrl);
        });
    }
}
