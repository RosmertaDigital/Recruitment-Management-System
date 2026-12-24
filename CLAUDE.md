# RMS project instructions

Recruitment Management System with an in-house ATS for Rosmerta Group (RTL, RAL, RDSL and more). One developer maintains it, so the simplest design that meets the requirement wins.

## Phases

Five phases, defined in `docs/REQUIREMENTS.md`. **All five are built; UAT and go-live are open.** Do not start new features without the user's approval. Before calling a piece of work complete: build, migrate a development database, run the tests, run the app and look at every screen, test authorization and cross-company isolation, update the documents, write manual test steps, list what is unresolved. Never report a test as passed unless it ran. No placeholder screens or mock features.

## Technology

- ASP.NET Core 10 Razor Pages, C# 14, PostgreSQL, Npgsql, Dapper, Bootstrap 5 with our own design system, plain ES6+ JavaScript, Lucide icons, Serilog, IIS.
- Charts use ECharts through `_Chart` and `charts.js`. A new report is one entry in `ReportDefinitions.cs`.
- Not allowed: Angular, React, Vue, Blazor, SPA, microservices, a separate Web API project, paid components, external ATS platforms, CDN assets.
- Do not add Clean Architecture, CQRS, generic repositories, a mediator or more projects.

## HRMS

The existing HRMS is a **read-only** reference. Never change its files. We follow its shape (web, Libraries, Dapper; feature folders with `XModels.cs` and `XService.cs`; dated SQL scripts; snake_case) and none of its shortcuts. The analysis and the security review are in `docs/internal/`, which is not in the repository.

## Where things go

```
DatabaseScripts/YYYY-MM-DD_NN_name.sql   schema changes
RMS.Dapper/                              data access helper, migrator
RMS.Libraries/<Feature>/                 <Feature>Models.cs, <Feature>Service.cs
RMS.Libraries/Shared/                    exceptions, paging, text rules, time, security
RMS/Pages/<Area>/                        pages; partials start with _
RMS/TagHelpers, RMS/Pages/Shared         reusable UI
RMS/wwwroot/css/rms.css, js/rms.js       all styling and behaviour
RMS.Tests/                               tests
```

## Code

- Page models derive from `RmsPageModel` and only read the request and choose a response. Rules and SQL live in services.
- **Every service method checks access itself**: `current.Demand(permission, companyId)`, `DemandDepartment` or `DemandGroupWide`. `[RequirePermission]` on the page and hiding a button are additions, not substitutes.
- Every query on company data filters by company. A record outside the user's reach is `RecordNotFoundException` (404), so its existence is not revealed.
- Changes run in `database.InTransactionAsync`; the audit entry and notifications are written in the same transaction.
- Editable records carry `RowVersion`. A mismatch is `StaleRecordException`.
- Rules the user can fix are `BusinessRuleException(message, field)`. Wrap saves in `DatabaseErrors.TranslateAsync` so unique and foreign key violations become readable messages.
- Never put a value into SQL text. Parameters only. Identifiers built into SQL come from constants.
- Dates and times are stored in UTC and shown through `IndianTimeZone`.
- Warnings are errors. Comments explain why, not what.

## Database

- snake_case; masters are `<name>_master` with `<name>_id`, `<name>_code`, `<name>_name`.
- Audit columns on every editable table: `created_on`, `created_by_user_id`, `updated_on`, `updated_by_user_id`, `row_version`.
- Use composite foreign keys `(company_id, x_id)` so a cross-company link is impossible. Unique, check and foreign key constraints are required even when the service also checks.
- **Never edit an applied script.** Add a new one. The migrator refuses changed files.
- A new permission needs a constant in `Permissions.cs` and a row in `permission_master`. A test compares them.
- **The website settings point to `RMSTest`, the UAT database on a shared server.** `--migrate` and everything saved in the site go there. Never touch another database on that server, and never run the tests against it; they use the local server.
- `audit_log` is append-only. No JSON for business data.
- The website has the rights of `tools/database-rights.sql`, and so do the tests. A new append-only table belongs in that file.

## Interface

- Follow `docs/UI_DESIGN_SYSTEM.md`. Use `<page-header>`, `<field>`, `<status>`, `<icon>`, the drawer, `_Pager`, `_Empty` and `_EmployeePicker` before writing new markup.
- The Content-Security-Policy is `default-src 'self'`: no inline `style`, `<script>` or `on...` attributes. Behaviour attaches through `data-` attributes in `rms.js`.
- Business words, sentence case, no database terms. Confirm before high-impact actions with `data-confirm`.
- Forms use `asp-page`, never `action=`, or the anti-forgery token is lost.
- A screen is finished after you have looked at it at desktop, laptop and phone width.

## Business rules

- Requisition approvals: `docs/APPROVAL_MATRIX.md`. Status changes: `docs/WORKFLOW_TRANSITIONS.md`.
- Approvers come from the hierarchy, the department head and roles. Never hardcode an employee.
- Candidates and applications are separate. Requisitions, jobs, applications, interviews, approvals, offers, documents, BGV and joining each have their own lifecycle.
- Unresolved decisions are in `docs/PENDING_REQUIREMENTS.md`. Do not treat an assumption as confirmed. Add new questions there.

## Security

- **The GitHub repository is public.** Weaknesses of RMS or HRMS, server names and anything internal go in `docs/internal/` (ignored by Git), never in code comments, commit messages or other documents.
- No secrets, production data or candidate data in the repository. Local values go in `*.Local.json` or `.local/`.
- Confidential files are stored outside `wwwroot` and served only through an authorized page.
- Compensation, identity, bank and BGV data need their own permissions and masking. Notifications and audit entries never carry an amount. Never log them, and never log request bodies.
- Candidate consent, privacy notice versions and retention are designed for DPDP, subject to legal approval.

## Commands

```powershell
.\tools\dev-database.ps1 start            # local server, needed by the tests; or stop, status
dotnet build RMS.sln
dotnet test RMS.sln                       # one class: --filter FullyQualifiedName~LoginTests
dotnet run --project RMS -- --migrate
dotnet run --project RMS --launch-profile http   # http://localhost:5240
.\tools\publish.ps1                      # files for the server, in artifacts\rms; -Uat: package with settings and password
```

A running site locks its DLLs: stop it before building.
