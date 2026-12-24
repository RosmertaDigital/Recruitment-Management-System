# Workflow transitions

The allowed status changes for Phases 2 to 5, taken from the hiring flow document and the project brief. All of it is built. Items marked † are not in either source and need confirmation.

Each lifecycle has its own status. The candidate pipeline stage is a view of the application and does not replace the others. A move that is not listed is refused on the server, including one made by dragging a card.

## Built in Phase 1

| Item | From → to | Condition |
|---|---|---|
| Any master or employee | Active ↔ Inactive | Not while an active record uses it |
| User | Active ↔ Inactive | Not yourself, not the last group administrator |
| User | Open → Locked → Open | Five failures; after 15 minutes or a password reset |

## Requisition

| From | Action | To |
|---|---|---|
| Draft | Submit | Pending Approval |
| Pending Approval | Final approval | Approved |
| Pending Approval | Reject | Rejected |
| Pending Approval | Send back | Clarification Needed |
| Clarification Needed | Resubmit | Pending Approval |
| Approved | Some vacancies filled or released | Partially Closed |
| Approved, Partially Closed | All filled, or authorized closure | Closed |
| Closed, Partially Closed | Authorized reopening | Approved, or Partially Closed if some stay closed |
| Draft, Pending Approval, Clarification Needed | Cancel, by the requester or HR † | Cancelled |
| Approved | Cancel, by HR, while nobody has accepted an offer † | Cancelled |

Once some vacancies are closed or filled, the rest are closed instead of cancelling.

A resubmitted requisition starts again at the first step.

An amendment to an approved requisition goes back for approval †. It may change vacancies (upwards only; use closure to reduce), budget, location, employment type and grade. The approved values stay in force until it is approved. Vacancies cannot be closed or reopened while it waits.

## Job

Draft → Open ↔ On Hold; Open or On Hold → Closed or Cancelled; Closed → Open with authorization. Draft → Cancelled. Only an approved requisition can have a job.

Opening needs an open vacancy, an active recruiter and a source. Every move except the first opening and resuming needs a reason. When the last vacancy is filled or closed, the job closes by itself; reopening vacancies does not reopen it. Cancelling the requisition cancels the job.

## Application

| From | Action | To | Who |
|---|---|---|---|
| Applied | Start screening | Resume Screening | Recruiter of the job, HR |
| Resume Screening | Shortlisted | HR Screening | Recruiter, HR |
| Resume Screening | Need more information | Clarification Needed | Recruiter, HR |
| Clarification Needed | Information received | Resume Screening | Recruiter, HR |
| HR Screening | Cleared | Interview | Recruiter, HR |
| Interview | Every mandatory round completed | Final Selection | Recruiter, HR |
| Interview | Continue without complete feedback, with a reason | Final Selection | HR Manager, HR Head |
| Final Selection | Recommend: select, backup, reject or hold | Final Selection, waiting for HR | Requester or department head |
| Final Selection | Confirm | As recommended | HR Manager, HR Head |
| Final Selection | Return, with a comment | Final Selection | HR Manager, HR Head |
| Backup | Select, when a place is free | Selected | HR Manager, HR Head |
| Any stage before Selected | Hold; resume returns to the same stage † | On Hold | Recruiter, HR |
| Any stage before final selection | Reject, with a reason | Rejected | Recruiter, HR |
| Any stage | Candidate withdraws, with a reason | Withdrawn | Recruiter, HR |
| Rejected, Withdrawn | Reopen, with a reason, while the job is open | The stage it left | HR Manager, HR Head |
| Selected | The work after selection, below | Stays Selected; the board shows how far it is | |
| Selected | The joining is confirmed | Joined | HR |

Conditions, all checked on the server:

- Moving forward needs an open job. Holding, rejecting and withdrawing do not.
- Interview, Final Selection, Selected and Backup need the candidate's consent.
- Not more people are Selected than the requisition has vacancies that are not closed.
- One application for each candidate and job. After a rejection the same company waits 6 months (`Recruitment:ReapplyMonths`); an HR Manager or HR Head can allow it earlier with a reason.
- Holding, rejecting or withdrawing cancels coming interviews and tells the panel.

The board shows Interview in four columns that nobody sets: Shortlisted (nothing arranged), Interview Scheduled, Interview In Progress and Feedback Pending. They follow from the interviews and the clock. Dropping a card opens the form for that step; nothing moves until the form is saved.

