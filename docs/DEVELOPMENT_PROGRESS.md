# Development progress

Last updated 23 December 2026.

| Phase | State |
|---|---|
| 1. Foundation and masters | Built and tested in development |
| 2. Approvals, requisitions, jobs | Built and tested in development |
| 3. Applicant tracking | Built and tested in development |
| 4. Documents, compensation, offers, BGV | Built and tested in development |
| 5. Joining, reports, readiness | **Built and tested in development. Ready for UAT, awaiting approval** |

## Phase 1 checklist

| No. | Item | State | Where |
|---|---|---|---|
| 1 | .NET 10 Razor Pages project | Done | `RMS` |
| 2 | PostgreSQL and data access | Done | `RMS.Dapper` |
| 3 | HRMS-aligned structure | Done | Internal analysis, not published |
| 4 | Environment configuration | Done | `appsettings*.json`, environment variables |
| 5 | Dependency injection | Done | `Extensions/ServiceExtensions.cs` |
| 6 | Exception handling | Done | `ExceptionHandling`, `Pages/Error` |
| 7 | Logging and audit | Done | Serilog, `Audit` |
| 8 | Sign-in | Done | `Login`, `Pages/Account` |
| 9 | Users | Done | `UserMaster`, `Administration/Users` |
| 10 | Roles | Done | `RoleMaster`, `Administration/Roles` |
| 11 | Permissions | Done | `Shared/Security`, role matrix |
| 12 | Multi-company authorization | Done | Services, `PageGuardFilter`, composite keys |
| 13 | Company | Done | `Masters/Companies` |
| 14–20 | Business unit, cost centre, department, designation, grade, location, employment type | Done | `Masters/Organization` |
| 21 | Employee | Done | `Pages/Employees` |
| 22 | Reporting hierarchy | Done | `Employees/Hierarchy` |
| 23 | Layout and navigation | Done | `Shared/_Layout`, `NavigationMenu` |
| 24 | Design system | Done | [UI_DESIGN_SYSTEM.md](UI_DESIGN_SYSTEM.md) |
| 25 | Reusable components | Done for the screens so far | Board, calendar and preview come with their screens |
| 26 | Notification infrastructure | Done, in-app only | Email waits for P-14 |
| 27 | Test foundation | Done | [TESTING.md](TESTING.md) |

## Phase 2 checklist

| No. | Item | State | Where |
|---|---|---|---|
| 1 | Reusable approval engine | Done | `Approvals/ApprovalEngine` |
| 2 | Workflow definitions | Done | `WorkflowService`, `Approvals/Workflows` |
| 3 | Conditional routing | Done | `ApprovalRules` |
| 4 | Sequential and parallel approvals | Done | Same order number = parallel |
| 5 | Approval inbox | Done | `Pages/Approvals` |
| 6 | History and timelines | Done | `_ApprovalTimeline`, `_History` |
| 7–8 | Requisition creation, draft, submission | Done | `Requisitions/Edit` |
| 9–10 | New and replacement hiring, routing by last working date | Done | [APPROVAL_MATRIX.md](APPROVAL_MATRIX.md) |
| 11 | Requisitions created by HR | Done | Creator and requester are kept apart |
| 12 | Amendments | Done | `RequisitionAmendmentService` |
| 13 | Budget tracking | Done | `Requisitions/Budget` |
| 14 | Job description master | Done | `Masters/job-descriptions` |
| 15–16 | Job creation, recruiters | Done | `Pages/Jobs` |
| 17 | Job statuses | Done | [WORKFLOW_TRANSITIONS.md](WORKFLOW_TRANSITIONS.md) |
| 18 | Vacancy management | Done | `VacancyService`. Reserving happens when an LOI is accepted, filling when a joining is confirmed |
| 19–20 | Partial closure, reopening | Done | `Requisitions/Details` |
| 21 | Reminders and escalation | Done, in-app only | `ReminderService` |
| 22 | Automated rule tests | Done | [TESTING.md](TESTING.md) |

## Phase 3 checklist

| No. | Item | State | Where |
|---|---|---|---|
| 1 | ATS dashboard | Done | `Pages/Recruitment`. Offers and joiners included since Phase 5 |
| 2, 4 | Candidate master and registration | Done | `CandidateService`, `Pages/Candidates` |
| 3 | Applications | Done | `ApplicationService`, `ApplicationStarter` |
| 5–6 | Resumes and preview | Done | PDF is shown in the page; for Word files the text is shown |
| 7 | Skills | Done | `Masters/skills`, filled while recruiters type |
| 8 | Duplicate detection | Done | `CandidateDuplicateService` |
| 9 | Consent and privacy notice versions | Done, the text is a draft | Legal must approve it (P-26) |
| 10 | Sources | Done | Master from Phase 2, now used for candidates and applications |
| 11 | Employee referrals | Done | `Pages/Referrals` |
| 12 | Bulk import | Done | `CandidateImportService` |
| 13 | Search | Done | Filters on the candidate and application lists |
| 14–15 | Board and table | Done | `Applications/Board`, `Applications/Index` |
| 16–17 | Workspace and timeline | Done | `Applications/Details`, `Candidates/Details` |
| 18–20 | Screening, rejection and withdrawal reasons | Done | `ApplicationFlowService`, `Masters/closing-reasons` |
| 21–22 | Interview templates, interviewers | Done | `Interviews/Setup` |
| 23–25 | Scheduling, calendar, rescheduling, no-show | Done | `InterviewService`. Calendar files (.ics) can be downloaded; nothing is sent to Outlook (P-13) |
| 26–27 | Scorecards, mandatory feedback | Done | `Interviews/Feedback` |
| 28 | Comparison | Done | `Applications/Compare` |
| 29–31 | Final selection, backup, selection approval | Done | The hiring manager recommends, HR confirms (P-36) |
| 32 | Notifications | Done, in-app only | Email waits for P-14 |
| 33 | Automated tests | Done | [TESTING.md](TESTING.md) |

