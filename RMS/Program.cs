using RMS.Extensions;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
// Machine-specific values (connection string). The file is ignored by Git and never published.
builder.Configuration.AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.Local.json", optional: true);
builder.Configuration.AddEnvironmentVariables();

builder.AddRmsLogging();
builder.Services.AddRmsServices(builder.Configuration);
builder.Services.AddRmsWeb(builder.Configuration, builder.Environment);

var app = builder.Build();

// Server maintenance commands (--migrate, --create-admin, --seed-demo) run and exit without starting the site.
if (await app.TryRunCommandAsync(args)) return;

app.UseRms();
app.Run();

public partial class Program;
