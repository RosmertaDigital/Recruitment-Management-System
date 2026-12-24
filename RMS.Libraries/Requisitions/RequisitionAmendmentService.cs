using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.Notifications;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Requisitions;

/// <summary>
/// Changes to an approved requisition. The approved values stay in force, and hiring continues, until
/// the amendment has been through the same approval. Fewer vacancies is a closure, not an amendment.
/// </summary>
public sealed class RequisitionAmendmentService(DapperRepository database, RequisitionService requisitions, ApprovalEngine engine, VacancyService vacancies,
    AuditService audit, NotificationService notifications, CurrentUser current) : IApprovalDocument
{
    public const string Entity = "Requisition amendment";
    public string DocumentType => Entity;

    private sealed class CurrentValues
    {
        public string RequisitionNo { get; set; } = "";
        public string HiringType { get; set; } = "";
        public int CompanyId { get; set; }
        public int RowVersion { get; set; }
        public int Vacancies { get; set; }
        public decimal BudgetCtc { get; set; }
        public int? GradeId { get; set; }
        public int LocationId { get; set; }
        public int EmploymentTypeId { get; set; }
    }

    internal static Task<List<AmendmentRow>> ListAsync(DapperRepository database, int requisitionId, CancellationToken ct) => database.QueryAsync<AmendmentRow>("""
        SELECT a.*, g1.grade_name AS old_grade, g2.grade_name AS new_grade, l1.location_name AS old_location, l2.location_name AS new_location,
               t1.employment_type_name AS old_employment_type, t2.employment_type_name AS new_employment_type, u.full_name AS created_by_name
        FROM requisition_amendment a JOIN user_master u ON u.user_id = a.created_by_user_id
        LEFT JOIN grade_master g1 ON g1.grade_id = a.old_grade_id LEFT JOIN grade_master g2 ON g2.grade_id = a.new_grade_id
        JOIN location_master l1 ON l1.location_id = a.old_location_id JOIN location_master l2 ON l2.location_id = a.new_location_id
        JOIN employment_type_master t1 ON t1.employment_type_id = a.old_employment_type_id JOIN employment_type_master t2 ON t2.employment_type_id = a.new_employment_type_id
        WHERE a.requisition_id = @requisitionId ORDER BY a.amendment_no DESC
        """, new { requisitionId }, ct);

    /// <summary>The current values, or the amendment that was sent back.</summary>
    public async Task<AmendmentForm> GetFormAsync(int requisitionId, CancellationToken ct = default)
    {
        var detail = await requisitions.DetailAsync(requisitionId, ct);
        var returned = detail.LiveAmendment is { Status: "Clarification" };
        if (!detail.CanAmend && !(returned && CanWorkOn(detail))) throw new BusinessRuleException("This requisition cannot be amended now.");
        var form = await database.QuerySingleOrDefaultAsync<AmendmentForm>("""
            SELECT r.requisition_id, coalesce(a.amendment_id, 0) AS amendment_id, coalesce(a.row_version, r.row_version) AS row_version, coalesce(a.new_vacancies, r.vacancies) AS vacancies,
                   coalesce(a.new_budget_ctc, r.budget_ctc) AS budget_ctc, CASE WHEN a.amendment_id IS NULL THEN r.grade_id ELSE a.new_grade_id END AS grade_id,
                   coalesce(a.new_location_id, r.location_id) AS location_id, coalesce(a.new_employment_type_id, r.employment_type_id) AS employment_type_id, a.reason
            FROM requisition r LEFT JOIN requisition_amendment a ON a.requisition_id = r.requisition_id AND a.status = 'Clarification' WHERE r.requisition_id = @requisitionId
            """, new { requisitionId }, ct);
        form!.BudgetCtc = Money.Plain(form.BudgetCtc);
        (form.IsReplacement, form.CurrentVacancies) = (detail.HiringType == HiringTypes.Replacement, detail.Vacancies);
        return form;
    }

    /// <summary>The creator, the requester or HR, in the company they have selected.</summary>
    public bool CanWorkOn(RequisitionDetail d) => d.CompanyId == current.Company?.CompanyId && (current.Access.Covers(Permissions.RequisitionsManage, d.CompanyId, d.DepartmentId)
        || ((d.CreatedByUserId == current.UserId || (current.EmployeeId is { } me && me == d.RequesterEmployeeId)) && current.Access.Covers(Permissions.RequisitionsRaise, d.CompanyId, d.DepartmentId)));

    public async Task SubmitAsync(AmendmentForm form)
    {
        var reason = TextRules.Multiline(form.Reason) ?? throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
        var detail = await requisitions.DetailAsync(form.RequisitionId);
        if (!CanWorkOn(detail) || !detail.CanSeeBudget) throw new RecordNotFoundException();

        await DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            await VacancyService.LockAsync(tx, form.RequisitionId);
            var now = await db.QuerySingleOrDefaultAsync<CurrentValues>("SELECT * FROM requisition WHERE requisition_id = @RequisitionId AND status IN ('Approved', 'PartlyClosed')", new { form.RequisitionId }, tx)
                ?? throw new BusinessRuleException("Only an approved requisition that is still open can be amended.");
            if (form.AmendmentId == 0 && form.RowVersion != now.RowVersion) throw new StaleRecordException();
            if (now.HiringType == HiringTypes.Replacement) form.Vacancies = 1;
            if (form.Vacancies < now.Vacancies) throw new BusinessRuleException($"Enter {now.Vacancies} or more. To hire fewer people, close vacancies instead.", nameof(form.Vacancies));

            // Budget changes appear in the amendment itself, which only people with budget access can see in full.
            var changes = new AuditChanges().Add("Vacancies", now.Vacancies, form.Vacancies);
            if (now.BudgetCtc != form.BudgetCtc) changes.Add("Budgeted CTC", null, "Changed");
            await MasterLinks.CheckAsync(tx, now.CompanyId, changes, "Grade", "grade", now.GradeId, form.GradeId, nameof(form.GradeId));
            await MasterLinks.CheckAsync(tx, now.CompanyId, changes, "Location", "location", now.LocationId, form.LocationId, nameof(form.LocationId));
            await MasterLinks.CheckAsync(tx, now.CompanyId, changes, "Employment type", "employment_type", now.EmploymentTypeId, form.EmploymentTypeId, nameof(form.EmploymentTypeId));
            if (changes.Count == 0) throw new BusinessRuleException("Nothing is different from the approved requisition. Change at least one value.");
            changes.Add("Reason", null, reason);

            var args = new
            {
                form.RequisitionId, form.AmendmentId, form.RowVersion, reason, current.UserId, OldVacancies = now.Vacancies, form.Vacancies, OldBudget = now.BudgetCtc, form.BudgetCtc,
                OldGrade = now.GradeId, form.GradeId, OldLocation = now.LocationId, form.LocationId, OldType = now.EmploymentTypeId, form.EmploymentTypeId
            };
            int id;
            if (form.AmendmentId == 0)
                id = await db.QuerySingleAsync<int>("""
                    INSERT INTO requisition_amendment (requisition_id, amendment_no, reason, old_vacancies, new_vacancies, old_budget_ctc, new_budget_ctc, old_grade_id, new_grade_id,
                        old_location_id, new_location_id, old_employment_type_id, new_employment_type_id, created_by_user_id)
                    VALUES (@RequisitionId, (SELECT count(*) + 1 FROM requisition_amendment WHERE requisition_id = @RequisitionId), @reason, @OldVacancies, @Vacancies, @OldBudget, @BudgetCtc,
                        @OldGrade, @GradeId, @OldLocation, @LocationId, @OldType, @EmploymentTypeId, @UserId) RETURNING amendment_id
                    """, args, tx);
            else
                id = await db.QuerySingleOrDefaultAsync<int?>("""
                    UPDATE requisition_amendment SET status = 'Pending', reason = @reason, new_vacancies = @Vacancies, new_budget_ctc = @BudgetCtc, new_grade_id = @GradeId, new_location_id = @LocationId,
                           new_employment_type_id = @EmploymentTypeId, row_version = row_version + 1
                    WHERE amendment_id = @AmendmentId AND requisition_id = @RequisitionId AND status = 'Clarification' AND row_version = @RowVersion RETURNING amendment_id
                    """, args, tx) ?? throw new StaleRecordException();
            await RequisitionService.SendForApprovalAsync(tx, engine, form.RequisitionId, Entity, id, form.Vacancies!.Value, form.BudgetCtc!.Value);
            await audit.WriteAsync(tx, AuditActions.Submitted, Entity, id, $"Amendment to {now.RequisitionNo}", now.CompanyId, changes);
            return id;
        }));
    }

    /// <summary>Withdraws an amendment that is not decided yet. The approved values never changed.</summary>
    public async Task WithdrawAsync(int requisitionId)
    {
        var detail = await requisitions.DetailAsync(requisitionId);
        if (!CanWorkOn(detail)) throw new RecordNotFoundException();
        await database.InTransactionAsync(async tx =>
        {
            await VacancyService.LockAsync(tx, requisitionId);
            var id = await CancelLiveAsync(tx, requisitionId) ?? throw new BusinessRuleException("There is no amendment in progress.");
            await audit.WriteAsync(tx, AuditActions.Cancelled, Entity, id, $"Amendment to {detail.RequisitionNo}", detail.CompanyId);
        });
    }

    /// <summary>The caller holds the requisition lock.</summary>
    internal static async Task<int?> CancelLiveAsync(NpgsqlTransaction tx, int requisitionId)
    {
        var id = await tx.Connection!.QuerySingleOrDefaultAsync<int?>("""
            UPDATE requisition_amendment SET status = 'Cancelled', completed_on = now(), row_version = row_version + 1
            WHERE requisition_id = @requisitionId AND status IN ('Pending', 'Clarification') RETURNING amendment_id
            """, new { requisitionId }, tx);
        if (id is { } live) await ApprovalEngine.CancelAsync(tx, Entity, live);
        return id;
    }

    // The requisition row is the lock for everything below it, amendments included.
    Task IApprovalDocument.LockAsync(NpgsqlTransaction tx, int documentId) =>
        tx.Connection!.ExecuteAsync("SELECT 1 FROM requisition WHERE requisition_id = (SELECT requisition_id FROM requisition_amendment WHERE amendment_id = @documentId) FOR UPDATE", new { documentId }, tx);

    async Task IApprovalDocument.CompleteAsync(NpgsqlTransaction tx, ApprovalOutcome outcome)
    {
        var db = tx.Connection!;
        var status = outcome.Status == "SentBack" ? "Clarification" : outcome.Status;
        var a = await db.QuerySingleAsync<AmendmentRow>("""
            UPDATE requisition_amendment SET status = @status, completed_on = CASE WHEN @status <> 'Clarification' THEN now() END, row_version = row_version + 1 WHERE amendment_id = @DocumentId RETURNING *
            """, new { status, outcome.DocumentId }, tx);
        if (status == "Approved")
        {
            var companyId = await db.QuerySingleAsync<int>("""
                UPDATE requisition r SET vacancies = a.new_vacancies, budget_ctc = a.new_budget_ctc, grade_id = a.new_grade_id, location_id = a.new_location_id,
                       employment_type_id = a.new_employment_type_id, updated_on = now(), row_version = r.row_version + 1
                FROM requisition_amendment a WHERE a.amendment_id = @DocumentId AND r.requisition_id = a.requisition_id RETURNING r.company_id
                """, new { outcome.DocumentId }, tx);
            await VacancyService.AddAsync(tx, companyId, a.RequisitionId, a.NewVacancies - a.OldVacancies);
            await vacancies.RefreshStatusAsync(tx, a.RequisitionId);
        }
        var number = await db.QuerySingleAsync<string>("SELECT requisition_no FROM requisition WHERE requisition_id = @RequisitionId", new { a.RequisitionId }, tx);
        var (title, text) = status switch
        {
            "Approved" => ("Amendment approved", "is approved and now applies."),
            "Rejected" => ("Amendment rejected", $"was rejected by {outcome.DecidedBy}: {outcome.Comments}"),
            _ => ("Clarification needed", $"was sent back by {outcome.DecidedBy}: {outcome.Comments}")
        };
        await RequisitionService.NotifyOwnersAsync(tx, notifications, a.RequisitionId, title, $"The amendment to {number} {text}");
    }
}
