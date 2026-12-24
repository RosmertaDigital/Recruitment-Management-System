using System.Globalization;
using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.OrganizationMaster;

/// <summary>List, read and save for every master described in MasterDefinitions.</summary>
public sealed class OrganizationMasterService(DapperRepository database, AuditService audit, CurrentUser current)
{
    /// <summary>Records of the selected company, plus the ones shared by the group.</summary>
    public async Task<PageResult<MasterRow>> ListAsync(MasterDefinition master, ListQuery query, CancellationToken ct = default)
    {
        current.Demand(master.ViewPermission, current.CompanyId);
        var from = $"""
            FROM {master.Table} m
            WHERE (m.company_id = @CompanyId OR m.company_id IS NULL)
              AND (@IsActive::boolean IS NULL OR m.is_active = @IsActive)
              AND (@Pattern::text IS NULL OR concat_ws(' ', m.{master.CodeColumn}, m.{master.NameColumn}) ILIKE @Pattern)
            """;
        var sorts = new Dictionary<string, string> { ["code"] = $"lower(m.{master.CodeColumn})", ["name"] = $"lower(m.{master.NameColumn})", ["usage"] = "usage_count" };
        var extras = string.Concat(master.Fields.Select(f => $", {f.DisplaySql} AS {f.Column}"));
        var args = new { current.CompanyId, query.IsActive, query.Pattern, query.Limit, query.Offset };

        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        var rows = await database.QueryAsync<dynamic>($"""
            SELECT m.{master.IdColumn} AS id, m.company_id, m.{master.CodeColumn} AS code, m.{master.NameColumn} AS name, m.is_active, m.row_version,
                   ({master.UsageSql})::int AS usage_count
                   {extras}
            {from} ORDER BY {query.OrderBy(sorts, "name")}, m.{master.IdColumn} LIMIT @Limit OFFSET @Offset
            """, args, ct);
        return PageResult<MasterRow>.Create(rows.Select(r => ToRow(master, (IDictionary<string, object?>)r)).ToList(), total, query);
    }

    private static MasterRow ToRow(MasterDefinition master, IDictionary<string, object?> r) => new()
    {
        Id = (int)r["id"]!, CompanyId = (int?)r["company_id"], Code = (string)r["code"]!, Name = (string)r["name"]!,
        IsActive = (bool)r["is_active"]!, RowVersion = (int)r["row_version"]!, UsageCount = (int)r["usage_count"]!,
        Display = master.Fields.ToDictionary(f => f.Column, f => f.Choices is not null && r[f.Column] is string key ? f.Choices[key] : r[f.Column] as string)
    };

    public async Task<MasterForm> GetAsync(MasterDefinition master, int id, CancellationToken ct = default)
    {
        var stored = await database.QuerySingleOrDefaultAsync<dynamic>(StoredSql(master), new { Id = id }, ct) ?? throw new RecordNotFoundException();
        var form = ToForm(master, (IDictionary<string, object?>)stored, out var companyId);
        DemandManage(master, companyId);
        return form;
    }

    private static string StoredSql(MasterDefinition master) => $"""
        SELECT m.{master.IdColumn} AS id, m.company_id, m.{master.CodeColumn} AS code, m.{master.NameColumn} AS name, m.is_active, m.row_version
               {string.Concat(master.Fields.Select(f => $", m.{f.Column}::text AS {f.Column}, {f.DisplaySql} AS {f.Column}_label"))}
        FROM {master.Table} m WHERE m.{master.IdColumn} = @Id
        """;

    private static MasterForm ToForm(MasterDefinition master, IDictionary<string, object?> r, out int? companyId)
    {
        companyId = (int?)r["company_id"];
        return new MasterForm
        {
            Id = (int)r["id"]!, RowVersion = (int)r["row_version"]!, Code = (string)r["code"]!, Name = (string)r["name"]!,
            IsActive = (bool)r["is_active"]!, IsShared = companyId is null,
            Values = master.Fields.ToDictionary(f => f.Column, f => r[f.Column] as string),
            Labels = master.Fields.ToDictionary(f => f.Column, f => r[f.Column + "_label"] as string)
        };
    }

