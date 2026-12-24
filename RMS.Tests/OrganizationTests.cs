using System.Net;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.CompanyMaster;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;

namespace RMS.Tests;

public sealed class OrganizationTests(RmsApp app) : IClassFixture<RmsApp>
{
    private static MasterDefinition Master(string slug) => MasterDefinitions.Find(slug)!;
    private Task<int> SaveAsync(TestUser user, string slug, MasterForm form, string company = "RTL") =>
        app.AsAsync(user, company, async s => { await s.GetRequiredService<OrganizationMasterService>().SaveAsync(Master(slug), form); return 0; });

    [Theory]
    [InlineData("business-units")]
    [InlineData("cost-centres")]
    [InlineData("departments")]
    [InlineData("designations")]
    [InlineData("grades")]
    [InlineData("locations")]
    [InlineData("employment-types")]
    [InlineData("job-descriptions")]
    [InlineData("recruitment-sources")]
    public async Task Every_master_can_be_added_edited_and_deactivated(string slug)
    {
        var user = await app.CreateUserAsync("COMPANY_ADMIN", "RTL");
        var client = await app.SignInAsync(user);
        var name = RmsApp.Unique("Sample ");
        var added = new MasterForm { Code = name[7..] + slug[..2], Name = name };
        if (slug == "job-descriptions") added.Values["description"] = "What the job is.";
        await SaveAsync(user, slug, added);
        Assert.Contains(name, await client.TextAsync("/Masters/" + slug + "?PageSize=100"));

        var row = await app.AsAsync(user, "RTL", async s => (await s.GetRequiredService<OrganizationMasterService>().ListAsync(Master(slug), new ListQuery { Search = name })).Items.Single());
        var form = await app.AsAsync(user, "RTL", s => s.GetRequiredService<OrganizationMasterService>().GetAsync(Master(slug), row.Id));
        form.Name = name + " renamed";
        form.IsActive = false;
        await SaveAsync(user, slug, form);
        Assert.DoesNotContain(name, await client.TextAsync("/Masters/" + slug + "?PageSize=100"));
        Assert.Contains(name + " renamed", await client.TextAsync("/Masters/" + slug + "?PageSize=100&Status=inactive"));

        // The first copy of the form is now out of date.
        await Assert.ThrowsAsync<StaleRecordException>(() => SaveAsync(user, slug, form));
        Assert.Equal(2, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE entity_id = @Id AND entity_name LIKE @name || '%'", new { Id = row.Id.ToString(), name }));
    }

    [Fact]
    public async Task Duplicate_codes_are_refused_per_company_ignoring_case()
    {
        var user = await app.CreateUserAsync("SUPER_ADMIN", null);
        var code = RmsApp.Unique("DUP");
        await SaveAsync(user, "departments", new MasterForm { Code = code, Name = code + " A" });
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => SaveAsync(user, "departments", new MasterForm { Code = code.ToLowerInvariant(), Name = code + " B" }));
        Assert.Equal("Code", error.Field);
        await SaveAsync(user, "departments", new MasterForm { Code = code, Name = code + " A" }, "RAL");
    }

