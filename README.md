# Rosmerta RMS

Recruitment Management System for Rosmerta Group: manpower requisition through to joining, with an in-house applicant tracking system. Server-rendered ASP.NET Core 10 Razor Pages, PostgreSQL, Dapper.

**Status: all five phases are built and ready for user acceptance testing.** Not yet in production: some business and legal decisions are open, and the installation has not been tried on a Windows Server. See [docs/DEVELOPMENT_PROGRESS.md](docs/DEVELOPMENT_PROGRESS.md).

## Databases

| Database | Used by | Connection |
|---|---|---|
| `RMSTest`, on the shared test server | The website during UAT, also when it runs on the maintainer's computer | `RMS\appsettings.Development.Local.json`, or the environment of the server. Ignored by Git: this repository is public |
| Temporary databases on the local PostgreSQL | The automated tests, always | `.local\dev-connection.txt`, written by `tools\dev-database.ps1` |

`RMSTest` holds fictional people, requisitions, applications, an offer and a joining to try RMS with. Enter invented candidates only. The connection has this form:

```json
{ "ConnectionStrings": { "PrimaryDatabase": "Host=...;Port=...;Database=RMSTest;Username=...;Password=...;SSL Mode=Require" } }
```

After pulling a version with new scripts, run `dotnet run --project RMS -- --migrate`. It applies the missing ones to the database in these settings.

## Run it with a private database

Needs the .NET 10 SDK or later, and the PostgreSQL Windows binaries extracted to `.local\postgres` (so that `.local\postgres\bin\postgres.exe` exists).

```powershell
.\tools\dev-database.ps1 start
dotnet run --project RMS -- --migrate
dotnet run --project RMS -- --seed-demo
dotnet run --project RMS -- --create-admin admin admin@example.com "Demo Administrator"
dotnet run --project RMS --launch-profile http
```

Open http://localhost:5240. `--create-admin` prints a temporary password once; it must be changed at first sign-in. `--seed-demo` adds fictional records and is refused outside Development. Run it once, on a new database. To try approvals, the demo employees need logins: add them under Users and choose the employee.

The first command points the website to the private database only if `RMS\appsettings.Development.Local.json` does not exist yet. To switch an existing one back, copy the line of `.local\dev-connection.txt` into it.

RMS runs on PostgreSQL 16 or later.

## Test

```powershell
dotnet test RMS.sln
```

Tests need the local PostgreSQL (`.\tools\dev-database.ps1 start`). They create and drop their own databases there and never use the settings of the website, so they cannot touch `RMSTest`. They also create a role without login, `rms_test_app`, which has the database rights of the website.

## Publish

```powershell
.\tools\publish.ps1
```

Writes the files for the server to `artifacts\rms`. With `-Uat` it writes a package for the UAT server with all settings inside, `artifacts\rms-uat.zip`, which must be kept as safe as a password. The steps are in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).

## Projects

| Project | Purpose |
|---|---|
| `RMS` | Razor Pages, tag helpers, CSS and JavaScript, authentication, host setup |
| `RMS.Libraries` | One folder per feature: models and a service holding the rules and SQL |
| `RMS.Dapper` | Connection, query and transaction helper, migration runner |
| `RMS.Tests` | Tests that run the real application against a real PostgreSQL |
| `DatabaseScripts` | Schema changes, applied in file name order |

## Documents

Start with [CLAUDE.md](CLAUDE.md) for the working rules and [docs/PENDING_REQUIREMENTS.md](docs/PENDING_REQUIREMENTS.md) for decisions the business still owes.

[Overview](docs/PROJECT_OVERVIEW.md) · [Requirements](docs/REQUIREMENTS.md) · [Architecture](docs/ARCHITECTURE.md) · [Database](docs/DATABASE_DESIGN.md) · [Approval matrix](docs/APPROVAL_MATRIX.md) · [Workflow transitions](docs/WORKFLOW_TRANSITIONS.md) · [UI design system](docs/UI_DESIGN_SYSTEM.md) · [Decisions](docs/DECISIONS.md) · [Testing](docs/TESTING.md) · [Deployment](docs/DEPLOYMENT.md) · [Traceability](docs/TRACEABILITY.md) · [UAT](docs/UAT.md) · [User guide](docs/USER_GUIDE.md)
