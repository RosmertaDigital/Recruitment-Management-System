using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Login;
using RMS.Libraries.Shared.Security;

namespace RMS.Tests;

/// <summary>
/// The real application against a real PostgreSQL. Each test class gets its own temporary database,
/// built by the same migrations as production and dropped afterwards, so classes run in parallel.
/// The server comes from RMS_TEST_CONNECTION, or from the local development settings.
/// </summary>
public sealed partial class RmsApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "correct horse battery staple";
    private static readonly string PasswordHash = new PasswordService().Hash(Password);
    private const string SiteRole = "rms_test_app";
    private static int _sequence;

    private readonly string _database = "rms_test_" + Guid.NewGuid().ToString("N");
    private readonly string _server = FindServer();
    public string FilesPath => Path.Combine(Path.GetTempPath(), _database);

    public string ConnectionString => new NpgsqlConnectionStringBuilder(_server) { Database = _database, MaxPoolSize = 20 }.ConnectionString;

    private static string FindServer()
    {
        if (Environment.GetEnvironmentVariable("RMS_TEST_CONNECTION") is { Length: > 0 } configured) return configured;
        var file = Path.Combine(SolutionFolder(), "RMS", "appsettings.Development.Local.json");
        if (!File.Exists(file)) throw new InvalidOperationException("Run tools/dev-database.ps1 start, or set RMS_TEST_CONNECTION.");
        return JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("ConnectionStrings").GetProperty("PrimaryDatabase").GetString()!;
    }

    private static string SolutionFolder()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "RMS.sln"))) folder = folder.Parent;
        return folder?.FullName ?? "";
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing"); // Not Development: secure cookies, HSTS and HTTPS are on, as in production.
        // The website works with the rights it has in production; the tests themselves keep their own account.
        builder.UseSetting("ConnectionStrings:PrimaryDatabase", new NpgsqlConnectionStringBuilder(ConnectionString) { Options = "-c role=" + SiteRole }.ConnectionString);
        builder.UseSetting("Security:LoginAttemptsPerMinute", "10000");
        builder.UseSetting("Serilog:MinimumLevel:Default", "Fatal");
        builder.UseSetting("Storage:FilesPath", FilesPath);
        builder.UseSetting("Reminders:CheckEveryMinutes", "0"); // Tests call the reminder check themselves.
    }

    async Task IAsyncLifetime.InitializeAsync()
    {
        await using (var db = new NpgsqlConnection(_server)) await db.ExecuteAsync($"CREATE DATABASE {_database}");
        await new DatabaseMigrator(ConnectionString).MigrateAsync();
        await ExecuteAsync($"DO $$ BEGIN CREATE ROLE {SiteRole} NOLOGIN; EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; END $$");
        await ExecuteAsync((await File.ReadAllTextAsync(Path.Combine(SolutionFolder(), "tools", "database-rights.sql"))).Replace("rms_app", SiteRole));
        // A company-level administrator: everything except what only the group may do.
        await ExecuteAsync("""
            INSERT INTO role_master (role_code, role_name) VALUES ('COMPANY_ADMIN', 'Company Administrator');
            INSERT INTO role_permission SELECT (SELECT role_id FROM role_master WHERE role_code = 'COMPANY_ADMIN'), permission_code FROM permission_master;
            INSERT INTO designation_master (designation_code, designation_name) VALUES ('ENG', 'Engineer');
            INSERT INTO department_master (company_id, department_code, department_name)
            SELECT company_id, d, company_code || ' ' || d FROM company_master, unnest(ARRAY['IT', 'HR']) d;
            INSERT INTO location_master (location_code, location_name) VALUES ('GGN', 'Gurugram'), ('PUN', 'Pune');
            """);
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(FilesPath)) Directory.Delete(FilesPath, true);
        await using var db = new NpgsqlConnection(_server);
        await db.ExecuteAsync($"DROP DATABASE {_database} WITH (FORCE)", commandTimeout: 180); // Slow when several test runs share the machine.
    }

    // ---------------------------------------------------------------- database
    public async Task ExecuteAsync(string sql, object? args = null)
    {
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync(sql, args);
    }

    public async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var db = new NpgsqlConnection(ConnectionString);
        return (await db.ExecuteScalarAsync<T>(sql, args))!;
    }

    public static string Unique(string prefix) => $"{prefix}{Interlocked.Increment(ref _sequence)}";

    public Task<int> CompanyIdAsync(string code) => ScalarAsync<int>("SELECT company_id FROM company_master WHERE company_code = @code", new { code });
    public Task<int> DepartmentIdAsync(string company, string code) => ScalarAsync<int>(
        "SELECT department_id FROM department_master JOIN company_master USING (company_id) WHERE company_code = @company AND department_code = @code", new { company, code });
    public Task<int> DesignationIdAsync() => ScalarAsync<int>("SELECT designation_id FROM designation_master WHERE designation_code = 'ENG'");

    /// <summary>company null = all companies.</summary>
    public async Task<TestUser> CreateUserAsync(string? role, string? company, string? department = null, bool mustChangePassword = false)
    {
        var name = Unique("user");
        var id = await ScalarAsync<int>("""
            INSERT INTO user_master (user_name, full_name, email, password_hash, must_change_password)
            VALUES (@name, 'Test ' || @name, @name || '@example.com', @PasswordHash, @mustChangePassword) RETURNING user_id
            """, new { name, PasswordHash, mustChangePassword });
        if (role is not null) await AssignAsync(id, role, company, department);
        return new TestUser(id, name);
    }

    public Task AssignAsync(int userId, string role, string? company, string? department = null) => ExecuteAsync("""
        WITH a AS (
            INSERT INTO user_role_assignment (user_id, company_id, role_id, all_departments)
            SELECT @userId, (SELECT company_id FROM company_master WHERE company_code = @company), role_id, @department::text IS NULL
            FROM role_master WHERE role_code = @role RETURNING assignment_id, company_id)
        INSERT INTO user_role_department SELECT a.assignment_id, a.company_id, d.department_id
        FROM a JOIN department_master d ON d.company_id = a.company_id AND d.department_code = @department
        """, new { userId, role, company, department });

    public async Task<int> CreateEmployeeAsync(string company, string department = "IT", string? name = null, int? managerId = null)
    {
        var code = Unique("E");
        return await ScalarAsync<int>("""
            INSERT INTO employee_master (company_id, employee_code, employee_name, department_id, designation_id, reporting_manager_id)
            VALUES (@CompanyId, @code, @Name, @DepartmentId, @DesignationId, @managerId) RETURNING employee_id
            """, new { CompanyId = await CompanyIdAsync(company), code, Name = name ?? "Employee " + code, DepartmentId = await DepartmentIdAsync(company, department), DesignationId = await DesignationIdAsync(), managerId });
    }

    // ---------------------------------------------------------------- browser
    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

    public async Task<HttpClient> SignInAsync(TestUser user)
    {
        var client = Browser();
        var response = await SignInAsync(client, user.UserName, Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    public async Task<HttpClient> SignInAsAsync(string role, string? company, string? department = null) =>
        await SignInAsync(await CreateUserAsync(role, company, department));

    public static Task<HttpResponseMessage> SignInAsync(HttpClient client, string userName, string password, string page = "/Account/Login") =>
        PostAsync(client, page, page, ("Input.UserName", userName), ("Input.Password", password));

    /// <summary>Opens a page for its anti-forgery token and hidden company, then posts like the browser does.</summary>
    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string page, string action, params (string Name, object? Value)[] fields)
    {
        var html = await (await client.GetAsync(page)).Content.ReadAsStringAsync();
        var form = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", Token().Match(html).Groups[1].Value) };
        if (Company().Match(html) is { Success: true } company) form.Add(new("__company", company.Groups[1].Value));
        form.AddRange(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value?.ToString() ?? "")));
        return await client.PostAsync(action, new FormUrlEncodedContent(form));
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")] private static partial Regex Token();
    [GeneratedRegex("name=\"__company\"[^>]*value=\"([^\"]+)\"")] private static partial Regex Company();

    // ---------------------------------------------------------------- services
    /// <summary>Runs service code exactly as a request by this user would.</summary>
    public async Task<T> AsAsync<T>(TestUser user, string? company, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        var login = scope.ServiceProvider.GetRequiredService<LoginService>();
        var result = await login.SignInAsync(user.UserName, Password, null);
        Assert.True(await login.LoadAsync(result.SessionId, true, default));
        var current = scope.ServiceProvider.GetRequiredService<CurrentUser>();
        if (company is not null) current.Company = current.Companies.Single(c => c.CompanyCode == company);
        return await action(scope.ServiceProvider);
    }

    public Task AsAsync(TestUser user, string? company, Func<IServiceProvider, Task> action) =>
        AsAsync(user, company, async s => { await action(s); return true; });
}

public sealed record TestUser(int UserId, string UserName);

public static class HttpExtensions
{
    public static async Task<string> TextAsync(this HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    public static async Task<HttpStatusCode> StatusAsync(this HttpClient client, string url) => (await client.GetAsync(url)).StatusCode;
}
