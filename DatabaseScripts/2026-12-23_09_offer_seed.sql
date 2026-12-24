-- Reference data for Phase 4.

INSERT INTO permission_master (permission_code, module_name, permission_name, description, display_order) VALUES
    ('documents.view',             'Candidate documents',     'View',   'See which documents are missing and open those that are not confidential', 250),
    ('documents.manage',           'Candidate documents',     'Manage', 'Ask for documents, upload them, send upload links',                     251),
    ('documents.verify',           'Document verification',   'Manage', 'Verify or reject uploaded documents',                                   252),
    ('documents.confidential',     'Confidential documents',  'View',   'Open identity, salary and bank documents',                              253),
    ('compensation.view',          'Salary proposals',        'View',   'See proposed salaries, their breakdown and history',                    260),
    ('compensation.manage',        'Salary proposals',        'Manage', 'Propose and revise salaries, ask for management approval of a hire',    261),
    ('offers.view',                'Offers and LOI',          'View',   'See LOI and offer letters',                                             270),
    ('offers.manage',              'Offers and LOI',          'Manage', 'Prepare and release letters, record the candidate''s answer',           271),
    ('letter-templates.view',      'Letter templates',        'View',   'See LOI and offer letter templates',                                    272),
    ('letter-templates.manage',    'Letter templates',        'Manage', 'Add and edit LOI and offer letter templates',                           273),
    ('bgv.view',                   'Background verification', 'View',   'See background verification, findings and references',                  280),
    ('bgv.manage',                 'Background verification', 'Manage', 'Start and carry out background verification and reference checks',      281),
    ('bgv.exception',              'Verification exceptions', 'Manage', 'Accept a candidate although the verification found something',          282),
    ('document-types.view',        'Document types',          'View',   'See document types',                                                    290),
    ('document-types.manage',      'Document types',          'Manage', 'Add, edit and deactivate document types',                               291),
    ('salary-components.view',     'Salary components',       'View',   'See how a CTC is divided',                                              292),
    ('salary-components.manage',   'Salary components',       'Manage', 'Change how a CTC is divided',                                           293),
    ('verification-checks.view',   'Verification checks',     'View',   'See what background verification checks',                               294),
    ('verification-checks.manage', 'Verification checks',     'Manage', 'Change what background verification checks',                            295);

-- Starting permissions only. Administrators adjust them under Administration > Roles.
INSERT INTO role_permission (role_id, permission_code)
SELECT r.role_id, p.permission_code
FROM role_master r JOIN permission_master p ON p.display_order BETWEEN 250 AND 295 AND (
       r.role_code = 'HR_HEAD'
    OR (r.role_code = 'HR_MANAGER' AND p.permission_code NOT IN ('bgv.exception', 'letter-templates.manage', 'document-types.manage', 'salary-components.manage', 'verification-checks.manage'))
    OR (r.role_code = 'RECRUITER' AND p.permission_code = 'document-types.view')
    OR (r.role_code = 'MANAGEMENT' AND p.permission_code IN ('compensation.view', 'offers.view'))
    OR (r.role_code = 'DOC_VERIFIER' AND p.permission_code IN ('documents.view', 'documents.verify', 'documents.confidential', 'document-types.view'))
    OR (r.role_code = 'BGV_EXECUTIVE' AND p.permission_code IN ('bgv.view', 'bgv.manage', 'verification-checks.view')));

-- The list in steps 10 and 14 of the hiring workflow document.
INSERT INTO document_type_master (document_type_code, document_type_name, category, asked_at, requirement, instructions) VALUES
    ('PHOTO',       'Photograph',                          'Photo',      'Selection',  'Required', 'A recent passport size photograph.'),
    ('PAN',         'PAN card',                            'Identity',   'Selection',  'Required', NULL),
    ('AADHAAR',     'Aadhaar card',                        'Identity',   'Selection',  'Required', 'Front and back. A masked Aadhaar is accepted.'),
    ('EDUCATION',   'Educational certificates',            'Education',  'Selection',  'Required', 'Your highest qualification first.'),
    ('EMPLOYMENT',  'Previous employment documents',       'Employment', 'Selection',  'Required', 'Appointment letter, and your latest appraisal or increment letter.'),
    ('SALARYSLIP',  'Salary slips, last 3 months',         'Salary',     'Selection',  'Required', NULL),
    ('STATEMENT',   'Bank statement, last 3 months',       'Salary',     'Selection',  'Required', NULL),
    ('CHEQUE',      'Cancelled cheque',                    'Bank',       'Selection',  'Required', 'For the account your salary will be paid to.'),
    ('RESIGNATION', 'Resignation from current company',    'Employment', 'PreJoining', 'Required', 'The resignation and its acceptance.'),
    ('RELIEVING',   'Relieving letter',                    'Employment', 'PreJoining', 'Optional', 'Upload it once you receive it.');

