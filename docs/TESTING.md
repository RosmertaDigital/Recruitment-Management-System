# Testing

## Automated

```powershell
.\tools\dev-database.ps1 start
dotnet test RMS.sln
```

The tests start the real application and use a real PostgreSQL. Each test class creates its own database from the production migrations and drops it afterwards. The site under test has only the rights of `tools\database-rights.sql`, like the real one. The whole run takes several minutes; four parts at the same time, chosen with `--filter`, are faster. They use the local server of `tools\dev-database.ps1`, never the settings of the website, which may point to the shared UAT server. To use another server, set `RMS_TEST_CONNECTION` to an account that may create databases and roles.

| Class | Covers |
|---|---|
| `LoginTests` | Every page needs sign-in, lockout (including parallel guesses), temporary passwords, session expiry and sign-out, anti-forgery, return addresses, rate limit, headers, HTTPS |
| `AccessTests` | Page access by role, company isolation, department limits, granting access, administrator protection, page structure |
| `OrganizationTests` | All masters, duplicates, shared records, cross-company links, reporting loops, script and SQL injection, audit protection, migrations, notifications |
| `ApprovalTests` | The approval matrix with real requisitions: order, day 30 and 31, one person in two steps, requester as approver, reject, send back, change of approver, double decisions, missing approvers |
| `WorkflowTests` | Versions, parallel steps, conditions, who may publish, published versions cannot change |
| `ReminderTests` | Reminder, escalation, unfilled review, two servers at once |
| `RequisitionTests` | Drafts, numbers under concurrent use, HR on behalf, isolation, hidden budgets, closure, overhiring, amendments, budget totals, uploads, the whole path through the pages |
| `JobTests` | Creation, opening rules, one live job, salary limit, statuses, recruiter access, internal openings |
| `CandidateTests` | Registration, contact numbers, duplicates within and across companies, merging, two people registering one person at once, CTC hiding, resumes, search, consent, notice versions, import, referrals |
| `ApplicationTests` | Every board move, the whole way to selection, screening outcomes, consent, open job, reapplying, recruiter and company isolation, recommendation and confirmation, vacancy limit, backup, comparison, lists, overview |
| `InterviewTests` | Scheduling, conflicts, double booking at once, rescheduling, no-show, mandatory and hidden feedback, what a panel sees, override, reminders, templates, interviewers |
| `OfferTests` | Salary, approval of the hire, LOI, offer: order, revisions, what needs approval again, release without authorization, versions, answers, expiry, withdrawal, vacancy reservation, two answers at once, isolation, hidden amounts |
| `SalaryMatrixTests` | Approvers by company, grade and CTC, including the exact limit |
| `DocumentTests` | Requests, uploads, links (expired, ended, replaced, guessed), verification, resubmission, confidential documents, background verification, references, exceptions, who sees what |
| `OfferRuleTests` | CTC breakdown, amounts in words, letter fields, PDF |
| `JoiningTests`, `JoiningAccessTests`, `JoiningReminderTests` | Checklist, dates, missing documents and override, filling and closing, two confirmations at once, no-show and second offer, isolation, employee record, reminders |
| `ReportTests` | Every figure for one known hire, periods, ageing, companies and departments of the reader, group reports, amounts, every report as page and Excel file, costs |
| Unit tests | Access rules, passwords, text, paging, routing, workflow checks, statuses, file content |

Last full run, 23 December 2026: **482 passed, 0 failed.**

Three important tests were checked by breaking the code on purpose in a copy: removing the company filter, removing the "only give what you hold" rule, and counting background checks as activity. Each made its test fail as it should.

The same was done for Phase 2 with the 30-day limit, the check that only the approver can decide, the hidden budget and the vacancy lock. The first two were caught at once. The other two were not, so their tests were strengthened until they were. That also uncovered a real fault: the edit form showed the budget to someone who may manage requisitions but not see budgets.

For Phase 3, six rules were removed in a copy: consent before interviews, company isolation of a candidate, hidden feedback, and the locks for registering, booking and selecting. Four were caught at once. The tests for booking and selecting at the same moment depended on luck; they now hold both requests at the point of saving, and fail as they should.

