using System.Globalization;
using Dapper;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Approvals;

/// <summary>Approval definitions. A published version is never edited: saving publishes the next one.</summary>
public sealed class WorkflowService(DapperRepository database, AuditService audit, CurrentUser current)
{
    public bool CanManage => current.Access.HasGroupWide(Permissions.WorkflowsManage);

    /// <summary>All versions of one workflow, newest first, with their steps.</summary>
    public async Task<List<WorkflowVersion>> VersionsAsync(string code, CancellationToken ct = default)
    {
        current.Demand(Permissions.WorkflowsView, current.CompanyId);
        var versions = await database.QueryAsync<WorkflowVersion>("""
            SELECT w.*, u.full_name AS created_by_name, (SELECT count(*) FROM approval_request r WHERE r.workflow_id = w.workflow_id AND r.status = 'Pending')::int AS request_count
            FROM approval_workflow w LEFT JOIN user_master u ON u.user_id = w.created_by_user_id
            WHERE w.workflow_code = @code ORDER BY w.version_no DESC
            """, new { code }, ct);
        var steps = await database.InTransactionAsync(tx => ApprovalEngine.LoadStepsAsync(tx.Connection!, versions.Select(v => v.WorkflowId).ToArray(), tx), ct);
        var byVersion = steps.ToLookup(s => s.WorkflowId);
        foreach (var version in versions) version.Steps = [.. byVersion[version.WorkflowId]];
        return versions;
    }

    public async Task<WorkflowForm> GetFormAsync(string code, CancellationToken ct = default)
    {
        DemandManage();
        var latest = (await VersionsAsync(code, ct)).First(v => v.IsCurrent);
        return new WorkflowForm
        {
            BasedOnVersion = latest.VersionNo,
            Steps = latest.Steps.Select(s => new WorkflowStepForm
            {
                StepNo = s.StepNo, StepName = s.StepName, ApproverType = s.ApproverType, ApproverRoleId = s.ApproverRoleId, ReminderDays = s.ReminderDays,
                EscalationDays = s.EscalationDays, EscalationRoleId = s.EscalationRoleId, MatchAll = s.MatchAll,
                Conditions = s.Conditions.Select(c => new WorkflowConditionForm { FactCode = c.FactCode, Operator = c.Operator, ComparedValue = c.ComparedValue }).ToList()
            }).ToList()
        };
    }

    /// <summary>A type with the current companies and grades as choices.</summary>
    public async Task<ApprovalWorkflowType> TypeAsync(string code, CancellationToken ct = default)
    {
        current.Demand(Permissions.WorkflowsView, current.CompanyId);
        var type = ApprovalWorkflowTypes.Find(code);
        if (type.Facts.All(f => f.Master is null)) return type;
        var options = (await database.QueryAsync<(string Master, string Code, string Name)>("""
            SELECT 'company', company_code, min(company_name) FROM company_master WHERE is_active GROUP BY company_code
            UNION ALL SELECT 'grade', grade_code, min(grade_name) FROM grade_master WHERE is_active GROUP BY grade_code ORDER BY 1, 2
            """, ct: ct)).ToLookup(o => o.Master);
        return type with { Facts = type.Facts.Select(f => f.Master is null ? f : f with { Choices = options[f.Master].ToDictionary(o => o.Code, o => o.Name == o.Code ? o.Code : $"{o.Code} ({o.Name})") }).ToArray() };
    }

    private void DemandManage() => current.DemandGroupWide(Permissions.WorkflowsManage, "Approval rules apply to every company, so changing them needs group-wide access.");

    public Task<List<SelectOption>> RolesAsync(CancellationToken ct = default)
    {
        current.Demand(Permissions.WorkflowsView, current.CompanyId);
        return database.QueryAsync<SelectOption>("SELECT role_id AS id, role_name AS name FROM role_master WHERE is_active AND NOT is_super_admin ORDER BY role_name", ct: ct);
    }

