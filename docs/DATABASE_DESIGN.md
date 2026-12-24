# Database design

PostgreSQL, one database for all companies. Scripts are in `DatabaseScripts` and are applied by `RMS --migrate`.

## Tables in Phase 1

| Table | Holds | Notes |
|---|---|---|
| `company_master` | Group companies | |
| `business_unit_master`, `cost_centre_master`, `department_master` | Company structure | Always belong to one company |
| `designation_master`, `grade_master`, `location_master`, `employment_type_master` | Shared vocabulary | `company_id` empty = shared by the group |
| `employee_master` | Employees and `reporting_manager_id` | A manager may be in another group company |
| `user_master` | Sign-in accounts | May link to one employee |
| `role_master`, `permission_master`, `role_permission` | What roles may do | |
| `user_role_assignment`, `user_role_department` | Who holds a role, and where | `company_id` empty = every company |
| `user_session` | Active sign-ins | |
| `audit_log` | History of changes | Append-only by trigger |
| `notification` | In-app messages | Links must stay inside the application |
| `schema_migration` | Applied scripts and checksums | |

```
company ─┬─ business_unit ── cost_centre
         ├─ department ── head ──────────┐
         └─ employee ── reporting manager┘
user ── assignment ── role ── permission
          └─ company, departments
```

## Tables in Phase 2

| Table | Holds | Notes |
|---|---|---|
| `approval_workflow`, `approval_workflow_step`, `approval_step_condition` | Versioned definitions | One current version per workflow. Steps and conditions cannot be changed after publishing |
| `approval_request`, `approval_task`, `approval_reassignment` | One round of approval, each step in it, and changes of approver | Refer to a document by type and id, so any feature can use them |
| `requisition` | The request to hire | |
| `requisition_amendment` | Proposed new values | The requisition keeps its approved values until this is approved |
| `requisition_closure` | Who closed or reopened vacancies, and why | |
| `vacancy` | One row per approved vacancy | |
| `job`, `job_recruiter`, `job_source` | The opening and who works on it | |
| `job_description_master`, `recruitment_source_master` | Standard texts, channels | |
| `stored_file` | Name, size and type of an uploaded file | The file itself is on disk |
| `document_counter` | Last number per company, series and year | |

## Tables in Phase 3

| Table | Holds | Notes |
|---|---|---|
| `candidate` | The person: name, email, mobile | One for the group. Normalized `email_key` and `mobile_key` find duplicates |
| `candidate_profile`, `candidate_skill`, `candidate_resume` | What one company knows about the person | Keyed by candidate and company, so another company sees none of it |
| `candidate_consent`, `privacy_notice` | Consent and the version it was given for | One live consent per company. A published notice cannot be changed |
| `candidate_duplicate` | Records kept apart on purpose, and the decision | |
| `candidate_import`, `candidate_import_row` | An uploaded sheet waiting for confirmation | Rows are removed when it is confirmed or discarded |
| `application` | One candidate for one job | Its own status; unique for job and candidate |
| `application_screening`, `application_round`, `application_selection` | Screening results, interview rounds, recommendations and decisions | Rounds are copied from the template, so later changes do not affect running applications |
| `interviewer`, `interviewer_unavailable` | Who takes interviews, and when they cannot | |
| `interview_template`, `interview_template_round` | Rounds by company, designation and grade | |
| `interview`, `interview_panel`, `interview_change` | Appointments, members, rescheduling and cancelling | A round has at most one live interview |
| `interview_feedback`, `interview_feedback_score` | Scorecards | Cannot be changed, by trigger |
| `candidate_event` | The activity timeline | Append-only by trigger |
| `skill_master`, `closing_reason_master`, `evaluation_criterion_master` | Shared or company lists | |

## Tables in Phase 4

| Table | Holds | Notes |
|---|---|---|
| `document_type_master`, `salary_component_master`, `verification_check_master` | What is collected, how a CTC is divided, what is verified | Shared or per company |
| `application_document`, `document_submission`, `document_submission_file` | Documents asked for, each upload with its review, the files | One current upload per document; earlier ones stay |
| `upload_link` | The candidate's link | Only a hash of the key. One live link per application |
| `salary_proposal`, `salary_proposal_line`, `salary_negotiation` | Revisions, their breakdown, what was discussed | Terms cannot be changed after submission, by trigger. At most one pending and one approved |
| `hiring_approval` | What management was asked and answered | Refers to the salary it was given for |
| `letter_template`, `offer_letter`, `offer_letter_version` | Templates, letters, versions | A version keeps its text and PDF, so later template changes do not touch it |
| `background_check`, `background_check_item`, `background_check_finding`, `background_check_decision`, `reference_check` | Verification, checks, findings, results, references | Findings and results are append-only |

`application.vacancy_id` names the vacancy reserved for the candidate and is unique, so two people cannot hold the same one.

## Tables in Phase 5

| Table | Holds | Notes |
|---|---|---|
| `joining` | One expected or actual joining | One live joining per application. Final once joined, by trigger |
| `joining_deferral` | Each change of the date, with who asked and why | Append-only |
| `joining_item`, `joining_task_master` | The checklist of one joining, and the list it is copied from | |
| `recruitment_cost`, `cost_type_master` | Costs, for a job or for the company | Removed with a reason, never deleted |

Reports have no tables or views of their own. They read the records directly.

Script 12 adds four indexes that a test with 90,000 applications showed to be missing: interviews, letters and upload links by application, and stage changes in the timeline.

## Rules the database enforces
- Codes and names are unique without regard to case, within the company or within the shared list.
- `(company_id, department_id)`, `(company_id, business_unit_id)` and `(company_id, cost_centre_id)` are composite foreign keys, so cross-company links are impossible.
- An employee cannot be their own manager, and cannot leave before joining. Longer reporting loops are refused by the service while it holds a lock.
- A group-wide assignment cannot be limited to departments.
- One employee has at most one user account.
- A document has at most one pending approval, a requisition at most one live amendment and one job that is not cancelled, and a leaver at most one live replacement.

## Conventions

- Integer identity keys; `bigint` for audit and notifications.
- `timestamptz` in UTC. Dates without a time are `date`.
- `created_*`, `updated_*` and `row_version` on editable tables. Saving compares `row_version`, so nobody silently overwrites another person's change.
- Records are deactivated, not deleted. A record in use cannot be deactivated.
- Money, from Phase 2, is `numeric(14,2)`. JSON is used only for the before-and-after display in `audit_log`.

## Migrations

`YYYY-MM-DD_NN_name.sql`, applied in name order, each in its own transaction, under a lock so two deployments cannot run together. An applied script must never be edited; the migrator compares checksums and stops. Correct a mistake with a new script.

## Rights

The website signs in as `rms_app`, which owns nothing. `tools\database-rights.sql` gives it what it needs; history tables can only be added to. Run it after every migration, because new tables have no rights until then. The tests use the same file.

## Numbers

Numbers such as `RTL-REQ-2026-0001` come from a locked row in `document_counter`, in the same transaction as the record, so they are unique and a failed save leaves no gap.
