using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.Files;
using RMS.Libraries.Notifications;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Requisitions;

/// <summary>
/// Requisitions from draft to closure. Readable by whoever holds the view permission for the
/// department, and by the people involved: the creator, the requester and its approvers.
/// </summary>
public sealed class RequisitionService(DapperRepository database, ApprovalEngine engine, VacancyService vacancies, FileStore files,
    AuditService audit, NotificationService notifications, CurrentUser current) : IApprovalDocument
{
    public const string Entity = "Requisition";
    public string DocumentType => Entity;

    // ---------------------------------------------------------------- who may do what
    private sealed class AccessRow
    {
        public int RequisitionId { get; set; }
        public int CompanyId { get; set; }
        public int DepartmentId { get; set; }
        public int CreatedByUserId { get; set; }
        public int RequesterEmployeeId { get; set; }
        public string? RequisitionNo { get; set; }
        public string Status { get; set; } = "";
        public string DesignationName { get; set; } = "";
        public Guid? JdFileId { get; set; }
    }

    private bool IsMine(int creatorId, int requesterId) => creatorId == current.UserId || (current.EmployeeId is { } me && me == requesterId);
    private bool CanManage(int companyId, int departmentId) => companyId == current.Company?.CompanyId && current.Access.Covers(Permissions.RequisitionsManage, companyId, departmentId);
    private bool CanWorkOn(int companyId, int departmentId, int creatorId, int requesterId) => CanManage(companyId, departmentId)
        || (IsMine(creatorId, requesterId) && companyId == current.Company?.CompanyId && current.Access.Covers(Permissions.RequisitionsRaise, companyId, departmentId));

    /// <summary>The form shows the budget, so correcting someone else's requisition also needs budget access.</summary>
    private bool CanEdit(int companyId, int departmentId, int creatorId, int requesterId) => CanWorkOn(companyId, departmentId, creatorId, requesterId)
        && (IsMine(creatorId, requesterId) || current.Access.Covers(Permissions.BudgetsView, companyId, departmentId));

    public bool CanRaise => current.Can(Permissions.RequisitionsRaise) || current.Can(Permissions.RequisitionsManage);
    public bool CanRaiseForOthers => current.Can(Permissions.RequisitionsManage);
    public bool CanList => CanRaise || current.Can(Permissions.RequisitionsView);

    private void DemandList() { _ = current.CompanyId; if (!CanList) throw new ForbiddenException(); }

    /// <summary>Departments the user may raise for: null means all.</summary>
    public int[]? RaiseScope
    {
        get
        {
            var scopes = new[] { Permissions.RequisitionsRaise, Permissions.RequisitionsManage }
                .Where(current.Can).Select(p => current.Access.DepartmentScope(p, current.CompanyId)).ToList();
            return scopes.Any(s => s is null) ? null : scopes.SelectMany(s => s!).Distinct().ToArray();
        }
    }

    // ---------------------------------------------------------------- list
    private static readonly Dictionary<string, string> Sorts = new()
    {
        ["newest"] = "r.requisition_id", ["number"] = "r.requisition_no", ["position"] = "lower(g.designation_name)", ["department"] = "lower(d.department_name)",
        ["requester"] = "lower(q.employee_name)", ["vacancies"] = "r.vacancies"
    };

    private const string ListFrom = """
        FROM requisition r JOIN department_master d USING (department_id) JOIN designation_master g USING (designation_id)
        JOIN employee_master q ON q.employee_id = r.requester_employee_id LEFT JOIN location_master l ON l.location_id = r.location_id
        WHERE r.company_id = @CompanyId
          AND ((@CanView AND (@Scope::int[] IS NULL OR r.department_id = ANY(@Scope))) OR r.created_by_user_id = @UserId OR r.requester_employee_id = @EmployeeId)
          AND (r.status <> 'Draft' OR r.created_by_user_id = @UserId OR r.requester_employee_id = @EmployeeId OR @CanManage)
          AND (NOT @Mine OR r.created_by_user_id = @UserId OR r.requester_employee_id = @EmployeeId)
        """;

    private object ListScope(bool mine) => new
    {
        current.CompanyId, current.UserId, current.EmployeeId, Mine = mine, CanView = current.Can(Permissions.RequisitionsView), CanManage = current.Can(Permissions.RequisitionsManage),
        Scope = current.Access.DepartmentScope(Permissions.RequisitionsView, current.CompanyId)
    };

    public async Task<PageResult<RequisitionRow>> ListAsync(RequisitionQuery query, CancellationToken ct = default)
    {
        DemandList();
        const string from = ListFrom + """

              AND (@State::text IS NULL OR r.status = @State OR (@State = 'Hiring' AND r.status IN ('Approved', 'PartlyClosed')))
              AND (@DepartmentId::int IS NULL OR r.department_id = @DepartmentId)
              AND (@HiringType::text IS NULL OR r.hiring_type = @HiringType)
              AND (@Pattern::text IS NULL OR concat_ws(' ', r.requisition_no, g.designation_name, q.employee_name, d.department_name) ILIKE @Pattern)
            """;
        var args = new DynamicParameters(ListScope(query.Mine));
        args.AddDynamicParams(new { State = Blank(query.State), query.DepartmentId, HiringType = Blank(query.HiringType), query.Pattern, query.Limit, query.Offset });
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        if (string.IsNullOrEmpty(query.Sort)) query.Desc = true; // Newest first unless a column was chosen.
        var rows = await database.QueryAsync<RequisitionRow>($"""
            SELECT r.requisition_id, r.requisition_no, g.designation_name, d.department_name, l.location_name, r.hiring_type, q.employee_name AS requester_name, r.status,
                   r.vacancies, (SELECT count(*) FROM vacancy v WHERE v.requisition_id = r.requisition_id AND v.status = 'Open')::int AS open_count, r.created_on, r.first_submitted_on,
                   (SELECT string_agg(coalesce(e.employee_name, m.role_name), ', ') FROM approval_request a JOIN approval_task t USING (request_id)
                      LEFT JOIN employee_master e ON e.employee_id = t.approver_employee_id LEFT JOIN role_master m ON m.role_id = t.approver_role_id
                     WHERE a.document_type = 'Requisition' AND a.document_id = r.requisition_id AND t.status = 'Pending') AS pending_with
            {from} ORDER BY {query.OrderBy(Sorts, "newest")}, r.requisition_id DESC LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<RequisitionRow>.Create(rows, total, query);
    }

    /// <summary>Open positions across the requisitions this user can list.</summary>
    public Task<int> OpenVacancyCountAsync(CancellationToken ct = default)
    {
        DemandList();
        return database.QuerySingleOrDefaultAsync<int>("SELECT count(*) FROM vacancy v WHERE v.status = 'Open' AND v.requisition_id IN (SELECT r.requisition_id " + ListFrom + ")", ListScope(false), ct);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    // ---------------------------------------------------------------- form
    private const string FormSql = """
        SELECT r.*, q.employee_name || ' (' || q.employee_code || ')' AS requester_label, p.employee_name || ' (' || p.employee_code || ')' AS replaced_label,
               m.employee_name || ' (' || m.employee_code || ')' AS position_manager_label, f.file_name AS jd_file_name
        FROM requisition r JOIN employee_master q ON q.employee_id = r.requester_employee_id LEFT JOIN employee_master p ON p.employee_id = r.replaced_employee_id
        LEFT JOIN employee_master m ON m.employee_id = r.position_manager_id LEFT JOIN stored_file f ON f.file_id = r.jd_file_id
        WHERE r.requisition_id = @id AND r.company_id = @CompanyId
        """;

    /// <summary>An empty form requested by the current user, or an existing draft.</summary>
    public async Task<RequisitionForm> GetFormAsync(int id, CancellationToken ct = default)
    {
        if (id == 0)
        {
            if (!CanRaise) throw new ForbiddenException();
            var me = await database.QuerySingleOrDefaultAsync<EmployeeLookup>("SELECT employee_id AS id, employee_name || ' (' || employee_code || ')' AS name FROM employee_master WHERE employee_id = @EmployeeId AND is_active", new { current.EmployeeId }, ct);
            return new RequisitionForm { RequesterEmployeeId = me?.Id, RequesterLabel = me?.Name };
        }
        var access = await FindAsync(id, ct);
        if (!CanEdit(access.CompanyId, access.DepartmentId, access.CreatedByUserId, access.RequesterEmployeeId)) throw new RecordNotFoundException();
        DemandEditable(access.Status);
        var form = await database.QuerySingleOrDefaultAsync<RequisitionForm>(FormSql, new { id, current.CompanyId }, ct) ?? throw new RecordNotFoundException();
        (form.BudgetCtc, form.MinExperience, form.MaxExperience) = (Money.Plain(form.BudgetCtc), Money.Plain(form.MinExperience), Money.Plain(form.MaxExperience));
        return form;
    }

    private static void DemandEditable(string status)
    {
        if (status is not (RequisitionStatus.Draft or RequisitionStatus.Clarification))
            throw new BusinessRuleException("This requisition can no longer be edited. After approval, use an amendment.");
    }

    private Task<AccessRow> FindAsync(int id, CancellationToken ct) => FindAsync(sql => database.QuerySingleOrDefaultAsync<AccessRow>(sql, new { id }, ct));
    private static Task<AccessRow> FindAsync(NpgsqlTransaction tx, int id) => FindAsync(sql => tx.Connection!.QuerySingleOrDefaultAsync<AccessRow>(sql + " FOR UPDATE OF r", new { id }, tx));
    private static async Task<AccessRow> FindAsync(Func<string, Task<AccessRow?>> query) =>
        await query("SELECT r.*, g.designation_name FROM requisition r JOIN designation_master g USING (designation_id) WHERE r.requisition_id = @id") ?? throw new RecordNotFoundException();

    /// <summary>Saves a draft, or saves and sends it for approval.</summary>
    public async Task<int> SaveAsync(RequisitionForm form, UploadedFile? upload, bool submit)
    {
        var companyId = current.CompanyId;
        if (!CanRaise) throw new ForbiddenException();
        Guid? added = null, dropped = null;
        try
        {
            var id = await DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
            {
                RequisitionForm? old = null;
                if (form.RequisitionId != 0)
                {
                    var access = await FindAsync(tx, form.RequisitionId);
                    if (!CanEdit(access.CompanyId, access.DepartmentId, access.CreatedByUserId, access.RequesterEmployeeId)) throw new RecordNotFoundException();
                    DemandEditable(access.Status);
                    old = await tx.Connection!.QuerySingleAsync<RequisitionForm>(FormSql, new { id = form.RequisitionId, current.CompanyId }, tx);
                    if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
                }
                if (RaiseScope is { } scope && !scope.Contains(form.DepartmentId!.Value)) throw new BusinessRuleException("You cannot raise requisitions for this department.", nameof(form.DepartmentId));

                var changes = await CheckAsync(tx, companyId, form, old);
                form.JdFileId = old?.JdFileId;
                if (upload is not null || form.RemoveFile) (dropped, form.JdFileId) = (old?.JdFileId, null);
                if (upload is not null)
                {
                    form.JdFileId = added = await files.SaveAsync(tx, companyId, upload);
                    changes.Add("Attached file", old?.JdFileName, upload.FileName);
                }
                else if (dropped is not null) changes.Add("Attached file", old?.JdFileName, null);

                form.RequisitionId = await WriteAsync(tx, companyId, form, old is null);
                if (dropped is not null) await tx.Connection!.ExecuteAsync("DELETE FROM stored_file WHERE file_id = @dropped", new { dropped }, tx);
                if (old is null || changes.Count > 0)
                    await audit.WriteAsync(tx, old is null ? AuditActions.Created : AuditActions.Updated, Entity, form.RequisitionId, await NameAsync(tx, form.RequisitionId), companyId, changes);
                if (submit) await SubmitAsync(tx, form);
                return form.RequisitionId;
            }));
            files.Delete(dropped);
            return id;
        }
        catch
        {
            files.Delete(added); // The transaction rolled back, so nothing points at this file.
            throw;
        }
    }

    private static Task<string> NameAsync(NpgsqlTransaction tx, int id) => tx.Connection!.QuerySingleAsync<string>(
        "SELECT coalesce(r.requisition_no, 'Draft') || ' · ' || g.designation_name FROM requisition r JOIN designation_master g USING (designation_id) WHERE r.requisition_id = @id", new { id }, tx);

    /// <summary>Normalizes the form, checks every linked record and collects the changes for the audit trail.</summary>
    private async Task<AuditChanges> CheckAsync(NpgsqlTransaction tx, int companyId, RequisitionForm form, RequisitionForm? old)
    {
        var changes = new AuditChanges().Add("Hiring type", old is null ? null : HiringTypes.Text(old.HiringType!), HiringTypes.Text(form.HiringType!));
        await CheckRequesterAsync(tx, changes, form, old);
        await CheckReplacementAsync(tx, companyId, changes, form, old);

        Task Link(string label, string prefix, int? oldId, int? newId, string property) => MasterLinks.CheckAsync(tx, companyId, changes, label, prefix, oldId, newId, property);
        await Link("Department", "department", old?.DepartmentId, form.DepartmentId, nameof(form.DepartmentId));
        await Link("Designation", "designation", old?.DesignationId, form.DesignationId, nameof(form.DesignationId));
        await Link("Grade", "grade", old?.GradeId, form.GradeId, nameof(form.GradeId));
        await Link("Location", "location", old?.LocationId, form.LocationId, nameof(form.LocationId));
        await Link("Employment type", "employment_type", old?.EmploymentTypeId, form.EmploymentTypeId, nameof(form.EmploymentTypeId));
        await Link("Business unit", "business_unit", old?.BusinessUnitId, form.BusinessUnitId, nameof(form.BusinessUnitId));
        await Link("Cost centre", "cost_centre", old?.CostCentreId, form.CostCentreId, nameof(form.CostCentreId));
        await Link("Job description", "job_description", old?.JobDescriptionId, form.JobDescriptionId, nameof(form.JobDescriptionId));
        if (form.PositionManagerId != old?.PositionManagerId)
        {
            var name = form.PositionManagerId is null ? null : await tx.Connection!.QuerySingleOrDefaultAsync<string>(
                "SELECT employee_name || ' (' || employee_code || ')' FROM employee_master WHERE employee_id = @PositionManagerId AND company_id = @companyId AND is_active", new { form.PositionManagerId, companyId }, tx)
                ?? throw new BusinessRuleException("Choose an active employee of this company.", nameof(form.PositionManagerId));
            changes.Add("Will report to", old?.PositionManagerLabel, name);
        }

        (form.Qualification, form.Skills) = (TextRules.Clean(form.Qualification), TextRules.Clean(form.Skills));
        (form.JobDescription, form.Justification) = (TextRules.Multiline(form.JobDescription), TextRules.Multiline(form.Justification));
        changes.Add("Vacancies", old?.Vacancies, form.Vacancies)
            .Add("Minimum experience", Money.Plain(old?.MinExperience), Money.Plain(form.MinExperience)).Add("Maximum experience", Money.Plain(old?.MaxExperience), Money.Plain(form.MaxExperience))
            .Add("Qualification", old?.Qualification, form.Qualification).Add("Skills", old?.Skills, form.Skills)
            .Add("Justification", old?.Justification, form.Justification);
        if (old?.JobDescription != form.JobDescription) changes.Add("Job description text", null, "Changed");
        if (old?.BudgetCtc != form.BudgetCtc) changes.Add("Budgeted CTC", null, "Changed"); // The audit trail has more readers than budgets have.
        return changes;
    }

    /// <summary>HR may raise for anyone they can see. Everyone else raises for themselves.</summary>
    private async Task CheckRequesterAsync(NpgsqlTransaction tx, AuditChanges changes, RequisitionForm form, RequisitionForm? old)
    {
        const string field = nameof(RequisitionForm.RequesterEmployeeId);
        if (!current.Access.Covers(Permissions.RequisitionsManage, current.CompanyId, form.DepartmentId!.Value))
        {
            form.RequesterEmployeeId = old?.RequesterEmployeeId ?? current.EmployeeId
                ?? throw new BusinessRuleException("Your login is not linked to an employee record, so approval cannot be routed. Ask your administrator to link it.");
        }
        if (form.RequesterEmployeeId is not { } id) throw new BusinessRuleException("Choose who needs this hire.", field);
        if (id == old?.RequesterEmployeeId) return;
        var person = await tx.Connection!.QuerySingleOrDefaultAsync<(int CompanyId, string Label)?>(
            "SELECT company_id, employee_name || ' (' || employee_code || ')' FROM employee_master WHERE employee_id = @id AND is_active", new { id }, tx);
        if (person is null || (id != current.EmployeeId && !current.Access.Has(Permissions.EmployeesView, person.Value.CompanyId))) throw new BusinessRuleException("Choose an active employee.", field);
        changes.Add("Requested by", old?.RequesterLabel, person.Value.Label);
    }

    private async Task CheckReplacementAsync(NpgsqlTransaction tx, int companyId, AuditChanges changes, RequisitionForm form, RequisitionForm? old)
    {
        if (form.HiringType == HiringTypes.New) (form.ReplacedEmployeeId, form.LastWorkingDate) = (null, null);
        else form.Vacancies = 1;
        string? label = null;
        if (form.ReplacedEmployeeId is { } id)
        {
            const string field = nameof(RequisitionForm.ReplacedEmployeeId);
            var person = await tx.Connection!.QuerySingleOrDefaultAsync<(int DepartmentId, string Label, DateOnly? LastDay)?>(
                "SELECT department_id, employee_name || ' (' || employee_code || ')', last_working_date FROM employee_master WHERE employee_id = @id AND company_id = @companyId", new { id, companyId }, tx);
            if (person is null || (id != old?.ReplacedEmployeeId && RaiseScope is { } scope && !scope.Contains(person.Value.DepartmentId)))
                throw new BusinessRuleException("Choose an employee of this company and department.", field);
            if (id == form.RequesterEmployeeId) throw new BusinessRuleException("The requester cannot be the person being replaced.", field);
            var other = await tx.Connection!.QuerySingleOrDefaultAsync<string>(
                "SELECT requisition_no FROM requisition WHERE replaced_employee_id = @id AND requisition_id <> @RequisitionId AND status NOT IN ('Draft', 'Rejected', 'Cancelled')", new { id, form.RequisitionId }, tx);
            if (other is not null) throw new BusinessRuleException($"{other} already replaces this employee.", field);
            // The date decides whether Management must approve, so the employee record wins over what was typed.
            form.LastWorkingDate = person.Value.LastDay ?? form.LastWorkingDate;
            label = person.Value.Label;
        }
        changes.Add("Employee being replaced", old?.ReplacedLabel, label).Add("Last working date", old?.LastWorkingDate, form.LastWorkingDate);
    }

    private async Task<int> WriteAsync(NpgsqlTransaction tx, int companyId, RequisitionForm form, bool isNew)
    {
        var args = new DynamicParameters(new { companyId, current.UserId });
        args.AddDynamicParams(form);
        return isNew
            ? await tx.Connection!.QuerySingleAsync<int>("""
                INSERT INTO requisition (company_id, hiring_type, requester_employee_id, department_id, designation_id, business_unit_id, cost_centre_id, grade_id, location_id, employment_type_id,
                    position_manager_id, vacancies, budget_ctc, min_experience, max_experience, qualification, skills, job_description_id, job_description, jd_file_id, justification,
                    replaced_employee_id, last_working_date, created_by_user_id)
                VALUES (@companyId, @HiringType, @RequesterEmployeeId, @DepartmentId, @DesignationId, @BusinessUnitId, @CostCentreId, @GradeId, @LocationId, @EmploymentTypeId,
                    @PositionManagerId, @Vacancies, @BudgetCtc, @MinExperience, @MaxExperience, @Qualification, @Skills, @JobDescriptionId, @JobDescription, @JdFileId, @Justification,
                    @ReplacedEmployeeId, @LastWorkingDate, @UserId) RETURNING requisition_id
                """, args, tx)
            : await tx.Connection!.QuerySingleAsync<int>("""
                UPDATE requisition SET hiring_type = @HiringType, requester_employee_id = @RequesterEmployeeId, department_id = @DepartmentId, designation_id = @DesignationId,
                       business_unit_id = @BusinessUnitId, cost_centre_id = @CostCentreId, grade_id = @GradeId, location_id = @LocationId, employment_type_id = @EmploymentTypeId,
                       position_manager_id = @PositionManagerId, vacancies = @Vacancies, budget_ctc = @BudgetCtc, min_experience = @MinExperience, max_experience = @MaxExperience,
                       qualification = @Qualification, skills = @Skills, job_description_id = @JobDescriptionId, job_description = @JobDescription, jd_file_id = @JdFileId,
                       justification = @Justification, replaced_employee_id = @ReplacedEmployeeId, last_working_date = @LastWorkingDate,
                       updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                WHERE requisition_id = @RequisitionId RETURNING requisition_id
                """, args, tx);
    }

    // ---------------------------------------------------------------- approval
    private async Task SubmitAsync(NpgsqlTransaction tx, RequisitionForm form)
    {
        var missing = RequisitionRules.Missing(form, form.JdFileId is not null);
        if (missing.Count > 0) throw new IncompleteException(missing);

        var db = tx.Connection!;
        var number = await db.QuerySingleAsync<string?>("SELECT requisition_no FROM requisition WHERE requisition_id = @RequisitionId", new { form.RequisitionId }, tx)
            ?? await DocumentNumber.NextAsync(tx, current.CompanyId, DocumentNumber.Requisition);
        await db.ExecuteAsync("UPDATE requisition SET requisition_no = @number, first_submitted_on = coalesce(first_submitted_on, now()), status = 'Pending' WHERE requisition_id = @RequisitionId",
            new { number, form.RequisitionId }, tx);
        await SendForApprovalAsync(tx, engine, form.RequisitionId, Entity, form.RequisitionId, form.Vacancies!.Value, form.BudgetCtc!.Value);
        await audit.WriteAsync(tx, AuditActions.Submitted, Entity, form.RequisitionId, await NameAsync(tx, form.RequisitionId), current.CompanyId);
    }

    /// <summary>Shared with amendments, which follow the same policy with their proposed numbers.</summary>
    internal static async Task SendForApprovalAsync(NpgsqlTransaction tx, ApprovalEngine engine, int requisitionId, string documentType, int documentId, int vacancies, decimal budget)
    {
        var r = await tx.Connection!.QuerySingleAsync<(int CompanyId, int DepartmentId, int RequesterId, string No, string HiringType, DateOnly? LastDay, DateTime RaisedOn, string Designation)>("""
            SELECT r.company_id, r.department_id, r.requester_employee_id, r.requisition_no, r.hiring_type, r.last_working_date, r.first_submitted_on, g.designation_name
            FROM requisition r JOIN designation_master g USING (designation_id) WHERE r.requisition_id = @requisitionId
            """, new { requisitionId }, tx);
        var facts = new Dictionary<string, object?>
        {
            ["hiring_type"] = r.HiringType, ["vacancies"] = vacancies, ["budget_per_vacancy"] = budget, ["total_budget"] = budget * vacancies,
            ["days_after_lwd"] = RequisitionRules.DaysAfterLastWorkingDate(r.HiringType, r.LastDay, DateOnly.FromDateTime(IndianTimeZone.FromUtc(r.RaisedOn)))
        };
        var title = documentType == Entity ? $"{r.No} · {r.Designation}" : $"Amendment to {r.No} · {r.Designation}";
        await engine.SubmitAsync(tx, new ApprovalSubmission(ApprovalWorkflowTypes.Requisition, documentType, documentId, title, $"/Requisitions/Details/{requisitionId}",
            r.CompanyId, r.DepartmentId, r.RequesterId, facts));
    }

    Task IApprovalDocument.LockAsync(NpgsqlTransaction tx, int documentId) => VacancyService.LockAsync(tx, documentId);

    async Task IApprovalDocument.CompleteAsync(NpgsqlTransaction tx, ApprovalOutcome outcome)
    {
        var db = tx.Connection!;
        var status = outcome.Status switch { "Approved" => RequisitionStatus.Approved, "Rejected" => RequisitionStatus.Rejected, _ => RequisitionStatus.Clarification };
        await db.ExecuteAsync("""
            UPDATE requisition SET status = @status, approved_on = CASE WHEN @status = 'Approved' THEN now() END, updated_on = now(), row_version = row_version + 1 WHERE requisition_id = @DocumentId
            """, new { status, outcome.DocumentId }, tx);
        var r = await FindAsync(tx, outcome.DocumentId);
        if (status == RequisitionStatus.Approved)
        {
            var count = await db.QuerySingleAsync<int>("SELECT vacancies FROM requisition WHERE requisition_id = @DocumentId", new { outcome.DocumentId }, tx);
            await VacancyService.AddAsync(tx, r.CompanyId, r.RequisitionId, count);
            var hr = await db.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.JobsManage, r.CompanyId, r.DepartmentId }, tx);
            await notifications.SendAsync(tx, hr, Entity, "Requisition approved", $"{r.RequisitionNo} for {r.DesignationName} is approved. Create the job to start hiring.", Url(r.RequisitionId));
        }
        await audit.WriteAsync(tx, AuditActions.StatusChanged, Entity, r.RequisitionId, $"{r.RequisitionNo} · {r.DesignationName}", r.CompanyId,
            new AuditChanges().Add("Status", RequisitionStatus.Display[RequisitionStatus.Pending].Text, RequisitionStatus.Display[status].Text));
        var (title, text) = status switch
        {
            RequisitionStatus.Approved => ("Requisition approved", "is fully approved."),
            RequisitionStatus.Rejected => ("Requisition rejected", $"was rejected by {outcome.DecidedBy}: {outcome.Comments}"),
            _ => ("Clarification needed", $"was sent back by {outcome.DecidedBy}: {outcome.Comments}")
        };
        await NotifyOwnersAsync(tx, notifications, r.RequisitionId, title, $"{r.RequisitionNo} for {r.DesignationName} {text}");
    }

    internal static string Url(int id) => $"/Requisitions/Details/{id}";

    /// <summary>Tells the creator and the requester.</summary>
    internal static async Task NotifyOwnersAsync(NpgsqlTransaction tx, NotificationService notifications, int requisitionId, string title, string message, int? except = null)
    {
        var users = await tx.Connection!.QueryAsync<int>("""
            SELECT u.user_id FROM requisition r JOIN user_master u ON u.user_id = r.created_by_user_id OR u.employee_id = r.requester_employee_id WHERE r.requisition_id = @requisitionId
            """, new { requisitionId }, tx);
        await notifications.SendAsync(tx, users.Where(u => u != except), Entity, title, message, Url(requisitionId));
    }

    // ---------------------------------------------------------------- cancel, close and reopen
    private static bool CanCancel(string status) => status is RequisitionStatus.Draft or RequisitionStatus.Pending or RequisitionStatus.Clarification or RequisitionStatus.Approved;

    public Task CancelAsync(ReasonForm form)
    {
        var reason = TextRules.Clean(form.Reason) ?? throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
        return database.InTransactionAsync(async tx =>
        {
            var r = await FindAsync(tx, form.Id);
            if (!CanWorkOn(r.CompanyId, r.DepartmentId, r.CreatedByUserId, r.RequesterEmployeeId)) throw new RecordNotFoundException();
            if (!CanCancel(r.Status)) throw new BusinessRuleException("This requisition can no longer be cancelled. Close the remaining vacancies instead.");
            if (r.Status == RequisitionStatus.Approved)
            {
                current.DemandDepartment(Permissions.RequisitionsManage, r.CompanyId, r.DepartmentId);
                if ((await VacancyService.CountsAsync(tx, r.RequisitionId)).Reserved > 0) throw new BusinessRuleException("A candidate has accepted an offer for this requisition, so it cannot be cancelled.");
                await RequisitionAmendmentService.CancelLiveAsync(tx, r.RequisitionId);
                await tx.Connection!.ExecuteAsync("UPDATE vacancy SET status = 'Closed', status_on = now() WHERE requisition_id = @RequisitionId", new { r.RequisitionId }, tx);
                await vacancies.EndJobAsync(tx, r.RequisitionId, "Cancelled", "The requisition was cancelled: " + reason);
            }
            await ApprovalEngine.CancelAsync(tx, Entity, r.RequisitionId);
            await tx.Connection!.ExecuteAsync("UPDATE requisition SET status = 'Cancelled', updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE requisition_id = @RequisitionId", new { r.RequisitionId, current.UserId }, tx);
            await audit.WriteAsync(tx, AuditActions.Cancelled, Entity, r.RequisitionId, $"{r.RequisitionNo ?? "Draft"} · {r.DesignationName}", r.CompanyId, new AuditChanges().Add("Reason", null, reason));
            if (r.Status != RequisitionStatus.Draft)
                await NotifyOwnersAsync(tx, notifications, r.RequisitionId, "Requisition cancelled", $"{r.RequisitionNo} was cancelled by {current.FullName}: {reason}", current.UserId);
        });
    }

    public Task CloseAsync(VacancyChangeForm form) => ChangeVacanciesAsync(form, close: true);
    public Task ReopenAsync(VacancyChangeForm form) => ChangeVacanciesAsync(form, close: false);

    private Task ChangeVacanciesAsync(VacancyChangeForm form, bool close)
    {
        var reason = TextRules.Clean(form.Reason) ?? throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
        if (form.Vacancies is not > 0) throw new BusinessRuleException("Enter 1 or more.", nameof(form.Vacancies));
        return database.InTransactionAsync(async tx =>
        {
            var r = await FindAsync(tx, form.RequisitionId);
            if (r.CompanyId != current.CompanyId) throw new RecordNotFoundException();
            current.DemandDepartment(Permissions.RequisitionsManage, r.CompanyId, r.DepartmentId);
            if (r.Status is not (RequisitionStatus.Approved or RequisitionStatus.PartlyClosed or RequisitionStatus.Closed)) throw new BusinessRuleException("Only an approved requisition has vacancies.");
            // An amendment is judged against the current positions, so they stay as they are until it is decided.
            if (await tx.Connection!.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM requisition_amendment WHERE requisition_id = @RequisitionId AND status IN ('Pending', 'Clarification'))", new { r.RequisitionId }, tx))
                throw new BusinessRuleException("An amendment is in progress. Wait for the decision or withdraw it first.");
            await vacancies.MoveManyAsync(tx, r.RequisitionId, form.Vacancies.Value, close, reason, current.UserId);
            await audit.WriteAsync(tx, close ? AuditActions.Closed : AuditActions.Reopened, Entity, r.RequisitionId, $"{r.RequisitionNo} · {r.DesignationName}", r.CompanyId,
                new AuditChanges().Add("Vacancies", null, form.Vacancies).Add("Reason", null, reason));
            var plural = form.Vacancies == 1 ? "vacancy was" : "vacancies were";
            await NotifyOwnersAsync(tx, notifications, r.RequisitionId, close ? "Vacancies closed" : "Vacancies reopened",
                $"{form.Vacancies} {plural} {(close ? "closed" : "reopened")} on {r.RequisitionNo} by {current.FullName}: {reason}", current.UserId);
        });
    }

    // ---------------------------------------------------------------- detail
    /// <summary>A draft is private to its owners and to HR until it is submitted.</summary>
    private async Task<bool> CanReadAsync(AccessRow r, CancellationToken ct) =>
        current.Access.Covers(r.Status == RequisitionStatus.Draft ? Permissions.RequisitionsManage : Permissions.RequisitionsView, r.CompanyId, r.DepartmentId) || IsMine(r.CreatedByUserId, r.RequesterEmployeeId) || await IsApproverAsync(r.RequisitionId, ct);

    private async Task<bool> IsApproverAsync(int id, CancellationToken ct)
    {
        if (await engine.IsApproverAsync(Entity, [id], ct)) return true;
        var amendments = await database.QueryAsync<int>("SELECT amendment_id FROM requisition_amendment WHERE requisition_id = @id", new { id }, ct);
        return amendments.Count > 0 && await engine.IsApproverAsync(RequisitionAmendmentService.Entity, [.. amendments], ct);
    }

    public async Task<RequisitionDetail> DetailAsync(int id, CancellationToken ct = default)
    {
        var access = await FindAsync(id, ct);
        if (!await CanReadAsync(access, ct)) throw new RecordNotFoundException();
        var d = (await database.QuerySingleOrDefaultAsync<RequisitionDetail>("""
            SELECT r.*, c.company_name, d.department_name, g.designation_name, b.business_unit_name, k.cost_centre_name, a.grade_name, l.location_name, t.employment_type_name,
                   q.employee_name AS requester_name, u.full_name AS created_by_name, u.employee_id AS creator_employee_id, m.employee_name AS position_manager_name,
                   p.employee_name || ' (' || p.employee_code || ')' AS replaced_employee_name, f.file_name AS jd_file_name, j.job_id, j.job_no, j.status AS job_status
            FROM requisition r JOIN company_master c ON c.company_id = r.company_id JOIN department_master d ON d.department_id = r.department_id JOIN designation_master g ON g.designation_id = r.designation_id
            JOIN employee_master q ON q.employee_id = r.requester_employee_id JOIN user_master u ON u.user_id = r.created_by_user_id
            LEFT JOIN business_unit_master b ON b.business_unit_id = r.business_unit_id LEFT JOIN cost_centre_master k ON k.cost_centre_id = r.cost_centre_id
            LEFT JOIN grade_master a ON a.grade_id = r.grade_id LEFT JOIN location_master l ON l.location_id = r.location_id LEFT JOIN employment_type_master t ON t.employment_type_id = r.employment_type_id
            LEFT JOIN employee_master m ON m.employee_id = r.position_manager_id LEFT JOIN employee_master p ON p.employee_id = r.replaced_employee_id
            LEFT JOIN stored_file f ON f.file_id = r.jd_file_id LEFT JOIN job j ON j.requisition_id = r.requisition_id AND j.status <> 'Cancelled'
            WHERE r.requisition_id = @id
            """, new { id }, ct))!;
        d.Counts = (await database.QuerySingleOrDefaultAsync<VacancyCounts>(VacancyService.CountsSql, new { requisitionId = id }, ct))!;
        d.Rounds = await engine.HistoryAsync(Entity, [id], ct);
        d.Amendments = await RequisitionAmendmentService.ListAsync(database, id, ct);
        var amendmentIds = d.Amendments.Select(a => a.AmendmentId).ToArray();
        var amendmentRounds = (await engine.HistoryAsync(RequisitionAmendmentService.Entity, amendmentIds, ct)).ToLookup(r => r.DocumentId);
        foreach (var amendment in d.Amendments) amendment.Rounds = [.. amendmentRounds[amendment.AmendmentId]];
        d.History = [.. (await audit.HistoryAsync(Entity, [id], ct)).Concat(await audit.HistoryAsync(RequisitionAmendmentService.Entity, amendmentIds, ct)).OrderByDescending(h => h.AuditId)];

        if (d.Status == RequisitionStatus.Pending) (d.MyTaskId, d.MyTaskFor) = (await engine.MyTaskAsync(Entity, id, ct), "this requisition");
        else if (d.LiveAmendment is { Status: "Pending" } live) (d.MyTaskId, d.MyTaskFor) = (await engine.MyTaskAsync(RequisitionAmendmentService.Entity, live.AmendmentId, ct), "this amendment");

        var isMine = IsMine(d.CreatedByUserId, d.RequesterEmployeeId);
        var canWork = CanWorkOn(d.CompanyId, d.DepartmentId, d.CreatedByUserId, d.RequesterEmployeeId);
        var canManage = CanManage(d.CompanyId, d.DepartmentId);
        var isHiring = d.Status is RequisitionStatus.Approved or RequisitionStatus.PartlyClosed;
        d.CanSeeBudget = isMine || current.Access.Covers(Permissions.BudgetsView, d.CompanyId, d.DepartmentId) || await IsApproverAsync(id, ct);
        if (!d.CanSeeBudget) d.BudgetCtc = null;
        d.CanEdit = CanEdit(d.CompanyId, d.DepartmentId, d.CreatedByUserId, d.RequesterEmployeeId) && d.Status is RequisitionStatus.Draft or RequisitionStatus.Clarification;
        d.CanCancel = canWork && CanCancel(d.Status) && (d.Status != RequisitionStatus.Approved || canManage) && d.Counts.Reserved == 0;
        d.CanAmend = canWork && d.CanSeeBudget && isHiring && d.LiveAmendment is null;
        d.CanClose = canManage && isHiring && d.Counts.Open > 0 && d.LiveAmendment is null;
        d.CanReopen = canManage && d.Status is RequisitionStatus.PartlyClosed or RequisitionStatus.Closed && d.Counts.Closed > 0 && d.LiveAmendment is null;
        d.CanCreateJob = isHiring && d.JobId is null && d.CompanyId == current.Company?.CompanyId && current.Access.Covers(Permissions.JobsManage, d.CompanyId, d.DepartmentId);
        d.CanOpenJob = d.JobId is not null && current.Access.Covers(Permissions.JobsView, d.CompanyId, d.DepartmentId);
        if (d.CanEdit)
        {
            var form = await database.QuerySingleOrDefaultAsync<RequisitionForm>(FormSql, new { id, d.CompanyId }, ct);
            d.Missing = RequisitionRules.Missing(form!, d.JdFileId is not null).Select(m => m.Message).ToList();
        }
        return d;
    }

    /// <summary>The attached job description, for anyone who may read the requisition.</summary>
    public async Task<(Stream Content, StoredFile File)> OpenFileAsync(int id, CancellationToken ct = default)
    {
        var access = await FindAsync(id, ct);
        if (access.JdFileId is not { } fileId || !await CanReadAsync(access, ct)) throw new RecordNotFoundException();
        var file = await database.QuerySingleOrDefaultAsync<StoredFile>("SELECT * FROM stored_file WHERE file_id = @fileId", new { fileId }, ct);
        return (files.Open(fileId), file!);
    }

    // ---------------------------------------------------------------- lookups for the form
    /// <summary>
    /// People of the selected company. For a replacement: anyone, including people who have left, in the
    /// departments the user raises for. Otherwise: active employees, as the position's manager.
    /// </summary>
    public Task<List<EmployeeLookup>> LookupAsync(string? term, bool forReplacement, CancellationToken ct = default)
    {
        if (!CanRaise) throw new ForbiddenException();
        var pattern = ListQuery.ToPattern(term);
        if (pattern is null) return Task.FromResult(new List<EmployeeLookup>());
        return database.QueryAsync<EmployeeLookup>("""
            SELECT e.employee_id AS id, e.employee_name || ' (' || e.employee_code || ')' AS name,
                   concat_ws(' · ', g.designation_name, d.department_name, CASE WHEN e.last_working_date IS NOT NULL THEN 'Last day ' || to_char(e.last_working_date, 'DD Mon YYYY') WHEN NOT e.is_active THEN 'Inactive' END) AS detail
            FROM employee_master e JOIN designation_master g USING (designation_id) JOIN department_master d USING (department_id)
            WHERE e.company_id = @CompanyId AND (@forReplacement OR e.is_active) AND (NOT @forReplacement OR @Scope::int[] IS NULL OR e.department_id = ANY(@Scope))
              AND concat_ws(' ', e.employee_code, e.employee_name) ILIKE @pattern
            ORDER BY e.is_active DESC, e.employee_name LIMIT 10
            """, new { current.CompanyId, Scope = RaiseScope, forReplacement, pattern }, ct);
    }

    /// <summary>Text of a standard job description, to copy into the form.</summary>
    public async Task<(string Description, string? Qualification, string? Skills)> TemplateAsync(int id, CancellationToken ct = default)
    {
        if (!CanRaise) throw new ForbiddenException();
        return await database.QuerySingleOrDefaultAsync<(string, string?, string?)?>(
            "SELECT description, qualification, skills FROM job_description_master WHERE job_description_id = @id AND is_active AND (company_id = @CompanyId OR company_id IS NULL)", new { id, current.CompanyId }, ct)
            ?? throw new RecordNotFoundException();
    }

    // ---------------------------------------------------------------- budget
    /// <summary>
    /// Approved budget by department for requisitions approved in the period, split by what happened to
    /// each position. Amount per vacancy times positions, so the parts always add up to the total.
    /// </summary>
    public Task<List<BudgetRow>> BudgetAsync(DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        current.Demand(Permissions.BudgetsView, current.CompanyId);
        current.Demand(Permissions.RequisitionsView, current.CompanyId);
        var scopes = new[] { Permissions.BudgetsView, Permissions.RequisitionsView }.Select(p => current.Access.DepartmentScope(p, current.CompanyId)).Where(s => s is not null).ToList();
        return database.QueryAsync<BudgetRow>("""
            WITH positions AS (
                SELECT r.department_id, r.budget_ctc, v.status FROM requisition r JOIN vacancy v USING (requisition_id)
                WHERE r.company_id = @CompanyId AND r.status <> 'Cancelled' AND (@From::timestamptz IS NULL OR r.approved_on >= @From) AND (@To::timestamptz IS NULL OR r.approved_on < @To)),
            waiting AS (
                SELECT department_id, sum(budget_ctc * vacancies) AS amount FROM requisition WHERE company_id = @CompanyId AND status = 'Pending' GROUP BY department_id)
            SELECT d.department_name, count(p.status)::int AS vacancies, coalesce(sum(p.budget_ctc), 0) AS approved,
                   coalesce(sum(p.budget_ctc) FILTER (WHERE p.status = 'Filled'), 0) AS filled, coalesce(sum(p.budget_ctc) FILTER (WHERE p.status = 'Reserved'), 0) AS reserved,
                   coalesce(sum(p.budget_ctc) FILTER (WHERE p.status = 'Open'), 0) AS open_amount, coalesce(sum(p.budget_ctc) FILTER (WHERE p.status = 'Closed'), 0) AS closed,
                   coalesce(max(w.amount), 0) AS awaiting
            FROM department_master d LEFT JOIN positions p USING (department_id) LEFT JOIN waiting w USING (department_id)
            WHERE d.company_id = @CompanyId AND (@ScopeA::int[] IS NULL OR d.department_id = ANY(@ScopeA)) AND (@ScopeB::int[] IS NULL OR d.department_id = ANY(@ScopeB))
            GROUP BY d.department_id, d.department_name HAVING count(p.status) > 0 OR max(w.amount) > 0 ORDER BY approved DESC, d.department_name
            """, new
        {
            current.CompanyId, From = from is { } f ? IndianTimeZone.ToUtc(f) : (DateTime?)null, To = to is { } t ? IndianTimeZone.ToUtc(t.AddDays(1)) : (DateTime?)null,
            ScopeA = scopes.ElementAtOrDefault(0), ScopeB = scopes.ElementAtOrDefault(1)
        }, ct);
    }
}
