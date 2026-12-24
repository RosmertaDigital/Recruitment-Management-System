-- FICTIONAL data for local evaluation. Every person here is invented. Refused outside Development.
-- Run with "RMS --seed-demo" on a freshly migrated database.

INSERT INTO designation_master (designation_code, designation_name) VALUES
    ('CEO', 'Chief Executive Officer'), ('VP', 'Vice President'), ('GM', 'General Manager'), ('MGR', 'Manager'),
    ('AM', 'Assistant Manager'), ('SSE', 'Senior Software Engineer'), ('SE', 'Software Engineer'), ('EXE', 'Executive'), ('SEXE', 'Senior Executive');
INSERT INTO grade_master (grade_code, grade_name, grade_band, grade_rank) VALUES
    ('E1', 'Executive 1', 'E', 1), ('E2', 'Executive 2', 'E', 2), ('E3', 'Executive 3', 'E', 3),
    ('M1', 'Management 1', 'M', 4), ('M2', 'Management 2', 'M', 5), ('M3', 'Management 3', 'M', 6);
INSERT INTO location_master (location_code, location_name, city, state) VALUES
    ('GGN', 'Gurugram Office', 'Gurugram', 'Haryana'), ('MUM', 'Mumbai Office', 'Mumbai', 'Maharashtra'), ('RPR', 'Raipur Site', 'Raipur', 'Chhattisgarh');

INSERT INTO business_unit_master (company_id, business_unit_code, business_unit_name)
SELECT company_id, v.code, v.name FROM company_master, (VALUES ('MOB', 'Mobility'), ('DIG', 'Digital Services')) v(code, name) WHERE company_code IN ('RTL', 'RAL');
INSERT INTO cost_centre_master (company_id, cost_centre_code, cost_centre_name, business_unit_id)
SELECT company_id, 'CC-' || business_unit_code, business_unit_name || ' Operations', business_unit_id FROM business_unit_master;
INSERT INTO department_master (company_id, department_code, department_name)
SELECT company_id, v.code, v.name FROM company_master,
    (VALUES ('IT', 'Information Technology'), ('HR', 'Human Resources'), ('FIN', 'Finance'), ('SAL', 'Sales'), ('OPS', 'Operations')) v(code, name)
WHERE company_code = 'RTL' OR (company_code = 'RAL' AND v.code IN ('HR', 'OPS')) OR (company_code = 'RDSL' AND v.code = 'IT');