## Also verified for Phase 1

- Migrations applied to the development database; a second run changes nothing.
- A Release build, with a database account that cannot change tables or audit entries: administrator created, signed in, password changed, department saved.
- Screens inspected in a browser at 1440×900, 1280×720 and 375×812. The pages measured at phone width had no sideways scrolling.
- Contrast of the main text and status colours is at least 4.8:1.

## Also verified for Phase 2

- Migrations applied to the development database, after a backup.
- The two database accounts described in [DEPLOYMENT.md](DEPLOYMENT.md), with the new tables: the web account can add records, but cannot create tables or change a published workflow.
- Requisitions in every state created through the running site with six different logins.
- The new screens inspected at 1440, 1024 and 375 pixels wide. None scrolls sideways on a phone. Faults found this way and corrected include a lost requester name after a failed submission, a cut-off status column, and amendments that showed their changes only at the bottom of the page.

## Also verified for Phase 3

- Scripts 05, 06 and 07 applied to the development database, after a backup.
- 16 fictional candidates entered and moved through most stages in the running site as recruiter, interviewers, hiring manager and HR head. Interview times were moved into the past in the database, because feedback cannot be given before an interview starts.
- The new screens inspected at 1440, 1280 and 375 pixels wide, including the board, resume preview, calendar, import check and duplicate decision.
- Faults found this way and by the tests, and corrected: three masters without a page, an "available by" filter that ignored the notice period, a menu entry leading to a refusal, a privacy notice that could be changed after publishing, buttons and filters that left the screen on a phone.

## Also verified for Phase 4

- Scripts 08 and 09 applied to the development database, after a backup.
- One fictional candidate taken from selection to an accepted offer in the running site, as HR Manager, HR Head, Management and candidate: documents uploaded through the link, salary with buyout, approval of the hire, LOI in two versions, offer letter, verification with a discrepancy.
- Both letters opened as PDF and read. The new screens inspected at 1440, 1280 and 375 pixels wide, without sideways scrolling.
- The key of the upload link was searched for in the log files and not found.
- Faults found this way and by the tests, and corrected: "Submit salary" did nothing after "Calculate", a damaged request to the upload page gave an error page, the line under the logo touched the text of a letter, a status without colour, a file name cut off on a phone.

The rules of Phases 4 and 5 were **not** checked by breaking the code on purpose, as was done for the earlier phases.

## Also verified for Phase 5

- Scripts 10, 11 and 12 applied to the development database, after a backup.
- The candidate of Phase 4 taken to the end in the running site as HR Head: date moved, checklist item done, confirmation refused without a reason for the missing documents, confirmed with one, employee record created, handover list. The no-show was recorded in a copy of the same database: application withdrawn, position open again, reason in the backout report.
- 15 addresses of joining, reports, costs and masters opened as six different people. Each got the page or a refusal as the role demands.
- The new screens inspected at 1440, 1280 and 375 pixels wide, without sideways scrolling.
- **Load**: a temporary database with 60,000 candidates, 90,000 applications, 4,000 requisitions and 400,000 audit entries, one user at a time on a development machine. At first some lists took up to 29 seconds or did not answer. After changes to the application lists and four indexes, 81 pages had a median of 0.09 seconds, and the slowest normal page took 1.0. Reports over five years took up to 2.6 seconds.
- **Published build** under IIS Express: in-process, Production settings, restricted database account. `/health` answers, HTTP redirects to HTTPS, `web.config` is not served, no server names in the headers.
- **Backup and restore**: numbers of applications, history and audit entries, triggers, indexes, constraints and files were equal. A second restore into the same database was refused.
- Security review, reported internally.
- **UAT database** `RMSTest` on PostgreSQL 16, 24 December 2026: all 12 scripts applied by `--migrate`, demo data copied with equal counts in every table, every foreign key checked again. 330 pages opened as HR Head, Recruiter and Administrator without an error (median 0.25 seconds over the internet), a cost saved, a report exported, resumes opened. The automated tests run on PostgreSQL 18.
- **UAT package**, 24 December 2026: the zip was unpacked and run under IIS Express with its own settings. Health, redirect to HTTPS, sign-in, 16 pages, 13 resumes, the key file, the log and the hidden settings file were checked. Not tried on a Windows Server.
- Faults found this way and by the tests, and corrected: merging candidates failed with the rights of the real website account; reports for several companies were missing; two masters without a page; a scrollbar in short tables; steps of less than a day shown as 0; a button wider than its panel.

