using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;
using RMS.Dapper;
using RMS.ExceptionHandling;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.CandidateDocuments;
using RMS.Libraries.Candidates;
using RMS.Libraries.CompanyMaster;
using RMS.Libraries.Compensation;
using RMS.Libraries.Dashboard;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.Files;
using RMS.Libraries.Interviews;
using RMS.Libraries.Jobs;
using RMS.Libraries.Joining;
using RMS.Libraries.Login;
using RMS.Libraries.Notifications;
using RMS.Libraries.Offers;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Reports;
using RMS.Libraries.Requisitions;
using RMS.Libraries.RoleMaster;
using RMS.Libraries.Search;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.UserMaster;
using RMS.Libraries.Verification;
using RMS.Security;
using Serilog;

namespace RMS.Extensions;

public static class ServiceExtensions
{
    public const string LoginRateLimit = "login";
    public const string UploadRateLimit = "upload";

    public static void AddRmsLogging(this WebApplicationBuilder builder) =>
        builder.Services.AddSerilog(log =>
        {
            log.ReadFrom.Configuration(builder.Configuration).Enrich.FromLogContext().WriteTo.Console();
            // Request bodies are never logged: they contain passwords.
            if (builder.Configuration["Storage:LogsPath"] is { Length: > 0 } path)
                log.WriteTo.File(Path.Combine(builder.Environment.ContentRootPath, path, "rms-.log"), rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 30, shared: true,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {RequestId} {SourceContext}: {Message:lj}{NewLine}{Exception}");
        });

    /// <summary>Data access and one service per feature.</summary>
    public static void AddRmsServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ConnectionString>(configuration.GetSection("ConnectionStrings"));
        services.Configure<SecuritySettings>(configuration.GetSection("Security"));
        services.Configure<StorageSettings>(configuration.GetSection("Storage"));
        services.Configure<ReminderSettings>(configuration.GetSection("Reminders"));
        services.Configure<RecruitmentSettings>(configuration.GetSection("Recruitment"));
        services.AddSingleton(_ =>
        {
            var connection = configuration.GetConnectionString("PrimaryDatabase");
            if (string.IsNullOrWhiteSpace(connection))
                throw new InvalidOperationException("ConnectionStrings:PrimaryDatabase is not configured. See docs/DEPLOYMENT.md.");
            return NpgsqlDataSource.Create(connection);
        });
        services.AddSingleton<DapperRepository>();
        services.AddSingleton<PasswordService>();
        services.AddScoped<CurrentUser>();
        services.AddScoped<AuditService>();
        services.AddScoped<LoginService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<CompanyMasterService>();
        services.AddScoped<OrganizationMasterService>();
        services.AddScoped<EmployeeMasterService>();
        services.AddScoped<UserMasterService>();
        services.AddScoped<RoleMasterService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<FileStore>();
        services.AddScoped<ApprovalEngine>();
        services.AddScoped<ApprovalService>();
        services.AddScoped<WorkflowService>();
        services.AddScoped<ReminderService>();
        services.AddScoped<VacancyService>();
        services.AddScoped<RequisitionService>();
        services.AddScoped<RequisitionAmendmentService>();
        // Modules the approval engine calls back when a request ends.
        services.AddScoped<IApprovalDocument>(s => s.GetRequiredService<RequisitionService>());
        services.AddScoped<IApprovalDocument>(s => s.GetRequiredService<RequisitionAmendmentService>());
        services.AddScoped<JobService>();
        services.AddScoped<CandidateService>();
        services.AddScoped<CandidateDuplicateService>();
        services.AddScoped<CandidateImportService>();
        services.AddScoped<ReferralService>();
        services.AddScoped<PrivacyNoticeService>();
        services.AddScoped<ApplicationAccess>();
        services.AddScoped<ApplicationStarter>();
        services.AddScoped<ApplicationService>();
        services.AddScoped<ApplicationFlowService>();
        services.AddScoped<RecruitmentDashboardService>();
        services.AddScoped<InterviewService>();
        services.AddScoped<InterviewSetupService>();
        services.AddScoped<SearchService>();
        services.AddScoped<DocumentService>();
        services.AddScoped<SalaryService>();
        services.AddScoped<HiringApprovalService>();
        services.AddScoped<OfferService>();
        services.AddScoped<LetterTemplateService>();
        services.AddScoped<VerificationService>();
        services.AddScoped<AfterSelectionService>();
        services.AddScoped<JoiningService>();
        services.AddScoped<ReportService>();
        services.AddScoped<RecruitmentCostService>();
        services.AddScoped<IApprovalDocument>(s => s.GetRequiredService<SalaryService>());
        services.AddScoped<IApprovalDocument>(s => s.GetRequiredService<HiringApprovalService>());
        services.AddScoped<IApprovalDocument>(s => s.GetRequiredService<OfferService>());
    }

