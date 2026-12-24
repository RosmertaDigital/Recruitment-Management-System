using Dapper;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Interviews;

/// <summary>Who interviews, and which rounds a position needs.</summary>
public sealed class InterviewSetupService(DapperRepository database, AuditService audit, CurrentUser current)
{
    public bool CanManage => current.Can(Permissions.InterviewSetupManage);

    // ---------------------------------------------------------------- interviewers
    public async Task<PageResult<InterviewerRow>> InterviewersAsync(ListQuery query, CancellationToken ct = default)
    {
        current.Demand(Permissions.InterviewSetupView, current.CompanyId);
        const string from = """
            FROM interviewer w JOIN employee_master e USING (employee_id) JOIN designation_master g USING (designation_id) JOIN department_master d USING (department_id)
            WHERE w.company_id = @CompanyId AND (@IsActive::boolean IS NULL OR w.is_active = @IsActive) AND (@Pattern::text IS NULL OR concat_ws(' ', e.employee_code, e.employee_name, g.designation_name, d.department_name) ILIKE @Pattern)
            """;
        var args = new { current.CompanyId, query.IsActive, query.Pattern, query.Limit, query.Offset };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<InterviewerRow>($"""
            SELECT w.interviewer_id, w.takes_technical, w.takes_managerial, w.takes_hr, w.is_active, e.employee_name, e.employee_code, g.designation_name, d.department_name,
                   EXISTS (SELECT 1 FROM user_master u WHERE u.employee_id = w.employee_id AND u.is_active) AS has_login,
                   (SELECT count(*) FROM interview_panel p JOIN interview i USING (interview_id) WHERE p.interviewer_id = w.interviewer_id AND i.status = 'Scheduled' AND i.starts_at > now())::int AS upcoming,
                   (SELECT count(*) FROM interview_panel p JOIN interview i USING (interview_id) WHERE p.interviewer_id = w.interviewer_id AND i.status = 'Scheduled' AND i.ends_at <= now()
                        AND NOT EXISTS (SELECT 1 FROM interview_feedback f WHERE f.interview_id = p.interview_id AND f.interviewer_id = p.interviewer_id))::int AS feedback_due
            {from} ORDER BY lower(e.employee_name), w.interviewer_id LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<InterviewerRow>.Create(rows, total, query);
    }

    public async Task<InterviewerForm> GetInterviewerAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.InterviewSetupManage, current.CompanyId);
        return id == 0 ? new InterviewerForm() : await database.QuerySingleOrDefaultAsync<InterviewerForm>("""
            SELECT w.*, e.employee_name || ' (' || e.employee_code || ')' AS employee_label FROM interviewer w JOIN employee_master e USING (employee_id) WHERE w.interviewer_id = @id AND w.company_id = @CompanyId
            """, new { id, current.CompanyId }, ct) ?? throw new RecordNotFoundException();
    }

    public Task SaveInterviewerAsync(InterviewerForm form)
    {
        current.Demand(Permissions.InterviewSetupManage, current.CompanyId);
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var old = form.InterviewerId == 0 ? null : await db.QuerySingleOrDefaultAsync<InterviewerForm>("SELECT * FROM interviewer WHERE interviewer_id = @InterviewerId AND company_id = @CompanyId FOR UPDATE", new { form.InterviewerId, current.CompanyId }, tx) ?? throw new RecordNotFoundException();
            if (old is not null && old.RowVersion != form.RowVersion) throw new StaleRecordException();
            var employeeId = old?.EmployeeId ?? form.EmployeeId; // The person behind an interviewer never changes.
            var name = await db.QuerySingleOrDefaultAsync<string?>("SELECT employee_name || ' (' || employee_code || ')' FROM employee_master WHERE employee_id = @employeeId AND company_id = @CompanyId AND (is_active OR @IsOld)", new { employeeId, current.CompanyId, IsOld = old is not null }, tx)
                ?? throw new BusinessRuleException("Choose an active employee of this company.", nameof(form.EmployeeId));
            if (old is { IsActive: true } && !form.IsActive && await db.ExecuteScalarAsync<int>("SELECT count(*) FROM interview_panel JOIN interview i USING (interview_id) WHERE interviewer_id = @InterviewerId AND i.status = 'Scheduled'", new { form.InterviewerId }, tx) is > 0 and var open)
                throw new BusinessRuleException($"This interviewer still has {open} open interview(s). Give them to someone else first.", nameof(form.IsActive));
            var changes = new AuditChanges().Add("Technical", old?.TakesTechnical, form.TakesTechnical).Add("Managerial", old?.TakesManagerial, form.TakesManagerial).Add("HR", old?.TakesHr, form.TakesHr).Add("Active", old?.IsActive, form.IsActive);
            if (old is not null && changes.Count == 0) return true;
            var args = new { form.InterviewerId, current.CompanyId, employeeId, form.TakesTechnical, form.TakesManagerial, form.TakesHr, form.IsActive, current.UserId };
            var id = await db.QuerySingleAsync<int>(old is null
                ? """
                  INSERT INTO interviewer (company_id, employee_id, takes_technical, takes_managerial, takes_hr, is_active, created_by_user_id)
                  VALUES (@CompanyId, @employeeId, @TakesTechnical, @TakesManagerial, @TakesHr, @IsActive, @UserId) RETURNING interviewer_id
                  """
                : """
                  UPDATE interviewer SET takes_technical = @TakesTechnical, takes_managerial = @TakesManagerial, takes_hr = @TakesHr, is_active = @IsActive, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                  WHERE interviewer_id = @InterviewerId RETURNING interviewer_id
                  """, args, tx);
            await audit.WriteAsync(tx, old is null ? AuditActions.Created : AuditActions.Updated, "Interviewer", id, name, current.CompanyId, changes);
            return true;
        }));
    }

    // ---------------------------------------------------------------- templates
    public async Task<List<TemplateRow>> TemplatesAsync(CancellationToken ct = default)
    {
        current.Demand(Permissions.InterviewSetupView, current.CompanyId);
        var rows = await database.QueryAsync<TemplateRow>("""
            SELECT t.*, g.designation_name, h.grade_name FROM interview_template t LEFT JOIN designation_master g USING (designation_id) LEFT JOIN grade_master h ON h.grade_id = t.grade_id
            WHERE t.company_id IS NULL OR t.company_id = @CompanyId ORDER BY t.is_active DESC, t.company_id NULLS LAST, lower(t.template_name)
            """, new { current.CompanyId }, ct);
        var rounds = (await database.QueryAsync<TemplateRoundForm>("SELECT * FROM interview_template_round WHERE template_id = ANY(@Ids) ORDER BY template_id, line_no", new { Ids = rows.Select(r => r.TemplateId).ToArray() }, ct)).ToLookup(r => r.TemplateId);
        foreach (var row in rows) row.Rounds = [.. rounds[row.TemplateId]];
        return rows;
    }

    /// <summary>The shared template changes every company, so it needs group-wide access.</summary>
    public bool CanEdit(int? companyId) => CanManage && (companyId is not null || current.Access.HasGroupWide(Permissions.InterviewSetupManage));

    public async Task<TemplateForm> GetTemplateAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.InterviewSetupManage, current.CompanyId);
        if (id == 0) return new TemplateForm { Rounds = [new() { RoundName = "Technical interview", RoundType = "Technical", DurationMinutes = 60 }] };
        var form = await database.QuerySingleOrDefaultAsync<TemplateForm>("SELECT * FROM interview_template WHERE template_id = @id AND (company_id IS NULL OR company_id = @CompanyId)", new { id, current.CompanyId }, ct) ?? throw new RecordNotFoundException();
        form.Rounds = await database.QueryAsync<TemplateRoundForm>("SELECT * FROM interview_template_round WHERE template_id = @id ORDER BY line_no", new { id }, ct);
        return form;
    }

    public Task<List<SelectOption>> OptionsAsync(bool grades, int? selected, CancellationToken ct = default)
    {
        current.Demand(Permissions.InterviewSetupManage, current.CompanyId);
        var prefix = grades ? "grade" : "designation";
        return database.QueryAsync<SelectOption>($"SELECT {prefix}_id AS id, {prefix}_name AS name FROM {prefix}_master WHERE (company_id IS NULL OR company_id = @CompanyId) AND (is_active OR {prefix}_id = @selected) ORDER BY 2", new { current.CompanyId, selected }, ct);
    }

    public Task SaveTemplateAsync(TemplateForm form)
    {
        current.Demand(Permissions.InterviewSetupManage, current.CompanyId);
        var name = TextRules.Clean(form.TemplateName) ?? throw new BusinessRuleException("Enter a name.", nameof(form.TemplateName));
        if (form.Rounds.Count is 0 or > 10) throw new BusinessRuleException("A template needs 1 to 10 rounds.");
        if (form.Rounds.Any(r => r.RoundType is null || !InterviewNames.RoundTypes.ContainsKey(r.RoundType))) throw new BusinessRuleException("Choose the type of every round.");
        if (!form.Rounds.Any(r => r.IsMandatory)) throw new BusinessRuleException("At least one round must be mandatory.");
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var old = form.TemplateId == 0 ? null : await db.QuerySingleOrDefaultAsync<TemplateForm>("SELECT * FROM interview_template WHERE template_id = @TemplateId AND (company_id IS NULL OR company_id = @CompanyId) FOR UPDATE", new { form.TemplateId, current.CompanyId }, tx) ?? throw new RecordNotFoundException();
            var companyId = old is null ? current.CompanyId : await db.QuerySingleAsync<int?>("SELECT company_id FROM interview_template WHERE template_id = @TemplateId", new { form.TemplateId }, tx);
            if (!CanEdit(companyId)) throw new ForbiddenException("This template is shared by all companies. Create one for your company instead.");
            if (old is not null && old.RowVersion != form.RowVersion) throw new StaleRecordException();
            if (companyId is null && !form.IsActive) throw new BusinessRuleException("The shared template is used where a company has none, so it stays active.", nameof(form.IsActive));

            var changes = new AuditChanges().Add("Name", old?.TemplateName, name);
            await MasterLinks.CheckAsync(tx, current.CompanyId, changes, "Designation", "designation", old?.DesignationId, form.DesignationId, nameof(form.DesignationId));
            await MasterLinks.CheckAsync(tx, current.CompanyId, changes, "Grade", "grade", old?.GradeId, form.GradeId, nameof(form.GradeId));
            changes.Add("Active", old?.IsActive, form.IsActive);
            var before = old is null ? null : Describe(await db.QueryAsync<TemplateRoundForm>("SELECT * FROM interview_template_round WHERE template_id = @TemplateId ORDER BY line_no", new { form.TemplateId }, tx));
            changes.Add("Rounds", before, Describe(form.Rounds));
            if (changes.Count == 0) return true;

            var args = new { form.TemplateId, companyId, name, form.DesignationId, form.GradeId, form.IsActive, current.UserId };
            var id = await db.QuerySingleAsync<int>(old is null
                ? "INSERT INTO interview_template (company_id, template_name, designation_id, grade_id, is_active, created_by_user_id) VALUES (@companyId, @name, @DesignationId, @GradeId, @IsActive, @UserId) RETURNING template_id"
                : """
                  UPDATE interview_template SET template_name = @name, designation_id = @DesignationId, grade_id = @GradeId, is_active = @IsActive, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                  WHERE template_id = @TemplateId RETURNING template_id
                  """, args, tx);
            await db.ExecuteAsync("DELETE FROM interview_template_round WHERE template_id = @id", new { id }, tx);
            await db.ExecuteAsync("INSERT INTO interview_template_round (template_id, line_no, round_name, round_type, is_mandatory, duration_minutes) VALUES (@id, @Line, @Name, @RoundType, @IsMandatory, @DurationMinutes)",
                form.Rounds.Select((r, n) => new { id, Line = n + 1, Name = TextRules.Clean(r.RoundName), r.RoundType, r.IsMandatory, r.DurationMinutes }), tx);
            await audit.WriteAsync(tx, old is null ? AuditActions.Created : AuditActions.Updated, "Interview template", id, name, companyId, changes);
            return true;
        }));
    }

    private static string Describe(IEnumerable<TemplateRoundForm> rounds) => string.Join("; ", rounds.Select(r => $"{TextRules.Clean(r.RoundName)} ({r.RoundType}, {r.DurationMinutes} min{(r.IsMandatory ? "" : ", optional")})"));
}
