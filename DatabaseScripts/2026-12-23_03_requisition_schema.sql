-- RMS Phase 2: approval engine, requisitions, vacancies and jobs.

-- ---------------------------------------------------------------- numbering
-- One row per company, series and year. The row lock makes numbers unique and gap-free under concurrent use.
CREATE TABLE document_counter (
    company_id  integer     NOT NULL REFERENCES company_master,
    series      varchar(10) NOT NULL,
    series_year integer     NOT NULL,
    last_number integer     NOT NULL,
    PRIMARY KEY (company_id, series, series_year)
);

-- ---------------------------------------------------------------- files
-- The content is on disk under Storage:FilesPath, outside the web folder, in a file named by file_id.
CREATE TABLE stored_file (
    file_id             uuid         PRIMARY KEY,
    company_id          integer      NOT NULL REFERENCES company_master,
    file_name           varchar(200) NOT NULL,
    content_type        varchar(100) NOT NULL,
    size_bytes          bigint       NOT NULL CHECK (size_bytes > 0),
    sha256              char(64)     NOT NULL,
    uploaded_on         timestamptz  NOT NULL DEFAULT now(),
    uploaded_by_user_id integer      NOT NULL REFERENCES user_master,
    CONSTRAINT uq_stored_file_company UNIQUE (company_id, file_id)
);

-- Does this user hold this role in this company, for this department? Asked by inboxes, decisions and notifications.
CREATE FUNCTION user_holds_role(p_user_id integer, p_role_id integer, p_company_id integer, p_department_id integer) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT 1 FROM user_role_assignment a JOIN role_master r ON r.role_id = a.role_id JOIN user_master u ON u.user_id = a.user_id
        WHERE a.user_id = p_user_id AND a.role_id = p_role_id AND r.is_active AND u.is_active
          AND (a.company_id IS NULL OR a.company_id = p_company_id)
          AND (a.all_departments OR EXISTS (SELECT 1 FROM user_role_department d WHERE d.assignment_id = a.assignment_id AND d.department_id = p_department_id)))
$$;