    public async Task<int> PublishAsync(string code, WorkflowForm form)
    {
        DemandManage();
        var type = await TypeAsync(code);
        var note = TextRules.Clean(form.ChangeNote) ?? throw new BusinessRuleException("Describe the change.", nameof(form.ChangeNote));
        var steps = Validate(type, form);

        return await database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var latest = await db.QuerySingleAsync<(int Id, int VersionNo)>("SELECT workflow_id, version_no FROM approval_workflow WHERE workflow_code = @code AND is_current FOR UPDATE", new { code }, tx);
            if (latest.VersionNo != form.BasedOnVersion) throw new StaleRecordException();
            var roles = (await db.QueryAsync<(int Id, string Name)>("SELECT role_id, role_name FROM role_master WHERE is_active AND NOT is_super_admin", transaction: tx)).ToDictionary(r => r.Id, r => r.Name);
            for (var i = 0; i < steps.Count; i++)
            {
                if (steps[i].ApproverRoleId is { } approver && !roles.ContainsKey(approver)) throw new BusinessRuleException("Choose an active role.", $"Steps[{i}].ApproverRoleId");
                if (steps[i].EscalationRoleId is { } escalation && !roles.ContainsKey(escalation)) throw new BusinessRuleException("Choose an active role.", $"Steps[{i}].EscalationRoleId");
            }

            var version = latest.VersionNo + 1;
            await db.ExecuteAsync("UPDATE approval_workflow SET is_current = false WHERE workflow_id = @Id", new { latest.Id }, tx);
            var id = await db.QuerySingleAsync<int>("INSERT INTO approval_workflow (workflow_code, version_no, change_note, created_by_user_id) VALUES (@code, @version, @note, @UserId) RETURNING workflow_id",
                new { code, version, note, current.UserId }, tx);
            var changes = new AuditChanges().Add("Version", latest.VersionNo, version).Add("Reason", null, note);
            foreach (var step in steps)
            {
                step.StepId = await db.QuerySingleAsync<int>("""
                    INSERT INTO approval_workflow_step (workflow_id, line_no, step_no, step_name, approver_type, approver_role_id, match_all, reminder_days, escalation_days, escalation_role_id)
                    VALUES (@id, @LineNo, @StepNo, @StepName, @ApproverType, @ApproverRoleId, @MatchAll, @ReminderDays, @EscalationDays, @EscalationRoleId) RETURNING step_id
                    """, new { id, step.LineNo, step.StepNo, step.StepName, step.ApproverType, step.ApproverRoleId, step.MatchAll, step.ReminderDays, step.EscalationDays, step.EscalationRoleId }, tx);
                await db.ExecuteAsync("INSERT INTO approval_step_condition (step_id, line_no, fact_code, operator, compared_value) VALUES (@StepId, @Line, @FactCode, @Operator, @ComparedValue)",
                    step.Conditions.Select((c, n) => new { step.StepId, Line = n + 1, c.FactCode, c.Operator, c.ComparedValue }), tx);
                var who = step.ApproverRoleId is { } role ? roles[role] : ApproverTypes.Labels[step.ApproverType];
                changes.Add($"Step {step.StepNo}: {step.StepName}", null, $"{who}. {ApprovalRules.Describe(type, step)}");
            }
            await audit.WriteAsync(tx, AuditActions.Published, "Approval workflow", id, $"{type.Name} version {version}", null, changes);
            return version;
        });
    }

    /// <summary>Turns the form into steps, renumbered 1, 2, 3 in the order given. Equal numbers stay together and run in parallel.</summary>
    public static List<WorkflowStep> Validate(ApprovalWorkflowType type, WorkflowForm form)
    {
        if (form.Steps.Count is 0 or > 10) throw new BusinessRuleException("A workflow has 1 to 10 steps.");
        var numbers = form.Steps.Select(s => s.StepNo).Distinct().Order().ToList();
        var steps = new List<WorkflowStep>();
        for (var i = 0; i < form.Steps.Count; i++)
        {
            var (input, prefix) = (form.Steps[i], $"Steps[{i}]");
            var isRole = input.ApproverType == ApproverTypes.Role;
            if (input.ApproverType is null || !ApproverTypes.Labels.ContainsKey(input.ApproverType)) throw new BusinessRuleException("Choose the approver.", prefix + ".ApproverType");
            if (isRole && input.ApproverRoleId is null) throw new BusinessRuleException("Choose the role that approves.", prefix + ".ApproverRoleId");
            if (input.EscalationDays is null != input.EscalationRoleId is null)
                throw new BusinessRuleException("Enter both the days and the role, or neither.", prefix + (input.EscalationDays is null ? ".EscalationDays" : ".EscalationRoleId"));

            var step = new WorkflowStep
            {
                LineNo = i + 1, StepNo = numbers.IndexOf(input.StepNo) + 1, ApproverType = input.ApproverType, ApproverRoleId = isRole ? input.ApproverRoleId : null, MatchAll = input.MatchAll,
                StepName = TextRules.Clean(input.StepName) ?? throw new BusinessRuleException("Enter a step name.", prefix + ".StepName"),
                ReminderDays = input.ReminderDays, EscalationDays = input.EscalationDays, EscalationRoleId = input.EscalationRoleId
            };
            for (var n = 0; n < input.Conditions.Count; n++)
            {
                var condition = input.Conditions[n];
                if (string.IsNullOrEmpty(condition.FactCode)) continue;
                var key = $"{prefix}.Conditions[{n}].ComparedValue";
                var fact = type.Facts.FirstOrDefault(f => f.Code == condition.FactCode) ?? throw new BusinessRuleException("Choose one of the listed conditions.", key);
                var value = TextRules.Clean(condition.ComparedValue) ?? throw new BusinessRuleException("Enter the value to compare with.", key);
                if (condition.Operator is null || !ApprovalRules.OperatorLabels.ContainsKey(condition.Operator)) throw new BusinessRuleException("Choose how to compare.", key);
                if (fact.Choices is { } choices)
                {
                    value = choices.FirstOrDefault(c => c.Key.Equals(value, StringComparison.OrdinalIgnoreCase) || c.Value.Equals(value, StringComparison.OrdinalIgnoreCase)).Key
                        ?? throw new BusinessRuleException(choices.Count > 12 ? $"{fact.Label}: enter a code that exists." : $"{fact.Label} must be one of: {string.Join(", ", choices.Values)}.", key);
                    if (condition.Operator is not ("=" or "<>")) throw new BusinessRuleException($"{fact.Label} can only be compared with \"is\" or \"is not\".", key);
                }
                else if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                    throw new BusinessRuleException("Enter a number without commas.", key);
                else value = number.ToString(CultureInfo.InvariantCulture);
                step.Conditions.Add(new WorkflowCondition { FactCode = fact.Code, Operator = condition.Operator, ComparedValue = value });
            }
            steps.Add(step);
        }
        // At least one step must be unconditional, or some requests would have nobody to approve them.
        if (steps.All(s => s.Conditions.Count > 0)) throw new BusinessRuleException("At least one step must always apply. Remove the conditions of one step.");
        return steps;
    }
}
