-- Reference data for Phase 2.

INSERT INTO permission_master (permission_code, module_name, permission_name, description, display_order) VALUES
    ('requisitions.raise',         'Raise requisitions',  'Manage', 'Raise requisitions and follow their own',                          130),
    ('requisitions.view',          'All requisitions',    'View',   'See every requisition of the company or their departments',        131),
    ('requisitions.manage',        'All requisitions',    'Manage', 'Raise for others, close and reopen vacancies, cancel after approval', 132),
    ('budgets.view',               'Budgets and salary',  'View',   'See budgeted CTC and salary ranges',                               133),
    ('approvals.view',             'All approvals',       'View',   'See every approval in progress',                                   140),
    ('approvals.manage',           'All approvals',       'Manage', 'Move a pending approval to another person',                        141),
    ('workflows.view',             'Approval workflows',  'View',   'See who approves what',                                            142),
    ('workflows.manage',           'Approval workflows',  'Manage', 'Publish new approval rules. Needs group-wide access',              143),
    ('jobs.view',                  'All job openings',    'View',   'See every job of the company or their departments',                150),
    ('jobs.manage',                'All job openings',    'Manage', 'Create jobs, assign recruiters, open, hold and close',             151),
    ('jobs.recruit',               'Recruit for jobs',    'Manage', 'Be assigned to jobs as a recruiter and see those jobs',            152),
    ('job-descriptions.view',      'Job descriptions',    'View',   'See standard job descriptions',                                    160),
    ('job-descriptions.manage',    'Job descriptions',    'Manage', 'Add, edit and deactivate job descriptions',                        161),
    ('recruitment-sources.view',   'Recruitment sources', 'View',   'See recruitment sources',                                          170),
    ('recruitment-sources.manage', 'Recruitment sources', 'Manage', 'Add, edit and deactivate recruitment sources',                     171);

-- Starting permissions only. Administrators adjust them under Administration > Roles.
INSERT INTO role_permission (role_id, permission_code)
SELECT r.role_id, v.permission_code
FROM (VALUES
    ('HR_HEAD', 'requisitions.raise'), ('HR_HEAD', 'requisitions.view'), ('HR_HEAD', 'requisitions.manage'), ('HR_HEAD', 'budgets.view'),
    ('HR_HEAD', 'approvals.view'), ('HR_HEAD', 'approvals.manage'), ('HR_HEAD', 'workflows.view'), ('HR_HEAD', 'jobs.view'), ('HR_HEAD', 'jobs.manage'),
    ('HR_HEAD', 'jobs.recruit'), ('HR_HEAD', 'job-descriptions.view'), ('HR_HEAD', 'job-descriptions.manage'),
    ('HR_HEAD', 'recruitment-sources.view'), ('HR_HEAD', 'recruitment-sources.manage'),
    ('HR_MANAGER', 'requisitions.raise'), ('HR_MANAGER', 'requisitions.view'), ('HR_MANAGER', 'requisitions.manage'), ('HR_MANAGER', 'budgets.view'),
    ('HR_MANAGER', 'approvals.view'), ('HR_MANAGER', 'jobs.view'), ('HR_MANAGER', 'jobs.manage'), ('HR_MANAGER', 'jobs.recruit'),
    ('HR_MANAGER', 'job-descriptions.view'), ('HR_MANAGER', 'job-descriptions.manage'), ('HR_MANAGER', 'recruitment-sources.view'),
    ('RECRUITER', 'jobs.recruit'), ('RECRUITER', 'job-descriptions.view'), ('RECRUITER', 'recruitment-sources.view'),
    ('HIRING_MANAGER', 'requisitions.raise'), ('HIRING_MANAGER', 'job-descriptions.view'),
    ('REPORTING_MANAGER', 'requisitions.raise'), ('REPORTING_MANAGER', 'job-descriptions.view'),
    ('DEPARTMENT_HEAD', 'requisitions.raise'), ('DEPARTMENT_HEAD', 'job-descriptions.view'),
    ('MANAGEMENT', 'requisitions.view'), ('MANAGEMENT', 'budgets.view'), ('MANAGEMENT', 'approvals.view'), ('MANAGEMENT', 'jobs.view'),
    ('MANAGEMENT', 'workflows.view')
) v(role_code, permission_code) JOIN role_master r USING (role_code);

-- Sources named in the project brief and the hiring workflow document.
INSERT INTO recruitment_source_master (recruitment_source_code, recruitment_source_name) VALUES
    ('NAUKRI', 'Naukri'), ('LINKEDIN', 'LinkedIn'), ('REFERRAL', 'Employee referral'), ('INTERNAL', 'Internal candidate'),
    ('DIRECT', 'Direct application'), ('WALKIN', 'Walk-in interview'), ('AGENCY', 'Recruitment agency'), ('CAREER', 'Company career page');

-- The confirmed requisition policy (docs/APPROVAL_MATRIX.md). Management joins for new positions, and for a
-- replacement raised more than 30 days after the last working date. Reminder and escalation days are a
-- starting point (P-28).
INSERT INTO approval_workflow (workflow_code, version_no, change_note) VALUES ('Requisition', 1, 'Confirmed requisition approval policy');
INSERT INTO approval_workflow_step (workflow_id, line_no, step_no, step_name, approver_type, approver_role_id, reminder_days, escalation_days, escalation_role_id)
SELECT w.workflow_id, v.no, v.no, v.name, v.type, CASE v.type WHEN 'Role' THEN (SELECT role_id FROM role_master WHERE role_code = 'MANAGEMENT') END,
       2, 5, (SELECT role_id FROM role_master WHERE role_code = 'HR_HEAD')
FROM approval_workflow w, (VALUES (1, 'Reporting manager', 'ReportingManager'), (2, 'Department head', 'DepartmentHead'), (3, 'Management', 'Role')) v(no, name, type);
INSERT INTO approval_step_condition (step_id, line_no, fact_code, operator, compared_value)
SELECT s.step_id, v.no, v.fact, v.op, v.value
FROM approval_workflow_step s, (VALUES (1, 'hiring_type', '=', 'New'), (2, 'days_after_lwd', '>', '30')) v(no, fact, op, value) WHERE s.step_name = 'Management';