-- ---------------------------------------------------------------- masters (company_id NULL = shared by the group)
CREATE TABLE job_description_master (
    job_description_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id           integer REFERENCES company_master,
    job_description_code varchar(20)  NOT NULL,
    job_description_name varchar(150) NOT NULL,
    description          varchar(8000) NOT NULL,
    qualification        varchar(300),
    skills               varchar(500),
    is_active            boolean      NOT NULL DEFAULT true,
    created_on           timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id   integer REFERENCES user_master,
    updated_on           timestamptz,
    updated_by_user_id   integer REFERENCES user_master,
    row_version          integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_job_description_code ON job_description_master (coalesce(company_id, 0), lower(job_description_code));
CREATE UNIQUE INDEX ux_job_description_name ON job_description_master (coalesce(company_id, 0), lower(job_description_name));

CREATE TABLE recruitment_source_master (
    recruitment_source_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id              integer REFERENCES company_master,
    recruitment_source_code varchar(20)  NOT NULL,
    recruitment_source_name varchar(150) NOT NULL,
    is_active               boolean      NOT NULL DEFAULT true,
    created_on              timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id      integer REFERENCES user_master,
    updated_on              timestamptz,
    updated_by_user_id      integer REFERENCES user_master,
    row_version             integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_recruitment_source_code ON recruitment_source_master (coalesce(company_id, 0), lower(recruitment_source_code));
CREATE UNIQUE INDEX ux_recruitment_source_name ON recruitment_source_master (coalesce(company_id, 0), lower(recruitment_source_name));

-- ---------------------------------------------------------------- approval engine: definitions
-- A published version never changes. Editing publishes a new one; requests keep the version they started with.
CREATE TABLE approval_workflow (
    workflow_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workflow_code      varchar(40)  NOT NULL,
    version_no         integer      NOT NULL,
    is_current         boolean      NOT NULL DEFAULT true,
    change_note        varchar(300) NOT NULL,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    CONSTRAINT uq_approval_workflow_version UNIQUE (workflow_code, version_no)
);
CREATE UNIQUE INDEX ux_approval_workflow_current ON approval_workflow (workflow_code) WHERE is_current;

-- Steps with the same step_no run in parallel, and all of them must approve.
CREATE TABLE approval_workflow_step (
    step_id            integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workflow_id        integer      NOT NULL REFERENCES approval_workflow,
    line_no            integer      NOT NULL,
    step_no            integer      NOT NULL CHECK (step_no > 0),
    step_name          varchar(100) NOT NULL,
    approver_type      varchar(20)  NOT NULL CHECK (approver_type IN ('ReportingManager', 'DepartmentHead', 'Role')),
    approver_role_id   integer REFERENCES role_master,
    match_all          boolean      NOT NULL DEFAULT false, -- With conditions: every one, or any one, must hold
    reminder_days      integer CHECK (reminder_days BETWEEN 1 AND 60),
    escalation_days    integer CHECK (escalation_days BETWEEN 1 AND 90),
    escalation_role_id integer REFERENCES role_master,
    CONSTRAINT uq_approval_step_line UNIQUE (workflow_id, line_no),
    CONSTRAINT ck_approval_step_role CHECK ((approver_type = 'Role') = (approver_role_id IS NOT NULL)),
    CONSTRAINT ck_approval_step_escalation CHECK ((escalation_days IS NULL) = (escalation_role_id IS NULL))
);

CREATE TABLE approval_step_condition (
    step_id        integer     NOT NULL REFERENCES approval_workflow_step,
    line_no        integer     NOT NULL,
    fact_code      varchar(40) NOT NULL,
    operator       varchar(2)  NOT NULL CHECK (operator IN ('=', '<>', '>', '>=', '<', '<=')),
    compared_value varchar(60) NOT NULL,
    PRIMARY KEY (step_id, line_no)
);

CREATE FUNCTION approval_definition_is_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'A published approval workflow cannot be changed. Publish a new version.';
END $$;
CREATE TRIGGER tr_approval_step_immutable BEFORE UPDATE OR DELETE ON approval_workflow_step
    FOR EACH ROW EXECUTE FUNCTION approval_definition_is_immutable();
CREATE TRIGGER tr_approval_condition_immutable BEFORE UPDATE OR DELETE ON approval_step_condition
    FOR EACH ROW EXECUTE FUNCTION approval_definition_is_immutable();

-- ---------------------------------------------------------------- approval engine: requests
-- One row each time a document is submitted, so a resubmission keeps the earlier round.
CREATE TABLE approval_request (
    request_id            integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id            integer      NOT NULL REFERENCES company_master,
    department_id         integer      NOT NULL,
    document_type         varchar(40)  NOT NULL,
    document_id           integer      NOT NULL,
    document_title        varchar(300) NOT NULL,
    document_url          varchar(200) NOT NULL CHECK (document_url LIKE '/%' AND document_url NOT LIKE '//%'),
    workflow_id           integer      NOT NULL REFERENCES approval_workflow,
    status                varchar(20)  NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Approved', 'Rejected', 'SentBack', 'Cancelled')),
    requester_employee_id integer      NOT NULL REFERENCES employee_master,
    submitted_by_user_id  integer      NOT NULL REFERENCES user_master,
    submitted_on          timestamptz  NOT NULL DEFAULT now(),
    completed_on          timestamptz,
    CONSTRAINT fk_approval_request_department FOREIGN KEY (company_id, department_id) REFERENCES department_master (company_id, department_id),
    CONSTRAINT ck_approval_request_completed CHECK ((status = 'Pending') = (completed_on IS NULL))
);
CREATE UNIQUE INDEX ux_approval_request_pending ON approval_request (document_type, document_id) WHERE status = 'Pending';
CREATE INDEX ix_approval_request_document ON approval_request (document_type, document_id, request_id);
CREATE INDEX ix_approval_request_company ON approval_request (company_id, status);

CREATE TABLE approval_task (
    task_id              integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    request_id           integer      NOT NULL REFERENCES approval_request,
    step_id              integer      NOT NULL REFERENCES approval_workflow_step,
    step_no              integer      NOT NULL,
    step_name            varchar(100) NOT NULL,
    -- A named person, or anyone who holds a role in the company when the decision is made.
    approver_employee_id integer REFERENCES employee_master,
    approver_role_id     integer REFERENCES role_master,
    status               varchar(20)  NOT NULL DEFAULT 'Waiting' CHECK (status IN ('Waiting', 'Pending', 'Approved', 'Rejected', 'SentBack', 'Covered', 'Cancelled')),
    activated_on         timestamptz,
    decided_on           timestamptz,
    decided_by_user_id   integer REFERENCES user_master,
    comments             varchar(1000),
    last_reminded_on     timestamptz,
    reminder_count       integer      NOT NULL DEFAULT 0,
    escalated_on         timestamptz,
    CONSTRAINT ck_approval_task_approver CHECK (num_nonnulls(approver_employee_id, approver_role_id) = 1),
    CONSTRAINT ck_approval_task_decision CHECK ((status IN ('Approved', 'Rejected', 'SentBack', 'Covered')) = (decided_by_user_id IS NOT NULL AND decided_on IS NOT NULL)),
    CONSTRAINT ck_approval_task_reason CHECK (status NOT IN ('Rejected', 'SentBack') OR comments IS NOT NULL)
);
CREATE INDEX ix_approval_task_request ON approval_task (request_id, step_no);
CREATE INDEX ix_approval_task_employee ON approval_task (approver_employee_id, status);
CREATE INDEX ix_approval_task_role ON approval_task (approver_role_id, status);

-- Moving a pending approval to someone else is a decision of its own, so it keeps its own history.
CREATE TABLE approval_reassignment (
    reassignment_id     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    task_id             integer      NOT NULL REFERENCES approval_task,
    from_employee_id    integer      NOT NULL REFERENCES employee_master,
    to_employee_id      integer      NOT NULL REFERENCES employee_master,
    reason              varchar(500) NOT NULL,
    reassigned_on       timestamptz  NOT NULL DEFAULT now(),
    reassigned_by_user_id integer    NOT NULL REFERENCES user_master
);
CREATE INDEX ix_approval_reassignment_task ON approval_reassignment (task_id);

-- ---------------------------------------------------------------- requisitions
CREATE TABLE requisition (
    requisition_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id            integer      NOT NULL REFERENCES company_master,
    requisition_no        varchar(50), -- Given at first submission
    hiring_type           varchar(20)  NOT NULL CHECK (hiring_type IN ('New', 'Replacement')),
    -- The person who needs the hire. created_by_user_id is whoever typed it in, for example HR.
    requester_employee_id integer      NOT NULL REFERENCES employee_master,
    department_id         integer      NOT NULL,
    designation_id        integer      NOT NULL REFERENCES designation_master,
    business_unit_id      integer,
    cost_centre_id        integer,
    grade_id              integer REFERENCES grade_master,
    location_id           integer REFERENCES location_master,
    employment_type_id    integer REFERENCES employment_type_master,
    position_manager_id   integer REFERENCES employee_master,
    vacancies             integer      NOT NULL CHECK (vacancies BETWEEN 1 AND 500),
    budget_ctc            numeric(14,2) CHECK (budget_ctc > 0), -- Annual, for one vacancy
    min_experience        numeric(4,1) CHECK (min_experience BETWEEN 0 AND 60),
    max_experience        numeric(4,1) CHECK (max_experience BETWEEN 0 AND 60),
    qualification         varchar(300),
    skills                varchar(500),
    job_description_id    integer REFERENCES job_description_master,
    job_description       varchar(8000),
    jd_file_id            uuid,
    justification         varchar(2000),
    replaced_employee_id  integer REFERENCES employee_master,
    -- Copied at first submission: routing must not change if the employee record is edited later.
    last_working_date     date,
    status                varchar(20)  NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft', 'Pending', 'Clarification', 'Approved', 'PartlyClosed', 'Closed', 'Rejected', 'Cancelled')),
    first_submitted_on    timestamptz,
    approved_on           timestamptz,
    unfilled_reminded_on  timestamptz,
    created_on            timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id    integer      NOT NULL REFERENCES user_master,
    updated_on            timestamptz,
    updated_by_user_id    integer REFERENCES user_master,
    row_version           integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_requisition_company UNIQUE (company_id, requisition_id),
    CONSTRAINT fk_requisition_department    FOREIGN KEY (company_id, department_id)    REFERENCES department_master (company_id, department_id),
    CONSTRAINT fk_requisition_business_unit FOREIGN KEY (company_id, business_unit_id) REFERENCES business_unit_master (company_id, business_unit_id),
    CONSTRAINT fk_requisition_cost_centre   FOREIGN KEY (company_id, cost_centre_id)   REFERENCES cost_centre_master (company_id, cost_centre_id),
    CONSTRAINT fk_requisition_file          FOREIGN KEY (company_id, jd_file_id)       REFERENCES stored_file (company_id, file_id),
    CONSTRAINT ck_requisition_experience CHECK (max_experience >= min_experience),
    CONSTRAINT ck_requisition_replacement CHECK (CASE hiring_type WHEN 'New' THEN replaced_employee_id IS NULL ELSE vacancies = 1 END),
    -- It may be incomplete while someone is writing or correcting it. Nothing incomplete can ever be approved.
    CONSTRAINT ck_requisition_complete CHECK (status IN ('Draft', 'Clarification', 'Cancelled') OR (
        requisition_no IS NOT NULL AND first_submitted_on IS NOT NULL AND location_id IS NOT NULL AND employment_type_id IS NOT NULL AND budget_ctc IS NOT NULL
        AND min_experience IS NOT NULL AND qualification IS NOT NULL AND skills IS NOT NULL AND justification IS NOT NULL
        AND (job_description IS NOT NULL OR jd_file_id IS NOT NULL)
        AND (hiring_type = 'New' OR (replaced_employee_id IS NOT NULL AND last_working_date IS NOT NULL)))),
    CONSTRAINT ck_requisition_numbered CHECK (requisition_no IS NOT NULL OR status IN ('Draft', 'Cancelled')),
    CONSTRAINT ck_requisition_approved CHECK (status NOT IN ('Approved', 'PartlyClosed', 'Closed') OR approved_on IS NOT NULL)
);
CREATE UNIQUE INDEX ux_requisition_no ON requisition (requisition_no);
CREATE INDEX ix_requisition_company ON requisition (company_id, status, requisition_id DESC);
CREATE INDEX ix_requisition_department ON requisition (department_id);
CREATE INDEX ix_requisition_requester ON requisition (requester_employee_id);
CREATE INDEX ix_requisition_creator ON requisition (created_by_user_id);
-- One person leaves once: two live requisitions for the same replacement would hire twice.
CREATE UNIQUE INDEX ux_requisition_replaced ON requisition (replaced_employee_id) WHERE status NOT IN ('Draft', 'Rejected', 'Cancelled');

-- One row per approved position. A position is in exactly one state, so counts always add up and can never go negative.
CREATE TABLE vacancy (
    vacancy_id     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id     integer      NOT NULL,
    requisition_id integer      NOT NULL,
    vacancy_no     integer      NOT NULL CHECK (vacancy_no > 0),
    status         varchar(20)  NOT NULL DEFAULT 'Open' CHECK (status IN ('Open', 'Reserved', 'Filled', 'Closed')), -- Reserved = offer accepted
    status_on      timestamptz  NOT NULL DEFAULT now(),
    CONSTRAINT uq_vacancy_no UNIQUE (requisition_id, vacancy_no),
    CONSTRAINT fk_vacancy_requisition FOREIGN KEY (company_id, requisition_id) REFERENCES requisition (company_id, requisition_id)
);

-- Closing and reopening positions, with the reason.
CREATE TABLE requisition_closure (
    closure_id         integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    requisition_id     integer      NOT NULL REFERENCES requisition,
    action             varchar(10)  NOT NULL CHECK (action IN ('Closed', 'Reopened')),
    vacancies          integer      NOT NULL CHECK (vacancies > 0),
    reason             varchar(500) NOT NULL,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master
);
CREATE INDEX ix_requisition_closure ON requisition_closure (requisition_id);

-- A change to an approved requisition. The requisition keeps its approved values until this is approved too.
CREATE TABLE requisition_amendment (
    amendment_id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    requisition_id         integer      NOT NULL REFERENCES requisition,
    amendment_no           integer      NOT NULL,
    status                 varchar(20)  NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Clarification', 'Approved', 'Rejected', 'Cancelled')),
    reason                 varchar(1000) NOT NULL,
    old_vacancies          integer      NOT NULL,
    new_vacancies          integer      NOT NULL CHECK (new_vacancies BETWEEN 1 AND 500),
    old_budget_ctc         numeric(14,2) NOT NULL,
    new_budget_ctc         numeric(14,2) NOT NULL CHECK (new_budget_ctc > 0),
    old_grade_id           integer REFERENCES grade_master,
    new_grade_id           integer REFERENCES grade_master,
    old_location_id        integer      NOT NULL REFERENCES location_master,
    new_location_id        integer      NOT NULL REFERENCES location_master,
    old_employment_type_id integer      NOT NULL REFERENCES employment_type_master,
    new_employment_type_id integer      NOT NULL REFERENCES employment_type_master,
    created_on             timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id     integer      NOT NULL REFERENCES user_master,
    completed_on           timestamptz,
    row_version            integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_requisition_amendment_no UNIQUE (requisition_id, amendment_no),
    CONSTRAINT ck_requisition_amendment_vacancies CHECK (new_vacancies >= old_vacancies), -- Fewer positions is a closure
    CONSTRAINT ck_requisition_amendment_changes CHECK ((new_vacancies, new_budget_ctc, new_location_id, new_employment_type_id, coalesce(new_grade_id, 0))
        <> (old_vacancies, old_budget_ctc, old_location_id, old_employment_type_id, coalesce(old_grade_id, 0)))
);
CREATE UNIQUE INDEX ux_requisition_amendment_live ON requisition_amendment (requisition_id) WHERE status IN ('Pending', 'Clarification');

-- ---------------------------------------------------------------- jobs
CREATE TABLE job (
    job_id             integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer      NOT NULL,
    requisition_id     integer      NOT NULL,
    job_no             varchar(50)  NOT NULL,
    job_title          varchar(150) NOT NULL,
    job_description    varchar(8000),
    jd_file_id         uuid,
    min_experience     numeric(4,1) NOT NULL CHECK (min_experience BETWEEN 0 AND 60),
    max_experience     numeric(4,1) CHECK (max_experience BETWEEN 0 AND 60),
    qualification      varchar(300) NOT NULL,
    skills             varchar(500) NOT NULL,
    min_salary         numeric(14,2) CHECK (min_salary > 0),
    max_salary         numeric(14,2) CHECK (max_salary > 0),
    is_internal        boolean      NOT NULL DEFAULT false, -- Shown to employees under Internal openings while open
    status             varchar(20)  NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'Open', 'OnHold', 'Closed', 'Cancelled')),
    status_reason      varchar(500),
    opened_on          timestamptz,
    closed_on          timestamptz,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1,
    CONSTRAINT fk_job_requisition FOREIGN KEY (company_id, requisition_id) REFERENCES requisition (company_id, requisition_id),
    CONSTRAINT fk_job_file FOREIGN KEY (company_id, jd_file_id) REFERENCES stored_file (company_id, file_id),
    CONSTRAINT ck_job_description CHECK (job_description IS NOT NULL OR jd_file_id IS NOT NULL),
    CONSTRAINT ck_job_experience CHECK (max_experience >= min_experience),
    CONSTRAINT ck_job_salary CHECK (max_salary >= min_salary),
    CONSTRAINT ck_job_reason CHECK (status NOT IN ('OnHold', 'Closed', 'Cancelled') OR status_reason IS NOT NULL),
    CONSTRAINT ck_job_opened CHECK (status NOT IN ('Open', 'OnHold') OR opened_on IS NOT NULL)
);
CREATE UNIQUE INDEX ux_job_no ON job (job_no);
-- One live job per requisition. After a cancelled job, a new one may be created.
CREATE UNIQUE INDEX ux_job_requisition ON job (requisition_id) WHERE status <> 'Cancelled';
CREATE INDEX ix_job_company ON job (company_id, status, job_id DESC);

CREATE TABLE job_recruiter (
    job_id              integer     NOT NULL REFERENCES job,
    user_id             integer     NOT NULL REFERENCES user_master,
    assigned_on         timestamptz NOT NULL DEFAULT now(),
    assigned_by_user_id integer     NOT NULL REFERENCES user_master,
    PRIMARY KEY (job_id, user_id)
);
CREATE INDEX ix_job_recruiter_user ON job_recruiter (user_id);

CREATE TABLE job_source (
    job_id                integer NOT NULL REFERENCES job,
    recruitment_source_id integer NOT NULL REFERENCES recruitment_source_master,
    PRIMARY KEY (job_id, recruitment_source_id)
);
