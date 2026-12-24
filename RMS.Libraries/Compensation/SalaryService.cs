using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.Interviews;
using RMS.Libraries.Notifications;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Compensation;

/// <summary>
/// Salary proposals and their negotiation. A proposal is never edited: a different salary is a new revision, and an
/// increase goes through the approval workflow again.
/// </summary>
public sealed class SalaryService(DapperRepository database, ApplicationAccess access, ApprovalEngine engine, CandidateService candidates, AuditService audit, NotificationService notifications, CurrentUser current) : IApprovalDocument
{
    public const string Entity = "Salary proposal";
    public string DocumentType => Entity;

    // ---------------------------------------------------------------- reading
    /// <summary>HR with the permission, and whoever was asked to approve the salary or the hire.</summary>
    private async Task<ApplicationScope> FindAsync(int id, CancellationToken ct)
    {
        var scope = await access.ReachAsync(id, ct);
        if (scope.CanSeeSalary) return scope;
        foreach (var (type, sql) in new[] { (Entity, "SELECT proposal_id FROM salary_proposal WHERE application_id = @id"), (HiringApprovalService.Entity, "SELECT hiring_approval_id FROM hiring_approval WHERE application_id = @id") })
            if (await engine.IsApproverAsync(type, [.. await database.QueryAsync<int>(sql, new { id }, ct)], ct)) return scope;
        throw new RecordNotFoundException();
    }

    public async Task<CompensationPage> PageAsync(int id, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        var proposals = await database.QueryAsync<ProposalRow>("SELECT p.*, u.full_name AS created_by_name FROM salary_proposal p JOIN user_master u ON u.user_id = p.created_by_user_id WHERE p.application_id = @id ORDER BY p.revision_no DESC", new { id }, ct);
        var ids = proposals.Select(p => p.ProposalId).ToArray();
        var lines = (await database.QueryAsync<SalaryLine>("SELECT * FROM salary_proposal_line WHERE proposal_id = ANY(@ids) ORDER BY proposal_id, line_no", new { ids }, ct)).ToLookup(l => l.ProposalId);
        var approvals = (await engine.HistoryAsync(Entity, ids, ct)).ToLookup(r => r.DocumentId);
        foreach (var p in proposals) (p.Lines, p.Approval) = ([.. lines[p.ProposalId]], approvals[p.ProposalId].FirstOrDefault());

        var hirings = await database.QueryAsync<HiringApprovalRow>("""
            SELECT h.*, p.revision_no, u.full_name AS created_by_name FROM hiring_approval h JOIN salary_proposal p USING (proposal_id) JOIN user_master u ON u.user_id = h.created_by_user_id WHERE h.application_id = @id ORDER BY h.submission_no DESC
            """, new { id }, ct);
        var decisions = (await engine.HistoryAsync(HiringApprovalService.Entity, [.. hirings.Select(h => h.HiringApprovalId)], ct)).ToLookup(r => r.DocumentId);
        foreach (var h in hirings) h.Approval = decisions[h.HiringApprovalId].FirstOrDefault();

        var pending = proposals.FirstOrDefault(p => p.Status == ProposalStatus.Pending);
        var hiring = hirings.FirstOrDefault(h => h.Status == ProposalStatus.Pending);
        return new CompensationPage
        {
            Scope = scope, Facts = await FactsAsync(scope, ct), Proposals = proposals, Hirings = hirings, RevisionBlock = Block(await database.QueryAsync<(string, string)>(LettersSql, new { id }, ct)),
            Negotiations = await database.QueryAsync<NegotiationRow>("SELECT n.*, u.full_name AS created_by_name FROM salary_negotiation n JOIN user_master u ON u.user_id = n.created_by_user_id WHERE n.application_id = @id ORDER BY n.negotiation_id DESC", new { id }, ct),
            Rounds = [.. (await InterviewReader.RoundsAsync(database, [id], current.EmployeeId, ct))[id]],
            SalaryTaskId = pending is null ? null : await engine.MyTaskAsync(Entity, pending.ProposalId, ct), HiringTaskId = hiring is null ? null : await engine.MyTaskAsync(HiringApprovalService.Entity, hiring.HiringApprovalId, ct)
        };
    }