-- A usual starting structure. The percentages need confirmation by payroll (P-46).
INSERT INTO salary_component_master (salary_component_code, salary_component_name, component_kind, calculation, rate, display_order) VALUES
    ('BASIC',    'Basic salary',           'Earning',  'CtcPercent',   50,    10),
    ('HRA',      'House rent allowance',   'Earning',  'BasicPercent', 40,    20),
    ('SPECIAL',  'Special allowance',      'Earning',  'Balance',      NULL,  30),
    ('PF',       'Employer provident fund', 'Employer', 'BasicPercent', 12,   40),
    ('GRATUITY', 'Gratuity',               'Employer', 'BasicPercent', 4.81,  50),
    ('VARIABLE', 'Variable pay',           'Variable', 'Manual',       NULL,  60);

INSERT INTO verification_check_master (verification_check_code, verification_check_name, applies) VALUES
    ('IDENTITY', 'Identity', 'Always'), ('ADDRESS', 'Address', 'Always'), ('EDUCATION', 'Education', 'Always'), ('EMPLOYMENT', 'Previous employment', 'Always'), ('CRIMINAL', 'Criminal record', 'OnRequest');

-- Confirmed (P-02): the HR Head and then Management approve every salary. Management then approves the hire.
-- Who authorizes a letter is not decided yet (P-42): the HR Head to start with.
INSERT INTO approval_workflow (workflow_code, version_no, change_note) VALUES
    ('Salary', 1, 'Confirmed salary approval policy'), ('Hiring', 1, 'Management approval of the hire'), ('Letter', 1, 'Starting rule, to be confirmed');
INSERT INTO approval_workflow_step (workflow_id, line_no, step_no, step_name, approver_type, approver_role_id, reminder_days, escalation_days, escalation_role_id)
SELECT w.workflow_id, v.no, v.no, v.name, 'Role', (SELECT role_id FROM role_master WHERE role_code = v.role), 2, 5, (SELECT role_id FROM role_master WHERE role_code = CASE v.role WHEN 'HR_HEAD' THEN 'MANAGEMENT' ELSE 'HR_HEAD' END)
FROM (VALUES ('Salary', 1, 'HR Head', 'HR_HEAD'), ('Salary', 2, 'Management', 'MANAGEMENT'), ('Hiring', 1, 'Management', 'MANAGEMENT'), ('Letter', 1, 'HR Head', 'HR_HEAD')) v(code, no, name, role)
JOIN approval_workflow w ON w.workflow_code = v.code ORDER BY w.workflow_id, v.no;

-- Working drafts, so letters can be tested. The wording needs approval by HR and Legal (P-43).
INSERT INTO letter_template (letter_type, template_name, signatory_name, signatory_title, body) VALUES
('LOI', 'Standard letter of intent', 'Authorised Signatory', 'Human Resources',
'DRAFT WORDING, NOT YET APPROVED BY LEGAL

Ref: {{LetterNo}}
Date: {{LetterDate}}

{{CandidateName}}

# Letter of intent

Dear {{CandidateName}},

We are pleased to inform you of our intent to offer you the position of {{Designation}} in the {{Department}} department of {{Company}}, based at {{Location}}.

Your annual cost to company will be {{AnnualCtc}} ({{AnnualCtcInWords}}). The full breakdown will be part of your offer letter.

{{NoticeBuyout}}

We expect you to join on {{JoiningDate}}. Please confirm your acceptance by {{ValidUntil}}. After this date the letter is no longer valid.

This letter states our intent. The terms of employment will be set out in the offer letter, which follows your acceptance.

We look forward to welcoming you.'),
('Offer', 'Standard offer letter', 'Authorised Signatory', 'Human Resources',
'DRAFT WORDING, NOT YET APPROVED BY LEGAL

Ref: {{LetterNo}}
Date: {{LetterDate}}

{{CandidateName}}

# Offer of employment

Dear {{CandidateName}},

Further to your acceptance of our letter of intent, we are pleased to offer you employment with {{Company}} on the following terms.

- Position: {{Designation}}
- Department: {{Department}}
- Location: {{Location}}
- Employment type: {{EmploymentType}}
- Reporting to: {{ReportingManager}}
- Date of joining: {{JoiningDate}}

# Compensation

Your annual cost to company will be {{AnnualCtc}} ({{AnnualCtcInWords}}), divided as follows.

{{SalaryTable}}

{{NoticeBuyout}}

# Acceptance

Please sign and return a copy of this letter by {{ValidUntil}}. This offer depends on the documents and information you have given being correct.

We look forward to working with you.');
