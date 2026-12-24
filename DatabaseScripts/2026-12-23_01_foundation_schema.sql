-- RMS Phase 1: identity, access, organization masters, audit and notifications.
-- Applied by "RMS --migrate" inside one transaction. Do not edit after it has been applied.

-- ---------------------------------------------------------------- users
CREATE TABLE user_master (
    user_id              integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_name            varchar(100) NOT NULL,
    full_name            varchar(150) NOT NULL,
    email                varchar(200) NOT NULL,
    password_hash        text         NOT NULL,
    must_change_password boolean      NOT NULL DEFAULT true,
    password_changed_on  timestamptz,
    failed_login_count   integer      NOT NULL DEFAULT 0,
    locked_until         timestamptz,
    last_login_on        timestamptz,
    employee_id          integer,
    is_active            boolean      NOT NULL DEFAULT true,
    created_on           timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id   integer REFERENCES user_master,
    updated_on           timestamptz,
    updated_by_user_id   integer REFERENCES user_master,
    row_version          integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_user_master_user_name ON user_master (lower(user_name));
CREATE UNIQUE INDEX ux_user_master_email     ON user_master (lower(email));
CREATE UNIQUE INDEX ux_user_master_employee  ON user_master (employee_id) WHERE employee_id IS NOT NULL;

-- ---------------------------------------------------------------- company scoped masters
CREATE TABLE company_master (
    company_id         integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_code       varchar(20)  NOT NULL,
    company_name       varchar(250) NOT NULL,
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_company_master_code ON company_master (lower(company_code));
CREATE UNIQUE INDEX ux_company_master_name ON company_master (lower(company_name));

CREATE TABLE business_unit_master (
    business_unit_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer      NOT NULL REFERENCES company_master,
    business_unit_code varchar(20)  NOT NULL,
    business_unit_name varchar(150) NOT NULL,
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_business_unit_company UNIQUE (company_id, business_unit_id)
);
CREATE UNIQUE INDEX ux_business_unit_code ON business_unit_master (company_id, lower(business_unit_code));
CREATE UNIQUE INDEX ux_business_unit_name ON business_unit_master (company_id, lower(business_unit_name));

CREATE TABLE cost_centre_master (
    cost_centre_id     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer      NOT NULL REFERENCES company_master,
    cost_centre_code   varchar(20)  NOT NULL,
    cost_centre_name   varchar(150) NOT NULL,
    business_unit_id   integer,
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_cost_centre_company UNIQUE (company_id, cost_centre_id),
    -- Composite keys make a cross-company link impossible, whatever the application does.
    CONSTRAINT fk_cost_centre_business_unit FOREIGN KEY (company_id, business_unit_id)
        REFERENCES business_unit_master (company_id, business_unit_id)
);
CREATE UNIQUE INDEX ux_cost_centre_code ON cost_centre_master (company_id, lower(cost_centre_code));
CREATE UNIQUE INDEX ux_cost_centre_name ON cost_centre_master (company_id, lower(cost_centre_name));

CREATE TABLE department_master (
    department_id      integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer      NOT NULL REFERENCES company_master,
    department_code    varchar(20)  NOT NULL,
    department_name    varchar(150) NOT NULL,
    head_employee_id   integer,
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_department_company UNIQUE (company_id, department_id)
);
CREATE UNIQUE INDEX ux_department_code ON department_master (company_id, lower(department_code));
CREATE UNIQUE INDEX ux_department_name ON department_master (company_id, lower(department_name));

-- ---------------------------------------------------------------- masters shared by the group (company_id NULL) or specific to one company
CREATE TABLE designation_master (
    designation_id     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master,
    designation_code   varchar(20)  NOT NULL,
    designation_name   varchar(150) NOT NULL,
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_designation_code ON designation_master (coalesce(company_id, 0), lower(designation_code));
CREATE UNIQUE INDEX ux_designation_name ON designation_master (coalesce(company_id, 0), lower(designation_name));

CREATE TABLE grade_master (
    grade_id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master,
    grade_code         varchar(20)  NOT NULL,
    grade_name         varchar(150) NOT NULL,
    grade_band         varchar(1) CHECK (grade_band IN ('E', 'M')),
    grade_rank         integer CHECK (grade_rank BETWEEN 1 AND 999),
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_grade_code ON grade_master (coalesce(company_id, 0), lower(grade_code));
CREATE UNIQUE INDEX ux_grade_name ON grade_master (coalesce(company_id, 0), lower(grade_name));

CREATE TABLE location_master (
    location_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master,
    location_code      varchar(20)  NOT NULL,
    location_name      varchar(150) NOT NULL,
    city               varchar(100),
    state              varchar(100),
    address            varchar(500),
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_location_code ON location_master (coalesce(company_id, 0), lower(location_code));
CREATE UNIQUE INDEX ux_location_name ON location_master (coalesce(company_id, 0), lower(location_name));

CREATE TABLE employment_type_master (
    employment_type_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id           integer REFERENCES company_master,
    employment_type_code varchar(20)  NOT NULL,
    employment_type_name varchar(150) NOT NULL,
    is_active            boolean      NOT NULL DEFAULT true,
    created_on           timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id   integer REFERENCES user_master,
    updated_on           timestamptz,
    updated_by_user_id   integer REFERENCES user_master,
    row_version          integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_employment_type_code ON employment_type_master (coalesce(company_id, 0), lower(employment_type_code));
CREATE UNIQUE INDEX ux_employment_type_name ON employment_type_master (coalesce(company_id, 0), lower(employment_type_name));

-- ---------------------------------------------------------------- employees and reporting hierarchy
CREATE TABLE employee_master (
    employee_id          integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id           integer      NOT NULL REFERENCES company_master,
    employee_code        varchar(30)  NOT NULL,
    employee_name        varchar(150) NOT NULL,
    work_email           varchar(200),
    mobile               varchar(20),
    business_unit_id     integer,
    cost_centre_id       integer,
    department_id        integer      NOT NULL,
    designation_id       integer      NOT NULL REFERENCES designation_master,
    grade_id             integer REFERENCES grade_master,
    location_id          integer REFERENCES location_master,
    employment_type_id   integer REFERENCES employment_type_master,
    -- A manager may belong to another group company.
    reporting_manager_id integer REFERENCES employee_master,
    date_of_joining      date,
    last_working_date    date,
    is_active            boolean      NOT NULL DEFAULT true,
    created_on           timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id   integer REFERENCES user_master,
    updated_on           timestamptz,
    updated_by_user_id   integer REFERENCES user_master,
    row_version          integer      NOT NULL DEFAULT 1,
    CONSTRAINT ck_employee_not_own_manager CHECK (reporting_manager_id <> employee_id),
    CONSTRAINT ck_employee_dates CHECK (last_working_date >= date_of_joining),
    CONSTRAINT fk_employee_department    FOREIGN KEY (company_id, department_id)    REFERENCES department_master (company_id, department_id),
    CONSTRAINT fk_employee_business_unit FOREIGN KEY (company_id, business_unit_id) REFERENCES business_unit_master (company_id, business_unit_id),
    CONSTRAINT fk_employee_cost_centre   FOREIGN KEY (company_id, cost_centre_id)   REFERENCES cost_centre_master (company_id, cost_centre_id)
);
CREATE UNIQUE INDEX ux_employee_code ON employee_master (company_id, lower(employee_code));
CREATE UNIQUE INDEX ux_employee_work_email ON employee_master (lower(work_email)) WHERE work_email IS NOT NULL;
CREATE INDEX ix_employee_company_name   ON employee_master (company_id, employee_name);
CREATE INDEX ix_employee_department     ON employee_master (department_id);
CREATE INDEX ix_employee_manager        ON employee_master (reporting_manager_id);
CREATE INDEX ix_employee_designation    ON employee_master (designation_id);

ALTER TABLE department_master ADD CONSTRAINT fk_department_head FOREIGN KEY (head_employee_id) REFERENCES employee_master;
CREATE INDEX ix_department_head ON department_master (head_employee_id);
ALTER TABLE user_master ADD CONSTRAINT fk_user_employee FOREIGN KEY (employee_id) REFERENCES employee_master;

-- ---------------------------------------------------------------- roles, permissions and access
CREATE TABLE role_master (
    role_id            integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    role_code          varchar(40)  NOT NULL,
    role_name          varchar(100) NOT NULL,
    description        varchar(300),
    is_super_admin     boolean      NOT NULL DEFAULT false, -- Holds every permission, including ones added later.
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_role_code ON role_master (lower(role_code));
CREATE UNIQUE INDEX ux_role_name ON role_master (lower(role_name));

CREATE TABLE permission_master (
    permission_code varchar(60)  PRIMARY KEY,
    module_name     varchar(60)  NOT NULL,
    permission_name varchar(100) NOT NULL,
    description     varchar(250) NOT NULL,
    display_order   integer      NOT NULL
);

CREATE TABLE role_permission (
    role_id         integer     NOT NULL REFERENCES role_master,
    permission_code varchar(60) NOT NULL REFERENCES permission_master,
    PRIMARY KEY (role_id, permission_code)
);

-- One row = "this user holds this role in this company". company_id NULL = every company, including future ones.
CREATE TABLE user_role_assignment (
    assignment_id      integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id            integer     NOT NULL REFERENCES user_master,
    company_id         integer REFERENCES company_master,
    role_id            integer     NOT NULL REFERENCES role_master,
    all_departments    boolean     NOT NULL DEFAULT true,
    created_on         timestamptz NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    CONSTRAINT uq_assignment_company UNIQUE (assignment_id, company_id),
    CONSTRAINT ck_assignment_group_scope CHECK (company_id IS NOT NULL OR all_departments)
);
CREATE UNIQUE INDEX ux_user_role_assignment ON user_role_assignment (user_id, coalesce(company_id, 0), role_id);
CREATE INDEX ix_user_role_assignment_role ON user_role_assignment (role_id);

CREATE TABLE user_role_department (
    assignment_id integer NOT NULL,
    company_id    integer NOT NULL,
    department_id integer NOT NULL,
    PRIMARY KEY (assignment_id, department_id),
    FOREIGN KEY (assignment_id, company_id) REFERENCES user_role_assignment (assignment_id, company_id) ON DELETE CASCADE,
    FOREIGN KEY (company_id, department_id) REFERENCES department_master (company_id, department_id)
);

CREATE TABLE user_session (
    session_id          uuid        PRIMARY KEY,
    user_id             integer     NOT NULL REFERENCES user_master,
    selected_company_id integer REFERENCES company_master,
    created_on          timestamptz NOT NULL DEFAULT now(),
    last_seen_on        timestamptz NOT NULL DEFAULT now(),
    expires_on          timestamptz NOT NULL,
    revoked_on          timestamptz,
    ip_address          varchar(64),
    user_agent          varchar(300)
);
CREATE INDEX ix_user_session_user ON user_session (user_id) WHERE revoked_on IS NULL;

-- ---------------------------------------------------------------- audit and notifications
CREATE TABLE audit_log (
    audit_id       bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    occurred_on    timestamptz  NOT NULL DEFAULT now(),
    user_id        integer REFERENCES user_master,
    user_name      varchar(150) NOT NULL,
    company_id     integer REFERENCES company_master, -- NULL = group-level event
    action         varchar(40)  NOT NULL,
    entity_type    varchar(60)  NOT NULL,
    entity_id      varchar(60),
    entity_name    varchar(250),
    changes        jsonb, -- [{field, from, to}]; a display record, never queried as business data
    ip_address     varchar(64),
    correlation_id varchar(64)
);
CREATE INDEX ix_audit_log_company ON audit_log (company_id, occurred_on DESC);
CREATE INDEX ix_audit_log_entity  ON audit_log (entity_type, entity_id, occurred_on DESC);
CREATE INDEX ix_audit_log_time    ON audit_log (occurred_on DESC);

CREATE FUNCTION audit_log_is_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'audit_log is append-only';
END $$;
CREATE TRIGGER tr_audit_log_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON audit_log
    FOR EACH STATEMENT EXECUTE FUNCTION audit_log_is_append_only();

CREATE TABLE notification (
    notification_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id         integer      NOT NULL REFERENCES user_master,
    category        varchar(40)  NOT NULL,
    title           varchar(150) NOT NULL,
    message         varchar(500) NOT NULL,
    link_url        varchar(300) CHECK (link_url LIKE '/%' AND link_url NOT LIKE '//%'), -- in-app links only
    created_on      timestamptz  NOT NULL DEFAULT now(),
    read_on         timestamptz
);
CREATE INDEX ix_notification_user ON notification (user_id, notification_id DESC);
CREATE INDEX ix_notification_unread ON notification (user_id) WHERE read_on IS NULL;