    private void DemandManage(MasterDefinition master, int? companyId)
    {
        if (companyId is { } id) current.Demand(master.ManagePermission, id);
        else current.DemandGroupWide(master.ManagePermission, $"This {master.Singular.ToLowerInvariant()} is shared by all companies. Changing it needs group-wide access.");
    }

    public bool CanManage(MasterDefinition master, int? companyId) => companyId is { } id
        ? current.Access.Has(master.ManagePermission, id)
        : current.Access.HasGroupWide(master.ManagePermission);

    public Task<int> SaveAsync(MasterDefinition master, MasterForm form)
    {
        int? newCompanyId = form.IsShared && master.AllowsShared ? null : current.CompanyId;
        if (form.Id == 0) DemandManage(master, newCompanyId);
        var (code, name) = (TextRules.Code(form.Code)!, TextRules.Clean(form.Name)!);
        if (master.Check?.Invoke(code, form.Values) is { } broken) throw new BusinessRuleException(broken.Message, $"Values[{broken.Column}]");

        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            MasterForm? old = null;
            var companyId = newCompanyId;
            if (form.Id != 0)
            {
                var stored = await db.QuerySingleOrDefaultAsync<dynamic>(StoredSql(master) + " FOR UPDATE OF m", new { form.Id }, tx) ?? throw new RecordNotFoundException();
                old = ToForm(master, (IDictionary<string, object?>)stored, out companyId);
                DemandManage(master, companyId);
                if (old.RowVersion != form.RowVersion) throw new StaleRecordException();
                if (old.IsActive && !form.IsActive) await DemandUnusedAsync(tx, master, form.Id);
            }

            var parameters = new DynamicParameters(new { form.Id, companyId, code, name, form.IsActive, current.UserId });
            var changes = new AuditChanges().Add("Code", old?.Code, code).Add("Name", old?.Name, name);
            foreach (var field in master.Fields)
            {
                var (value, label) = await ReadFieldAsync(tx, field, form.Values.GetValueOrDefault(field.Column), old?.Values.GetValueOrDefault(field.Column), companyId);
                parameters.Add(field.Column, value);
                var oldLabel = old?.Labels.GetValueOrDefault(field.Column);
                changes.Add(field.Label, field.Choices is not null && oldLabel is not null ? field.Choices[oldLabel] : oldLabel, label);
            }

            var columns = master.Fields.Select(f => f.Column).ToArray();
            if (old is null)
            {
                var id = await db.QuerySingleAsync<int>($"""
                    INSERT INTO {master.Table} (company_id, {master.CodeColumn}, {master.NameColumn}, created_by_user_id {string.Concat(columns.Select(c => ", " + c))})
                    VALUES (@companyId, @code, @name, @UserId {string.Concat(columns.Select(c => ", @" + c))}) RETURNING {master.IdColumn}
                    """, parameters, tx);
                await audit.WriteAsync(tx, AuditActions.Created, master.Singular, id, name, companyId, changes);
                return id;
            }

            changes.Add("Active", old.IsActive, form.IsActive);
            if (changes.Count == 0) return form.Id;
            await db.ExecuteAsync($"""
                UPDATE {master.Table} SET {master.CodeColumn} = @code, {master.NameColumn} = @name, is_active = @IsActive,
                       updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 {string.Concat(columns.Select(c => $", {c} = @{c}"))}
                WHERE {master.IdColumn} = @Id
                """, parameters, tx);
            var action = old.IsActive == form.IsActive ? AuditActions.Updated : form.IsActive ? AuditActions.Activated : AuditActions.Deactivated;
            await audit.WriteAsync(tx, action, master.Singular, form.Id, name, companyId, changes);
            return form.Id;
        }));
    }

    private static async Task DemandUnusedAsync(NpgsqlTransaction tx, MasterDefinition master, int id)
    {
        foreach (var (sql, label) in master.UsedBy)
        {
            var count = await tx.Connection!.ExecuteScalarAsync<int>(sql, new { Id = id }, tx);
            if (count > 0) throw new BusinessRuleException($"This {master.Singular.ToLowerInvariant()} is used by {count} {label}. Move them first, then deactivate it.", "IsActive");
        }
    }

    /// <summary>Validates one extra field and returns the value to store with the text to show in the audit trail.</summary>
    private async Task<(object? Value, string? Label)> ReadFieldAsync(NpgsqlTransaction tx, MasterField field, string? input, string? oldInput, int? companyId)
    {
        var key = $"Values[{field.Column}]";
        var text = field.Type == MasterFieldType.LongText ? TextRules.Multiline(input) : TextRules.Clean(input);
        if (text is null && field.Required) throw new BusinessRuleException($"Enter the {field.Label.ToLowerInvariant()}.", key);
        if (text is null) return (field.Type switch { MasterFieldType.Text or MasterFieldType.LongText or MasterFieldType.Choice => (string?)null, MasterFieldType.Percent => (object?)(decimal?)null, _ => (object?)(int?)null }, null);

        switch (field.Type)
        {
            case MasterFieldType.Text or MasterFieldType.LongText:
                if (text.Length > field.MaxLength) throw new BusinessRuleException($"Use at most {field.MaxLength} characters.", key);
                return (text, text);
            case MasterFieldType.Choice:
                if (!field.Choices!.TryGetValue(text, out var choice)) throw new BusinessRuleException("Choose one of the listed options.", key);
                return (text, choice);
            case MasterFieldType.Number:
                if (!int.TryParse(text, out var number) || number is < 1 or > 999) throw new BusinessRuleException("Enter a whole number from 1 to 999.", key);
                return (number, number.ToString());
            case MasterFieldType.Percent:
                if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) || percent is <= 0 or > 100 || decimal.Round(percent, 2) != percent)
                    throw new BusinessRuleException("Enter a percentage up to 100, with at most two decimals.", key);
                return (percent, percent.ToString("0.00", CultureInfo.InvariantCulture));
        }

        if (!int.TryParse(text, out var id)) throw new BusinessRuleException("Choose one of the listed options.", key);
        var isUnchanged = text == oldInput; // An inactive record may stay where it already was, but cannot be newly picked.
        if (field.Type == MasterFieldType.BusinessUnit)
        {
            var unit = await tx.Connection!.QuerySingleOrDefaultAsync<string>(
                "SELECT business_unit_name FROM business_unit_master WHERE business_unit_id = @id AND company_id = @companyId AND (is_active OR @isUnchanged)", new { id, companyId, isUnchanged }, tx);
            return (id, unit ?? throw new BusinessRuleException("Choose an active business unit of this company.", key));
        }

        var employee = await tx.Connection!.QuerySingleOrDefaultAsync<(int CompanyId, string Label)?>(
            "SELECT company_id, employee_name || ' (' || employee_code || ')' FROM employee_master WHERE employee_id = @id AND (is_active OR @isUnchanged)", new { id, isUnchanged }, tx);
        if (employee is null || (!isUnchanged && !current.Access.Has(Permissions.EmployeesView, employee.Value.CompanyId)))
            throw new BusinessRuleException("Choose an active employee.", key);
        return (id, employee.Value.Label);
    }

    /// <summary>Active options for a dropdown in the selected company. The current value is always included.</summary>
    public Task<List<SelectOption>> OptionsAsync(string slug, int? currentId = null, CancellationToken ct = default)
    {
        var master = MasterDefinitions.Find(slug)!;
        return database.QueryAsync<SelectOption>($"""
            SELECT {master.IdColumn} AS id, {master.NameColumn} AS name, {master.CodeColumn} AS detail, is_active
            FROM {master.Table} WHERE (company_id = @CompanyId OR company_id IS NULL) AND (is_active OR {master.IdColumn} = @currentId)
            ORDER BY {master.NameColumn}
            """, new { current.CompanyId, currentId }, ct);
    }
}
