using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.EmployeeMaster;

public sealed class EmployeeMasterService(DapperRepository database, AuditService audit, CurrentUser current)
{
    private const string Entity = "Employee";
    private const long HierarchyLock = 7_265_733;

    private int[]? ViewScope => current.Access.DepartmentScope(Permissions.EmployeesView, current.CompanyId);

    private static readonly Dictionary<string, string> Sorts = new()
    {
        ["name"] = "lower(e.employee_name)", ["code"] = "lower(e.employee_code)", ["department"] = "lower(d.department_name)",
        ["designation"] = "lower(g.designation_name)", ["location"] = "lower(l.location_name)", ["manager"] = "lower(m.employee_name)"
    };

    public async Task<PageResult<EmployeeRow>> ListAsync(EmployeeQuery query, CancellationToken ct = default)
    {
        current.Demand(Permissions.EmployeesView, current.CompanyId);
        const string from = """
            FROM employee_master e
            JOIN department_master d USING (department_id)
            JOIN designation_master g USING (designation_id)
            LEFT JOIN location_master l USING (location_id)
            LEFT JOIN grade_master r USING (grade_id)
            LEFT JOIN employee_master m ON m.employee_id = e.reporting_manager_id
            WHERE e.company_id = @CompanyId
              AND (@Scope::int[] IS NULL OR e.department_id = ANY(@Scope))
              AND (@IsActive::boolean IS NULL OR e.is_active = @IsActive)
              AND (@DepartmentId::int IS NULL OR e.department_id = @DepartmentId)
              AND (@LocationId::int IS NULL OR e.location_id = @LocationId)
              AND (@Issue::text IS NULL OR (@Issue = 'no-manager' AND e.reporting_manager_id IS NULL) OR (@Issue = 'inactive-manager' AND NOT m.is_active))
              AND (@Pattern::text IS NULL OR concat_ws(' ', e.employee_code, e.employee_name, e.work_email, g.designation_name) ILIKE @Pattern)
            """;
        var args = new { current.CompanyId, Scope = ViewScope, query.IsActive, query.DepartmentId, query.LocationId, query.Issue, query.Pattern, query.Limit, query.Offset };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<EmployeeRow>($"""
            SELECT e.employee_id, e.employee_code, e.employee_name, e.work_email, e.is_active, d.department_name, g.designation_name,
                   l.location_name, r.grade_code, m.employee_name AS manager_name, m.is_active AS is_manager_active
            {from} ORDER BY {query.OrderBy(Sorts, "name")}, e.employee_id LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<EmployeeRow>.Create(rows, total, query);
    }

    private const string FormSql = """
        SELECT e.employee_id, e.row_version, e.employee_code AS code, e.employee_name AS name, e.work_email AS email, e.mobile,
               e.department_id, e.designation_id, e.grade_id, e.location_id, e.employment_type_id, e.business_unit_id, e.cost_centre_id,
               e.reporting_manager_id, m.employee_name || ' (' || m.employee_code || ')' AS reporting_manager_label,
               e.date_of_joining, e.last_working_date, e.is_active
        FROM employee_master e LEFT JOIN employee_master m ON m.employee_id = e.reporting_manager_id
        WHERE e.employee_id = @id AND e.company_id = @CompanyId
        """;

    public async Task<EmployeeForm> GetAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.EmployeesManage, current.CompanyId);
        var form = await database.QuerySingleOrDefaultAsync<EmployeeForm>(FormSql, new { id, current.CompanyId }, ct) ?? throw new RecordNotFoundException();
        current.DemandDepartment(Permissions.EmployeesManage, current.CompanyId, form.DepartmentId!.Value);
        return form;
    }

    /// <summary>Departments in which the user may place an employee.</summary>
    public int[]? ManageScope => current.Access.DepartmentScope(Permissions.EmployeesManage, current.CompanyId);

    public Task<int> SaveAsync(EmployeeForm form)
    {
        var companyId = current.CompanyId;
        current.DemandDepartment(Permissions.EmployeesManage, companyId, form.DepartmentId!.Value);
        form.Code = TextRules.Code(form.Code);
        form.Name = TextRules.Clean(form.Name);
        form.Email = TextRules.Clean(form.Email)?.ToLowerInvariant();
        form.Mobile = TextRules.Clean(form.Mobile);

        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            // Two managers moved under each other at the same moment would each look valid alone.
            await db.ExecuteAsync("SELECT pg_advisory_xact_lock(@HierarchyLock)", new { HierarchyLock }, tx);

            EmployeeForm? old = null;
            if (form.EmployeeId != 0)
            {
                old = await db.QuerySingleOrDefaultAsync<EmployeeForm>(FormSql + " FOR UPDATE OF e", new { id = form.EmployeeId, current.CompanyId }, tx) ?? throw new RecordNotFoundException();
                current.DemandDepartment(Permissions.EmployeesManage, companyId, old.DepartmentId!.Value);
                if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
            }

            var changes = new AuditChanges()
                .Add("Employee code", old?.Code, form.Code).Add("Name", old?.Name, form.Name)
                .Add("Work email", old?.Email, form.Email).Add("Mobile", old?.Mobile, form.Mobile);
            await MasterLinks.CheckAsync(tx, companyId, changes, "Department", "department", old?.DepartmentId, form.DepartmentId, nameof(form.DepartmentId));
            await MasterLinks.CheckAsync(tx, companyId, changes, "Designation", "designation", old?.DesignationId, form.DesignationId, nameof(form.DesignationId));
            await MasterLinks.CheckAsync(tx, companyId, changes, "Grade", "grade", old?.GradeId, form.GradeId, nameof(form.GradeId));
            await MasterLinks.CheckAsync(tx, companyId, changes, "Location", "location", old?.LocationId, form.LocationId, nameof(form.LocationId));
            await MasterLinks.CheckAsync(tx, companyId, changes, "Employment type", "employment_type", old?.EmploymentTypeId, form.EmploymentTypeId, nameof(form.EmploymentTypeId));
            await MasterLinks.CheckAsync(tx, companyId, changes, "Business unit", "business_unit", old?.BusinessUnitId, form.BusinessUnitId, nameof(form.BusinessUnitId));
            await MasterLinks.CheckAsync(tx, companyId, changes, "Cost centre", "cost_centre", old?.CostCentreId, form.CostCentreId, nameof(form.CostCentreId));
            await CheckManagerAsync(tx, changes, old, form);
            changes.Add("Date of joining", old?.DateOfJoining, form.DateOfJoining).Add("Last working date", old?.LastWorkingDate, form.LastWorkingDate);

            var args = new
            {
                form.EmployeeId, companyId, form.Code, form.Name, form.Email, form.Mobile, form.DepartmentId, form.DesignationId, form.GradeId, form.LocationId,
                form.EmploymentTypeId, form.BusinessUnitId, form.CostCentreId, form.ReportingManagerId, form.DateOfJoining, form.LastWorkingDate, form.IsActive, current.UserId
            };
            if (old is null)
            {
                var id = await db.QuerySingleAsync<int>("""
                    INSERT INTO employee_master (company_id, employee_code, employee_name, work_email, mobile, department_id, designation_id, grade_id, location_id,
                        employment_type_id, business_unit_id, cost_centre_id, reporting_manager_id, date_of_joining, last_working_date, is_active, created_by_user_id)
                    VALUES (@companyId, @Code, @Name, @Email, @Mobile, @DepartmentId, @DesignationId, @GradeId, @LocationId,
                        @EmploymentTypeId, @BusinessUnitId, @CostCentreId, @ReportingManagerId, @DateOfJoining, @LastWorkingDate, @IsActive, @UserId)
                    RETURNING employee_id
                    """, args, tx);
                // One joiner becomes one employee, even when two people save at the same moment.
                if (form.JoiningId is { } joiningId && await db.ExecuteAsync("""
                    UPDATE joining SET employee_id = @id, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE joining_id = @joiningId AND company_id = @companyId AND status = 'Joined' AND employee_id IS NULL
                      AND EXISTS (SELECT 1 FROM application a JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) WHERE a.application_id = joining.application_id AND (@JoiningScope::int[] IS NULL OR r.department_id = ANY(@JoiningScope)))
                    """, new { id, joiningId, companyId, current.UserId, JoiningScope = current.Access.Has(Permissions.JoiningView, companyId) ? current.Access.DepartmentScope(Permissions.JoiningView, companyId) : [] }, tx) == 0)
                    throw new BusinessRuleException("This joiner already has an employee record.");
                await audit.WriteAsync(tx, AuditActions.Created, Entity, id, form.Name, companyId, changes);
                return id;
            }

            changes.Add("Active", old.IsActive, form.IsActive);
            if (changes.Count == 0) return form.EmployeeId;
            await db.ExecuteAsync("""
                UPDATE employee_master SET employee_code = @Code, employee_name = @Name, work_email = @Email, mobile = @Mobile, department_id = @DepartmentId,
                       designation_id = @DesignationId, grade_id = @GradeId, location_id = @LocationId, employment_type_id = @EmploymentTypeId,
                       business_unit_id = @BusinessUnitId, cost_centre_id = @CostCentreId, reporting_manager_id = @ReportingManagerId,
                       date_of_joining = @DateOfJoining, last_working_date = @LastWorkingDate, is_active = @IsActive,
                       updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                WHERE employee_id = @EmployeeId
                """, args, tx);
            await audit.WriteAsync(tx, AuditActions.Updated, Entity, form.EmployeeId, form.Name, companyId, changes);
            return form.EmployeeId;
        }));
    }

    private async Task CheckManagerAsync(NpgsqlTransaction tx, AuditChanges changes, EmployeeForm? old, EmployeeForm form)
    {
        if (old?.ReportingManagerId == form.ReportingManagerId) return;
        string? label = null;
        if (form.ReportingManagerId is { } managerId)
        {
            const string property = nameof(form.ReportingManagerId);
            if (managerId == form.EmployeeId) throw new BusinessRuleException("An employee cannot report to themselves.", property);
            var manager = await tx.Connection!.QuerySingleOrDefaultAsync<(int CompanyId, string Label)?>(
                "SELECT company_id, employee_name || ' (' || employee_code || ')' FROM employee_master WHERE employee_id = @managerId AND is_active", new { managerId }, tx);
            if (manager is null || !current.Access.Has(Permissions.EmployeesView, manager.Value.CompanyId))
                throw new BusinessRuleException("Choose an active employee as the manager.", property);
            // Walk up from the new manager. Meeting this employee on the way means a loop.
            var isLoop = form.EmployeeId != 0 && await tx.Connection!.ExecuteScalarAsync<bool>("""
                WITH RECURSIVE chain AS (
                    SELECT employee_id, reporting_manager_id FROM employee_master WHERE employee_id = @managerId
                    UNION
                    SELECT e.employee_id, e.reporting_manager_id FROM employee_master e JOIN chain c ON e.employee_id = c.reporting_manager_id)
                SELECT EXISTS (SELECT 1 FROM chain WHERE employee_id = @EmployeeId)
                """, new { managerId, form.EmployeeId }, tx);
            if (isLoop) throw new BusinessRuleException("This person already reports to the employee, directly or through others. Choose someone else.", property);
            label = manager.Value.Label;
        }
        changes.Add("Reporting manager", old?.ReportingManagerLabel, label);
    }

    /// <summary>
    /// Direct reports of a manager, or the top of the tree when managerId is null. With a department
    /// scope, people whose manager is out of view appear at the top.
    /// </summary>
    public Task<List<HierarchyNode>> HierarchyAsync(int? managerId, CancellationToken ct = default)
    {
        current.Demand(Permissions.EmployeesView, current.CompanyId);
        return database.QueryAsync<HierarchyNode>("""
            WITH visible AS (
                SELECT * FROM employee_master
                WHERE company_id = @CompanyId AND is_active AND (@Scope::int[] IS NULL OR department_id = ANY(@Scope)))
            SELECT v.employee_id, v.employee_code, v.employee_name, g.designation_name, d.department_name, c.company_code,
                   (SELECT count(*) FROM visible r WHERE r.reporting_manager_id = v.employee_id) AS report_count
            FROM visible v JOIN designation_master g USING (designation_id) JOIN department_master d USING (department_id) JOIN company_master c ON c.company_id = v.company_id
            WHERE CASE WHEN @managerId::int IS NULL
                       THEN NOT EXISTS (SELECT 1 FROM visible p WHERE p.employee_id = v.reporting_manager_id)
                       ELSE v.reporting_manager_id = @managerId END
            ORDER BY report_count DESC, v.employee_name
            """, new { current.CompanyId, Scope = ViewScope, managerId }, ct);
    }

    /// <summary>Type-ahead for manager and head pickers: active employees in every company the user may view.</summary>
    public Task<List<EmployeeLookup>> LookupAsync(string? term, CancellationToken ct = default)
    {
        var pattern = ListQuery.ToPattern(term);
        var readable = current.Companies.Where(c => current.Access.Has(Permissions.EmployeesView, c.CompanyId)).Select(c => c.CompanyId).ToArray();
        if (pattern is null || readable.Length == 0) return Task.FromResult(new List<EmployeeLookup>());
        var unrestricted = readable.Where(c => current.Access.DepartmentScope(Permissions.EmployeesView, c) is null).ToArray();
        var departments = readable.SelectMany(c => current.Access.DepartmentScope(Permissions.EmployeesView, c) ?? []).ToArray();
        return database.QueryAsync<EmployeeLookup>("""
            SELECT e.employee_id AS id, e.employee_name AS name, concat_ws(' · ', e.employee_code, g.designation_name, c.company_code) AS detail
            FROM employee_master e JOIN designation_master g USING (designation_id) JOIN company_master c ON c.company_id = e.company_id
            WHERE e.is_active AND (e.company_id = ANY(@unrestricted) OR e.department_id = ANY(@departments))
              AND concat_ws(' ', e.employee_code, e.employee_name) ILIKE @pattern
            ORDER BY e.employee_name LIMIT 10
            """, new { unrestricted, departments, pattern }, ct);
    }
}
