# Pending requirements

Decisions the business still owes. **An assumption here is not a confirmed rule.** Record the answer, who gave it and the date, then update the document it affects.

Phases 1 to 5 are built with the assumptions below. None of them needs a rebuild to change.

## From the project brief

| No. | Decision | Needed for | Working assumption |
|---|---|---|---|
| P-10 | Ageing limits for requisitions | Before go-live | 30, 60 and 90 days, a setting |
| P-12 | HRMS integration: direction, fields, timing | After the first release | None. New joiners are handed over as an Excel file and entered by hand |
| P-13 | Microsoft 365 and Outlook: tenant, permissions, whether at all | Before go-live | Not used. Interviewers can download a calendar file; meeting links are pasted by hand |
| P-14 | Corporate email: server, sender address, authentication | Before go-live | In-app notifications only; passwords reset by an administrator |

## Found during Phase 1

| No. | Decision | Needed for | Working assumption |
|---|---|---|---|
| P-15 | Full legal names of RAL and RDSL | Before go-live | Names currently equal the codes; edit under Companies |
| P-16 | "Approved but not filled within X days": what is X, and who reviews? | Before go-live | 45 days, a setting. The requester and HR are asked, and asked again after the same time |
| P-17 | Open security question, kept in the internal notes | Before go-live | Internal notes |
| P-22 | Session limits (30 minutes idle, 12 hours), lockout (5 failures, 15 minutes), password length (12) | Before go-live | As stated; sessions and lockout are settings |
| P-23 | Are designations, grades, locations and employment types shared by the group? | Before go-live | Both supported: shared, or for one company |
| P-24 | Real grade list and which grades are band E or M | Before go-live | Demo grades in development only |
| P-25 | Starting permissions of each role | Before go-live | Seeded as suggestions; editable under Roles |
| P-26 | Privacy notice text, consent wording, retention periods, how long audit entries are kept | **Before real candidate data is entered**, legal | A draft notice marked as not approved. Nothing is deleted |

## Found during Phase 2

| No. | Decision | Needed for | Working assumption |
|---|---|---|---|
| P-28 | How often are approvers reminded, when is a delay escalated, and to whom? | Before go-live | Every 2 days; after 5 days to the HR Head. Editable per step |
| P-29 | Someone approves as reporting manager and also holds the Management role. Must they, or another holder, still decide the Management step? | Before go-live | Yes, the step waits |
| P-30 | Who may raise a requisition for someone with no reporting manager, such as the head of the company? Submitting is refused today | Before go-live | Nobody; a reporting manager must be entered |
| P-31 | Do amendments need the full approval again, and may vacancies only go up? | Before go-live | Yes to both; reducing is a closure |
| P-32 | Open security question, kept in the internal notes | Before go-live | Internal notes |
| P-33 | May a job offer more than the approved budget? | Before go-live | No |
| P-34 | Who may cancel, close and reopen a requisition? | Before go-live | The requester may cancel before approval; the rest needs "Manage requisitions" |
| P-35 | Which channels are used for jobs? | Before go-live | The list in the flow document; editable under Recruitment sources |

## Found during Phase 3

| No. | Decision | Needed for | Working assumption |
|---|---|---|---|
| P-37 | May more people be selected than there are vacancies, in case somebody declines? | Before go-live | No. Others are kept as backup and move up when a place is free |
| P-38 | The reasons for which candidates withdraw. The flow document lists only rejection reasons | Before go-live | Seven suggested reasons, editable under Closing reasons |
| P-39 | At which point must consent exist? | Before go-live, legal | Before the interview stage. Registration and screening are possible without it, and the lists mark it as missing |
| P-40 | May the hiring manager and department head see the candidate's expected CTC? | Before go-live | No, HR and management only |

## Found during Phase 4

