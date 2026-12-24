# Project overview

RMS runs recruitment for Rosmerta Group from the request to hire someone until that person joins, and reports on how well it went. It includes its own applicant tracking system and does not depend on an outside one.

## Who uses it

| Role | Main work |
|---|---|
| Super Administrator | Companies, users, roles |
| HR Head, HR Manager | Recruitment operations, employees, offers, joining |
| Recruiter | Jobs, candidates, screening, interview scheduling |
| Hiring Manager | Requisitions, candidate review, selection |
| Reporting Manager, Department Head, Management | Approvals |
| Interviewer | Interviews and feedback |
| Document Verification, Background Verification Executive | Candidate documents and checks |

Roles are data. Administrators can change what each one may do and add new ones. A user can hold different roles in different companies.

## The process

Requisition → approval → job → candidates → resume screening → HR screening → interviews → selection → documents → salary approval → management approval → offer → pre-joining and background check → joining → closure and reports.

## Phases

| Phase | Result | State |
|---|---|---|
| 1 | Foundation, access, masters, design system | Built |
| 2 | Approval engine, requisitions, jobs | Built |
| 3 | Applicant tracking system | Built |
| 4 | Documents, compensation, offers, BGV | Built |
| 5 | Joining, reports, production readiness | Built, ready for UAT, awaiting approval |

## Boundaries

RMS has its own solution, database, sign-in, configuration, repository and deployment. In the first release employees are maintained by hand, joining is confirmed by HR, there is no public career portal, and RMS is not connected to HRMS, Microsoft 365 or job portals. New joiners can be handed to HRMS as an Excel file.
