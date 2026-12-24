using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Approvals;

/// <summary>
/// A module whose documents need approval. The engine knows nothing about requisitions or offers; it
/// calls back here, in the same transaction, when a request ends.
/// </summary>
public interface IApprovalDocument
{
    string DocumentType { get; }

    /// <summary>Locks the document row. Always taken before the approval rows, so two actions cannot deadlock.</summary>
    Task LockAsync(NpgsqlTransaction tx, int documentId);

    Task CompleteAsync(NpgsqlTransaction tx, ApprovalOutcome outcome);
}

/// <summary>
/// The shared approval engine: starts a request from the current workflow version, moves it from step
/// to step, and reads its history. Callers check access to the document; ApprovalService checks the approver.
/// </summary>
public sealed class ApprovalEngine(DapperRepository database, NotificationService notifications, CurrentUser current)
{
    public const string Category = "Approval";

    /// <summary>Creates the approval steps this document needs and notifies the first approvers.</summary>
    public async Task<int> SubmitAsync(NpgsqlTransaction tx, ApprovalSubmission document)
    {
        var db = tx.Connection!;
        var workflow = await db.QuerySingleOrDefaultAsync<int?>("SELECT workflow_id FROM approval_workflow WHERE workflow_code = @WorkflowCode AND is_current", new { document.WorkflowCode }, tx)
            ?? throw new BusinessRuleException("No approval workflow is set up. Ask your administrator.");
        var steps = (await LoadStepsAsync(db, [workflow], tx)).Where(s => ApprovalRules.Applies(s, document.Facts)).ToList();
        if (steps.Count == 0) throw new BusinessRuleException("The approval workflow has no step for this request. Ask your administrator.");

        var requestId = await db.QuerySingleAsync<int>("""
            INSERT INTO approval_request (company_id, department_id, document_type, document_id, document_title, document_url, workflow_id, requester_employee_id, submitted_by_user_id)
            VALUES (@CompanyId, @DepartmentId, @DocumentType, @DocumentId, @Title, @Url, @workflow, @RequesterEmployeeId, @UserId) RETURNING request_id
            """, new { document.CompanyId, document.DepartmentId, document.DocumentType, document.DocumentId, document.Title, document.Url, workflow, document.RequesterEmployeeId, current.UserId }, tx);
        foreach (var step in steps)
        {
            var employeeId = await ResolveApproverAsync(tx, step, document);
            await db.ExecuteAsync("""
                INSERT INTO approval_task (request_id, step_id, step_no, step_name, approver_employee_id, approver_role_id)
                VALUES (@requestId, @StepId, @StepNo, @StepName, @employeeId, @ApproverRoleId)
                """, new { requestId, step.StepId, step.StepNo, step.StepName, employeeId, step.ApproverRoleId }, tx);
        }
        await AdvanceAsync(tx, requestId);
        return requestId;
    }