| No. | Decision | Needed for | Working assumption |
|---|---|---|---|
| P-41 | Does "offer accepted" (P-06) mean the LOI or the offer letter? | Before go-live | The LOI, because it is the first letter the candidate accepts |
| P-42 | Who authorizes an LOI and an offer letter before release? | Before go-live | The HR Head, for both. Editable under Approval workflows |
| P-43 | Wording of the LOI and the offer letter, per company, and who signs | **Before a real letter is released**, HR and legal | Two draft templates that say "not yet approved by legal" in the letter itself |
| P-44 | How do letters reach the candidate, and must acceptance be signed? | Before go-live | HR downloads the PDF, sends it, and records the answer. A signed copy can be attached and is not required |
| P-45 | How long are an upload link and a letter valid? | Before go-live | 7 days each. The link is a setting; the letter's date can be changed each time |
| P-46 | Salary components and percentages of each company | **Before a real salary is proposed**, payroll | Basic 50% of CTC, HRA 40%, employer PF 12% and gratuity 4.81% of basic, the rest as special allowance. Statutory ceilings are not applied |
| P-47 | Notice period buyout: limits, and who approves? | Before go-live | No limit. It is approved together with the salary, by the same people |
| P-48 | Who may open identity, salary and bank documents? | Before go-live, privacy | HR Head, HR Manager and document verifiers. Recruiters can collect them and not open them. BGV staff can open identity, education and employment documents, not salary or bank |
| P-49 | Who makes reference calls? | Before go-live | Whoever may carry out background verification |
| P-50 | A candidate declines. What happens to the application? | Before go-live | The vacancy is free again at once. The application stays Selected until HR withdraws it or prepares a new letter |
| P-51 | Which documents are required, and which are asked for before joining? A required one now stops the joining (P-52) | Before go-live | The list in the flow document. Resignation and relieving letter are requested when the LOI is accepted. Editable under Document types |

## Found during Phase 5

| No. | Decision | Needed for | Working assumption |
|---|---|---|---|
| P-55 | May a joining be confirmed while checklist items are open? | Before go-live | Yes. Open items are shown and can be completed later. Only documents stop it (P-52) |
| P-53 | Content of the joining checklist, and who is responsible for each item | Before go-live | Six usual items, editable under Joining checklist |
| P-57 | A joining was confirmed by mistake. How is it corrected? | Before go-live | Not possible on the screen. The question before saving says so |
| P-58 | How often may a joining date be moved, and does somebody approve it? | Before go-live | Any number of times, by HR, with a reason that stays in the history |
| P-59 | Should the handover file for HRMS contain the CTC? | Before go-live | No. It has no salary, identity or bank data |
| P-60 | Definition of the ratios | Before the first official report | Offer acceptance = accepted ÷ released offer letters. Offer to joining = joined ÷ released. The LOI is not counted |
| P-61 | Who may see group reports? | Before go-live | Whoever holds the right to see reports in more than one company, for exactly those companies |
| P-62 | A candidate does not come. How does the application end? | Before go-live | As Withdrawn, with a reason. It counts as a backout, and HR may reopen it |

## Answered
Confirmed by the project owner, 23 December 2026. Rules are in [APPROVAL_MATRIX.md](APPROVAL_MATRIX.md).

| No. | Answer |
|---|---|
| P-01 | One candidate record for the whole group. A match in another company only warns that the person exists; that company's applications, CTC and feedback stay hidden |
| P-03 | The requisition budget is per vacancy |
| P-04 | A reporting manager who is also the department head may approve. One approval counts for both steps (proposal accepted) |
| P-05 | A rejected candidate may apply again in that company after 6 months. The period is a setting, and an authorized person may override it |
| P-06 | A vacancy is reserved when the offer is accepted |
| P-18 | Day 30 counts as within 30 days. "Raised" is the date of first submission; before the last working date counts as within 30 days (proposal accepted) |
| P-19 | The requester's reporting manager approves (proposal accepted) |
| P-20 | One person with the Management role is enough |
| P-21 | A requester who is also an approver may approve their own requisition |
| P-11 | HR Manager and HR Head may reopen a rejected or withdrawn application, with a reason, while the job is open. It returns to the stage it left |
| P-36 | Final selection: the hiring manager or department head recommends, HR confirms. Management then approves the hire |
| P-02 | Every salary is approved by the HR Head and then by Management. Conditions by company, grade and CTC can be added under Approval workflows |
| P-07 | Background verification never blocks an offer or joining. Its result is shown and somebody decides |
| P-08 | The LOI comes first. The offer letter follows after the candidate has accepted the LOI |
| P-52 | A joining is stopped while a required document is missing or not verified. The HR Head may confirm it anyway, with a reason that stays in the history |
| P-56 | HR enters recruitment costs: type, date, amount, and one job or the company as a whole. The reports show the cost per joiner |
| P-54 | ECharts may be used and stored with the application |
| P-09 | Any increase of CTC or buyout needs salary and management approval again. The same or a lower amount does not |