    private async Task<HireFacts> FactsAsync(ApplicationScope scope, CancellationToken ct) => (await database.QuerySingleOrDefaultAsync<HireFacts>("""
        SELECT m.company_name, d.department_name, g.designation_name, h.grade_name, l.location_name, r.requisition_no, q.employee_name AS requester_name, p.current_company, p.current_designation, p.total_experience, p.notice_days, p.current_ctc, p.expected_ctc,
               (SELECT s.justification FROM application_selection s WHERE s.application_id = a.application_id AND s.status = 'Confirmed' ORDER BY s.selection_id DESC LIMIT 1) AS selection_justification,
               (SELECT x.resume_id FROM candidate_resume x WHERE x.candidate_id = a.candidate_id AND x.company_id = a.company_id AND x.is_current) AS resume_id
        FROM application a JOIN candidate_profile p USING (candidate_id, company_id) JOIN job j USING (job_id) JOIN requisition r ON r.requisition_id = j.requisition_id JOIN company_master m ON m.company_id = a.company_id
        JOIN department_master d ON d.department_id = r.department_id JOIN designation_master g ON g.designation_id = r.designation_id JOIN employee_master q ON q.employee_id = r.requester_employee_id
        LEFT JOIN grade_master h ON h.grade_id = r.grade_id LEFT JOIN location_master l ON l.location_id = r.location_id WHERE a.application_id = @ApplicationId
        """, new { scope.ApplicationId }, ct))!;

    /// <summary>The CV, for approvers who do not reach the application itself.</summary>
    public async Task<(Stream Content, StoredFile File)> OpenResumeAsync(int id, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        return await candidates.OpenResumeAsync(scope.CandidateId, scope.CompanyId, null, ct);
    }

    // ---------------------------------------------------------------- proposing
    private const string LettersSql = "SELECT letter_type, status FROM offer_letter WHERE application_id = @id AND status IN ('PendingApproval', 'Approved', 'Released', 'Accepted')";

    /// <summary>A letter that is on its way states the salary, so it has to be stopped first. An accepted LOI does not block: the offer letter still follows.</summary>
    private static string? Block(IEnumerable<(string Type, string Status)> letters)
    {
        foreach (var (type, status) in letters)
        {
            var name = type == "LOI" ? "LOI" : "offer letter";
            if (status == "Accepted" && type == "LOI") continue;
            return status == "Accepted" ? "The candidate accepted the offer letter, so the salary is final." : $"The {name} with the current salary is {(status == "Released" ? "with the candidate" : status == "Approved" ? "ready to be released" : "waiting for approval")}. Withdraw it, or record the candidate's answer, before you change the salary.";
        }
        return null;
    }

    private const string ComponentsSql = """
        SELECT DISTINCT ON (lower(salary_component_code)) upper(salary_component_code) AS code, salary_component_name AS name, component_kind AS kind, calculation, rate, display_order, is_active FROM salary_component_master
        WHERE company_id IS NULL OR company_id = @CompanyId ORDER BY lower(salary_component_code), company_id NULLS LAST
        """;

    // An inactive component of the company hides the shared one with the same code.
    private const string ActiveComponentsSql = $"SELECT * FROM ({ComponentsSql}) c WHERE is_active ORDER BY display_order NULLS LAST, name";

    public async Task<SalaryForm> FormAsync(int id, CancellationToken ct = default)
    {
        var page = await PageAsync(id, ct);
        Demand(page.Scope);
        if (page.Pending is not null) throw new BusinessRuleException("A salary proposal is already waiting for approval.");
        if (page.RevisionBlock is { } block) throw new BusinessRuleException(block);
        var last = page.Proposals.FirstOrDefault();
        var form = new SalaryForm
        {
            ApplicationId = id, BasedOnRevision = last?.RevisionNo ?? 0, ProposedCtc = Money.Plain(last?.ProposedCtc), BuyoutDays = last?.BuyoutDays, BuyoutAmount = Money.Plain(last?.BuyoutAmount),
            JoiningDate = last?.JoiningDate, Justification = last?.Status == ProposalStatus.SentBack ? last.Justification : null
        };
        await FillLinesAsync(form, page.Scope, last?.Lines.ToDictionary(l => l.ComponentCode, l => l.AnnualAmount) ?? [], ct);
        return form;
    }

    /// <summary>Puts the current components into the form and keeps the amounts that belong to them.</summary>
    private async Task FillLinesAsync(SalaryForm form, ApplicationScope scope, IReadOnlyDictionary<string, decimal> amounts, CancellationToken ct)
    {
        var components = await database.QueryAsync<SalaryComponent>(ActiveComponentsSql, new { scope.CompanyId }, ct);
        if (components.Count == 0) throw new BusinessRuleException("No salary components are set up. Add them under Masters, Salary components.");
        form.Lines = [.. components.Select(c => new SalaryLineForm { Code = c.Code, Name = c.Name, Kind = c.Kind, Rule = Rule(c), Amount = Money.Plain(amounts.GetValueOrDefault(c.Code)) })];
    }

