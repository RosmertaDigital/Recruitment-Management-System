using Microsoft.Extensions.Options;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Login;
using RMS.Libraries.UserMaster;

namespace RMS.Extensions;

public static class ApplicationExtensions
{
    public static void UseRms(this WebApplication app)
    {
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }
        app.Use(AddSecurityHeaders);
        // Empty error responses are rendered by /Error/{code} without changing the address.
        app.UseStatusCodePagesWithReExecute("/Error/{0}");
        app.UseExceptionHandler(_ => { });
        app.UseStaticFiles(new StaticFileOptions
        {
            // asp-append-version changes the address when a file changes, so versioned files can be cached for good.
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl =
                c.Context.Request.Query.ContainsKey("v") ? "public,max-age=31536000,immutable" : "public,max-age=3600"
        });
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRazorPages();
        app.MapGet("/health", async (NpgsqlDataSource database, CancellationToken ct) =>
        {
            try
            {
                await using var command = database.CreateCommand("SELECT 1");
                await command.ExecuteScalarAsync(ct);
                return Results.Text("Healthy");
            }
            catch (NpgsqlException) { return Results.Text("Unhealthy", statusCode: StatusCodes.Status503ServiceUnavailable); }
        }).AllowAnonymous();
    }

    private static Task AddSecurityHeaders(HttpContext context, RequestDelegate next)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        // Personal data must not stay in the browser cache after sign-out. Static files set their own value.
        headers.CacheControl = "no-store";
        return next(context);
    }

    public static async Task<bool> TryRunCommandAsync(this WebApplication app, string[] args)
    {
        var command = args.FirstOrDefault(a => a is "--migrate" or "--create-admin" or "--seed-demo");
        if (command is null) return false;
        try
        {
            var settings = app.Services.GetRequiredService<IOptions<ConnectionString>>().Value;
            var migrator = new DatabaseMigrator(settings.MigrationDatabase is { Length: > 0 } owner ? owner : settings.PrimaryDatabase);
            switch (command)
            {
                case "--migrate":
                    var applied = await migrator.MigrateAsync();
                    Console.WriteLine(applied.Count == 0 ? "The database is up to date." : "Applied: " + string.Join(", ", applied));
                    break;
                case "--seed-demo":
                    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Demo data is only available in the Development environment.");
                    await migrator.SeedDemoAsync();
                    Console.WriteLine("Demo data added.");
                    break;
                case "--create-admin":
                    var values = args.Skip(Array.IndexOf(args, command) + 1).ToArray();
                    if (values.Length != 3) throw new ArgumentException("Usage: RMS --create-admin <user name> <email> \"<full name>\"");
                    await using (var scope = app.Services.CreateAsyncScope())
                    {
                        var created = await scope.ServiceProvider.GetRequiredService<UserMasterService>().CreateFirstAdministratorAsync(values[0], values[1], values[2]);
                        Console.WriteLine($"Administrator created.\nUser name: {created.UserName}\nTemporary password: {created.Password}\nThe password must be changed at first sign-in.");
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Environment.ExitCode = 1;
        }
        return true;
    }
}
