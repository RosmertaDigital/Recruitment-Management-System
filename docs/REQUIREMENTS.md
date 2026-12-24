# Requirements

Sources: the project brief, and the document "Overall hiring process flow". Where they disagree, the brief is followed and the difference is listed at the end. Open questions are in [PENDING_REQUIREMENTS.md](PENDING_REQUIREMENTS.md).

## Across the application

- Several companies in one database. Users may work in more than one, with different roles, and switch between them. Data is separated on the server. Authorized management can see group reports.
- Own user accounts, configurable roles, granular permissions, and limits by company, department and assignment.
- Every approval and important change is recorded.
- Notifications and reminders for the events in the flow document.
- Confidential files outside the web folder. Compensation, identity, bank and BGV data only for authorized users.
- Usable by people who are not technical; approvers and interviewers can work on a phone.

## Phase 1: foundation and masters

Project setup, PostgreSQL access, HRMS-aligned structure, configuration, dependency injection, exception handling, logging and audit, sign-in, users, roles, permissions, multi-company authorization; masters for company, business unit, cost centre, department, designation, grade, location, employment type and employee; reporting hierarchy, layout and navigation, design system, reusable components, notification infrastructure, test foundation. State: [DEVELOPMENT_PROGRESS.md](DEVELOPMENT_PROGRESS.md).

## Phase 2: approvals, requisitions, jobs

- **Requisition**: company, business unit or cost centre, reporting manager, department, designation, vacancies, new or replacement (with previous employee and last working date), experience, qualification, skills, location, employment type, budgeted CTC, job description, justification. Draft and submit. HR may create one for a hiring manager; creator and requester are both kept. Amendments, partial closure, authorized reopening. Unique readable numbers that are safe under concurrent use.
- **Approval engine**: versioned definitions, conditions, sequential and parallel steps, approve, reject, send back, resubmit, comments, reminders, escalation, inbox and history. Reused for salary, hiring, buyout and offers. Rules: [APPROVAL_MATRIX.md](APPROVAL_MATRIX.md).
- **Job**: own number, only from an approved requisition; job description master, recruiters, channels, internal posting; Draft, Open, On Hold, Closed, Cancelled.
- **Vacancies**: approved, selected, accepted, joined and outstanding, with no overhiring.
- Review of requisitions that are approved but unfilled after a set number of days.

State: [DEVELOPMENT_PROGRESS.md](DEVELOPMENT_PROGRESS.md).

## Phase 3: applicant tracking

- **Candidate**: one record per person, with personal, employment, skill, CTC, notice and source details, referring employee, consent. **Application**: one per candidate and job, with its own status and history.
- Sources: company career page, Naukri, LinkedIn, referral, direct, walk-in, agency, internal. Bulk import from a validated Excel template.
- Resume upload (PDF, DOCX), versions, preview, text extraction where practical. No paid or AI service is required.
- Duplicate check on normalized email and mobile, with authorized resolution.
- Pipeline as board and as table; moves are checked on the server. Search with paging, sorting and filters.
- **Resume screening** (education, experience, skills, industry, CTC, notice, location, suitability): shortlist, reject, hold, need more information.
- **HR screening** (communication, career interest, reason for change, CTC, notice, location, availability): cleared, rejected, hold, not interested.
- **Rejection reasons** from the flow document, kept as a master: lack of relevant experience; insufficient technical or domain knowledge; skills not aligned with the job; communication below expectations; poor problem-solving or analytical skills; inadequate leadership or managerial skills; frequent job changes; salary beyond the approved budget; job-related cultural or team fit.
- **Interviews**: templates by company, position and grade; technical, HR and managerial rounds; panels, availability, online or offline, reschedule, cancel, no-show, calendar.
- **Scorecard**, 1 Poor to 5 Excellent: technical knowledge, communication, problem solving, relevant experience, role fit, overall, plus configurable criteria. Comments and a recommendation are required. A candidate does not move on until mandatory feedback is in, or an authorized override is recorded.
- Comparison, final selection (Selected, Rejected, Backup, Hold), selection approval, activity timeline.

State: [DEVELOPMENT_PROGRESS.md](DEVELOPMENT_PROGRESS.md).

## Phase 4: documents, compensation, offers, BGV

- Candidate documents by recruiter or through a secure, expiring, revocable link: photograph, PAN, Aadhaar, education certificates, previous employment letters, three months of salary slips and bank statement, cancelled cheque. Verification, rejection and resubmission.
- Salary proposal with breakdown, revisions and approval by company, grade and amount. Notice period buyout.
- Management approval of the hire, with CV, feedback, justification, project, location, CTC and joining date.
- Offer and LOI from company templates or uploaded; versions, authorization, release, acceptance, negotiation, expiry, withdrawal.
- Reference check and resignation proof. BGV has a separate status and restricted access.

State: [DEVELOPMENT_PROGRESS.md](DEVELOPMENT_PROGRESS.md).

## Phase 5: joining, reports, readiness

- Joining checklist, confirmation, deferral, no-show, offer withdrawal; vacancy update and closure in one transaction; readiness to pass data to HRMS.
- Reports: vacancies, candidates by stage, offers, joiners, pending vacancies, turnaround by stage, closure by grade band (E and M), source effectiveness, recruiter performance, offer acceptance and offer-to-joining ratios, backout reasons, offered CTC against budget, ageing, cost. Excel export.
- Reports for one company, or for all companies the reader may see.
- Performance and security review, UAT and deployment documents.

State: [DEVELOPMENT_PROGRESS.md](DEVELOPMENT_PROGRESS.md). Every requirement with its test: [TRACEABILITY.md](TRACEABILITY.md).

## Where the two sources differ

| Flow document | Brief | Followed |
|---|---|---|
| Candidates may enter through a company career page | No public career portal in the first release | Brief; kept as a source value |
| Resume as PDF or DOC | PDF and DOCX | Brief |
| System extracts resume information | Only where practical, manual entry always possible | Brief |
| Rejection reasons are a fixed list | Reasons are configurable | A master filled with the fixed list |
| Interview "cultural / role fit" | "Role suitability" | One criterion, configurable label |
| Joining creates an employee record and sends data to HRMS | Joining confirmed by hand; HRMS readiness only | Brief |
| Approval list shows two approvers, then describes three | Three for new positions | Three |
| Calendar invitations | Microsoft 365 is unconfirmed | Pending (P-13) |
