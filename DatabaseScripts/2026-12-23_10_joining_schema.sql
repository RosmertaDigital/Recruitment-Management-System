-- RMS Phase 5: joining, handover to HRMS, recruitment costs.

-- ---------------------------------------------------------------- the last stage of an application
ALTER TABLE application DROP CONSTRAINT application_status_check;
ALTER TABLE application ADD CONSTRAINT application_status_check CHECK (status IN ('Applied', 'ResumeScreening', 'Clarification', 'HrScreening',
    'Interview', 'FinalSelection', 'Selected', 'Joined', 'Backup', 'OnHold', 'Rejected', 'Withdrawn'));
-- Nobody joins without a position.
ALTER TABLE application ADD CONSTRAINT ck_application_joined CHECK (status <> 'Joined' OR vacancy_id IS NOT NULL);

ALTER TABLE candidate_event DROP CONSTRAINT candidate_event_event_type_check;
ALTER TABLE candidate_event ADD CONSTRAINT candidate_event_event_type_check CHECK (event_type IN ('Candidate', 'Resume', 'Consent', 'Note', 'Stage', 'Screening', 'Interview',
    'Feedback', 'Selection', 'Override', 'Assignment', 'Document', 'Salary', 'Hiring', 'Offer', 'Verification', 'Joining'));

