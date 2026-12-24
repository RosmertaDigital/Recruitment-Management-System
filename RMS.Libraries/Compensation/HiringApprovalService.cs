using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Compensation;

/// <summary>Management approves the hire itself, with the salary that was approved before. No letter is released without it.</summary>
public sealed class HiringApprovalService(DapperRepository database, ApplicationAccess access, ApprovalEngine engine, AuditService audit, NotificationService notifications, CurrentUser current) : IApprovalDocument
{
    public const string Entity = "Hiring approval";
    public string DocumentType => Entity;

    /// <summary>Starts from what was written last time, or from the recommendation that selected the candidate.</summary>
    public async Task<HiringForm> FormAsync(int id, CancellationToken ct = default)
    {
        var scope = await access.ReachAsync(id, ct);
        if (!scope.CanSeeSalary) throw new RecordNotFoundException();
        Demand(scope);
        return await database.QuerySingleOrDefaultAsync<HiringForm>("""
            SELECT a.application_id, h.project, coalesce(h.justification, (SELECT s.justification FROM application_selection s WHERE s.application_id = a.application_id AND s.status = 'Confirmed' ORDER BY s.selection_id DESC LIMIT 1)) AS justification
            FROM application a LEFT JOIN hiring_approval h ON h.application_id = a.application_id WHERE a.application_id = @id ORDER BY h.submission_no DESC NULLS LAST LIMIT 1
            """, new { id }, ct) ?? throw new RecordNotFoundException();
    }

    private static void Demand(ApplicationScope scope)
    {
        if (!scope.CanManageSalary) throw new ForbiddenException();
        ApplicationAccess.DemandSelected(scope);
    }

    private async Task<ApplicationScope> LockAsync(NpgsqlTransaction tx, int id)
    {
        var scope = await access.ReachAsync(tx, id);
        if (!scope.CanSeeSalary) throw new RecordNotFoundException();
        Demand(scope);
        return scope;
    }

    public Task SubmitAsync(HiringForm form)
    {
        var project = TextRules.Clean(form.Project) ?? throw new BusinessRuleException("Enter the project.", nameof(form.Project));
        var justification = TextRules.Multiline(form.Justification) ?? throw new BusinessRuleException("Explain why this candidate is selected.", nameof(form.Justification));
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var scope = await LockAsync(tx, form.ApplicationId);
            var id = scope.ApplicationId;
            var proposals = (await db.QueryAsync<(int Id, string Status)>("SELECT proposal_id, status FROM salary_proposal WHERE application_id = @id AND status IN ('Pending', 'Approved')", new { id }, tx)).AsList();
            if (proposals.Any(p => p.Status == ProposalStatus.Pending)) throw new BusinessRuleException("The salary is still waiting for approval. Management decides after that.");
            if (proposals.Count == 0) throw new BusinessRuleException("The salary has to be approved first.");
            if (await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM hiring_approval WHERE application_id = @id AND status IN ('Pending', 'Approved'))", new { id }, tx)) throw new BusinessRuleException("The hire is already approved or waiting for approval.");

            var proposalId = proposals[0].Id;
            var approvalId = await db.QuerySingleAsync<int>("""
                INSERT INTO hiring_approval (company_id, application_id, proposal_id, submission_no, project, justification, created_by_user_id)
                SELECT @CompanyId, @id, @proposalId, coalesce(max(submission_no), 0) + 1, @project, @justification, @UserId FROM hiring_approval WHERE application_id = @id RETURNING hiring_approval_id
                """, new { scope.CompanyId, id, proposalId, project, justification, current.UserId }, tx);
            await audit.WriteAsync(tx, AuditActions.Submitted, Entity, approvalId, scope.Title, scope.CompanyId, new AuditChanges().Add("Project", null, project));
            await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Hiring, "Sent to management for approval of the hire");
            await engine.SubmitAsync(tx, new ApprovalSubmission(ApprovalWorkflowTypes.Hiring, Entity, approvalId, $"Hire of {scope.FullName} for {scope.JobTitle}", SalaryService.Url(id), scope.CompanyId, scope.DepartmentId, scope.RequesterEmployeeId,
                await SalaryService.ApprovalFactsAsync(tx, scope, proposalId)));
            return true;
        }));
    }

    public Task CancelAsync(int id) => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, id);
        if (await EndAsync(tx, id, [ProposalStatus.Pending], ProposalStatus.Cancelled) == 0) throw new BusinessRuleException("Nothing is waiting for approval.");
        await audit.WriteAsync(tx, AuditActions.Cancelled, Entity, id, scope.Title, scope.CompanyId);
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Hiring, "Request to management taken back");
    });

    /// <summary>Ends approvals in these states, and the request behind a pending one. The caller holds the application lock.</summary>
    internal static async Task<int> EndAsync(NpgsqlTransaction tx, int applicationId, string[] from, string to)
    {
        var ended = (await tx.Connection!.QueryAsync<int>("UPDATE hiring_approval SET status = @to, completed_on = coalesce(completed_on, now()) WHERE application_id = @applicationId AND status = ANY(@from) RETURNING hiring_approval_id", new { applicationId, from, to }, tx)).AsList();
        foreach (var id in ended) await ApprovalEngine.CancelAsync(tx, Entity, id);
        return ended.Count;
    }

    // ---------------------------------------------------------------- called by the approval engine
    Task IApprovalDocument.LockAsync(NpgsqlTransaction tx, int documentId) =>
        tx.Connection!.ExecuteAsync("SELECT 1 FROM application WHERE application_id = (SELECT application_id FROM hiring_approval WHERE hiring_approval_id = @documentId) FOR UPDATE", new { documentId }, tx);

    async Task IApprovalDocument.CompleteAsync(NpgsqlTransaction tx, ApprovalOutcome outcome)
    {
        var db = tx.Connection!;
        var (id, by) = await db.QuerySingleAsync<(int, int)>("UPDATE hiring_approval SET status = @Status, completed_on = now() WHERE hiring_approval_id = @DocumentId RETURNING application_id, created_by_user_id", new { outcome.DocumentId, outcome.Status }, tx);
        var scope = await access.ReachAsync(tx, id);
        var (title, text) = outcome.Status switch
        {
            "Approved" => ("Hire approved", "is approved by management. Prepare the LOI."), "Rejected" => ("Hire rejected", $"was rejected by {outcome.DecidedBy}: {outcome.Comments}"), _ => ("Hire sent back", $"was sent back by {outcome.DecidedBy}: {outcome.Comments}")
        };
        await audit.WriteAsync(tx, AuditActions.StatusChanged, Entity, outcome.DocumentId, scope.Title, scope.CompanyId, new AuditChanges().Add("Status", ProposalStatus.Display[ProposalStatus.Pending].Text, ProposalStatus.Display[outcome.Status].Text));
        // The comment may speak about the salary, and the timeline has readers who must not see it.
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Hiring, title);
        var people = new List<int> { by };
        if (outcome.Status == "Approved") people.AddRange(await db.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.OffersManage, scope.CompanyId, scope.DepartmentId }, tx));
        var message = $"The hire of {scope.FullName} for {scope.JobTitle} {text}";
        // Whoever prepares letters may not see salaries, so an approval leads to the letters.
        await notifications.SendAsync(tx, people.Distinct(), Entity, title, message.Length > 500 ? message[..497] + "..." : message, outcome.Status == "Approved" ? $"/Offers/Details/{id}" : SalaryService.Url(id));
    }
}
