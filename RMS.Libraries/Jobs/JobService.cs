using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Files;
using RMS.Libraries.Notifications;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Jobs;

/// <summary>
/// Jobs created from approved requisitions. HR manages them; a recruiter sees the ones they are
/// assigned to. How many people may be hired is decided by the requisition's vacancies, never here.
/// </summary>
public sealed class JobService(DapperRepository database, FileStore files, AuditService audit, NotificationService notifications, CurrentUser current)
{
    private const string Entity = "Job";

    public bool CanManage => current.Can(Permissions.JobsManage);
    public bool CanList => current.Can(Permissions.JobsView) || current.Can(Permissions.JobsRecruit);

    // ---------------------------------------------------------------- list
    private static readonly Dictionary<string, string> Sorts = new()
    {
        ["newest"] = "j.job_id", ["number"] = "j.job_no", ["title"] = "lower(j.job_title)", ["department"] = "lower(d.department_name)", ["opened"] = "j.opened_on"
    };

    public async Task<PageResult<JobRow>> ListAsync(JobQuery query, CancellationToken ct = default)
    {
        _ = current.CompanyId;
        if (!CanList) throw new ForbiddenException();
        const string from = """
            FROM job j JOIN requisition r USING (requisition_id) JOIN department_master d USING (department_id) LEFT JOIN location_master l ON l.location_id = r.location_id
            CROSS JOIN LATERAL (SELECT count(*)::int AS approved, count(*) FILTER (WHERE v.status = 'Open')::int AS open, count(*) FILTER (WHERE v.status = 'Reserved')::int AS reserved,
                                       count(*) FILTER (WHERE v.status = 'Filled')::int AS filled FROM vacancy v WHERE v.requisition_id = j.requisition_id) v
            WHERE j.company_id = @CompanyId
              AND ((@CanView AND (@Scope::int[] IS NULL OR r.department_id = ANY(@Scope))) OR (@CanRecruit AND EXISTS (SELECT 1 FROM job_recruiter x WHERE x.job_id = j.job_id AND x.user_id = @UserId)))
              AND (@State::text IS NULL OR j.status = @State)
              AND (@DepartmentId::int IS NULL OR r.department_id = @DepartmentId)
              AND (@Pattern::text IS NULL OR concat_ws(' ', j.job_no, j.job_title, r.requisition_no, d.department_name) ILIKE @Pattern)
            """;
        var args = new
        {
            current.CompanyId, current.UserId, CanView = current.Can(Permissions.JobsView), CanRecruit = current.Can(Permissions.JobsRecruit),
            Scope = current.Access.DepartmentScope(Permissions.JobsView, current.CompanyId), State = string.IsNullOrWhiteSpace(query.State) ? null : query.State,
            query.DepartmentId, query.Pattern, query.Limit, query.Offset
        };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        if (string.IsNullOrEmpty(query.Sort)) query.Desc = true;
        var rows = await database.QueryAsync<JobRow>($"""
            SELECT j.job_id, j.job_no, j.job_title, j.status, j.is_internal, j.opened_on, j.created_on, d.department_name, l.location_name,
                   (SELECT string_agg(u.full_name, ', ' ORDER BY u.full_name) FROM job_recruiter x JOIN user_master u USING (user_id) WHERE x.job_id = j.job_id) AS recruiters, v.*
            {from}
            ORDER BY {query.OrderBy(Sorts, "newest")}, j.job_id DESC LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<JobRow>.Create(rows, total, query);
    }

    /// <summary>Open jobs that HR chose to show to employees. No salary, recruiter or vacancy figures.</summary>
    public async Task<PageResult<InternalOpening>> InternalAsync(ListQuery query, CancellationToken ct = default)
    {
        const string from = """
            FROM job j JOIN requisition r USING (requisition_id) JOIN department_master d USING (department_id)
            LEFT JOIN location_master l ON l.location_id = r.location_id LEFT JOIN employment_type_master t ON t.employment_type_id = r.employment_type_id
            WHERE j.company_id = @CompanyId AND j.is_internal AND j.status = 'Open'
              AND (@Pattern::text IS NULL OR concat_ws(' ', j.job_no, j.job_title, d.department_name, l.location_name, j.skills) ILIKE @Pattern)
            """;
        var args = new { current.CompanyId, query.Pattern, query.Limit, query.Offset };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<InternalOpening>($"""
            SELECT j.job_id, j.job_no, j.job_title, d.department_name, l.location_name, t.employment_type_name, j.min_experience, j.max_experience, j.qualification, j.skills, j.job_description, j.opened_on
            {from} ORDER BY j.opened_on DESC, j.job_id DESC LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<InternalOpening>.Create(rows, total, query);
    }

    // ---------------------------------------------------------------- form
    private sealed class RequisitionRow
    {
        public int RequisitionId { get; set; }
        public int CompanyId { get; set; }
        public int DepartmentId { get; set; }
        public string RequisitionNo { get; set; } = "";
        public string Status { get; set; } = "";
        public decimal BudgetCtc { get; set; }
        public Guid? JdFileId { get; set; }
    }

    private sealed class StoredJob
    {
        public string JobNo { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public string? JobDescription { get; set; }
        public Guid? JdFileId { get; set; }
        public decimal MinExperience { get; set; }
        public decimal? MaxExperience { get; set; }
        public string Qualification { get; set; } = "";
        public string Skills { get; set; } = "";
        public decimal? MinSalary { get; set; }
        public decimal? MaxSalary { get; set; }
        public bool IsInternal { get; set; }
        public string Status { get; set; } = "";
        public int RowVersion { get; set; }
    }

    private void DemandManage(int companyId, int departmentId)
    {
        if (companyId != current.CompanyId) throw new RecordNotFoundException();
        if (!current.Access.Has(Permissions.JobsManage, companyId)) throw new ForbiddenException();
        if (!current.Access.Covers(Permissions.JobsManage, companyId, departmentId)) throw new RecordNotFoundException();
    }

    private bool CanSeeSalary(int companyId, int departmentId) => current.Access.Covers(Permissions.BudgetsView, companyId, departmentId);

    /// <summary>An existing job, or a new one filled in from its requisition.</summary>
    public async Task<JobForm> GetFormAsync(int jobId, int requisitionId, CancellationToken ct = default)
    {
        var form = await database.QuerySingleOrDefaultAsync<JobForm>(jobId != 0
            ? """
              SELECT j.*, r.requisition_no, r.budget_ctc, f.file_name AS jd_file_name FROM job j JOIN requisition r USING (requisition_id) LEFT JOIN stored_file f ON f.file_id = j.jd_file_id WHERE j.job_id = @jobId
              """
            : """
              SELECT 0 AS job_id, r.requisition_id, g.designation_name AS job_title, r.job_description, r.min_experience, r.max_experience, r.qualification, r.skills, r.budget_ctc AS max_salary,
                     r.requisition_no, r.budget_ctc, 'Draft' AS status, f.file_name AS jd_file_name
              FROM requisition r JOIN designation_master g USING (designation_id) LEFT JOIN stored_file f ON f.file_id = r.jd_file_id WHERE r.requisition_id = @requisitionId AND r.requisition_no IS NOT NULL
              """, new { jobId, requisitionId }, ct) ?? throw new RecordNotFoundException();
        var scope = await FindRequisitionAsync(form.RequisitionId, ct);
        DemandManage(scope.CompanyId, scope.DepartmentId);
        if (jobId == 0) DemandHiring(scope.Status);
        else if (form.Status is JobStatus.Closed or JobStatus.Cancelled) throw new BusinessRuleException("A closed or cancelled job cannot be edited.");
        form.CanSeeSalary = CanSeeSalary(scope.CompanyId, scope.DepartmentId);
        (form.MinSalary, form.MaxSalary, form.BudgetCtc) = form.CanSeeSalary ? (Money.Plain(form.MinSalary), Money.Plain(form.MaxSalary), Money.Plain(form.BudgetCtc)) : (null, null, null);
        (form.MinExperience, form.MaxExperience) = (Money.Plain(form.MinExperience), Money.Plain(form.MaxExperience));
        form.RecruiterIds = [.. await database.QueryAsync<int>("SELECT user_id FROM job_recruiter WHERE job_id = @jobId", new { jobId }, ct)];
        form.SourceIds = [.. await database.QueryAsync<int>("SELECT recruitment_source_id FROM job_source WHERE job_id = @jobId", new { jobId }, ct)];
        return form;
    }

    private static void DemandHiring(string status)
    {
        if (status is not (RequisitionStatus.Approved or RequisitionStatus.PartlyClosed)) throw new BusinessRuleException("A job can only be created from an approved requisition that is still open.");
    }

    private const string RequisitionSql = "SELECT * FROM requisition WHERE requisition_id = @id";
    private async Task<RequisitionRow> FindRequisitionAsync(int id, CancellationToken ct) => await database.QuerySingleOrDefaultAsync<RequisitionRow>(RequisitionSql, new { id }, ct) ?? throw new RecordNotFoundException();

    /// <summary>People who can be assigned: those who may recruit for the department, and whoever is assigned already.</summary>
    public async Task<List<SelectOption>> RecruiterOptionsAsync(JobForm form, CancellationToken ct = default)
    {
        var scope = await FindRequisitionAsync(form.RequisitionId, ct);
        DemandManage(scope.CompanyId, scope.DepartmentId);
        return await database.QueryAsync<SelectOption>($"""
            SELECT u.user_id AS id, u.full_name AS name, u.is_active FROM user_master u
            WHERE u.user_id IN ({PermissionHolders.Sql}) OR u.user_id IN (SELECT user_id FROM job_recruiter WHERE job_id = @JobId) ORDER BY u.full_name
            """, new { Permission = Permissions.JobsRecruit, scope.CompanyId, scope.DepartmentId, form.JobId }, ct);
    }

    public Task<int> SaveAsync(JobForm form)
    {
        var (title, qualification, skills) = (TextRules.Clean(form.JobTitle)!, TextRules.Clean(form.Qualification)!, TextRules.Clean(form.Skills)!);
        var description = TextRules.Multiline(form.JobDescription);
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            StoredJob? old = null;
            if (form.JobId != 0)
                form.RequisitionId = await db.QuerySingleOrDefaultAsync<int?>("SELECT requisition_id FROM job WHERE job_id = @JobId", new { form.JobId }, tx) ?? throw new RecordNotFoundException();
            var r = await db.QuerySingleOrDefaultAsync<RequisitionRow>(RequisitionSql + " FOR UPDATE", new { id = form.RequisitionId }, tx) ?? throw new RecordNotFoundException();
            DemandManage(r.CompanyId, r.DepartmentId);
            if (form.JobId == 0) DemandHiring(r.Status);
            else
            {
                old = await db.QuerySingleAsync<StoredJob>("SELECT * FROM job WHERE job_id = @JobId FOR UPDATE", new { form.JobId }, tx);
                if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
                if (old.Status is JobStatus.Closed or JobStatus.Cancelled) throw new BusinessRuleException("A closed or cancelled job cannot be edited.");
            }

            // Someone without budget access edits everything else; the stored amounts stay as they are.
            var seesSalary = CanSeeSalary(r.CompanyId, r.DepartmentId);
            var (minSalary, maxSalary) = seesSalary ? (form.MinSalary, form.MaxSalary) : (old?.MinSalary, old?.MaxSalary);
            if (seesSalary && maxSalary > r.BudgetCtc) throw new BusinessRuleException($"The approved budget is {Money.Format(r.BudgetCtc)}. Amend the requisition to offer more.", nameof(form.MaxSalary));
            if (seesSalary && minSalary > r.BudgetCtc) throw new BusinessRuleException($"The approved budget is {Money.Format(r.BudgetCtc)}.", nameof(form.MinSalary));
            var fileId = old is null ? r.JdFileId : old.JdFileId;
            if (description is null && fileId is null) throw new BusinessRuleException("Write the job description.", nameof(form.JobDescription));
            if (description is null && form.IsInternal) throw new BusinessRuleException("Employees see this text, so write the job description before showing the job to them.", nameof(form.JobDescription));

            var changes = new AuditChanges().Add("Job title", old?.JobTitle, title)
                .Add("Minimum experience", Money.Plain(old?.MinExperience), Money.Plain(form.MinExperience)).Add("Maximum experience", Money.Plain(old?.MaxExperience), Money.Plain(form.MaxExperience))
                .Add("Qualification", old?.Qualification, qualification).Add("Skills", old?.Skills, skills).Add("Internal opening", old?.IsInternal, form.IsInternal);
            if (old?.JobDescription != description) changes.Add("Job description text", null, "Changed");
            if (old?.MinSalary != minSalary || old?.MaxSalary != maxSalary) changes.Add("Salary range", null, "Changed");

            var args = new
            {
                form.JobId, r.CompanyId, r.RequisitionId, title, description, fileId, form.MinExperience, form.MaxExperience, qualification, skills, minSalary, maxSalary, form.IsInternal, current.UserId,
                Number = old?.JobNo ?? await DocumentNumber.NextAsync(tx, r.CompanyId, DocumentNumber.Job)
            };
            var id = old is null
                ? await db.QuerySingleAsync<int>("""
                    INSERT INTO job (company_id, requisition_id, job_no, job_title, job_description, jd_file_id, min_experience, max_experience, qualification, skills, min_salary, max_salary, is_internal, created_by_user_id)
                    VALUES (@CompanyId, @RequisitionId, @Number, @title, @description, @fileId, @MinExperience, @MaxExperience, @qualification, @skills, @minSalary, @maxSalary, @IsInternal, @UserId) RETURNING job_id
                    """, args, tx)
                : await db.QuerySingleAsync<int>("""
                    UPDATE job SET job_title = @title, job_description = @description, min_experience = @MinExperience, max_experience = @MaxExperience, qualification = @qualification, skills = @skills,
                           min_salary = @minSalary, max_salary = @maxSalary, is_internal = @IsInternal, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                    WHERE job_id = @JobId RETURNING job_id
                    """, args, tx);
            await SaveRecruitersAsync(tx, r, id, form.RecruiterIds, changes, $"{args.Number} · {title}");
            await SaveSourcesAsync(tx, r, id, form.SourceIds, changes);
            if (old?.Status == JobStatus.Open && (form.RecruiterIds.Length == 0 || form.SourceIds.Length == 0))
                throw new BusinessRuleException("An open job needs at least one recruiter and one source. Put it on hold first.", form.RecruiterIds.Length == 0 ? "RecruiterIds" : "SourceIds");
            if (old is null || changes.Count > 0) await audit.WriteAsync(tx, old is null ? AuditActions.Created : AuditActions.Updated, Entity, id, $"{args.Number} · {title}", r.CompanyId, changes);
            return id;
        }));
    }

    private async Task SaveRecruitersAsync(NpgsqlTransaction tx, RequisitionRow r, int jobId, int[] wanted, AuditChanges changes, string name)
    {
        var db = tx.Connection!;
        var before = (await db.QueryAsync<int>("SELECT user_id FROM job_recruiter WHERE job_id = @jobId", new { jobId }, tx)).ToArray();
        var (added, removed) = (wanted.Except(before).ToArray(), before.Except(wanted).ToArray());
        if (added.Length + removed.Length == 0) return;
        var allowed = await db.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.JobsRecruit, r.CompanyId, r.DepartmentId }, tx);
        if (added.Except(allowed).Any()) throw new BusinessRuleException("Choose recruiters from the list.", "RecruiterIds");
        await db.ExecuteAsync("""
            DELETE FROM job_recruiter WHERE job_id = @jobId AND user_id = ANY(@removed);
            INSERT INTO job_recruiter (job_id, user_id, assigned_by_user_id) SELECT @jobId, unnest(@added), @UserId;
            """, new { jobId, removed, added, current.UserId }, tx);
        var names = (await db.QueryAsync<(int Id, string Name)>("SELECT user_id, full_name FROM user_master WHERE user_id = ANY(@Ids)", new { Ids = before.Union(wanted).ToArray() }, tx)).ToDictionary(u => u.Id, u => u.Name);
        changes.Add("Recruiters", Join(before), Join(wanted));
        await notifications.SendAsync(tx, added.Where(u => u != current.UserId), Entity, "Job assigned to you", $"You are now a recruiter for {name}.", $"/Jobs/Details/{jobId}");
        string Join(int[] ids) => string.Join(", ", ids.Select(i => names[i]).Order());
    }

    private static async Task SaveSourcesAsync(NpgsqlTransaction tx, RequisitionRow r, int jobId, int[] wanted, AuditChanges changes)
    {
        var db = tx.Connection!;
        var before = (await db.QueryAsync<int>("SELECT recruitment_source_id FROM job_source WHERE job_id = @jobId", new { jobId }, tx)).ToArray();
        var (added, removed) = (wanted.Except(before).ToArray(), before.Except(wanted).ToArray());
        if (added.Length + removed.Length == 0) return;
        var usable = await db.ExecuteScalarAsync<int>("SELECT count(*) FROM recruitment_source_master WHERE recruitment_source_id = ANY(@added) AND is_active AND (company_id IS NULL OR company_id = @CompanyId)", new { added, r.CompanyId }, tx);
        if (usable != added.Length) throw new BusinessRuleException("Choose sources from the list.", "SourceIds");
        await db.ExecuteAsync("""
            DELETE FROM job_source WHERE job_id = @jobId AND recruitment_source_id = ANY(@removed);
            INSERT INTO job_source (job_id, recruitment_source_id) SELECT @jobId, unnest(@added);
            """, new { jobId, removed, added }, tx);
        var names = (await db.QueryAsync<(int Id, string Name)>("SELECT recruitment_source_id, recruitment_source_name FROM recruitment_source_master WHERE recruitment_source_id = ANY(@Ids)", new { Ids = before.Union(wanted).ToArray() }, tx)).ToDictionary(s => s.Id, s => s.Name);
        changes.Add("Sources", string.Join(", ", before.Select(i => names[i]).Order()), string.Join(", ", wanted.Select(i => names[i]).Order()));
    }

    // ---------------------------------------------------------------- status
    public Task ChangeStatusAsync(JobStatusForm form)
    {
        var reason = TextRules.Clean(form.Reason);
        return database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var requisitionId = await db.QuerySingleOrDefaultAsync<int?>("SELECT requisition_id FROM job WHERE job_id = @JobId", new { form.JobId }, tx) ?? throw new RecordNotFoundException();
            var r = await db.QuerySingleAsync<RequisitionRow>(RequisitionSql + " FOR UPDATE", new { id = requisitionId }, tx);
            DemandManage(r.CompanyId, r.DepartmentId);
            var job = await db.QuerySingleAsync<StoredJob>("SELECT * FROM job WHERE job_id = @JobId FOR UPDATE", new { form.JobId }, tx);
            if (!JobStatus.CanMove(job.Status, form.To)) throw new BusinessRuleException($"A job that is {JobStatus.Display[job.Status].Text.ToLowerInvariant()} cannot be changed this way. Reload the page.");
            if (reason is null && JobStatus.NeedsReason(job.Status, form.To)) throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
            if (form.To == JobStatus.Open)
            {
                var missing = Missing(r.Status, (await VacancyService.CountsAsync(tx, requisitionId)).Open,
                    await db.ExecuteScalarAsync<int>("SELECT count(*) FROM job_recruiter JOIN user_master USING (user_id) WHERE job_id = @JobId AND is_active", new { form.JobId }, tx),
                    await db.ExecuteScalarAsync<int>("SELECT count(*) FROM job_source WHERE job_id = @JobId", new { form.JobId }, tx));
                if (missing.Count > 0) throw new BusinessRuleException(missing[0]);
            }

            await db.ExecuteAsync("""
                UPDATE job SET status = @To, status_reason = @reason, opened_on = CASE WHEN @To = 'Open' THEN coalesce(opened_on, now()) ELSE opened_on END,
                       closed_on = CASE WHEN @To IN ('Closed', 'Cancelled') THEN now() END, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                WHERE job_id = @JobId
                """, new { form.JobId, form.To, reason, current.UserId }, tx);
            var changes = new AuditChanges().Add("Status", JobStatus.Display[job.Status].Text, JobStatus.Display[form.To].Text).Add("Reason", null, reason);
            await audit.WriteAsync(tx, AuditActions.StatusChanged, Entity, form.JobId, $"{job.JobNo} · {job.JobTitle}", r.CompanyId, changes);
            var recruiters = await db.QueryAsync<int>("SELECT user_id FROM job_recruiter WHERE job_id = @JobId", new { form.JobId }, tx);
            await notifications.SendAsync(tx, recruiters.Where(u => u != current.UserId), Entity, $"Job {JobStatus.Display[form.To].Text.ToLowerInvariant()}",
                $"{job.JobNo} · {job.JobTitle} is now {JobStatus.Display[form.To].Text.ToLowerInvariant()}.{(reason is null ? "" : " " + reason)}", $"/Jobs/Details/{form.JobId}");
        });
    }

    /// <summary>What a job needs before candidates can be added to it.</summary>
    public static List<string> Missing(string requisitionStatus, int openVacancies, int recruiters, int sources)
    {
        var missing = new List<string>();
        if (requisitionStatus is not (RequisitionStatus.Approved or RequisitionStatus.PartlyClosed)) missing.Add("The requisition is closed. Reopen its vacancies first.");
        else if (openVacancies == 0) missing.Add("No vacancy is open. Reopen or add vacancies on the requisition first.");
        if (recruiters == 0) missing.Add("Assign at least one active recruiter.");
        if (sources == 0) missing.Add("Choose at least one recruitment source.");
        return missing;
    }

    // ---------------------------------------------------------------- detail
    private async Task<(JobDetail Job, bool IsRecruiter)> FindReadableAsync(int id, CancellationToken ct)
    {
        var job = await database.QuerySingleOrDefaultAsync<JobDetail>("""
            SELECT j.*, r.department_id, r.requisition_no, r.status AS requisition_status, r.budget_ctc, c.company_name, d.department_name, g.designation_name, l.location_name, t.employment_type_name,
                   q.employee_name AS requester_name, f.file_name AS jd_file_name
            FROM job j JOIN requisition r USING (requisition_id) JOIN company_master c ON c.company_id = j.company_id JOIN department_master d ON d.department_id = r.department_id
            JOIN designation_master g ON g.designation_id = r.designation_id JOIN employee_master q ON q.employee_id = r.requester_employee_id
            LEFT JOIN location_master l ON l.location_id = r.location_id LEFT JOIN employment_type_master t ON t.employment_type_id = r.employment_type_id LEFT JOIN stored_file f ON f.file_id = j.jd_file_id
            WHERE j.job_id = @id
            """, new { id }, ct) ?? throw new RecordNotFoundException();
        var isRecruiter = current.Access.Has(Permissions.JobsRecruit, job.CompanyId)
            && await database.QuerySingleOrDefaultAsync<bool>("SELECT EXISTS (SELECT 1 FROM job_recruiter WHERE job_id = @id AND user_id = @UserId)", new { id, current.UserId }, ct);
        if (!isRecruiter && !current.Access.Covers(Permissions.JobsView, job.CompanyId, job.DepartmentId)) throw new RecordNotFoundException();
        return (job, isRecruiter);
    }

    public async Task<JobDetail> DetailAsync(int id, CancellationToken ct = default)
    {
        var (d, isRecruiter) = await FindReadableAsync(id, ct);
        d.Counts = (await database.QuerySingleOrDefaultAsync<VacancyCounts>(VacancyService.CountsSql, new { requisitionId = d.RequisitionId }, ct))!;
        d.Recruiters = await database.QueryAsync<SelectOption>("SELECT u.user_id AS id, u.full_name AS name, u.is_active FROM job_recruiter JOIN user_master u USING (user_id) WHERE job_id = @id ORDER BY u.full_name", new { id }, ct);
        d.Sources = await database.QueryAsync<SelectOption>("SELECT s.recruitment_source_id AS id, s.recruitment_source_name AS name, s.is_active FROM job_source JOIN recruitment_source_master s USING (recruitment_source_id) WHERE job_id = @id ORDER BY 2", new { id }, ct);
        d.History = await audit.HistoryAsync(Entity, [id], ct);
        d.CanSeeSalary = isRecruiter || CanSeeSalary(d.CompanyId, d.DepartmentId); // A recruiter needs the range to talk to candidates.
        if (!d.CanSeeSalary) (d.MinSalary, d.MaxSalary) = (null, null);
        d.CanManage = d.CompanyId == current.Company?.CompanyId && current.Access.Covers(Permissions.JobsManage, d.CompanyId, d.DepartmentId);
        d.CanOpenRequisition = current.Access.Covers(Permissions.RequisitionsView, d.CompanyId, d.DepartmentId);
        if (d.Status is JobStatus.Draft or JobStatus.OnHold or JobStatus.Closed) d.Missing = Missing(d.RequisitionStatus, d.Counts.Open, d.Recruiters.Count(r => r.IsActive), d.Sources.Count);
        return d;
    }

    public async Task<(Stream Content, StoredFile File)> OpenFileAsync(int id, CancellationToken ct = default)
    {
        var (job, _) = await FindReadableAsync(id, ct);
        if (job.JdFileId is not { } fileId) throw new RecordNotFoundException();
        var file = await database.QuerySingleOrDefaultAsync<StoredFile>("SELECT * FROM stored_file WHERE file_id = @fileId", new { fileId }, ct);
        return (files.Open(fileId), file!);
    }
}