## Not tested

- Letters on a Windows Server, where other fonts may be installed.
- Dragging with a real mouse or finger. Drag events were simulated; on a phone the card is opened and the button used.
- Resumes from real life. The files used were made for the tests.
- IIS on a Windows Server, and signing in over HTTPS through IIS.
- Safari, Firefox and real phones. Phone size was emulated.
- Screen readers. Labels, headings and keyboard use were checked, a full audit was not done.
- Many users at the same moment. The load test had much data and one user.
- An independent penetration test.
- The reminder timer over real days. The rules behind it were tested with shifted dates.

## Manual test of Phase 1

Start with demo data and sign in as the administrator. Use a private window for the second user.

| No. | Do this | Expect |
|---|---|---|
| 1 | Sign in with a wrong password | One message that does not say which part was wrong |
| 2 | Open **Departments**, add one, then add it again with the same code | Saved; the second attempt is refused at the Code field |
| 3 | Edit a department and choose a head by typing part of a name | The picker finds employees; the list shows the head |
| 4 | Add an employee with a reporting manager, then open **Reporting hierarchy** | The person appears under the manager |
| 5 | Edit that manager and set the new employee as their manager | Refused, because it would form a loop |
| 6 | Enter a last working date before the joining date | The page returns to that field with a message |
| 7 | Switch company in the top bar | Lists, dashboard and menu change |
| 8 | Open an employee form, switch company in another tab, then save the first | Refused, nothing saved |
| 9 | Open one record in two tabs, save both | The second is told that the record changed |
| 10 | **Users**: add a user with the Recruiter role in RTL | A temporary password is shown once |
| 11 | Sign in as that user | Must set a new password; the menu shows only some masters |
| 12 | As that user, open `/Administration/Users` directly | "You don't have access" |
| 13 | As administrator, deactivate that user | Their next click returns them to sign-in |
| 14 | Give a user a role limited to one department | They see only that department's employees |
| 15 | **Roles**: remove a permission from a role | It disappears for its users at their next click |
| 16 | **Audit trail**: open an entry's changes | Old and new values, person and time |
| 17 | Enter five wrong passwords for one user | Locked for 15 minutes; a reset unlocks it |
| 18 | Narrow the window to phone width | Tables become cards, the menu slides in |

## Manual test of Phase 2

Needs these people, each with a login linked to their employee record: a requester (Hiring Manager), their reporting manager, the head of the department, someone with the Management role, an HR Manager and a Recruiter. Use private windows to stay signed in as several of them.

| No. | Do this | Expect |
|---|---|---|
| 1 | Requester: **Raise requisition**, fill in only department and designation, **Save draft** | Saved without a number; the page lists what is missing |
| 2 | Submit it as it is | Refused, with a message at every missing field |
| 3 | Complete it as a new position with 3 vacancies and submit | A number is given; the reporting manager is next |
| 4 | Reporting manager: open the bell, then **My approvals**, and send it back without a comment | A comment is required |
| 5 | Send it back with a comment; requester: edit and resubmit | It starts again at the reporting manager, and the first round is still shown |
| 6 | Approve as reporting manager, department head and management | Approved; 3 open vacancies; requester and HR are notified |
| 7 | Raise a replacement with a last working date 30 days ago, and another with 31 | Two approvers, and three |
| 8 | Raise a second replacement for the same person | Refused |
| 9 | Reject a requisition | It ends; no job can be created |
| 10 | HR: **Create job** on the approved one, without a recruiter, then open it | Refused until it has a recruiter and a source |
| 11 | Add both and open the job | The recruiter is notified and sees only their own jobs |
| 12 | Mark it as an internal opening | Any user sees it under **Internal openings**, without the salary |
| 13 | HR: close 1 vacancy with a reason | Partially closed, 2 open |
| 14 | Close the other 2, then reopen 1 | The job closes by itself; it must be opened again by hand |
| 15 | Requester: **Amend**, more vacancies and a higher budget | The old values stay until the amendment is approved |
| 16 | HR: **Budget tracking** | Joined, offer accepted, open and closed add up to approved |
| 17 | Administrator: **Approvals in progress**, change an approver | The new person can decide; the old one is still named in the history |
| 18 | Administrator: **Approval workflows**, publish a change | New requisitions follow it, waiting ones do not |
| 19 | Switch to another company and open the address of the requisition | "Not found" |
| 20 | Attach a program renamed to `.pdf` as job description | Refused |

