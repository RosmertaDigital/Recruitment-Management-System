-- RMS Phase 3: candidates, applications, screening, interviews and selection.

-- Targets for composite foreign keys, so a record can never point into another company.
ALTER TABLE job ADD CONSTRAINT uq_job_company UNIQUE (company_id, job_id);
ALTER TABLE employee_master ADD CONSTRAINT uq_employee_company UNIQUE (company_id, employee_id);

-- ---------------------------------------------------------------- masters (company_id NULL = shared by the group)
CREATE TABLE skill_master (
    skill_id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master,
    skill_code         varchar(20)  NOT NULL,
    skill_name         varchar(150) NOT NULL,
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_skill_code ON skill_master (coalesce(company_id, 0), lower(skill_code));
CREATE UNIQUE INDEX ux_skill_name ON skill_master (coalesce(company_id, 0), lower(skill_name));

CREATE TABLE closing_reason_master (
    closing_reason_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id          integer REFERENCES company_master,
    closing_reason_code varchar(20)  NOT NULL,
    closing_reason_name varchar(150) NOT NULL,
    used_for            varchar(20)  NOT NULL DEFAULT 'Rejected' CHECK (used_for IN ('Rejected', 'Withdrawn')),
    is_active           boolean      NOT NULL DEFAULT true,
    created_on          timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id  integer REFERENCES user_master,
    updated_on          timestamptz,
    updated_by_user_id  integer REFERENCES user_master,
    row_version         integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_closing_reason_code ON closing_reason_master (coalesce(company_id, 0), lower(closing_reason_code));
CREATE UNIQUE INDEX ux_closing_reason_name ON closing_reason_master (coalesce(company_id, 0), lower(closing_reason_name));

-- One line of the scorecard. round_type NULL = asked in every round.
CREATE TABLE evaluation_criterion_master (
    evaluation_criterion_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id                integer REFERENCES company_master,
    evaluation_criterion_code varchar(20)  NOT NULL,
    evaluation_criterion_name varchar(150) NOT NULL,
    round_type                varchar(20) CHECK (round_type IN ('Technical', 'Managerial', 'HR')),
    is_active                 boolean      NOT NULL DEFAULT true,
    created_on                timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id        integer REFERENCES user_master,
    updated_on                timestamptz,
    updated_by_user_id        integer REFERENCES user_master,
    row_version               integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_evaluation_criterion_code ON evaluation_criterion_master (coalesce(company_id, 0), lower(evaluation_criterion_code));
CREATE UNIQUE INDEX ux_evaluation_criterion_name ON evaluation_criterion_master (coalesce(company_id, 0), lower(evaluation_criterion_name));

-- ---------------------------------------------------------------- candidates
-- One person, once for the whole group: only who they are and how to reach them.
CREATE TABLE candidate (
    candidate_id       integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    candidate_no       varchar(20)  GENERATED ALWAYS AS ('CAN-' || lpad(candidate_id::text, greatest(6, length(candidate_id::text)), '0')) STORED,
    full_name          varchar(150) NOT NULL,
    email              varchar(254),
    email_key          varchar(254), -- Lower case
    mobile             varchar(20),
    mobile_key         varchar(15) CHECK (mobile_key ~ '^[0-9]{8,15}$'), -- Digits with country code
    merged_into_id     integer REFERENCES candidate,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1,
    CONSTRAINT ck_candidate_contact CHECK (email_key IS NOT NULL OR mobile_key IS NOT NULL),
    CONSTRAINT ck_candidate_keys CHECK ((email IS NULL) = (email_key IS NULL) AND (mobile IS NULL) = (mobile_key IS NULL)),
    CONSTRAINT ck_candidate_merge CHECK (merged_into_id <> candidate_id)
);
CREATE UNIQUE INDEX ux_candidate_no ON candidate (candidate_no);
-- Not unique: relatives may share a phone. The service warns, and an authorized person decides.
CREATE INDEX ix_candidate_email ON candidate (email_key) WHERE merged_into_id IS NULL;
CREATE INDEX ix_candidate_mobile ON candidate (mobile_key) WHERE merged_into_id IS NULL;

-- What one company knows about the person. Another company never sees it.
CREATE TABLE candidate_profile (
    candidate_id          integer      NOT NULL REFERENCES candidate,
    company_id            integer      NOT NULL REFERENCES company_master,
    current_company       varchar(150),
    current_designation   varchar(150),
    total_experience      numeric(4,1) CHECK (total_experience BETWEEN 0 AND 60),
    relevant_experience   numeric(4,1) CHECK (relevant_experience BETWEEN 0 AND 60),
    education             varchar(300),
    qualification         varchar(300),
    current_location      varchar(100),
    preferred_location    varchar(100),
    current_ctc           numeric(14,2) CHECK (current_ctc >= 0),
    expected_ctc          numeric(14,2) CHECK (expected_ctc >= 0),
    notice_days           integer CHECK (notice_days BETWEEN 0 AND 365),
    available_from        date,
    recruitment_source_id integer      NOT NULL REFERENCES recruitment_source_master,
    -- Who referred them, or who they are when they already work here.
    source_employee_id    integer REFERENCES employee_master,
    created_on            timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id    integer      NOT NULL REFERENCES user_master,
    updated_on            timestamptz,
    updated_by_user_id    integer REFERENCES user_master,
    row_version           integer      NOT NULL DEFAULT 1,
    PRIMARY KEY (candidate_id, company_id),
    CONSTRAINT ck_candidate_profile_experience CHECK (relevant_experience <= total_experience)
);
CREATE INDEX ix_candidate_profile_company ON candidate_profile (company_id, candidate_id DESC);

CREATE TABLE candidate_skill (
    candidate_id integer NOT NULL,
    company_id   integer NOT NULL,
    skill_id     integer NOT NULL REFERENCES skill_master,
    PRIMARY KEY (candidate_id, company_id, skill_id),
    CONSTRAINT fk_candidate_skill_profile FOREIGN KEY (candidate_id, company_id) REFERENCES candidate_profile (candidate_id, company_id)
);
CREATE INDEX ix_candidate_skill_skill ON candidate_skill (skill_id);

CREATE TABLE candidate_resume (
    resume_id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    candidate_id        integer     NOT NULL,
    company_id          integer     NOT NULL,
    version_no          integer     NOT NULL CHECK (version_no > 0),
    file_id             uuid        NOT NULL,
    is_current          boolean     NOT NULL DEFAULT true,
    extracted_text      text, -- NULL when the file holds only pictures
    search_text         tsvector GENERATED ALWAYS AS (to_tsvector('simple', coalesce(extracted_text, ''))) STORED,
    uploaded_on         timestamptz NOT NULL DEFAULT now(),
    uploaded_by_user_id integer     NOT NULL REFERENCES user_master,
    CONSTRAINT uq_candidate_resume_version UNIQUE (candidate_id, company_id, version_no),
    CONSTRAINT fk_candidate_resume_profile FOREIGN KEY (candidate_id, company_id) REFERENCES candidate_profile (candidate_id, company_id),
    CONSTRAINT fk_candidate_resume_file FOREIGN KEY (company_id, file_id) REFERENCES stored_file (company_id, file_id)
);
CREATE UNIQUE INDEX ux_candidate_resume_current ON candidate_resume (candidate_id, company_id) WHERE is_current;
CREATE INDEX ix_candidate_resume_search ON candidate_resume USING gin (search_text);

-- A published notice never changes, so a consent always shows exactly what was agreed to.
CREATE TABLE privacy_notice (
    notice_id          integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    version_no         integer      NOT NULL UNIQUE,
    notice_text        varchar(8000) NOT NULL,
    published_on       timestamptz  NOT NULL DEFAULT now(),
    published_by_user_id integer REFERENCES user_master
);

CREATE TABLE candidate_consent (
    consent_id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    candidate_id         integer     NOT NULL,
    company_id           integer     NOT NULL,
    notice_id            integer     NOT NULL REFERENCES privacy_notice,
    method               varchar(20) NOT NULL CHECK (method IN ('Email', 'Phone', 'InPerson', 'Written', 'JobPortal', 'Referrer')),
    given_on             date        NOT NULL,
    recorded_on          timestamptz NOT NULL DEFAULT now(),
    recorded_by_user_id  integer     NOT NULL REFERENCES user_master,
    withdrawn_on         timestamptz,
    withdrawn_reason     varchar(500),
    withdrawn_by_user_id integer REFERENCES user_master,
    CONSTRAINT fk_candidate_consent_profile FOREIGN KEY (candidate_id, company_id) REFERENCES candidate_profile (candidate_id, company_id),
    CONSTRAINT ck_candidate_consent_withdrawn CHECK (num_nonnulls(withdrawn_on, withdrawn_reason, withdrawn_by_user_id) IN (0, 3))
);
CREATE UNIQUE INDEX ux_candidate_consent_live ON candidate_consent (candidate_id, company_id) WHERE withdrawn_on IS NULL;

-- Two records with the same email or mobile that somebody kept apart. The lower id is always first.
CREATE TABLE candidate_duplicate (
    duplicate_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id          integer      NOT NULL REFERENCES company_master, -- Where it was noticed
    first_candidate_id  integer      NOT NULL REFERENCES candidate,
    second_candidate_id integer      NOT NULL REFERENCES candidate,
    matched_on          varchar(20)  NOT NULL CHECK (matched_on IN ('Email', 'Mobile', 'Both')),
    reason              varchar(500) NOT NULL,
    status              varchar(20)  NOT NULL DEFAULT 'Open' CHECK (status IN ('Open', 'Merged', 'Different')),
    created_on          timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id  integer      NOT NULL REFERENCES user_master,
    decided_on          timestamptz,
    decided_by_user_id  integer REFERENCES user_master,
    decision_note       varchar(500),
    CONSTRAINT uq_candidate_duplicate UNIQUE (first_candidate_id, second_candidate_id),
    CONSTRAINT ck_candidate_duplicate_order CHECK (first_candidate_id < second_candidate_id),
    CONSTRAINT ck_candidate_duplicate_decided CHECK ((status = 'Open') = (decided_on IS NULL) AND (status = 'Open') = (decided_by_user_id IS NULL))
);
CREATE INDEX ix_candidate_duplicate_open ON candidate_duplicate (company_id) WHERE status = 'Open';

-- An uploaded Excel file between the check and the import. The rows hold personal data and are emptied afterwards.
CREATE TABLE candidate_import (
    import_id          integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer      NOT NULL REFERENCES company_master,
    job_id             integer,
    file_name          varchar(200) NOT NULL,
    status             varchar(20)  NOT NULL DEFAULT 'Checked' CHECK (status IN ('Checked', 'Imported', 'Discarded')),
    row_count          integer      NOT NULL,
    added_count        integer,
    linked_count       integer,
    skipped_count      integer,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master,
    completed_on       timestamptz,
    CONSTRAINT fk_candidate_import_job FOREIGN KEY (company_id, job_id) REFERENCES job (company_id, job_id)
);
CREATE TABLE candidate_import_row (
    import_id  integer NOT NULL REFERENCES candidate_import,
    row_no     integer NOT NULL, -- As numbered in Excel
    cell_texts text[]  NOT NULL,
    PRIMARY KEY (import_id, row_no)
);

-- ---------------------------------------------------------------- interview set-up
CREATE TABLE interviewer (
    interviewer_id     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer     NOT NULL REFERENCES company_master,
    employee_id        integer     NOT NULL,
    takes_technical    boolean     NOT NULL DEFAULT false,
    takes_managerial   boolean     NOT NULL DEFAULT false,
    takes_hr           boolean     NOT NULL DEFAULT false,
    is_active          boolean     NOT NULL DEFAULT true,
    created_on         timestamptz NOT NULL DEFAULT now(),
    created_by_user_id integer     NOT NULL REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer     NOT NULL DEFAULT 1,
    CONSTRAINT uq_interviewer_employee UNIQUE (company_id, employee_id),
    CONSTRAINT uq_interviewer_company UNIQUE (company_id, interviewer_id),
    CONSTRAINT fk_interviewer_employee FOREIGN KEY (company_id, employee_id) REFERENCES employee_master (company_id, employee_id),
    CONSTRAINT ck_interviewer_rounds CHECK (takes_technical OR takes_managerial OR takes_hr)
);

CREATE TABLE interviewer_unavailable (
    unavailable_id     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    interviewer_id     integer     NOT NULL REFERENCES interviewer,
    starts_at          timestamptz NOT NULL,
    ends_at            timestamptz NOT NULL,
    note               varchar(200),
    created_on         timestamptz NOT NULL DEFAULT now(),
    created_by_user_id integer     NOT NULL REFERENCES user_master,
    CONSTRAINT ck_interviewer_unavailable_times CHECK (ends_at > starts_at)
);
CREATE INDEX ix_interviewer_unavailable ON interviewer_unavailable (interviewer_id, ends_at);

-- The most specific active template wins: position and grade, then position, then grade, then neither; own company before shared.
CREATE TABLE interview_template (
    template_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master,
    template_name      varchar(150) NOT NULL,
    designation_id     integer REFERENCES designation_master,
    grade_id           integer REFERENCES grade_master,
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_interview_template_scope ON interview_template (coalesce(company_id, 0), coalesce(designation_id, 0), coalesce(grade_id, 0)) WHERE is_active;

CREATE TABLE interview_template_round (
    template_id      integer      NOT NULL REFERENCES interview_template,
    line_no          integer      NOT NULL,
    round_name       varchar(100) NOT NULL,
    round_type       varchar(20)  NOT NULL CHECK (round_type IN ('Technical', 'Managerial', 'HR')),
    is_mandatory     boolean      NOT NULL,
    duration_minutes integer      NOT NULL CHECK (duration_minutes BETWEEN 10 AND 480),
    PRIMARY KEY (template_id, line_no)
);

-- ---------------------------------------------------------------- applications
CREATE TABLE application (
    application_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id            integer      NOT NULL,
    application_no        varchar(50)  NOT NULL,
    job_id                integer      NOT NULL,
    candidate_id          integer      NOT NULL,
    recruitment_source_id integer      NOT NULL REFERENCES recruitment_source_master,
    source_employee_id    integer REFERENCES employee_master,
    recruiter_user_id     integer REFERENCES user_master, -- Who follows it up
    status                varchar(20)  NOT NULL DEFAULT 'Applied' CHECK (status IN ('Applied', 'ResumeScreening', 'Clarification', 'HrScreening',
                              'Interview', 'FinalSelection', 'Selected', 'Backup', 'OnHold', 'Rejected', 'Withdrawn')),
    status_on             timestamptz  NOT NULL DEFAULT now(),
    -- Where it returns to after a hold or a reopening.
    paused_from           varchar(20) CHECK (paused_from IN ('Applied', 'ResumeScreening', 'Clarification', 'HrScreening', 'Interview', 'FinalSelection', 'Selected', 'Backup')),
    closing_reason_id     integer REFERENCES closing_reason_master,
    status_note           varchar(1000),
    applied_on            timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id    integer      NOT NULL REFERENCES user_master,
    updated_on            timestamptz,
    updated_by_user_id    integer REFERENCES user_master,
    row_version           integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_application_company UNIQUE (company_id, application_id),
    CONSTRAINT fk_application_job FOREIGN KEY (company_id, job_id) REFERENCES job (company_id, job_id),
    CONSTRAINT fk_application_candidate FOREIGN KEY (candidate_id, company_id) REFERENCES candidate_profile (candidate_id, company_id),
    CONSTRAINT ck_application_paused CHECK ((status IN ('OnHold', 'Rejected', 'Withdrawn')) = (paused_from IS NOT NULL)),
    CONSTRAINT ck_application_closed CHECK ((status IN ('Rejected', 'Withdrawn')) = (closing_reason_id IS NOT NULL))
);
CREATE UNIQUE INDEX ux_application_no ON application (application_no);
CREATE UNIQUE INDEX ux_application_job_candidate ON application (job_id, candidate_id);
CREATE INDEX ix_application_company ON application (company_id, status, application_id DESC);
CREATE INDEX ix_application_candidate ON application (candidate_id, company_id);
CREATE INDEX ix_application_recruiter ON application (recruiter_user_id);

-- Every screening is a new row, so a changed mind keeps the earlier answer.
CREATE TABLE application_screening (
    screening_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id      integer      NOT NULL REFERENCES application,
    screening_type      varchar(10)  NOT NULL CHECK (screening_type IN ('Resume', 'HR')),
    outcome             varchar(20)  NOT NULL CHECK (outcome IN ('Passed', 'Rejected', 'OnHold', 'Clarification', 'NotInterested')),
    -- Resume screening: how well each point fits the job
    education_fit       varchar(10) CHECK (education_fit IN ('Yes', 'Partly', 'No')),
    experience_fit      varchar(10) CHECK (experience_fit IN ('Yes', 'Partly', 'No')),
    skills_fit          varchar(10) CHECK (skills_fit IN ('Yes', 'Partly', 'No')),
    industry_fit        varchar(10) CHECK (industry_fit IN ('Yes', 'Partly', 'No')),
    ctc_fit             varchar(10) CHECK (ctc_fit IN ('Yes', 'Partly', 'No')),
    notice_fit          varchar(10) CHECK (notice_fit IN ('Yes', 'Partly', 'No')),
    location_fit        varchar(10) CHECK (location_fit IN ('Yes', 'Partly', 'No')),
    relevant_experience numeric(4,1) CHECK (relevant_experience BETWEEN 0 AND 60),
    technical_rating    integer CHECK (technical_rating BETWEEN 1 AND 5),
    -- HR screening: what the candidate said
    communication_rating integer CHECK (communication_rating BETWEEN 1 AND 5),
    career_interest     varchar(500),
    change_reason       varchar(500),
    expected_ctc        numeric(14,2) CHECK (expected_ctc >= 0),
    notice_days         integer CHECK (notice_days BETWEEN 0 AND 365),
    location_preference varchar(100),
    available_from      date,
    comments            varchar(2000) NOT NULL,
    created_on          timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id  integer      NOT NULL REFERENCES user_master
);
CREATE INDEX ix_application_screening ON application_screening (application_id, screening_id);

-- Copied from the template when interviews start, so changing a template never changes a running application.
CREATE TABLE application_round (
    round_id         integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id   integer      NOT NULL REFERENCES application,
    line_no          integer      NOT NULL,
    round_name       varchar(100) NOT NULL,
    round_type       varchar(20)  NOT NULL CHECK (round_type IN ('Technical', 'Managerial', 'HR')),
    is_mandatory     boolean      NOT NULL,
    duration_minutes integer      NOT NULL CHECK (duration_minutes BETWEEN 10 AND 480),
    is_additional    boolean      NOT NULL DEFAULT false,
    CONSTRAINT uq_application_round_line UNIQUE (application_id, line_no),
    CONSTRAINT uq_application_round UNIQUE (application_id, round_id)
);

-- In progress and waiting for feedback are not stored: they follow from the time and the feedback.
CREATE TABLE interview (
    interview_id       integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer      NOT NULL,
    application_id     integer      NOT NULL,
    round_id           integer      NOT NULL,
    starts_at          timestamptz  NOT NULL,
    ends_at            timestamptz  NOT NULL,
    mode               varchar(20)  NOT NULL CHECK (mode IN ('Online', 'InPerson', 'Phone')),
    place              varchar(500), -- Meeting link, or the address
    instructions       varchar(1000),
    status             varchar(20)  NOT NULL DEFAULT 'Scheduled' CHECK (status IN ('Scheduled', 'Completed', 'Cancelled', 'NoShow')),
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_interview_company UNIQUE (company_id, interview_id),
    CONSTRAINT fk_interview_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id),
    CONSTRAINT fk_interview_round FOREIGN KEY (application_id, round_id) REFERENCES application_round (application_id, round_id),
    CONSTRAINT ck_interview_times CHECK (ends_at > starts_at),
    CONSTRAINT ck_interview_place CHECK (mode = 'Phone' OR place IS NOT NULL)
);
-- A round has one live interview. A cancelled or missed one stays as history.
CREATE UNIQUE INDEX ux_interview_round_live ON interview (round_id) WHERE status IN ('Scheduled', 'Completed');
CREATE INDEX ix_interview_company ON interview (company_id, starts_at);

CREATE TABLE interview_panel (
    company_id       integer     NOT NULL,
    interview_id     integer     NOT NULL,
    interviewer_id   integer     NOT NULL,
    is_mandatory     boolean     NOT NULL DEFAULT true, -- The interview is not complete without this feedback
    last_reminded_on timestamptz,
    PRIMARY KEY (interview_id, interviewer_id),
    CONSTRAINT fk_interview_panel_interview FOREIGN KEY (company_id, interview_id) REFERENCES interview (company_id, interview_id),
    CONSTRAINT fk_interview_panel_interviewer FOREIGN KEY (company_id, interviewer_id) REFERENCES interviewer (company_id, interviewer_id)
);
CREATE INDEX ix_interview_panel_interviewer ON interview_panel (interviewer_id);

CREATE TABLE interview_change (
    change_id          integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    interview_id       integer      NOT NULL REFERENCES interview,
    change_type        varchar(20)  NOT NULL CHECK (change_type IN ('Rescheduled', 'Cancelled', 'NoShow')),
    absent_party       varchar(20) CHECK (absent_party IN ('Candidate', 'Interviewer')),
    old_starts_at      timestamptz  NOT NULL,
    new_starts_at      timestamptz,
    reason             varchar(500) NOT NULL,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master,
    CONSTRAINT ck_interview_change_absent CHECK ((change_type = 'NoShow') = (absent_party IS NOT NULL)),
    CONSTRAINT ck_interview_change_time CHECK ((change_type = 'Rescheduled') = (new_starts_at IS NOT NULL))
);
CREATE INDEX ix_interview_change ON interview_change (interview_id);

CREATE TABLE interview_feedback (
    feedback_id     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    interview_id    integer      NOT NULL,
    interviewer_id  integer      NOT NULL,
    recommendation  varchar(20)  NOT NULL CHECK (recommendation IN ('StrongYes', 'Yes', 'Unsure', 'No')),
    strengths       varchar(1000),
    concerns        varchar(1000),
    comments        varchar(2000) NOT NULL,
    submitted_on    timestamptz  NOT NULL DEFAULT now(),
    submitted_by_user_id integer NOT NULL REFERENCES user_master,
    CONSTRAINT uq_interview_feedback UNIQUE (interview_id, interviewer_id),
    CONSTRAINT fk_interview_feedback_panel FOREIGN KEY (interview_id, interviewer_id) REFERENCES interview_panel (interview_id, interviewer_id)
);
CREATE TABLE interview_feedback_score (
    feedback_id             integer      NOT NULL REFERENCES interview_feedback,
    evaluation_criterion_id integer      NOT NULL REFERENCES evaluation_criterion_master,
    criterion_name          varchar(150) NOT NULL, -- As it was asked
    rating                  integer      NOT NULL CHECK (rating BETWEEN 1 AND 5),
    PRIMARY KEY (feedback_id, evaluation_criterion_id)
);
CREATE FUNCTION interview_feedback_is_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Submitted interview feedback cannot be changed.';
END $$;
CREATE TRIGGER tr_interview_feedback_final BEFORE UPDATE OR DELETE ON interview_feedback FOR EACH ROW EXECUTE FUNCTION interview_feedback_is_final();
CREATE TRIGGER tr_interview_feedback_score_final BEFORE UPDATE OR DELETE ON interview_feedback_score FOR EACH ROW EXECUTE FUNCTION interview_feedback_is_final();

-- The hiring manager or department head recommends; HR confirms or returns it.
CREATE TABLE application_selection (
    selection_id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id         integer       NOT NULL REFERENCES application,
    recommendation         varchar(20)   NOT NULL CHECK (recommendation IN ('Selected', 'Backup', 'Rejected')),
    justification          varchar(1000) NOT NULL,
    recommended_on         timestamptz   NOT NULL DEFAULT now(),
    recommended_by_user_id integer       NOT NULL REFERENCES user_master,
    status                 varchar(20)   NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Confirmed', 'Returned', 'Cancelled')),
    decided_on             timestamptz,
    decided_by_user_id     integer REFERENCES user_master,
    decision_note          varchar(1000),
    CONSTRAINT ck_application_selection_decided CHECK ((status = 'Pending') = (decided_on IS NULL) AND (status = 'Pending') = (decided_by_user_id IS NULL)),
    CONSTRAINT ck_application_selection_returned CHECK (status <> 'Returned' OR decision_note IS NOT NULL)
);
CREATE UNIQUE INDEX ux_application_selection_pending ON application_selection (application_id) WHERE status = 'Pending';
CREATE INDEX ix_application_selection ON application_selection (application_id);

-- ---------------------------------------------------------------- activity timeline
-- What happened, in words for the reader. Never holds CTC or the content of interview feedback.
CREATE TABLE candidate_event (
    event_id           bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    candidate_id       integer      NOT NULL,
    company_id         integer      NOT NULL,
    application_id     integer,
    event_type         varchar(20)  NOT NULL CHECK (event_type IN ('Candidate', 'Resume', 'Consent', 'Note', 'Stage', 'Screening', 'Interview', 'Feedback', 'Selection', 'Override', 'Assignment')),
    title              varchar(200) NOT NULL,
    detail             varchar(2000),
    from_status        varchar(20),
    to_status          varchar(20), -- With from_status: how long each stage took
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master,
    CONSTRAINT fk_candidate_event_profile FOREIGN KEY (candidate_id, company_id) REFERENCES candidate_profile (candidate_id, company_id),
    CONSTRAINT fk_candidate_event_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id)
);
CREATE INDEX ix_candidate_event_candidate ON candidate_event (candidate_id, company_id, event_id DESC);
CREATE INDEX ix_candidate_event_application ON candidate_event (application_id, event_id DESC);

-- History is not rewritten. Merging two records may only move it to the person who stays.
CREATE FUNCTION candidate_event_is_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE moved candidate_event;
BEGIN
    IF TG_OP = 'UPDATE' THEN
        moved := OLD;
        moved.candidate_id := NEW.candidate_id;
        IF moved IS NOT DISTINCT FROM NEW THEN RETURN NEW; END IF;
    END IF;
    RAISE EXCEPTION 'candidate_event is append-only';
END $$;
CREATE TRIGGER tr_candidate_event_append_only BEFORE UPDATE OR DELETE ON candidate_event FOR EACH ROW EXECUTE FUNCTION candidate_event_is_append_only();