    [Fact]
    public async Task Shared_records_need_group_wide_access()
    {
        var company = await app.CreateUserAsync("COMPANY_ADMIN", "RTL");
        await Assert.ThrowsAsync<ForbiddenException>(() => SaveAsync(company, "grades", new MasterForm { Code = RmsApp.Unique("G"), Name = RmsApp.Unique("Grade "), IsShared = true }));

        var shared = await app.DesignationIdAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => app.AsAsync(company, "RTL", s => s.GetRequiredService<OrganizationMasterService>().GetAsync(Master("designations"), shared)));
    }

    [Fact]
    public async Task A_cost_centre_cannot_use_another_companys_business_unit()
    {
        var user = await app.CreateUserAsync("SUPER_ADMIN", null);
        var code = RmsApp.Unique("BU");
        await SaveAsync(user, "business-units", new MasterForm { Code = code, Name = code }, "RAL");
        var unit = await app.ScalarAsync<int>("SELECT business_unit_id FROM business_unit_master WHERE business_unit_code = @code", new { code });
        await Assert.ThrowsAsync<BusinessRuleException>(() => SaveAsync(user, "cost-centres", new MasterForm { Code = code, Name = code, Values = { ["business_unit_id"] = unit.ToString() } }));

        // Even SQL that bypasses the application is stopped by the composite key.
        var error = await Assert.ThrowsAsync<PostgresException>(async () => await app.ExecuteAsync(
            "INSERT INTO cost_centre_master (company_id, cost_centre_code, cost_centre_name, business_unit_id) VALUES (@Id, 'Q', 'Q', @unit)", new { Id = await app.CompanyIdAsync("RTL"), unit }));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    [Fact]
    public async Task Adding_a_company_needs_group_wide_access()
    {
        var code = RmsApp.Unique("NEW");
        var form = new CompanyForm { Code = code, Name = code + " Limited" };
        var admin = await app.CreateUserAsync("COMPANY_ADMIN", "RTL");
        await Assert.ThrowsAsync<ForbiddenException>(() => app.AsAsync(admin, "RTL", s => s.GetRequiredService<CompanyMasterService>().SaveAsync(form)));
        var super = await app.CreateUserAsync("SUPER_ADMIN", null);
        await app.AsAsync(super, "RTL", s => s.GetRequiredService<CompanyMasterService>().SaveAsync(form));
        Assert.Contains(code, await (await app.SignInAsync(super)).TextAsync("/Masters/Companies"));
    }

    // ---------------------------------------------------------------- employees
    private async Task<EmployeeForm> OpenAsync(TestUser user, int id) => await app.AsAsync(user, "RTL", s => s.GetRequiredService<EmployeeMasterService>().GetAsync(id));
    private Task SaveAsync(TestUser user, EmployeeForm form) => app.AsAsync(user, "RTL", s => (Task)s.GetRequiredService<EmployeeMasterService>().SaveAsync(form));

    [Fact]
    public async Task A_reporting_loop_is_refused()
    {
        var user = await app.CreateUserAsync("HR_MANAGER", "RTL");
        var top = await app.CreateEmployeeAsync("RTL");
        var middle = await app.CreateEmployeeAsync("RTL", managerId: top);
        var bottom = await app.CreateEmployeeAsync("RTL", managerId: middle);
        var form = await OpenAsync(user, top);
        foreach (var manager in new[] { top, middle, bottom })
        {
            form.ReportingManagerId = manager;
            Assert.Equal("ReportingManagerId", (await Assert.ThrowsAsync<BusinessRuleException>(() => SaveAsync(user, form))).Field);
        }
    }

    [Fact]
    public async Task An_employee_can_be_added_through_the_form()
    {
        var client = await app.SignInAsAsync("HR_MANAGER", "RTL");
        var manager = await app.CreateEmployeeAsync("RTL");
        var code = RmsApp.Unique("N");
        (string, object?)[] fields = [("Form.Code", code), ("Form.Name", "Nila Thomas"), ("Form.Email", code + "@example.com"), ("Form.DepartmentId", await app.DepartmentIdAsync("RTL", "IT")),
            ("Form.DesignationId", await app.DesignationIdAsync()), ("Form.ReportingManagerId", manager), ("Form.DateOfJoining", "2026-01-05"), ("Form.IsActive", "true")];
        Assert.Equal(HttpStatusCode.Redirect, (await RmsApp.PostAsync(client, "/Employees/Edit", "/Employees/Edit", fields)).StatusCode);
        Assert.Contains("Nila Thomas", await client.TextAsync("/Employees?Search=" + code));
        Assert.Contains("This code is already in use", await (await RmsApp.PostAsync(client, "/Employees/Edit", "/Employees/Edit", [.. fields.Where(f => f.Item1 != "Form.Email")])).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Links_to_another_companys_department_are_refused()
    {
        var user = await app.CreateUserAsync("SUPER_ADMIN", null);
        var form = await OpenAsync(user, await app.CreateEmployeeAsync("RTL"));
        form.DepartmentId = await app.DepartmentIdAsync("RAL", "IT");
        Assert.Equal("DepartmentId", (await Assert.ThrowsAsync<BusinessRuleException>(() => SaveAsync(user, form))).Field);
    }

    [Fact]
    public async Task Names_are_encoded_when_shown()
    {
        var client = await app.SignInAsAsync("HR_MANAGER", "RTL");
        await app.CreateEmployeeAsync("RTL", name: "<script>alert(1)</script>");
        foreach (var url in new[] { "/Employees?Search=script", "/Search?q=script", "/Employees/Hierarchy" })
            Assert.DoesNotContain("<script>alert", await client.TextAsync(url));
    }

    [Fact]
    public async Task Search_text_is_never_run_as_sql()
    {
        var client = await app.SignInAsAsync("HR_MANAGER", "RTL");
        foreach (var text in new[] { "'; DROP TABLE employee_master; --", "%", "\\" })
            Assert.Equal(HttpStatusCode.OK, await client.StatusAsync("/Employees?Sort=name;--&Search=" + Uri.EscapeDataString(text)));
        Assert.True(await app.ScalarAsync<int>("SELECT count(*) FROM employee_master") >= 0);
    }

    // ---------------------------------------------------------------- database
    [Fact]
    public async Task The_audit_log_cannot_be_changed()
    {
        await app.ExecuteAsync("INSERT INTO audit_log (user_name, action, entity_type) VALUES ('x', 'Created', 'User')");
        foreach (var sql in new[] { "UPDATE audit_log SET user_name = 'y'", "DELETE FROM audit_log", "TRUNCATE audit_log" })
            Assert.Contains("append-only", (await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync(sql))).MessageText);
    }

    [Fact]
    public async Task Migrations_run_once_and_detect_edited_scripts()
    {
        var migrator = new DatabaseMigrator(app.ConnectionString);
        Assert.Empty(await migrator.MigrateAsync());
        await using var db = new NpgsqlConnection(app.ConnectionString);
        var original = await db.QuerySingleAsync<string>("SELECT checksum FROM schema_migration ORDER BY 1 LIMIT 1");
        await db.ExecuteAsync("UPDATE schema_migration SET checksum = 'edited' WHERE checksum = @original", new { original });
        await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync());
        await db.ExecuteAsync("UPDATE schema_migration SET checksum = @original WHERE checksum = 'edited'", new { original });
    }

    [Fact]
    public async Task Application_and_database_agree_on_permissions()
    {
        var codes = typeof(RMS.Libraries.Shared.Security.Permissions).GetFields().Select(f => (string)f.GetRawConstantValue()!)
            .Concat(MasterDefinitions.All.SelectMany(m => new[] { m.ViewPermission, m.ManagePermission })).Distinct().ToArray();
        Assert.Empty(await app.ScalarAsync<string[]>("SELECT ARRAY(SELECT c FROM unnest(@codes) c EXCEPT SELECT permission_code FROM permission_master)", new { codes }));
        Assert.Equal(codes.Length, await app.ScalarAsync<int>("SELECT count(*) FROM permission_master"));
    }

    [Fact]
    public async Task Notifications_belong_to_one_user()
    {
        var (owner, other) = (await app.CreateUserAsync("HR_HEAD", "RTL"), await app.CreateUserAsync("HR_HEAD", "RTL"));
        var id = await app.ScalarAsync<long>("INSERT INTO notification (user_id, category, title, message, link_url) VALUES (@UserId, 'Test', 'Private title', 'm', '/Employees') RETURNING notification_id", new { owner.UserId });
        var (ownerClient, otherClient) = (await app.SignInAsync(owner), await app.SignInAsync(other));
        Assert.Contains("Private title", await ownerClient.TextAsync("/Notifications"));
        Assert.DoesNotContain("Private title", await otherClient.TextAsync("/Notifications"));
        await RmsApp.PostAsync(otherClient, "/", $"/Notifications?handler=Open&id={id}");
        Assert.Contains("\"unread\":1", await ownerClient.TextAsync("/Notifications?handler=Count"));
        var open = await RmsApp.PostAsync(ownerClient, "/", $"/Notifications?handler=Open&id={id}");
        Assert.Equal("/Employees", open.Headers.Location!.ToString());
        Assert.Contains("\"unread\":0", await ownerClient.TextAsync("/Notifications?handler=Count"));
    }

    [Theory]
    [InlineData("DELETE FROM audit_log")]
    [InlineData("UPDATE candidate_event SET title = 'x'")]
    [InlineData("UPDATE permission_master SET permission_name = 'x'")]
    [InlineData("DROP TABLE notification")]
    [InlineData("ALTER TABLE audit_log DISABLE TRIGGER ALL")]
    public async Task The_website_account_cannot_change_history_or_tables(string sql)
    {
        var database = app.Services.GetRequiredService<RMS.Dapper.DapperRepository>();
        Assert.Equal("42501", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => database.QueryAsync<int>(sql, null))).SqlState);
    }
}
