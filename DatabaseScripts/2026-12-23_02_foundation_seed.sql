-- Reference data every environment needs. No users or passwords: the first administrator is
-- created with "RMS --create-admin".

-- RTL's name is confirmed by the supplied logo. RAL and RDSL full names are pending (docs/PENDING_REQUIREMENTS.md).
INSERT INTO company_master (company_code, company_name) VALUES
    ('RTL',  'Rosmerta Technologies Limited'),
    ('RAL',  'RAL'),
    ('RDSL', 'RDSL');

-- The two types named in the hiring workflow document.
INSERT INTO employment_type_master (employment_type_code, employment_type_name) VALUES
    ('PERM', 'Permanent'),
    ('CONT', 'Contract');

INSERT INTO permission_master (permission_code, module_name, permission_name, description, display_order) VALUES
    ('companies.view',          'Companies',        'View',   'See company details',                                10),
    ('companies.manage',        'Companies',        'Manage', 'Edit companies. Adding one needs group-wide access', 11),
    ('business-units.view',     'Business units',   'View',   'See business units',                                 20),
    ('business-units.manage',   'Business units',   'Manage', 'Add, edit and deactivate business units',            21),
    ('cost-centres.view',       'Cost centres',     'View',   'See cost centres',                                   30),
    ('cost-centres.manage',     'Cost centres',     'Manage', 'Add, edit and deactivate cost centres',              31),
    ('departments.view',        'Departments',      'View',   'See departments and their heads',                    40),
    ('departments.manage',      'Departments',      'Manage', 'Add, edit and deactivate departments',               41),
    ('designations.view',       'Designations',     'View',   'See designations',                                   50),
    ('designations.manage',     'Designations',     'Manage', 'Add, edit and deactivate designations',              51),
    ('grades.view',             'Employee grades',  'View',   'See employee grades',                                60),
    ('grades.manage',           'Employee grades',  'Manage', 'Add, edit and deactivate employee grades',           61),
    ('locations.view',          'Locations',        'View',   'See locations',                                      70),
    ('locations.manage',        'Locations',        'Manage', 'Add, edit and deactivate locations',                 71),
    ('employment-types.view',   'Employment types', 'View',   'See employment types',                               80),
    ('employment-types.manage', 'Employment types', 'Manage', 'Add, edit and deactivate employment types',          81),
    ('employees.view',          'Employees',        'View',   'See employees and the reporting hierarchy',          90),
    ('employees.manage',        'Employees',        'Manage', 'Add and edit employees and reporting lines',         91),
    ('users.view',              'Users',            'View',   'See application users and their access',             100),
    ('users.manage',            'Users',            'Manage', 'Add users, reset passwords and assign roles',       101),
    ('roles.view',              'Roles',            'View',   'See roles and their permissions',                   110),
    ('roles.manage',            'Roles',            'Manage', 'Create and edit roles. Needs group-wide access',    111),
    ('audit.view',              'Audit trail',      'View',   'See who changed what, and when',                    120);

INSERT INTO role_master (role_code, role_name, description, is_super_admin) VALUES
    ('SUPER_ADMIN',       'Super Administrator',               'Full access to every module and permission',          true),
    ('HR_HEAD',           'HR Head',                           'Owns recruitment and organization data',              false),
    ('HR_MANAGER',        'HR Manager',                        'Runs recruitment operations and maintains employees', false),
    ('RECRUITER',         'Recruiter',                         'Sources candidates and manages applications',         false),
    ('HIRING_MANAGER',    'Hiring Manager',                    'Raises requisitions and reviews candidates',          false),
    ('REPORTING_MANAGER', 'Reporting Manager',                 'First approver for requisitions from their team',     false),
    ('DEPARTMENT_HEAD',   'Department Head',                   'Approves requisitions for their department',          false),
    ('MANAGEMENT',        'Management',                        'Gives final approvals and reviews group reports',     false),
    ('INTERVIEWER',       'Interviewer',                       'Interviews candidates and submits feedback',          false),
    ('DOC_VERIFIER',      'Document Verification Executive',   'Verifies candidate documents',                        false),
    ('BGV_EXECUTIVE',     'Background Verification Executive', 'Runs background and reference checks',                false);

-- Starting permissions only. Administrators adjust them under Administration > Roles.
INSERT INTO role_permission (role_id, permission_code)
SELECT r.role_id, p.permission_code
FROM role_master r JOIN permission_master p ON
       (r.role_code = 'HR_HEAD'    AND p.permission_code NOT IN ('users.manage', 'roles.manage', 'companies.manage'))
    OR (r.role_code = 'HR_MANAGER' AND (p.permission_code = 'employees.manage'
            OR (p.permission_code LIKE '%.view' AND p.permission_code NOT IN ('users.view', 'roles.view', 'audit.view'))))
    OR (r.role_code = 'RECRUITER'  AND p.permission_code IN ('departments.view', 'designations.view', 'grades.view', 'locations.view', 'employment-types.view'))
    OR (r.role_code IN ('HIRING_MANAGER', 'REPORTING_MANAGER', 'DEPARTMENT_HEAD')
            AND p.permission_code IN ('departments.view', 'designations.view', 'locations.view', 'employees.view'))
    OR (r.role_code = 'MANAGEMENT' AND p.permission_code LIKE '%.view' AND p.permission_code NOT IN ('users.view', 'roles.view', 'audit.view'));
