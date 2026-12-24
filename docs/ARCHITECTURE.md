# Architecture

## Structure

```
Browser ──> RMS (Razor Pages) ──> RMS.Libraries (services) ──> RMS.Dapper ──> PostgreSQL
```

One web application, one database, three projects and a test project. Page models read the request; services hold rules, authorization and SQL; `DapperRepository` opens connections and transactions.

## A request

1. Outside Development, plain HTTP is redirected to HTTPS and HSTS is sent.
2. Security headers are added: Content-Security-Policy `default-src 'self'`, no framing, no MIME sniffing, no caching of pages.
3. The cookie is checked. It carries only a session id. `SessionCookieEvents` loads the session, the user, their access and the selected company from PostgreSQL **on every request**, so removing a role or deactivating a user applies to their next click.
4. Every page needs a sign-in unless marked `[AllowAnonymous]`. `[RequirePermission]` checks the page permission in the selected company.
5. `PageGuardFilter` holds a user with a temporary password on the change-password page, and refuses a form opened under a different company.
6. The service checks the permission again for the actual record.

## Authentication

- Own user names and passwords. PBKDF2-HMAC-SHA512, 210,000 iterations, random salt. At least 12 characters, not containing the user name, not a common word.
- The same message and similar timing whether or not the user exists. Five failures lock the account for 15 minutes. One address may attempt 20 sign-ins a minute.
- Sessions live in `user_session`: 30 minutes idle, 12 hours at most. The notification check that runs in the background does not count as activity. Signing out, resetting or changing a password, and deactivation end sessions on the server.
- Cookies are HttpOnly, SameSite=Lax, and Secure outside Development. Every form post needs an anti-forgery token.
- A forgotten password is reset by an administrator, who sees a temporary password once. Self-service reset needs corporate email.

## Authorization

A **permission** is a code such as `employees.manage`. A **role** is a set of permissions. An **assignment** gives a user a role in one company, optionally only for named departments, or in every company.

- Access is evaluated for the selected company. The same person can manage employees in RTL and only view them in RAL.
- Super Administrator holds every permission, including ones added later.
- Nobody can grant or remove a permission they do not hold there, change their own access, or manage someone with access beyond theirs. The last group administrator cannot be removed.
- Shared masters and companies can only be changed with group-wide access.
- Records outside the user's reach return "not found".
- The database backs this up with composite foreign keys: an employee cannot be linked to another company's department.

Some access comes from the record instead of a role:

- A recruiter without `jobs.manage` sees only the jobs assigned to them.
- A requester sees their own requisitions, and drafts are visible only to their owners and to HR.
- An approver sees a requisition once it reaches them, and afterwards. Holding a role is enough for a role step.
- Budgets are shown to the requester, the creator, the approvers and holders of `budgets.view`. The audit trail records only that a budget or salary changed.

- An application is open to HR by department, to the recruiters of its job, and to the requester and department head. The last two see neither contact details nor CTC.
- An interviewer sees the interview page only: resume, experience, notes. Not the application, contact details, CTC or, before giving their own feedback, the feedback of others.
- An employee who refers somebody sees only "In review", "Selected" or "Not selected".

## Candidates and applications

A `candidate` is one person for the group. What a company knows about them is in `candidate_profile`, and every query joins it for the selected company. A match in another company says only that the person exists.

`ApplicationStarter` is the only place where an application begins, for registration, import and referrals alike. `ApplicationFlowService.MoveAsync` is the only place where a stage changes: it checks the conditions and writes the history, audit entry and notifications in one transaction. `ApplicationRules` says which action is possible at which stage; buttons, board and server use the same rules.

## Approvals

`ApprovalEngine` knows steps, conditions and decisions, and nothing about requisitions. A kind of request takes part by implementing `IApprovalDocument`: it supplies the facts for the conditions and says what happens on approval, rejection and return. Requisitions, amendments, salary proposals, approvals of a hire and letters do so.

- Publishing a change creates a new version. A trigger refuses edits to a published one, and a request keeps the version it started with.
- Steps with the same order run in parallel; one rejection ends the request.
- Submitting stops with a clear message if an approver is missing, inactive or has no login.
- The document row is locked first and the request second, everywhere, so two decisions cannot cross.

## Vacancies

Each approved vacancy is a row: Open, Reserved (offer accepted), Filled (joined) or Closed. Counts are counted, never stored, so they cannot disagree. `VacancyService` locks the requisition before every change; hiring beyond the approved number is impossible. Accepting an LOI reserves one, declining gives it back, and confirming the joining fills it.

## After selection