    public static void AddRmsWeb(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        services.AddRazorPages().AddMvcOptions(options => options.Filters.Add<PageGuardFilter>());
        services.AddRouting(options => options.LowercaseUrls = false);
        services.AddExceptionHandler<RmsExceptionHandler>();
        services.AddScoped<SessionCookieEvents>();
        services.AddHostedService<ReminderWorker>();
        services.Configure<LetterSettings>(letters => letters.LogoFolder = Path.Combine(environment.WebRootPath ?? "", "images"));
        services.PostConfigure<StorageSettings>(storage =>
        {
            if (string.IsNullOrWhiteSpace(storage.FilesPath)) return;
            storage.FilesPath = Path.GetFullPath(Path.Combine(environment.ContentRootPath, storage.FilesPath));
            if (environment.WebRootPath is { } web && storage.FilesPath.StartsWith(Path.GetFullPath(web), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Storage:FilesPath must be outside wwwroot.");
        });

        var secure = environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "RMS.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = secure;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.LoginPath = "/Account/Login";
            options.ReturnUrlParameter = "returnUrl";
            // user_session decides when a session ends; the cookie only carries its id.
            options.ExpireTimeSpan = TimeSpan.FromHours(configuration.GetValue("Security:SessionHours", 12));
            options.SlidingExpiration = false;
            options.EventsType = typeof(SessionCookieEvents);
        });
        // Every page needs a sign-in unless it says otherwise with [AllowAnonymous].
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        services.AddScoped<IAuthorizationHandler, RequirePermissionHandler>();

        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = "RMS.Antiforgery";
            options.Cookie.SecurePolicy = secure;
            options.HeaderName = "X-CSRF-TOKEN";
        });
        services.Configure<Microsoft.AspNetCore.Mvc.CookieTempDataProviderOptions>(options =>
        {
            options.Cookie.Name = "RMS.Messages";
            options.Cookie.SecurePolicy = secure;
        });
        services.AddHsts(options => options.MaxAge = TimeSpan.FromDays(180));

        var keys = services.AddDataProtection().SetApplicationName("RMS");
        if (configuration["Storage:KeysPath"] is { Length: > 0 } keysPath)
        {
            keys.PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(environment.ContentRootPath, keysPath)));
            if (OperatingSystem.IsWindows()) keys.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Account lockout stops guessing one user; this stops trying many users from one address.
            options.AddPolicy(LoginRateLimit, context => HttpMethods.IsPost(context.Request.Method)
                ? RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("Security:LoginAttemptsPerMinute", 20), Window = TimeSpan.FromMinutes(1) })
                : RateLimitPartition.GetNoLimiter("read"));
            // The upload page needs no sign-in, so opening it is limited too: links must not be guessable by trying.
            options.AddPolicy(UploadRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("Security:UploadRequestsPerMinute", 60), Window = TimeSpan.FromMinutes(1) }));
        });
    }
}