## Manual test of Phase 3

Needs an open job marked as an internal opening, with a recruiter; the requester and department head of its requisition; two interviewers with logins; an HR Manager or HR Head; and any other employee.

| No. | Do this | Expect |
|---|---|---|
| 1 | HR: **Interview set-up**, add the interviewers | They are listed with "Ready" |
| 2 | Recruiter: **Add candidate** with a PDF resume, consent and the job | The candidate opens, with a resume and an application |
| 3 | Add another person with the same mobile, written with +91 | RMS shows the existing person; a separate record needs a reason |
| 4 | HR: **Candidates**, **Possible duplicates**, keep one record | Applications and resumes are together on it |
| 5 | Preview the resume, then search for a word that is only in the resume | The PDF opens in the page; the candidate is found |
| 6 | **Import from Excel**: download the template, enter five rows, one without a name | One row is refused with its reason; nothing is saved before you confirm |
| 7 | **Pipeline board**: drag a new card to Selected | Refused, the card stays |
| 8 | Drag it to Resume screening, then complete both screenings | It moves only after each form is saved |
| 9 | Try the same with a candidate without consent | HR screening cannot be passed until consent is recorded |
| 10 | Schedule the technical round for two interviewers, then a second candidate at the same time | The second is refused and names the person who is busy |
| 11 | Change the time without a reason | A reason is required |
| 12 | Interviewer: open the interview | Resume and experience, but no email, mobile or CTC |
| 13 | Schedule an interview a few minutes ahead, wait, and submit feedback with one rating missing | Refused at that rating |
| 14 | Submit it completely, then open it again | It can be read, not changed |
| 15 | Second interviewer: open it before giving feedback | The first feedback is hidden |
| 16 | Recruiter: move to final selection with a mandatory round open | Refused. An HR Head can continue with a reason |
| 17 | Requester: recommend. HR: return it, then confirm the next recommendation | The candidate is selected only after HR confirms |
| 18 | Select more people than there are vacancies | Refused; the others can be kept as backup |
| 19 | Tick two candidates of one job and **Compare selected** | Experience, ratings and recommendations side by side |
| 20 | Reject somebody, then add them to another job | Refused for 6 months; HR can allow it with a reason |
| 21 | Employee: **Internal openings**, **Refer someone**, then **My referrals** | Only "In review" is shown |
| 22 | Switch company and open the address of the candidate and the application | "Not found" both times |

## Manual test of Phase 4

Needs a candidate who is Selected and has consent; an HR Manager, the HR Head, someone with the Management role, a Recruiter, a document verifier and a background verification executive, each with a login.