Documents, salary, hire, letters and verification each have their own record and status. The application stays Selected, and the stage on the board is worked out from them.

- **Letters**: `OfferService` checks the approved salary, the approved hire and the approval of the letter again when it is released, not only when it is prepared. The text of a version and its PDF are stored, so what was released can always be shown.
- **Upload link**: 256 random bits. Only the hash is stored, so the database does not contain a usable link. The page shares a rate limit per address, passes its address to no other site, and shows names of documents, never files. The key is kept out of the logs.
- **Confidential documents**: identity, salary and bank documents need `documents.confidential`. Whoever collects them cannot open them without it. Verification staff reach only identity, education and employment documents.
- **Salary**: visible with `compensation.view` in that company and department, to the approvers of the proposal, and nobody else. The hiring manager and department head do not see it. Audit entries and notifications say that a salary changed, not the amount.

## Joining

Accepting an offer letter creates a `joining` with a copy of the checklist, in the same transaction. `JoiningService.ConfirmAsync` locks the application, checks the documents, then fills the vacancy, closes the requisition and job if it was the last one, and writes history, audit entry and notifications together. The lock, a unique index and a trigger make a second confirmation impossible. A no-show releases the vacancy the same way.

The employee record is created from the joining by a person, who adds the employee code. The handover to HRMS is a file and a mark; RMS never calls HRMS. A later connection would replace `Pages/Joining/Handover` and use the same list.

## Reports

A report in `ReportDefinitions` is a title, columns, one query and an optional chart. `ReportService` adds the companies and departments of the reader, runs it, works out ratios and totals, and writes Excel. Page and file therefore always agree. To add a report, add one entry; the tests run every entry.

- `reports.view` opens reports. Reports with amounts need `compensation.view` or `costs.view` as well, in the same departments.
- "All my companies" takes each company in which the reader holds these rights, with the department limits of each.
- Ratios are divided after adding up, never averaged.
- `charts.js` draws what the page puts into `data-chart`. It knows nothing about recruitment.

## Reminders

`ReminderWorker` runs inside the website every `Reminders:CheckEveryMinutes`. It reminds approvers, tells the escalation role about a delay, asks interviewers for missing feedback once a day, reminds HR and the recruiter before a joining and when its day has passed without a result, asks for a review of requisitions left unfilled, and ends letters whose last day has passed. An advisory lock in PostgreSQL stops two servers from sending twice. A missed run is caught up by the next one.

## Files

Job descriptions and resumes (PDF or DOCX, 5 MB at most) are stored under `Storage:FilesPath`, outside the web folder, under generated names. The content is checked, not only the extension, and Word files with macros are refused. A file is served only by the page of its record, as a download, after the access check. A PDF resume may also be shown inside our own page; only that response allows framing, and only by RMS itself.

## Audit and logs

`audit_log` records who changed what, from which address, with old and new values. It is written in the same transaction as the change, and a trigger refuses updates and deletes. Sign-ins, failures and access changes are included.

Serilog writes daily files and keeps 30. Request bodies are never logged. The reference on the error page is the request id in the log.

## Errors

| Situation | User sees |
|---|---|
| Rule broken, duplicate, record in use | The form again, with the message at the field |
| Someone else saved first | A message asking to reload |
| No permission / not found | A 403 or 404 page inside the normal layout |
| Unexpected fault | An error page with a reference, no technical detail |

## Notifications

`NotificationService.SendAsync` stores a message for chosen users inside the caller's transaction. The bell checks for new ones once a minute. Delivery is in-app only until corporate email is confirmed.

## Dependencies

| Package | Why | Licence |
|---|---|---|
| Dapper 2.1.86 | Data access, as in HRMS | Apache-2.0 |
| Npgsql 10.0.3 | PostgreSQL driver | PostgreSQL |
| ClosedXML 0.105.1 | Excel template and import | MIT |
| PdfPig 0.1.16 | Text of PDF resumes, for search | Apache-2.0 |
| PDFsharp-MigraDoc 6.2.4 | LOI and offer letters as PDF | MIT |
| System.Security.Cryptography.Pkcs 10.0.15 | Not used directly. PDFsharp asks for an older version with known vulnerabilities; this pins a corrected one | MIT |
| Serilog.AspNetCore 10.0.0 | File logging with rotation | Apache-2.0 |
| Bootstrap 5.3.3 | Grid, menus, dialogs | MIT |
| Lucide 0.577.0 | Icons | ISC |
| Apache ECharts 6.1.0 | Charts of the reports, build with common charts | Apache-2.0 |
| xUnit, Microsoft test packages | Tests only | Apache-2.0, MIT |