-- code, name, company, department, designation, grade, location, manager code
WITH people (code, name, company, dept, title, grade, loc, manager) AS (VALUES
    ('D001', 'Aarav Mehta',      'RTL', 'OPS', 'CEO',  'M3', 'GGN', NULL),
    ('D002', 'Nisha Kapoor',     'RTL', 'HR',  'VP',   'M3', 'GGN', 'D001'),
    ('D003', 'Vikram Rao',       'RTL', 'IT',  'VP',   'M3', 'GGN', 'D001'),
    ('D004', 'Farah Khan',       'RTL', 'FIN', 'GM',   'M2', 'GGN', 'D001'),
    ('D005', 'Rohan Desai',      'RTL', 'SAL', 'GM',   'M2', 'MUM', 'D001'),
    ('D006', 'Ishita Sen',       'RTL', 'HR',  'MGR',  'M1', 'GGN', 'D002'),
    ('D007', 'Kabir Anand',      'RTL', 'HR',  'EXE',  'E2', 'GGN', 'D006'),
    ('D008', 'Meera Joshi',      'RTL', 'IT',  'MGR',  'M1', 'GGN', 'D003'),
    ('D009', 'Arjun Nair',       'RTL', 'IT',  'SSE',  'E3', 'GGN', 'D008'),
    ('D010', 'Tara Pillai',      'RTL', 'IT',  'SE',   'E2', 'GGN', 'D008'),
    ('D011', 'Dev Malhotra',     'RTL', 'IT',  'SE',   'E2', 'MUM', 'D008'),
    ('D012', 'Sana Qureshi',     'RTL', 'IT',  'SE',   'E1', 'GGN', 'D009'),
    ('D013', 'Yash Trivedi',     'RTL', 'FIN', 'AM',   'E3', 'GGN', 'D004'),
    ('D014', 'Leela Menon',      'RTL', 'FIN', 'EXE',  'E1', 'GGN', 'D013'),
    ('D015', 'Harsh Vardhan',    'RTL', 'SAL', 'AM',   'E3', 'MUM', 'D005'),
    ('D016', 'Zoya Merchant',    'RTL', 'SAL', 'SEXE', 'E2', 'MUM', 'D015'),
    ('D017', 'Nikhil Bose',      'RTL', 'SAL', 'EXE',  'E1', 'MUM', 'D015'),
    ('D018', 'Pooja Iyer',       'RTL', 'SAL', 'EXE',  'E1', 'RPR', 'D015'),
    ('D019', 'Samar Gill',       'RTL', 'OPS', 'MGR',  'M1', 'RPR', 'D001'),
    ('D020', 'Ritu Chawla',      'RTL', 'OPS', 'SEXE', 'E2', 'RPR', 'D019'),
    ('D021', 'Imran Sheikh',     'RTL', 'OPS', 'EXE',  'E1', 'RPR', 'D019'),
    ('D022', 'Gauri Shetty',     'RTL', 'OPS', 'EXE',  'E1', 'RPR', 'D019'),
    ('D023', 'Omkar Patil',      'RTL', 'OPS', 'EXE',  'E1', 'RPR', 'D020'),
    ('D101', 'Lakshmi Reddy',    'RAL', 'OPS', 'GM',   'M2', 'GGN', NULL),
    ('D102', 'Farhan Ali',       'RAL', 'OPS', 'MGR',  'M1', 'GGN', 'D101'),
    ('D103', 'Bhavna Kulkarni',  'RAL', 'HR',  'AM',   'E3', 'GGN', 'D101'),
    ('D201', 'Jai Prakash',      'RDSL', 'IT', 'MGR',  'M1', 'GGN', NULL),
    ('D202', 'Anita Dsouza',     'RDSL', 'IT', 'SE',   'E2', 'GGN', 'D201'))
INSERT INTO employee_master (company_id, employee_code, employee_name, work_email, department_id, designation_id, grade_id, location_id, employment_type_id, date_of_joining)
SELECT c.company_id, p.code, p.name, lower(replace(p.name, ' ', '.')) || '@example.com', d.department_id, g.designation_id, r.grade_id, l.location_id,
       (SELECT employment_type_id FROM employment_type_master WHERE employment_type_code = 'PERM'), DATE '2023-04-03'
FROM people p JOIN company_master c ON c.company_code = p.company JOIN department_master d ON d.company_id = c.company_id AND d.department_code = p.dept
JOIN designation_master g ON g.designation_code = p.title JOIN grade_master r ON r.grade_code = p.grade JOIN location_master l ON l.location_code = p.loc;

UPDATE employee_master e SET reporting_manager_id = m.employee_id
FROM (VALUES ('D002','D001'),('D003','D001'),('D004','D001'),('D005','D001'),('D006','D002'),('D007','D006'),('D008','D003'),('D009','D008'),('D010','D008'),
             ('D011','D008'),('D012','D009'),('D013','D004'),('D014','D013'),('D015','D005'),('D016','D015'),('D017','D015'),('D018','D015'),('D019','D001'),
             ('D020','D019'),('D021','D019'),('D022','D019'),('D023','D020'),('D102','D101'),('D103','D101'),('D202','D201')) v(code, manager)
JOIN employee_master m ON m.employee_code = v.manager WHERE e.employee_code = v.code;

-- Two departments are left without a head so the dashboard check has something to show.
UPDATE department_master d SET head_employee_id = e.employee_id
FROM (VALUES ('RTL','IT','D003'),('RTL','HR','D002'),('RTL','FIN','D004'),('RAL','OPS','D101'),('RDSL','IT','D201')) v(company, dept, head)
JOIN company_master c ON c.company_code = v.company JOIN employee_master e ON e.employee_code = v.head
WHERE d.company_id = c.company_id AND d.department_code = v.dept;
