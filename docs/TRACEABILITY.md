# Requirement traceability

Where each requirement of the project brief is met, and which test covers it. Numbers are those of the brief. "Screen" means checked by hand only. The items of each phase are listed in [DEVELOPMENT_PROGRESS.md](DEVELOPMENT_PROGRESS.md).

| Brief | Requirement | Where | Tests | State |
|---|---|---|---|---|
| 3 | Structure of HRMS, HRMS unchanged, independent RMS | Internal analysis | – | Met |
| 4.1 | Several companies, switching, isolation | `CurrentUser`, `PageGuardFilter`, composite keys | `AccessTests` | Met |
| 4.1 | Consolidated group MIS | Reports, "All my companies" | `ReportTests` | Met |
| 4.2 | Organization and employee masters, hierarchy | `OrganizationMaster`, `EmployeeMaster` | `OrganizationTests` | Met |
| 4.3 | Users, roles, permissions, department and assignment limits | `UserMaster`, `RoleMaster`, `Shared/Security` | `AccessTests`, `LoginTests` | Met |
| 4.4 | Requisitions, amendments, partial closure, reopening | `Requisitions` | `RequisitionTests` | Met |
| 4.5 | Approval matrix, engine, reminders, versions | `Approvals` | `ApprovalTests`, `WorkflowTests`, `ReminderTests` | Met |
| 4.6 | Jobs, recruiters, sources, vacancies without overhiring | `Jobs`, `VacancyService` | `JobTests`, `RequisitionTests` | Met |
| 5.1 | ATS dashboard | `Pages/Recruitment`, dashboard | `ApplicationTests` | Met |
| 5.2 | Candidates, applications, duplicates | `Candidates` | `CandidateTests` | Met |
| 5.3 | Resumes, versions, preview, text, search | `Candidates` | `CandidateTests` | Met. Scanned resumes have no text |
| 5.4 | Sources, referrals, Excel import | `CandidateImportService`, `Referrals` | `CandidateTests` | Met. Portals are recorded, not connected |
| 5.5 | Board and list, valid moves only | `ApplicationFlowService` | `ApplicationTests` | Met |
| 5.6 | Search and filters, paging, sorting | Lists of candidates and applications | `CandidateTests`, `ApplicationTests` | Met |
| 5.7 | Resume and HR screening | `Applications` | `ApplicationTests` | Met |
| 5.8 | Interviews, panels, availability, calendar | `Interviews` | `InterviewTests` | Met. Invitations are sent by hand; Outlook open (P-13) |
| 5.9 | Scorecards, mandatory feedback | `Interviews` | `InterviewTests` | Met |
| 5.10 | Comparison, recommendation, confirmation, backup | `Applications` | `ApplicationTests` | Met |
| 5.11 | Activity timeline | `candidate_event`, `_Timeline` | `CandidateTests`, `ApplicationTests` | Met |
| 6 | Candidate documents and upload link | `CandidateDocuments`, `Pages/Upload` | `DocumentTests` | Met |
| 6 | Salary, breakdown, buyout, approval by company, grade, CTC | `Compensation` | `OfferTests`, `SalaryMatrixTests` | Met. Percentages need payroll (P-46) |
| 6 | Management approval of the hire | `HiringApprovalService` | `OfferTests` | Met |
| 6 | LOI and offer: templates, PDF, versions, authorization | `Offers` | `OfferTests`, `OfferRuleTests` | Met. Texts need legal (P-43) |
| 6 | Background verification | `Verification` | `DocumentTests` | Met |
| 7 | Joining dates, checklist, documents, deferral, no-show, notes | `Joining` | `JoiningTests` | Met |
| 7 | Joining updates the vacancy once, in one transaction | `JoiningService`, `VacancyService` | `JoiningTests` (two people at once) | Met |
| 7 | Employee record and HRMS readiness | `Employees/Edit`, `Joining/Handover` | `JoiningTests` | Met as an Excel file. No connection (P-12) |
| 8 | Own design system, navigation, components | [UI_DESIGN_SYSTEM.md](UI_DESIGN_SYSTEM.md) | Structure in `AccessTests`; screen | Met. Breadcrumbs are a link back |
| 8 | Desktop, laptop, phone | All pages | Screen, emulated sizes | Met. Real phones, Safari, Firefox not tried |
| 9 | Constraints, transactions, migrations, audit fields, separate lifecycles | [DATABASE_DESIGN.md](DATABASE_DESIGN.md) | `OrganizationTests` and all others | Met |
| 10 | Security list of the brief | [ARCHITECTURE.md](ARCHITECTURE.md) | `LoginTests`, `AccessTests` | Met. Reviewed internally |
| 10 | Retention and deletion readiness | Consent, notice versions | `CandidateTests` | **Partly.** Deletion waits for legal (P-26) |
| 11 | Dashboards, funnel, turnaround, ageing, grades, sources, recruiters, ratios, backouts, CTC, cost, Excel | `Reports` | `ReportTests` | Met |
| 11 | Performance, indexes | [TESTING.md](TESTING.md), script 12 | Measured once by hand | Met |
| 11 | IIS, background service, backup | [DEPLOYMENT.md](DEPLOYMENT.md) | IIS Express; backup and restore tried | **Partly.** Not tried on a Windows Server |
| 11 | UAT, user documents | [UAT.md](UAT.md), [USER_GUIDE.md](USER_GUIDE.md) | – | Written. UAT has not taken place |

Differences between the brief and the flow document are at the end of [REQUIREMENTS.md](REQUIREMENTS.md).