    private static string Rule(SalaryComponent c) => c.Calculation switch
    {
        "CtcPercent" => $"{c.Rate:0.##}% of CTC", "BasicPercent" => $"{c.Rate:0.##}% of basic", "Balance" => "What is left", _ => "Entered by hand"
    };

    /// <summary>Shows a rejected form again with the names of its lines.</summary>
    public async Task RefillAsync(SalaryForm form, CancellationToken ct = default)
    {
        var scope = await FindAsync(form.ApplicationId, ct);
        Demand(scope);
        await FillLinesAsync(form, scope, Amounts(form), ct);
    }

    private static Dictionary<string, decimal> Amounts(SalaryForm form) => form.Lines.GroupBy(l => (l.Code ?? "").ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First().Amount ?? 0);

    /// <summary>Divides the CTC by the rules of the company. Nothing is saved.</summary>
    public async Task CalculateAsync(SalaryForm form, CancellationToken ct = default)
    {
        var scope = await FindAsync(form.ApplicationId, ct);
        Demand(scope);
        if (form.ProposedCtc is not > 0) throw new BusinessRuleException("Enter the CTC first.", nameof(form.ProposedCtc));
        var components = await database.QueryAsync<SalaryComponent>(ActiveComponentsSql, new { scope.CompanyId }, ct);
        await FillLinesAsync(form, scope, SalaryRules.Split(form.ProposedCtc.Value, components, Amounts(form)), ct);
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

    /// <summary>Returns true when the proposal needs approval, false when it is approved at once because it is not an increase.</summary>
    public Task<bool> SubmitAsync(SalaryForm form)
    {
        var justification = TextRules.Multiline(form.Justification) ?? throw new BusinessRuleException("Explain the proposed salary.", nameof(form.Justification));
        if (form.ProposedCtc is not { } ctc || ctc <= 0) throw new BusinessRuleException("Enter the CTC.", nameof(form.ProposedCtc));
        if (form.BuyoutDays is null != form.BuyoutAmount is null) throw new BusinessRuleException("Enter both the days and the amount of the buyout, or neither.", form.BuyoutDays is null ? nameof(form.BuyoutDays) : nameof(form.BuyoutAmount));
        if (form.JoiningDate is not { } joining || joining < IndianTimeZone.Today) throw new BusinessRuleException("The joining date cannot be in the past.", nameof(form.JoiningDate));
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var scope = await LockAsync(tx, form.ApplicationId);
            var id = scope.ApplicationId;
            if (await db.QuerySingleAsync<int>("SELECT coalesce(max(revision_no), 0) FROM salary_proposal WHERE application_id = @id", new { id }, tx) is var latest && latest != form.BasedOnRevision) throw new StaleRecordException();
            if (await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM salary_proposal WHERE application_id = @id AND status = 'Pending')", new { id }, tx)) throw new BusinessRuleException("A salary proposal is already waiting for approval.");
            if (Block(await db.QueryAsync<(string, string)>(LettersSql, new { id }, tx)) is { } block) throw new BusinessRuleException(block);

            // Names and kinds come from the master, never from the form.
            var components = (await db.QueryAsync<SalaryComponent>(ActiveComponentsSql, new { scope.CompanyId }, tx)).AsList();
            var amounts = Amounts(form);
            if (amounts.Any(a => a.Value != 0 && components.All(c => c.Code != a.Key))) throw new BusinessRuleException("The salary components changed in the meantime. Calculate the breakdown again.");
            if (amounts.Values.Any(a => a < 0)) throw new BusinessRuleException("Amounts cannot be negative.");
            var total = amounts.Values.Sum();
            if (total != ctc) throw new BusinessRuleException($"The breakdown adds up to {Money.Format(total)}, not to {Money.Format(ctc)}. Use Calculate, or correct the amounts.", nameof(form.ProposedCtc));

            var approved = await db.QuerySingleOrDefaultAsync<(decimal Ctc, decimal? Buyout)?>("SELECT proposed_ctc, buyout_amount FROM salary_proposal WHERE application_id = @id AND status = 'Approved'", new { id }, tx);
            var needsApproval = SalaryRules.NeedsApproval(approved, ctc, form.BuyoutAmount);
            if (!needsApproval) await EndAsync(tx, "application_id = @id AND status = 'Approved'", new { id }, ProposalStatus.Superseded);
            var proposalId = await db.QuerySingleAsync<int>("""
                INSERT INTO salary_proposal (company_id, application_id, revision_no, status, current_ctc, expected_ctc, budget_ctc, proposed_ctc, buyout_days, buyout_amount, joining_date, justification, needed_approval, completed_on, created_by_user_id)
                SELECT @CompanyId, @id, @Revision, @Status, p.current_ctc, p.expected_ctc, @BudgetCtc, @ctc, @BuyoutDays, @BuyoutAmount, @joining, @justification, @needsApproval, CASE WHEN @needsApproval THEN NULL ELSE now() END, @UserId
                FROM candidate_profile p WHERE p.candidate_id = @CandidateId AND p.company_id = @CompanyId RETURNING proposal_id
                """, new
            {
                scope.CompanyId, id, Revision = latest + 1, Status = needsApproval ? ProposalStatus.Pending : ProposalStatus.Approved, scope.BudgetCtc, ctc, form.BuyoutDays, form.BuyoutAmount, joining, justification, needsApproval, current.UserId, scope.CandidateId
            }, tx);
            await db.ExecuteAsync("INSERT INTO salary_proposal_line (proposal_id, line_no, component_code, component_name, component_kind, annual_amount) VALUES (@proposalId, @Line, @Code, @Name, @Kind, @Amount)",
                components.Where(c => amounts.GetValueOrDefault(c.Code) > 0).Select((c, n) => new { proposalId, Line = n + 1, c.Code, c.Name, c.Kind, Amount = amounts[c.Code] }), tx);

            var name = $"Revision {latest + 1} · {scope.Title}";
            // The audit log has readers without access to salaries, so it says what happened and not how much.
            await audit.WriteAsync(tx, needsApproval ? AuditActions.Submitted : AuditActions.Approved, Entity, proposalId, name, scope.CompanyId, new AuditChanges().Add("Note", null, needsApproval ? null : "Not an increase, so no approval was needed"));
            await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Salary, needsApproval ? "Salary sent for approval" : "Salary revised without an increase");
            if (!needsApproval) return false;

            // Management would otherwise decide about a salary that is being raised at this moment.
            await HiringApprovalService.EndAsync(tx, id, [ProposalStatus.Pending], ProposalStatus.Superseded);
            await engine.SubmitAsync(tx, new ApprovalSubmission(ApprovalWorkflowTypes.Salary, Entity, proposalId, $"Salary of {scope.FullName} for {scope.JobTitle}", Url(id), scope.CompanyId, scope.DepartmentId, scope.RequesterEmployeeId, await ApprovalFactsAsync(tx, scope, proposalId)));
            return true;
        }));
    }

    /// <summary>What the conditions of the salary, hiring and letter workflows can ask.</summary>
    internal static async Task<Dictionary<string, object?>> ApprovalFactsAsync(NpgsqlTransaction tx, ApplicationScope scope, int proposalId)
    {
        var f = await tx.Connection!.QuerySingleAsync<(string Company, string? Grade, string? Band, decimal Ctc, decimal? Current, decimal? Budget, decimal? Buyout)>("""
            SELECT m.company_code, g.grade_code, g.grade_band, p.proposed_ctc, p.current_ctc, p.budget_ctc, p.buyout_amount
            FROM salary_proposal p JOIN company_master m USING (company_id) LEFT JOIN grade_master g ON g.grade_id = @GradeId WHERE p.proposal_id = @proposalId
            """, new { proposalId, scope.GradeId }, tx);
        return new Dictionary<string, object?>
        {
            ["company"] = f.Company, ["grade"] = f.Grade, ["grade_band"] = f.Band, ["ctc"] = f.Ctc, ["percent_of_budget"] = SalaryRules.PercentOf(f.Ctc, f.Budget), ["increase_percent"] = SalaryRules.IncreasePercent(f.Ctc, f.Current), ["buyout_amount"] = f.Buyout ?? 0
        };
    }

    private static Task<int> EndAsync(NpgsqlTransaction tx, string where, object args, string status) =>
        tx.Connection!.ExecuteAsync($"UPDATE salary_proposal SET status = '{status}', completed_on = coalesce(completed_on, now()) WHERE {where}", args, tx);

    /// <summary>Takes back a proposal that nobody finished deciding. The salary approved before it stays valid.</summary>
    public Task CancelAsync(int id) => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, id);
        if (!await CancelPendingAsync(tx, id)) throw new BusinessRuleException("No salary proposal is waiting for approval.");
        await audit.WriteAsync(tx, AuditActions.Cancelled, Entity, id, scope.Title, scope.CompanyId);
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Salary, "Salary proposal taken back");
    });

    private static async Task<bool> CancelPendingAsync(NpgsqlTransaction tx, int applicationId)
    {
        var pending = await tx.Connection!.QuerySingleOrDefaultAsync<int?>("SELECT proposal_id FROM salary_proposal WHERE application_id = @applicationId AND status = 'Pending'", new { applicationId }, tx);
        if (pending is not { } id) return false;
        await ApprovalEngine.CancelAsync(tx, Entity, id);
        await EndAsync(tx, "proposal_id = @id", new { id }, ProposalStatus.Cancelled);
        return true;
    }

    /// <summary>The candidate is no longer selected: whoever selects them again starts with a new proposal.</summary>
    internal static async Task StopAsync(NpgsqlTransaction tx, int applicationId)
    {
        await CancelPendingAsync(tx, applicationId);
        await EndAsync(tx, "application_id = @applicationId AND status = 'Approved'", new { applicationId }, ProposalStatus.Cancelled);
    }

    // ---------------------------------------------------------------- negotiation
    public Task AddNegotiationAsync(NegotiationForm form)
    {
        var comments = TextRules.Multiline(form.Comments) ?? throw new BusinessRuleException("Write what was discussed.", nameof(form.Comments));
        return database.InTransactionAsync(async tx =>
        {
            var scope = await LockAsync(tx, form.ApplicationId);
            await NegotiateAsync(tx, scope, form.AskedCtc, comments, current.UserId);
            await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Salary, "Salary discussed with the candidate");
        });
    }

    internal static Task NegotiateAsync(NpgsqlTransaction tx, ApplicationScope scope, decimal? asked, string comments, int userId) => tx.Connection!.ExecuteAsync(
        "INSERT INTO salary_negotiation (company_id, application_id, asked_ctc, comments, created_by_user_id) VALUES (@CompanyId, @ApplicationId, @asked, @comments, @userId)", new { scope.CompanyId, scope.ApplicationId, asked, comments, userId }, tx);

    // ---------------------------------------------------------------- called by the approval engine
    Task IApprovalDocument.LockAsync(NpgsqlTransaction tx, int documentId) =>
        tx.Connection!.ExecuteAsync("SELECT 1 FROM application WHERE application_id = (SELECT application_id FROM salary_proposal WHERE proposal_id = @documentId) FOR UPDATE", new { documentId }, tx);

    async Task IApprovalDocument.CompleteAsync(NpgsqlTransaction tx, ApprovalOutcome outcome)
    {
        var db = tx.Connection!;
        var (id, by) = await db.QuerySingleAsync<(int, int)>("SELECT application_id, created_by_user_id FROM salary_proposal WHERE proposal_id = @DocumentId", new { outcome.DocumentId }, tx);
        var scope = await access.ReachAsync(tx, id);
        if (outcome.Status == ProposalStatus.Approved)
        {
            // Only an increase comes here, so an earlier approval of the hire no longer covers it (P-09).
            await EndAsync(tx, "application_id = @id AND status = 'Approved'", new { id }, ProposalStatus.Superseded);
            await HiringApprovalService.EndAsync(tx, id, [ProposalStatus.Pending, ProposalStatus.Approved], ProposalStatus.Superseded);
        }
        await EndAsync(tx, "proposal_id = @DocumentId", new { outcome.DocumentId }, outcome.Status switch { "Approved" => ProposalStatus.Approved, "Rejected" => ProposalStatus.Rejected, _ => ProposalStatus.SentBack });
        var (title, text) = outcome.Status switch
        {
            "Approved" => ("Salary approved", "is approved. Ask management to approve the hire."), "Rejected" => ("Salary rejected", $"was rejected by {outcome.DecidedBy}: {outcome.Comments}"), _ => ("Salary sent back", $"was sent back by {outcome.DecidedBy}: {outcome.Comments}")
        };
        await audit.WriteAsync(tx, AuditActions.StatusChanged, Entity, outcome.DocumentId, scope.Title, scope.CompanyId, new AuditChanges().Add("Status", ProposalStatus.Display[ProposalStatus.Pending].Text, ProposalStatus.Display[outcome.Status].Text));
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Salary, title);
        var message = $"Salary of {scope.FullName} for {scope.JobTitle} {text}";
        await notifications.SendAsync(tx, [by], Entity, title, message.Length > 500 ? message[..497] + "..." : message, Url(id));
    }

    internal static string Url(int applicationId) => $"/Compensation/Details/{applicationId}";
}
