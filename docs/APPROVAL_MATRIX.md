# Approval matrix

The requisition rules are built and published as version 1 of the "Requisition" workflow. A group administrator can change them under **Approval workflows**.

## Manpower requisition: confirmed

The same policy applies to every company. Steps are sequential.

| Requisition | Condition | Reporting Manager | Department Head | Management |
|---|---|:-:|:-:|:-:|
| New position | Always | 1 | 2 | 3 |
| Replacement | Raised within 30 days of the previous employee's last working date | 1 | 2 | – |
| Replacement | Raised after 30 days | 1 | 2 | 3 |

Also confirmed by the project owner on 23 December 2026:

- Day 30 counts as within 30 days.
- Someone who raises a requisition and is also one of its approvers may approve it. Their step is not skipped, and the history shows that requester and approver are the same person.
- When several people hold the Management role, one approval is enough.
- The budgeted CTC is per vacancy. The requisition total is that amount times the number of vacancies.
- A vacancy is reserved when an offer is accepted, not when it is released. Several offers may therefore be open for one vacancy; accepting must lock the vacancy and refuse to go beyond the approved number.

Each approver can approve, reject, or send back for clarification. A rejected requisition never becomes a job. Name, date and comments are kept for every action.

## Where approvers come from

| Step | Source |
|---|---|
| Reporting Manager | Employee master, `reporting_manager_id` |
| Department Head | Department master, `head_employee_id` |
| Management | Users holding the Management role in that company |

No employee is ever named in code. The dashboard card "Ready for approvals" already shows gaps in this data.

## Accepted with the start of Phase 2

Proposed, and accepted by the project owner on 23 December 2026 when Phase 2 was started. Numbers refer to [PENDING_REQUIREMENTS.md](PENDING_REQUIREMENTS.md).

| No. | Question | Rule |
|---|---|---|
| P-04 | The reporting manager is also the department head. They may approve (confirmed), but once or twice? | One approval counts for both steps, recorded as such |
| P-18 | Is a requisition "raised" when the draft is created or when it is submitted? What if that is before the last working date? | Date of first submission; before the date counts as within 30 days |
| P-19 | Whose reporting manager: the requester's, or the one named for the new position? | The requester's. If it is the position's, one person who is both that manager and the department head could raise and fully approve a replacement alone |

## How details are handled

These are design choices, not confirmed rules. Questions about them are P-28 to P-31.

- The last working date in the employee record is used when there is one, otherwise the date typed in the form.
- "One approval counts for both" applies to steps tied to a person. If someone who approved as reporting manager also holds the Management role, the Management step still waits for a decision.
- An amendment follows the same steps as the requisition.
- Approvers are reminded every 2 days. After 5 days the HR Head is told; the approver stays the same.
- An administrator can move a waiting step to another employee, with a reason. Not to themselves, and not to the requester or the person who submitted it.

## After selection

Built in Phase 4. Each is a workflow a group administrator can change without programming.

| Approval | Steps | State |
|---|---|---|
| Salary proposal, with notice period buyout | HR Head, then Management | Confirmed (P-02). Buyout limits are open (P-47) |
| Management approval of the hire | Management | Confirmed (P-36) |
| LOI and offer letter, before release | HR Head | Assumed (P-42) |

Conditions of a salary step can use company, grade, grade band, CTC, CTC in percent of the budget, increase over the current CTC, and buyout amount. A letter step can also use the kind of letter and whether it was made from a template or uploaded. At least one step must apply always, so nothing is approved by nobody.

A lower or equal salary replaces an approved one without a new approval; the earlier approval is named in the history. A higher CTC or buyout starts both approvals again and stops letters that were prepared with the old amount (P-09).

Final selection stays a recommendation and a confirmation, not a workflow. See [ARCHITECTURE.md](ARCHITECTURE.md).
