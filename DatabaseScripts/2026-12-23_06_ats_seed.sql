-- Reference data for Phase 3.

INSERT INTO permission_master (permission_code, module_name, permission_name, description, display_order) VALUES
    ('candidates.view',             'Candidates',            'View',   'See the candidates of the company, their resumes and contact details', 180),
    ('candidates.manage',           'Candidates',            'Manage', 'Register, edit and import candidates, upload resumes, record consent', 181),
    ('candidates.ctc',              'Candidate CTC',         'View',   'See current and expected CTC',                                         182),
    ('candidates.resolve',          'Duplicate candidates',  'Manage', 'Merge duplicate candidates or confirm they are different people',      183),
    ('applications.view',           'All applications',      'View',   'See every application of the company or their departments',             190),
    ('applications.manage',         'All applications',      'Manage', 'Screen, schedule and move applications of any job',                    191),
    ('applications.select',         'Final selection',       'Manage', 'Confirm or return a selection recommendation',                         192),
    ('applications.override',       'Application exceptions', 'Manage', 'Reopen applications, continue without feedback, allow an early reapplication', 193),
    ('interviews.view',             'All interviews',        'View',   'See every interview in the calendar',                                  200),
    ('interview-setup.view',        'Interview set-up',      'View',   'See interview templates and interviewers',                             201),
    ('interview-setup.manage',      'Interview set-up',      'Manage', 'Change interview templates and interviewers',                          202),
    ('skills.view',                 'Skills',                'View',   'See skills',                                                           210),
    ('skills.manage',               'Skills',                'Manage', 'Add, edit and deactivate skills',                                      211),
    ('closing-reasons.view',        'Rejection reasons',     'View',   'See rejection and withdrawal reasons',                                 220),
    ('closing-reasons.manage',      'Rejection reasons',     'Manage', 'Add, edit and deactivate rejection and withdrawal reasons',            221),
    ('evaluation-criteria.view',    'Scorecard criteria',    'View',   'See what interviewers rate',                                           230),
    ('evaluation-criteria.manage',  'Scorecard criteria',    'Manage', 'Add, edit and deactivate scorecard criteria',                          231),
    ('privacy.view',                'Privacy notice',        'View',   'See the privacy notice and its earlier versions',                      240),
    ('privacy.manage',              'Privacy notice',        'Manage', 'Publish a new privacy notice. Needs group-wide access',                241);

-- Starting permissions only. Administrators adjust them under Administration > Roles.
INSERT INTO role_permission (role_id, permission_code)
SELECT r.role_id, p.permission_code
FROM role_master r JOIN permission_master p ON p.display_order BETWEEN 180 AND 241 AND (
       (r.role_code = 'HR_HEAD' AND p.permission_code <> 'privacy.manage')
    OR (r.role_code = 'HR_MANAGER' AND p.permission_code NOT IN ('privacy.manage', 'closing-reasons.manage', 'evaluation-criteria.manage'))
    OR (r.role_code = 'RECRUITER' AND p.permission_code IN ('candidates.view', 'candidates.manage', 'candidates.ctc', 'interview-setup.view', 'skills.view', 'closing-reasons.view', 'evaluation-criteria.view', 'privacy.view'))
    OR (r.role_code = 'MANAGEMENT' AND p.permission_code IN ('candidates.view', 'candidates.ctc', 'applications.view', 'interviews.view')));

-- Rejection reasons are from the hiring workflow document. The withdrawal reasons are a starting point (P-38).
INSERT INTO closing_reason_master (closing_reason_code, closing_reason_name, used_for) VALUES
    ('EXPERIENCE',    'Lack of relevant experience',                            'Rejected'),
    ('KNOWLEDGE',     'Insufficient technical or domain knowledge',             'Rejected'),
    ('SKILLS',        'Skills not aligned with the job',                        'Rejected'),
    ('COMMUNICATION', 'Communication below expectations',                       'Rejected'),
    ('ANALYTICAL',    'Poor problem-solving or analytical skills',              'Rejected'),
    ('LEADERSHIP',    'Inadequate leadership or managerial skills',             'Rejected'),
    ('JOBCHANGES',    'Frequent job changes',                                   'Rejected'),
    ('BUDGET',        'Salary expectation beyond the approved budget',          'Rejected'),
    ('TEAMFIT',       'Job-related cultural or team fit',                       'Rejected'),
    ('NOTINTERESTED', 'Not interested in the role',                             'Withdrawn'),
    ('OTHEROFFER',    'Accepted another offer',                                 'Withdrawn'),
    ('PAY',           'Salary expectation not met',                             'Withdrawn'),
    ('LOCATION',      'Location does not suit',                                 'Withdrawn'),
    ('NORESPONSE',    'Stopped responding',                                     'Withdrawn'),
    ('CONSENT',       'Withdrew consent',                                       'Withdrawn'),
    ('PERSONAL',      'Personal reasons',                                       'Withdrawn');

-- The six points of the hiring workflow document, asked in every round.
INSERT INTO evaluation_criterion_master (evaluation_criterion_code, evaluation_criterion_name) VALUES
    ('C1', 'Technical knowledge'), ('C2', 'Communication'), ('C3', 'Problem solving'), ('C4', 'Relevant experience'), ('C5', 'Role suitability'), ('C6', 'Overall assessment');

-- Used where a company has no template of its own.
INSERT INTO interview_template (template_name) VALUES ('Standard interviews');
INSERT INTO interview_template_round (template_id, line_no, round_name, round_type, is_mandatory, duration_minutes)
SELECT t.template_id, v.* FROM interview_template t, (VALUES
    (1, 'Technical interview', 'Technical', true, 60), (2, 'Managerial interview', 'Managerial', true, 45), (3, 'HR interview', 'HR', false, 30)) v;

-- A working draft so consent can be tested. The final wording needs legal approval (P-26).
INSERT INTO privacy_notice (version_no, notice_text) VALUES (1,
'DRAFT - not yet approved by Legal.

The Rosmerta Group company you are applying to collects your contact details, employment history, education, skills, salary information and resume to consider you for employment.

Only people involved in hiring can see this information. Your name, email and mobile are kept once for the whole group; everything else is seen only by the company you applied to.

You may ask to see or correct your information, and you may withdraw your consent at any time by telling the recruiter you are in contact with. After that, your applications are not taken further.');