| No. | Do this | Expect |
|---|---|---|
| 1 | Recruiter: open the application, **After selection**, **Documents** | The usual documents are listed as requested |
| 2 | Create an upload link, copy it, reload the page | The link is not shown again; it can be ended or replaced |
| 3 | Open the link on a phone, without signing in, and upload a PAN card | "Received"; the file itself cannot be opened there |
| 4 | Upload a program renamed to `.pdf` | Refused |
| 5 | Recruiter: try to open the PAN card | Not possible. The document verifier can |
| 6 | Verifier: reject it without a comment, then with one | A comment is required; the candidate sees it on the upload page and can upload again |
| 7 | End the link and open it once more | "This link does not work" |
| 8 | HR Manager: propose a salary, **Calculate**, then submit it with a buyout | The breakdown adds up to the CTC; the HR Head is next |
| 9 | HR Head, then Management: approve | Approved after both. The recruiter and hiring manager see no amount |
| 10 | HR Manager: ask for management approval of the hire; Management opens it | CV, interview feedback, project, location, CTC and joining date are on one page |
| 11 | Before that approval, open the page for letters | No letter can be prepared |
| 12 | After it, prepare the LOI and open it | A PDF with the company logo and the right names and amounts |
| 13 | Look for a way to release the draft | None; it must be approved first |
| 14 | Send it for approval, approve it as HR Head, release it | Released, with a last day for the answer |
| 15 | Record "Negotiation" with a higher wish, then propose a higher salary | Salary and hire need approval again; then a second version of the LOI |
| 16 | Propose a lower salary instead | It counts at once; no approval is asked for |
| 17 | Record that the LOI is accepted | One vacancy is reserved; resignation and relieving letter are requested; the offer letter can be prepared |
| 18 | Upload your own PDF as the offer letter | It follows the same approval and release |
| 19 | Record "Declined" without and with a comment | A comment is required; the vacancy is free again |
| 20 | BGV executive: start the verification, record a finding for every check, one as a discrepancy, complete it | Result "Discrepancy"; the offer is not stopped |
| 21 | HR Manager, then HR Head: accept the exception | Only the HR Head can, with a reason |
| 22 | BGV executive: look for the salary or the bank statement | Neither is visible |
| 23 | Administrator: **Approval workflows**, Salary: limit Management to CTC above 12,00,000 in one company, publish | A new proposal below the limit ends with the HR Head |
| 24 | Switch company and open the addresses of the documents, salary, letters and verification | "Not found" each time |

## Manual test of Phase 5

Needs a candidate with an accepted offer letter, an HR Manager, the HR Head, someone with the Management role and a Recruiter. The whole process from the requisition on is in [UAT.md](UAT.md).

| No. | Do this | Expect |
|---|---|---|
| 1 | HR Manager: open **Joining** | The candidate is expected, with the date of the letter and the number of open documents |
| 2 | **Mark as confirmed**, then **Move date** because the company asks | The date must be confirmed again; the change is listed with its reason |
| 3 | Finish a checklist item and add a note | Both are in the history with name and time |
| 4 | **Interviews**, the week of the joining | The joining is on its day |
| 5 | Move the date to today and choose **Confirm joining** while documents are missing | Refused, with the list of documents |
| 6 | The same as HR Head without, then with a reason | Refused, then joined. The reason is shown on the page |
| 7 | Open the requisition | One more position filled. With the last one, requisition and job are closed |
| 8 | Look for a way to confirm again | None |
| 9 | With another candidate: **Did not join** | A reason is required; the application is withdrawn, the position open again |
| 10 | **Create employee record** | Name, position, manager and mobile number are filled in; code and work email are missing |
| 11 | **Handover to HRMS**, download, then **Entered in HRMS** | No salary, identity or bank data in the file; the person leaves the list |
| 12 | **Recruitment costs**: add one for a job and one for the company, then remove one | A reason is required; it stays under Removed costs |
| 13 | **Reports and MIS**: open every report, change period and department, export one | Page and file show the same figures; the audit trail records the export |
| 14 | A user with access to two companies: **All my companies** | Both companies are added up, departments carry the company code |
| 15 | The same with a user of one company | The choice is not offered |
| 16 | Recruiter: open `/Reports` and `/Reports/Costs` | "You don't have access" |
| 17 | Switch company and open the address of the joining | "Not found" |

To see a letter expire without waiting, prepare it with today as the last day; it ends at the first check after midnight.

To see a reminder without waiting two days, set `Reminders:CheckEveryMinutes` to 1 in the local settings and publish a workflow with a reminder of 1 day.