## Interview

Scheduled → Completed when every mandatory member has given feedback. Scheduled → Cancelled; Scheduled → No Show once the start time has passed. A round whose interview was cancelled or missed can be arranged again.

- In Progress and Feedback Pending are shown from the time; they are not stored.
- A new time needs a reason and keeps the old one in the history. An interview with feedback can no longer be changed.
- Nobody on the panel, and not the candidate, may have another interview at that time. Interviewers can mark themselves as not available.
- Feedback needs every criterion, a recommendation and comments. It is final once submitted. Members see each other's feedback only after giving their own.

## After selection

The application stays Selected. Documentation, Management Approval, Salary Approval, Offer Preparation, LOI Released, LOI Accepted, Offer Released and Joining Pending are worked out from the records below, so the board cannot disagree with them.

Selection asks for the usual documents. Salary, management approval and letters follow in that order; documents and background verification run beside them and block nothing (P-07).

### Document

| From | Action | To | Who |
|---|---|---|---|
| Requested | Upload, by link or by a recruiter | Uploaded | Candidate, recruiter, HR |
| Requested | Not needed, with a reason; can be taken back | Waived | Recruiter, HR |
| Uploaded | Verify | Verified | Document verifier, HR |
| Uploaded | Reject, saying what is wrong | Rejected | Document verifier, HR |
| Uploaded, Rejected | Upload again | Uploaded; the earlier files stay in the history | Candidate, recruiter, HR |

An upload link ends after 7 days, when a new one is created, when somebody ends it, or when the application is closed. RMS stores only its fingerprint, so the link is shown once.

### Salary proposal and approval of the hire

Pending → Approved, Rejected, Sent back or Cancelled. Approved → Superseded by an approved revision. The terms of a submitted proposal cannot be changed; a revision is a new one.

- Management decides on the hire only after the salary is approved.
- A higher CTC or buyout supersedes the approval of the hire.

### LOI and offer letter

| From | Action | To | Who |
|---|---|---|---|
| – | Prepare, from a template or an uploaded PDF | Draft, version 1 | HR |
| Draft | Send for approval | Pending Approval | HR |
| Pending Approval | Approve | Approved | Letter workflow |
| Pending Approval | Reject or send back | Draft | Letter workflow |
| Approved | Release | Released | HR |
| Released, Expired | Record the answer; an acceptance must be dated within the validity | Accepted, Declined or Negotiation | HR |
| Released | Last day passes | Expired | RMS |
| Draft, Approved, Negotiation, Expired | Change | Draft, next version | HR |
| Any except Declined and Withdrawn | Withdraw, with a reason | Withdrawn | HR |

- A letter needs an approved salary and an approved hire, at the moment of release too. A salary raised in between stops the release.
- The offer letter needs an accepted LOI. An LOI cannot be withdrawn while an offer letter is open.
- Accepting the LOI reserves a vacancy (P-41) in the same transaction. When none is left, the answer is refused.
- Declining either letter, or withdrawing the LOI, gives the vacancy back. Withdrawing only the offer letter keeps it.

### Background verification

In Progress → Clear or Discrepancy, by the person who completes it. Discrepancy → Exception, with a reason and the right to accept one. A completed verification can be reopened. Each check is Pending, In Progress, Needs Information, Clear, Discrepancy or Not Possible, and every entry is kept.

## Joining

Accepting the offer letter creates it as Expected, with the date of the letter and a copy of the checklist.

| From | Action | To | Who |
|---|---|---|---|
| Expected | Mark the date as confirmed | Expected | HR |
| Expected | Move the date, with a reason and who asked | Expected; a date the company asked for must be confirmed again | HR |
| Expected | Confirm the joining with the first working day | Joined | HR |
| Expected | Did not join, with a reason, from the joining day on | Did Not Join | HR |
| Expected | The application or the offer letter is withdrawn | Cancelled | RMS |

- The first working day lies between the acceptance of the offer and today.
- Every required document must be verified or waived. The HR Head can confirm without them, with a reason (P-52). Open checklist items do not stop it (P-55).
- Joining fills the reserved vacancy and ends the application as Joined, in one transaction. When no vacancy is open or reserved, the requisition and its job close.
- Joined is final (P-57). Not joining frees the vacancy and ends the application as Withdrawn (P-62).
- An application on hold cannot join. A later offer to the same person starts a new joining.
- After joining: create the employee record, then mark it as entered in HRMS.
