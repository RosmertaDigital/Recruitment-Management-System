-- Reference data for Phase 5.

INSERT INTO permission_master (permission_code, module_name, permission_name, description, display_order) VALUES
    ('joining.view',         'Joining',             'View',   'See expected joiners, their checklist and joining history',           300),
    ('joining.manage',       'Joining',             'Manage', 'Agree and move joining dates, confirm joining, record no-shows',       301),
    ('joining.override',     'Joining exceptions',  'Manage', 'Confirm a joining although required documents are not verified',       302),
    ('joining-tasks.view',   'Joining checklist',   'View',   'See what is prepared for every joiner',                                303),
    ('joining-tasks.manage', 'Joining checklist',   'Manage', 'Change what is prepared for every joiner',                             304),
    ('reports.view',         'Reports and MIS',     'View',   'See and export recruitment reports. Amounts need their own permission', 310),
    ('costs.view',           'Recruitment costs',   'View',   'See recruitment costs and the cost report',                            311),
    ('costs.manage',         'Recruitment costs',   'Manage', 'Record and correct recruitment costs',                                 312),
    ('cost-types.view',      'Cost types',          'View',   'See types of recruitment cost',                                        313),
    ('cost-types.manage',    'Cost types',          'Manage', 'Add, edit and deactivate types of recruitment cost',                   314);

-- Starting permissions only. Administrators adjust them under Administration > Roles.
INSERT INTO role_permission (role_id, permission_code)
SELECT r.role_id, p.permission_code
FROM role_master r JOIN permission_master p ON p.display_order BETWEEN 300 AND 314 AND (
       r.role_code = 'HR_HEAD'
    OR (r.role_code = 'HR_MANAGER' AND p.permission_code NOT IN ('joining.override', 'joining-tasks.manage', 'cost-types.manage'))
    OR (r.role_code = 'MANAGEMENT' AND p.permission_code IN ('joining.view', 'reports.view', 'costs.view')));

-- A usual starting list. HR changes it under Joining checklist (P-53).
INSERT INTO joining_task_master (joining_task_code, joining_task_name, responsible) VALUES
    ('MANAGER',     'Reporting manager informed of the joining date', 'HR'),
    ('APPOINTMENT', 'Appointment letter ready',                       'HR'),
    ('FORMS',       'Joining forms ready: PF, ESI, nomination, bank', 'HR'),
    ('WORKPLACE',   'Workplace and ID card ready',                    'Administration'),
    ('SYSTEMS',     'Laptop, e-mail account and access ready',        'IT'),
    ('INDUCTION',   'Induction planned',                              'HR');

INSERT INTO cost_type_master (cost_type_code, cost_type_name) VALUES
    ('AGENCY', 'Agency fee'), ('PORTAL', 'Job portal'), ('REFERRAL', 'Referral bonus'), ('ADVERT', 'Advertisement'), ('TRAVEL', 'Candidate travel'), ('BGV', 'Background verification'), ('OTHER', 'Other');

-- Offers accepted before this phase become expected joiners.
INSERT INTO joining (company_id, application_id, letter_id, offered_date, joining_date, created_by_user_id)
SELECT o.company_id, o.application_id, o.letter_id, v.joining_date, v.joining_date, v.response_by_user_id
FROM offer_letter o JOIN offer_letter_version v USING (letter_id, version_no) JOIN application a ON a.application_id = o.application_id
WHERE o.letter_type = 'Offer' AND o.status = 'Accepted' AND a.status IN ('Selected', 'OnHold');
INSERT INTO joining_item (joining_id, line_no, item_name, responsible)
SELECT g.joining_id, row_number() OVER (PARTITION BY g.joining_id ORDER BY t.joining_task_id), t.joining_task_name, t.responsible FROM joining g CROSS JOIN joining_task_master t;