## Phase 4 checklist

| No. | Item | State | Where |
|---|---|---|---|
| 1 | Document type master | Done | `Masters/document-types` |
| 2, 7 | Secure storage, confidential documents | Done | Outside the web folder; every opening is checked, and recorded for confidential ones |
| 3–4 | Uploads by recruiters and by the candidate | Done | `CandidateDocuments/DocumentService`, `Pages/Upload` |
| 5–6 | Verification and resubmission | Done | `Pages/Documents` |
| 8–9 | Salary proposals, CTC breakdown | Done, the percentages are a suggestion | `Compensation/SalaryService`, `Masters/salary-components` (P-46) |
| 10–11 | Negotiation, revisions | Done | `Pages/Compensation` |
| 12 | Approval matrix by company, grade and CTC | Done | `Approvals/Workflows`, "Salary" |
| 13 | Notice period buyout | Done | Part of the salary proposal (P-47) |
| 14 | Management approval of the hire | Done | `HiringApprovalService` |
| 15 | Letter templates | Done, the wording is a draft | `Pages/Offers/Templates` (P-43) |
| 16–17 | PDF letters, uploaded letters | Done | `LetterPdf`, `Pages/Offers/Details` |
| 18–23 | Authorization, release, answers, negotiation, versions, expiry, withdrawal | Done | `Offers/OfferService` |
| 24–25 | Reference checks, background verification | Done | `Verification/VerificationService` |
| 26 | Pre-joining documents | Done | Requested when the LOI is accepted |
| 27 | Notifications and tests | Done, in-app only | [TESTING.md](TESTING.md) |

## Phase 5 checklist

| No. | Item | State | Where |
|---|---|---|---|
| 1–2 | Joining management, joining documents | Done | `Joining/JoiningService`, `Pages/Joining` |
| 3–5 | Confirmation, deferral, no-show | Done | `Joining/Details` |
| 6–7 | Vacancy updates, requisition closure | Done | `VacancyService`, in the transaction of the joining |
| 8 | HRMS readiness | Done as a file | `Joining/Handover`, `Employees/Edit`. No connection (P-12) |
| 9 | Dashboards by role | Done | Home page "To do in recruitment", `Pages/Recruitment`, `Pages/Reports` |
| 10–20 | Funnel, turnaround, ageing, grades, sources, recruiters, ratios, backouts, CTC, costs | Done | `Reports/ReportDefinitions`, 16 reports, for one company or all of the reader |
| 21 | Excel export | Done | Every report, and the handover |
| 22–23 | Performance, indexes | Done | Script 12, [TESTING.md](TESTING.md) |
| 24 | Security review | Done, internal | Internal report, not published |
| 25 | End-to-end test | Done | `JoiningTests`, and by hand in the running site |
| 26 | Responsive review | Done, emulated sizes | [TESTING.md](TESTING.md) |
| 27 | Traceability | Done | [TRACEABILITY.md](TRACEABILITY.md) |
| 28 | IIS configuration | Done, **not tried on a Windows Server** | `web.config`, `tools/publish.ps1`, [DEPLOYMENT.md](DEPLOYMENT.md) |
| 29 | Background service | Not needed | Reminders run in the website (D-43) |
| 30 | Backup and restore | Done and tried | `tools/backup.ps1`, `tools/restore.ps1` |
| 31–32 | UAT, technical and user documents | Done | [UAT.md](UAT.md), [USER_GUIDE.md](USER_GUIDE.md) |

## Known limits

- Candidates have no login and no career page. The only page they can open is the upload page, with a link. Recruiters send interview invitations; RMS prepares the text to copy.
- Scanned resumes hold no text, so they cannot be found by words in the resume. RMS says so beside the file.
- Consent is recorded by the recruiter. Candidates cannot confirm it online.
- Nothing about a candidate is deleted or anonymized until retention periods are decided (P-26).
- RMS does not send letters or upload links. HR sends them and records the answer. There is no electronic signature.
- The breakdown of a CTC follows the percentages in the master. Tax, statutory ceilings and take-home pay are not calculated.
- An upload link that was copied to somebody else works for them too, until it ends. It shows document names and the candidate's name, never the uploaded files.
- A joining confirmed by mistake cannot be undone on the screen (P-57).
- Cost reports are only as complete as the costs HR enters.
- Turnaround counts calendar days, with weekends and holidays.
- Channels are recorded on a job. Nothing is posted to Naukri, LinkedIn or a website.
- No substitute approver for a planned absence. An administrator moves the waiting step by hand.
- No email, so no self-service password reset.
- Employees are entered one at a time. There is no import.
- Real master data is not loaded: RAL and RDSL have placeholder names, and grades exist only in the demo data.
- The UAT database `RMSTest` is ready. UAT itself has not started.
- Tried under IIS Express, not on a Windows Server. Not tried on Safari or Firefox, or with many users at the same moment.
- HRMS and RMS employee records are separate and can drift until integration is decided.