-- ---------------------------------------------------------------- masters (company_id NULL = shared by the group)
CREATE TABLE joining_task_master (
    joining_task_id    integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master,
    joining_task_code  varchar(20)  NOT NULL,
    joining_task_name  varchar(150) NOT NULL,
    responsible        varchar(100), -- Who does it, for example IT
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_joining_task_code ON joining_task_master (coalesce(company_id, 0), lower(joining_task_code));
CREATE UNIQUE INDEX ux_joining_task_name ON joining_task_master (coalesce(company_id, 0), lower(joining_task_name));

CREATE TABLE cost_type_master (
    cost_type_id       integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master,
    cost_type_code     varchar(20)  NOT NULL,
    cost_type_name     varchar(150) NOT NULL,
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_cost_type_code ON cost_type_master (coalesce(company_id, 0), lower(cost_type_code));
CREATE UNIQUE INDEX ux_cost_type_name ON cost_type_master (coalesce(company_id, 0), lower(cost_type_name));

-- ---------------------------------------------------------------- joining
-- Created when the candidate accepts the offer letter. A second offer after a no-show is a new row.
CREATE TABLE joining (
    joining_id                integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id                integer      NOT NULL,
    application_id            integer      NOT NULL,
    letter_id                 integer      NOT NULL,
    status                    varchar(20)  NOT NULL DEFAULT 'Planned' CHECK (status IN ('Planned', 'Joined', 'NoShow', 'Cancelled')),
    offered_date              date         NOT NULL, -- As written in the offer letter
    joining_date              date         NOT NULL, -- As agreed now
    date_confirmed_on         timestamptz,           -- The candidate confirmed joining_date
    joined_on                 date,
    override_reason           varchar(500),          -- Confirmed although documents were missing
    ended_reason              varchar(500),
    employee_id               integer,
    handed_over_on            timestamptz,           -- Entered in HRMS
    handed_over_by_user_id    integer REFERENCES user_master,
    last_reminded_on          timestamptz,
    created_on                timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id        integer      NOT NULL REFERENCES user_master,
    updated_on                timestamptz,
    updated_by_user_id        integer REFERENCES user_master,
    row_version               integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_joining_company UNIQUE (company_id, joining_id),
    CONSTRAINT fk_joining_letter FOREIGN KEY (company_id, application_id, letter_id) REFERENCES offer_letter (company_id, application_id, letter_id),
    CONSTRAINT fk_joining_employee FOREIGN KEY (company_id, employee_id) REFERENCES employee_master (company_id, employee_id),
    CONSTRAINT ck_joining_joined CHECK ((status = 'Joined') = (joined_on IS NOT NULL)),
    CONSTRAINT ck_joining_after CHECK (status = 'Joined' OR num_nonnulls(override_reason, employee_id, handed_over_on) = 0),
    CONSTRAINT ck_joining_handed_over CHECK (num_nonnulls(handed_over_on, handed_over_by_user_id) IN (0, 2)),
    CONSTRAINT ck_joining_no_show CHECK (status <> 'NoShow' OR ended_reason IS NOT NULL)
);
-- One application joins once, whatever two people click at the same moment.
CREATE UNIQUE INDEX ux_joining_live ON joining (application_id) WHERE status IN ('Planned', 'Joined');
CREATE UNIQUE INDEX ux_joining_employee ON joining (employee_id);
CREATE INDEX ix_joining_application ON joining (application_id, joining_id DESC);
CREATE INDEX ix_joining_company ON joining (company_id, status, joining_date);

CREATE TABLE joining_deferral (
    deferral_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    joining_id         integer      NOT NULL REFERENCES joining,
    old_date           date         NOT NULL,
    new_date           date         NOT NULL,
    asked_by           varchar(20)  NOT NULL CHECK (asked_by IN ('Candidate', 'Company')),
    reason             varchar(500) NOT NULL,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master,
    CONSTRAINT ck_joining_deferral_date CHECK (new_date <> old_date)
);
CREATE INDEX ix_joining_deferral ON joining_deferral (joining_id);
CREATE TRIGGER tr_joining_deferral_append_only BEFORE UPDATE OR DELETE ON joining_deferral FOR EACH ROW EXECUTE FUNCTION is_append_only();

-- Copied from the master, so changing the checklist never changes a running joining.
CREATE TABLE joining_item (
    joining_id      integer      NOT NULL REFERENCES joining,
    line_no         integer      NOT NULL,
    item_name       varchar(150) NOT NULL,
    responsible     varchar(100),
    done_on         timestamptz,
    done_by_user_id integer REFERENCES user_master,
    PRIMARY KEY (joining_id, line_no),
    CONSTRAINT ck_joining_item_done CHECK (num_nonnulls(done_on, done_by_user_id) IN (0, 2))
);

-- A person who joined has joined. Reports, the vacancy and the employee record rely on it.
CREATE FUNCTION joining_is_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.status <> 'Planned' AND (NEW.status, NEW.joined_on, NEW.application_id) IS DISTINCT FROM (OLD.status, OLD.joined_on, OLD.application_id) THEN
        RAISE EXCEPTION 'A completed joining cannot be changed.';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER tr_joining_final BEFORE UPDATE ON joining FOR EACH ROW EXECUTE FUNCTION joining_is_final();

-- ---------------------------------------------------------------- what HRMS needs to know about a new joiner
-- The agreed shape for a later integration. It holds no salary, identity or bank data.
CREATE VIEW hrms_new_joiner AS
SELECT g.joining_id, g.company_id, r.department_id, a.application_id, m.company_code, a.application_no, e.employee_code, c.full_name, c.email, c.mobile, g.joined_on,
       d.department_code, d.department_name, s.designation_code, s.designation_name, y.grade_code, l.location_code, l.location_name, t.employment_type_code,
       b.business_unit_code, n.cost_centre_code, w.employee_code AS reporting_manager_code, w.employee_name AS reporting_manager_name,
       r.requisition_no, r.hiring_type, x.employee_code AS replaced_employee_code, o.recruitment_source_name, g.handed_over_on
FROM joining g JOIN application a USING (application_id) JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN requisition r USING (requisition_id)
JOIN company_master m ON m.company_id = g.company_id JOIN department_master d ON d.department_id = r.department_id JOIN designation_master s ON s.designation_id = r.designation_id
JOIN recruitment_source_master o ON o.recruitment_source_id = a.recruitment_source_id
JOIN employee_master w ON w.employee_id = coalesce(r.position_manager_id, r.requester_employee_id)
LEFT JOIN employee_master e ON e.employee_id = g.employee_id LEFT JOIN grade_master y ON y.grade_id = r.grade_id LEFT JOIN location_master l ON l.location_id = r.location_id
LEFT JOIN employment_type_master t ON t.employment_type_id = r.employment_type_id LEFT JOIN business_unit_master b ON b.business_unit_id = r.business_unit_id
LEFT JOIN cost_centre_master n ON n.cost_centre_id = r.cost_centre_id LEFT JOIN employee_master x ON x.employee_id = r.replaced_employee_id
WHERE g.status = 'Joined';

-- ---------------------------------------------------------------- recruitment costs
CREATE TABLE recruitment_cost (
    cost_id               integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id            integer       NOT NULL REFERENCES company_master,
    cost_type_id          integer       NOT NULL REFERENCES cost_type_master,
    cost_date             date          NOT NULL,
    amount                numeric(14,2) NOT NULL CHECK (amount > 0),
    job_id                integer, -- Empty: for the company as a whole, such as a portal subscription
    recruitment_source_id integer REFERENCES recruitment_source_master,
    description           varchar(500)  NOT NULL,
    removed_on            timestamptz, -- Entered by mistake: out of every report, but still on record
    removed_by_user_id    integer REFERENCES user_master,
    removed_reason        varchar(500),
    created_on            timestamptz   NOT NULL DEFAULT now(),
    created_by_user_id    integer       NOT NULL REFERENCES user_master,
    updated_on            timestamptz,
    updated_by_user_id    integer REFERENCES user_master,
    row_version           integer       NOT NULL DEFAULT 1,
    CONSTRAINT fk_recruitment_cost_job FOREIGN KEY (company_id, job_id) REFERENCES job (company_id, job_id),
    CONSTRAINT ck_recruitment_cost_removed CHECK (num_nonnulls(removed_on, removed_by_user_id, removed_reason) IN (0, 3))
);
CREATE INDEX ix_recruitment_cost ON recruitment_cost (company_id, cost_date) WHERE removed_on IS NULL;