    /// <summary>
    /// Finds the person now and refuses to start when somebody is missing: a request that nobody can
    /// decide would wait forever without anyone noticing.
    /// </summary>
    private static async Task<int?> ResolveApproverAsync(NpgsqlTransaction tx, WorkflowStep step, ApprovalSubmission document)
    {
        var db = tx.Connection!;
        if (step.ApproverType == ApproverTypes.Role)
        {
            var hasHolder = await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM user_master WHERE user_holds_role(user_id, @ApproverRoleId, @CompanyId, @DepartmentId))",
                new { step.ApproverRoleId, document.CompanyId, document.DepartmentId }, tx);
            if (!hasHolder) throw new BusinessRuleException($"Nobody holds the {step.ApproverRoleName} role for this company, so the {step.StepName} step cannot be approved. Ask your administrator.");
            return null;
        }

        var isManager = step.ApproverType == ApproverTypes.ReportingManager;
        var person = await db.QuerySingleOrDefaultAsync<(int Id, string Name, bool IsActive, bool HasLogin)?>($"""
            SELECT p.employee_id, p.employee_name, p.is_active, EXISTS (SELECT 1 FROM user_master u WHERE u.employee_id = p.employee_id AND u.is_active)
            FROM {(isManager ? "employee_master s JOIN employee_master p ON p.employee_id = s.reporting_manager_id WHERE s.employee_id = @RequesterEmployeeId"
                             : "department_master s JOIN employee_master p ON p.employee_id = s.head_employee_id WHERE s.department_id = @DepartmentId")}
            """, new { document.RequesterEmployeeId, document.DepartmentId }, tx);
        if (person is null)
            throw new BusinessRuleException(isManager
                ? "The requester has no reporting manager, so this cannot be approved. Ask HR to update the employee record."
                : "This department has no head, so this cannot be approved. Ask HR to set one under Departments.");
        if (!person.Value.IsActive) throw new BusinessRuleException($"{person.Value.Name} must approve this but is no longer active. Ask HR to update the {(isManager ? "reporting manager" : "department head")}.");
        if (!person.Value.HasLogin) throw new BusinessRuleException($"{person.Value.Name} must approve this but has no RMS login. Ask your administrator to add one.");
        return person.Value.Id;
    }

    /// <summary>
    /// Opens the next step when the current one is complete. Someone who already approved is not asked
    /// twice: their later steps are recorded as covered by the same decision. Returns true when nothing is left.
    /// </summary>
    internal async Task<bool> AdvanceAsync(NpgsqlTransaction tx, int requestId)
    {
        var db = tx.Connection!;
        while (true)
        {
            await db.ExecuteAsync("""
                UPDATE approval_task t SET status = 'Covered', decided_on = now(), decided_by_user_id = a.decided_by_user_id, comments = 'Already approved as ' || a.step_name
                FROM (SELECT DISTINCT ON (approver_employee_id) * FROM approval_task WHERE request_id = @requestId AND status = 'Approved' ORDER BY approver_employee_id, step_no) a
                WHERE t.request_id = @requestId AND t.status = 'Pending' AND t.approver_employee_id = a.approver_employee_id
                """, new { requestId }, tx);
            if (await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM approval_task WHERE request_id = @requestId AND status = 'Pending')", new { requestId }, tx)) return false;
            var opened = await db.ExecuteAsync("""
                UPDATE approval_task SET status = 'Pending', activated_on = now()
                WHERE request_id = @requestId AND status = 'Waiting' AND step_no = (SELECT min(step_no) FROM approval_task WHERE request_id = @requestId AND status = 'Waiting')
                """, new { requestId }, tx);
            if (opened == 0) return true;
            await NotifyApproversAsync(tx, requestId);
        }
    }

    private async Task NotifyApproversAsync(NpgsqlTransaction tx, int requestId)
    {
        var request = await tx.Connection!.QuerySingleAsync<ApprovalRequestRow>("SELECT * FROM approval_request WHERE request_id = @requestId", new { requestId }, tx);
        // Someone about to be covered by their own earlier approval has nothing to do.
        var users = await tx.Connection!.QueryAsync<int>($"""
            SELECT u.user_id FROM user_master u JOIN approval_task t ON t.request_id = @requestId AND t.status = 'Pending' JOIN approval_request r USING (request_id)
            WHERE {CanActSql}
              AND NOT EXISTS (SELECT 1 FROM approval_task a WHERE a.request_id = t.request_id AND a.status = 'Approved' AND a.approver_employee_id = t.approver_employee_id)
            """, new { requestId }, tx);
        await notifications.SendAsync(tx, users, Category, "Approval needed", $"{request.DocumentTitle} is waiting for your decision.", request.DocumentUrl);
    }

    /// <summary>User u may decide task t of request r: the named person, or anyone holding the role when they act.</summary>
    internal const string CanActSql = """
        u.is_active AND (t.approver_employee_id = u.employee_id
            OR (t.approver_role_id IS NOT NULL AND user_holds_role(u.user_id, t.approver_role_id, r.company_id, r.department_id)))
        """;

    /// <summary>Withdraws a pending request, for example when its document is cancelled.</summary>
    public static async Task CancelAsync(NpgsqlTransaction tx, string documentType, int documentId) =>
        await tx.Connection!.ExecuteAsync("""
            WITH r AS (UPDATE approval_request SET status = 'Cancelled', completed_on = now()
                       WHERE document_type = @documentType AND document_id = @documentId AND status = 'Pending' RETURNING request_id)
            UPDATE approval_task SET status = 'Cancelled' WHERE request_id IN (SELECT request_id FROM r) AND status IN ('Waiting', 'Pending')
            """, new { documentType, documentId }, tx);

    /// <summary>Was the current user ever asked to approve this document? Then they may keep reading it.</summary>
    public Task<bool> IsApproverAsync(string documentType, int[] documentIds, CancellationToken ct = default) =>
        database.QuerySingleOrDefaultAsync<bool>($"""
            SELECT EXISTS (SELECT 1 FROM user_master u, approval_request r JOIN approval_task t USING (request_id)
                           WHERE u.user_id = @UserId AND r.document_type = @documentType AND r.document_id = ANY(@documentIds)
                             AND t.status NOT IN ('Waiting', 'Cancelled') AND (t.decided_by_user_id = @UserId OR {CanActSql}))
            """, new { current.UserId, documentType, documentIds }, ct);

    /// <summary>The task the current user can decide now, if any.</summary>
    public Task<int?> MyTaskAsync(string documentType, int documentId, CancellationToken ct = default) =>
        database.QuerySingleOrDefaultAsync<int?>($"""
            SELECT t.task_id FROM user_master u, approval_request r JOIN approval_task t USING (request_id)
            WHERE u.user_id = @UserId AND r.document_type = @documentType AND r.document_id = @documentId AND t.status = 'Pending' AND {CanActSql}
            ORDER BY t.task_id LIMIT 1
            """, new { current.UserId, documentType, documentId }, ct);

    /// <summary>Every round of approval, newest first.</summary>
    public async Task<List<ApprovalRound>> HistoryAsync(string documentType, int[] documentIds, CancellationToken ct = default)
    {
        var rounds = await database.QueryAsync<ApprovalRound>("""
            SELECT r.request_id, r.document_type, r.document_id, r.status, w.version_no, r.submitted_on, r.completed_on, u.full_name AS submitted_by
            FROM approval_request r JOIN approval_workflow w USING (workflow_id) JOIN user_master u ON u.user_id = r.submitted_by_user_id
            WHERE r.document_type = @documentType AND r.document_id = ANY(@documentIds) ORDER BY r.request_id DESC
            """, new { documentType, documentIds }, ct);
        var steps = await database.QueryAsync<ApprovalTimelineStep>("""
            SELECT t.task_id, t.request_id, t.step_no, t.step_name, t.status, t.activated_on, t.decided_on, t.comments, t.escalated_on,
                   coalesce(e.employee_name, 'Anyone with the ' || l.role_name || ' role') AS approver, d.full_name AS decided_by,
                   coalesce(coalesce(d.employee_id, t.approver_employee_id) = r.requester_employee_id, false) AS is_requester,
                   (SELECT f.employee_name FROM approval_reassignment a JOIN employee_master f ON f.employee_id = a.from_employee_id
                     WHERE a.task_id = t.task_id ORDER BY a.reassignment_id LIMIT 1) AS reassigned_from
            FROM approval_task t JOIN approval_request r USING (request_id)
            LEFT JOIN employee_master e ON e.employee_id = t.approver_employee_id LEFT JOIN role_master l ON l.role_id = t.approver_role_id
            LEFT JOIN user_master d ON d.user_id = t.decided_by_user_id
            WHERE t.request_id = ANY(@Ids) ORDER BY t.step_no, t.task_id
            """, new { Ids = rounds.Select(r => r.RequestId).ToArray() }, ct);
        var byRequest = steps.ToLookup(s => s.RequestId);
        foreach (var round in rounds) round.Steps = [.. byRequest[round.RequestId]];
        return rounds;
    }

    internal static async Task<List<WorkflowStep>> LoadStepsAsync(NpgsqlConnection db, int[] workflowIds, NpgsqlTransaction? tx = null)
    {
        var steps = (await db.QueryAsync<WorkflowStep>("""
            SELECT s.*, a.role_name AS approver_role_name, e.role_name AS escalation_role_name
            FROM approval_workflow_step s LEFT JOIN role_master a ON a.role_id = s.approver_role_id LEFT JOIN role_master e ON e.role_id = s.escalation_role_id
            WHERE s.workflow_id = ANY(@workflowIds) ORDER BY s.step_no, s.line_no
            """, new { workflowIds }, tx)).AsList();
        var conditions = (await db.QueryAsync<WorkflowCondition>("SELECT * FROM approval_step_condition WHERE step_id = ANY(@Ids) ORDER BY line_no",
            new { Ids = steps.Select(s => s.StepId).ToArray() }, tx)).ToLookup(c => c.StepId);
        foreach (var step in steps) step.Conditions = [.. conditions[step.StepId]];
        return steps;
    }
}
