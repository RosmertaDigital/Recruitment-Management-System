# User acceptance test

For the people who decide whether RMS may be used. The detailed steps of each phase are the manual tests in [TESTING.md](TESTING.md); this document adds what to prepare, one run through the whole process, and the sign-off.

## Prepare

The database `RMSTest` is ready. It has all scripts and fictional demo data: three companies, 29 employees, requisitions in several states, 15 applications from new to joined, an offer and a cost. Its connection and logins are not in this repository; ask the maintainer.

1. Install RMS on a test server as in [DEPLOYMENT.md](DEPLOYMENT.md), connected to `RMSTest`. Copy the files folder of the maintainer too, or the resumes and documents of the demo data cannot be opened. **Use invented candidates only.**
2. The demo data is in RTL. For the other company, enter departments, department heads, designations, grades and employees with reporting managers.
3. The demo users cover requester, approvers, HR, HR Head and recruiter. Create the missing ones for the parts below and link the employee record. Do not test as Super Administrator, who sees everything.
4. HR: read the letter templates, salary components, document types, joining checklist and roles, and correct them.

| Part | Role | Tester |
|---|---|---|
| Requester | Hiring Manager | |
| Approver 1 | Reporting Manager | |
| Approver 2 | Department Head | |
| Approver 3 | Management | |
| HR | HR Manager | |
| HR Head | HR Head | |
| Recruiter | Recruiter | |
| Interviewers, two | Interviewer | |
| Verifier | Document Verification Executive | |
| BGV | Background Verification Executive | |
| Other company | HR Manager in the second company only | |

## One hire from start to end

Two vacancies, so that one is filled and one stays open.

| No. | Who | Does | Expected | OK |
|---|---|---|---|---|
| 1 | Requester | Raises a requisition for 2 new positions with a budget, submits it | A number; approver 1 is next | |
| 2 | Approvers 1, 2, 3 | Approve on a phone | Approved after all three; HR is notified | |
| 3 | HR | Creates the job, adds the recruiter and a source, opens it | The recruiter finds it under Job openings | |
| 4 | Recruiter | Adds candidates A, B and C with resume and consent | Three applications | |
| 5 | Recruiter | Screens all three, rejects C with a reason | A and B are in the interview stage | |
| 6 | Recruiter | Schedules the interviews of A and B at the same time with the same interviewer | The second is refused | |
| 7 | Interviewers | Give feedback after the interviews | Neither sees the other's feedback first | |
| 8 | Requester, HR | Recommends A and B; HR confirms | Both are selected | |
| 9 | Recruiter | Sends A and B an upload link | They upload on a phone without signing in | |
| 10 | Verifier | Verifies A's documents, rejects one of B | B can upload it again | |
| 11 | HR | Proposes both salaries; HR Head and Management approve | The recruiter sees no amount | |
| 12 | HR, Management | Approval of the hire | Letters can be prepared only now | |
| 13 | HR, HR Head | LOI: prepare, approve, release, record "Accepted" | A position is reserved for each | |
| 14 | HR, HR Head | Offer letter: the same | Both appear under Joining | |
| 15 | BGV | Records the checks of A | The result is shown and stops nothing | |
| 16 | HR | Moves A's joining date to today, then confirms the joining | Joined; 1 of 2 positions is filled | |
| 17 | HR, HR Head | Tries to confirm B without all documents | HR is refused; the HR Head can, with a reason. Do not save it | |
| 18 | HR | Moves B's date to today and records that B did not come | B's application ends; the position is open again | |
| 19 | HR | Creates A's employee record, downloads the handover file, marks A as entered in HRMS | The file has no salary, identity or bank data | |
| 20 | HR | Closes the last position with a reason | Requisition and job are closed | |
| 21 | HR | Records an agency fee for the job | It appears under Cost per joiner | |
| 22 | Approver 3 | Opens Reports and compares the figures with the steps above | 2 approved, 1 joined, 1 closed; offer acceptance 100%, offer to joining 50% | |
| 23 | Other company | Searches for A, opens the addresses of steps 1 to 19 | "Not found" or no access everywhere | |
| 24 | Administrator | Opens the audit trail | Every step with person and time, no amounts | |

## Also test

- The special cases of your own department in the manual tests of [TESTING.md](TESTING.md).
- Printing and opening the letters on your own computers.
- Someone who has both roles, such as a department head who raises requisitions.
- What happens during leave: an administrator hands an approval to somebody else.

## Record a problem

| No. | Step | What happened, with the reference of the error page | Expected | Stops go-live? | State |
|---|---|---|---|---|---|
| | | | | | |

## Before go-live

UAT does not replace these decisions. Details in [PENDING_REQUIREMENTS.md](PENDING_REQUIREMENTS.md).

- [ ] Privacy notice, consent and retention approved by legal (P-26)
- [ ] LOI and offer letter approved by HR and legal (P-43)
- [ ] Salary components confirmed by payroll (P-46)
- [ ] Rights of each role confirmed (P-25, P-48)
- [ ] Open security questions decided (P-17, P-32)
- [ ] Legal names, grades and other real masters entered (P-15, P-24)
- [ ] Restore of a backup practised on the server

## Sign-off

| Area | Name | Accepted, or with which conditions | Date |
|---|---|---|---|
| HR | | | |
| Management | | | |
| Legal and privacy | | | |
| IT | | | |
