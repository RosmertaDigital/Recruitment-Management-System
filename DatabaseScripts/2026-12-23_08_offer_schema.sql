-- RMS Phase 4: documents, salary proposals, hiring approval, LOI and offer letters, background verification.
-- Everything hangs off application, so merging two candidate records never has to touch these tables.

-- ---------------------------------------------------------------- what a candidate does has no user
ALTER TABLE stored_file ALTER COLUMN uploaded_by_user_id DROP NOT NULL; -- NULL: uploaded by the candidate, through a link
ALTER TABLE candidate_event ALTER COLUMN created_by_user_id DROP NOT NULL;
ALTER TABLE candidate_event DROP CONSTRAINT candidate_event_event_type_check;
ALTER TABLE candidate_event ADD CONSTRAINT candidate_event_event_type_check CHECK (event_type IN ('Candidate', 'Resume', 'Consent', 'Note', 'Stage', 'Screening', 'Interview',
    'Feedback', 'Selection', 'Override', 'Assignment', 'Document', 'Salary', 'Hiring', 'Offer', 'Verification'));

-- ---------------------------------------------------------------- masters (company_id NULL = shared by the group)
CREATE TABLE document_type_master (
    document_type_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master,
    document_type_code varchar(20)  NOT NULL,
    document_type_name varchar(150) NOT NULL,
    -- Decides who may open the file: identity, salary and bank documents need their own permission.
    category           varchar(20)  NOT NULL CHECK (category IN ('Photo', 'Identity', 'Education', 'Employment', 'Salary', 'Bank', 'Other')),
    asked_at           varchar(20)  NOT NULL CHECK (asked_at IN ('Selection', 'PreJoining')),
    requirement        varchar(20)  NOT NULL CHECK (requirement IN ('Required', 'Optional')),
    instructions       varchar(300),
    is_active          boolean      NOT NULL DEFAULT true,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_document_type_code ON document_type_master (coalesce(company_id, 0), lower(document_type_code));
CREATE UNIQUE INDEX ux_document_type_name ON document_type_master (coalesce(company_id, 0), lower(document_type_name));

-- How a yearly CTC is divided. A company's own component replaces the shared one with the same code.
CREATE TABLE salary_component_master (
    salary_component_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id            integer REFERENCES company_master,
    salary_component_code varchar(20)  NOT NULL,
    salary_component_name varchar(150) NOT NULL,
    component_kind        varchar(20)  NOT NULL CHECK (component_kind IN ('Earning', 'Employer', 'Variable')),
    calculation           varchar(20)  NOT NULL CHECK (calculation IN ('CtcPercent', 'BasicPercent', 'Balance', 'Manual')),
    rate                  numeric(6,2) CHECK (rate > 0 AND rate <= 100),
    display_order         integer CHECK (display_order BETWEEN 1 AND 999),
    is_active             boolean      NOT NULL DEFAULT true,
    created_on            timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id    integer REFERENCES user_master,
    updated_on            timestamptz,
    updated_by_user_id    integer REFERENCES user_master,
    row_version           integer      NOT NULL DEFAULT 1,
    CONSTRAINT ck_salary_component_rate CHECK ((calculation IN ('CtcPercent', 'BasicPercent')) = (rate IS NOT NULL))
);
CREATE UNIQUE INDEX ux_salary_component_code ON salary_component_master (coalesce(company_id, 0), lower(salary_component_code));
CREATE UNIQUE INDEX ux_salary_component_name ON salary_component_master (coalesce(company_id, 0), lower(salary_component_name));

CREATE TABLE verification_check_master (
    verification_check_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id              integer REFERENCES company_master,
    verification_check_code varchar(20)  NOT NULL,
    verification_check_name varchar(150) NOT NULL,
    applies                 varchar(20)  NOT NULL CHECK (applies IN ('Always', 'OnRequest')),
    is_active               boolean      NOT NULL DEFAULT true,
    created_on              timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id      integer REFERENCES user_master,
    updated_on              timestamptz,
    updated_by_user_id      integer REFERENCES user_master,
    row_version             integer      NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_verification_check_code ON verification_check_master (coalesce(company_id, 0), lower(verification_check_code));
CREATE UNIQUE INDEX ux_verification_check_name ON verification_check_master (coalesce(company_id, 0), lower(verification_check_name));

-- ---------------------------------------------------------------- documents
-- One row per document a candidate has to give. Every upload is a submission below it.
CREATE TABLE application_document (
    application_document_id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id              integer      NOT NULL,
    application_id          integer      NOT NULL,
    document_type_id        integer      NOT NULL REFERENCES document_type_master,
    is_required             boolean      NOT NULL,
    status                  varchar(20)  NOT NULL DEFAULT 'Requested' CHECK (status IN ('Requested', 'Uploaded', 'Verified', 'Rejected', 'Waived')),
    note                    varchar(500), -- To the candidate, for example what was wrong
    waived_reason           varchar(500),
    created_on              timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id      integer      NOT NULL REFERENCES user_master,
    updated_on              timestamptz,
    updated_by_user_id      integer REFERENCES user_master,
    row_version             integer      NOT NULL DEFAULT 1,
    CONSTRAINT uq_application_document_type UNIQUE (application_id, document_type_id),
    CONSTRAINT uq_application_document_company UNIQUE (company_id, application_document_id),
    CONSTRAINT fk_application_document_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id),
    CONSTRAINT ck_application_document_waived CHECK ((status = 'Waived') = (waived_reason IS NOT NULL)),
    CONSTRAINT ck_application_document_rejected CHECK (status <> 'Rejected' OR note IS NOT NULL)
);

-- The candidate's way in. Only a hash is stored: whoever reads the database cannot use the link.
CREATE TABLE upload_link (
    link_id            integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer     NOT NULL,
    application_id     integer     NOT NULL,
    token_hash         char(64)    NOT NULL,
    expires_on         timestamptz NOT NULL,
    last_used_on       timestamptz,
    revoked_on         timestamptz,
    created_on         timestamptz NOT NULL DEFAULT now(),
    created_by_user_id integer     NOT NULL REFERENCES user_master,
    CONSTRAINT uq_upload_link_token UNIQUE (token_hash),
    CONSTRAINT uq_upload_link_company UNIQUE (company_id, link_id),
    CONSTRAINT fk_upload_link_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id),
    CONSTRAINT ck_upload_link_expiry CHECK (expires_on > created_on)
);
CREATE UNIQUE INDEX ux_upload_link_live ON upload_link (application_id) WHERE revoked_on IS NULL;

CREATE TABLE document_submission (
    submission_id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id              integer     NOT NULL,
    application_document_id integer     NOT NULL,
    submission_no           integer     NOT NULL CHECK (submission_no > 0),
    link_id                 integer, -- Uploaded by the candidate through this link
    submitted_by_user_id    integer REFERENCES user_master, -- Or by somebody in HR
    submitted_on            timestamptz NOT NULL DEFAULT now(),
    status                  varchar(20) NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Verified', 'Rejected', 'Replaced')),
    reviewed_on             timestamptz,
    reviewed_by_user_id     integer REFERENCES user_master,
    review_note             varchar(500),
    CONSTRAINT uq_document_submission_no UNIQUE (application_document_id, submission_no),
    CONSTRAINT uq_document_submission_company UNIQUE (company_id, submission_id),
    CONSTRAINT fk_document_submission_document FOREIGN KEY (company_id, application_document_id) REFERENCES application_document (company_id, application_document_id),
    CONSTRAINT fk_document_submission_link FOREIGN KEY (company_id, link_id) REFERENCES upload_link (company_id, link_id),
    CONSTRAINT ck_document_submission_source CHECK (num_nonnulls(link_id, submitted_by_user_id) = 1),
    CONSTRAINT ck_document_submission_review CHECK ((status IN ('Verified', 'Rejected')) = (reviewed_on IS NOT NULL AND reviewed_by_user_id IS NOT NULL)),
    CONSTRAINT ck_document_submission_reason CHECK (status <> 'Rejected' OR review_note IS NOT NULL)
);
CREATE UNIQUE INDEX ux_document_submission_current ON document_submission (application_document_id) WHERE status IN ('Pending', 'Verified');

CREATE TABLE document_submission_file (
    submission_id integer NOT NULL,
    line_no       integer NOT NULL CHECK (line_no BETWEEN 1 AND 5),
    company_id    integer NOT NULL,
    file_id       uuid    NOT NULL,
    PRIMARY KEY (submission_id, line_no),
    CONSTRAINT fk_document_submission_file_submission FOREIGN KEY (company_id, submission_id) REFERENCES document_submission (company_id, submission_id),
    CONSTRAINT fk_document_submission_file_file FOREIGN KEY (company_id, file_id) REFERENCES stored_file (company_id, file_id)
);

-- ---------------------------------------------------------------- salary
-- Every submission is a new revision. A revision never changes; only its status does.
CREATE TABLE salary_proposal (
    proposal_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer       NOT NULL,
    application_id     integer       NOT NULL,
    revision_no        integer       NOT NULL CHECK (revision_no > 0),
    status             varchar(20)   NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Approved', 'Rejected', 'SentBack', 'Superseded', 'Cancelled')),
    current_ctc        numeric(14,2) CHECK (current_ctc >= 0), -- As they were when it was submitted
    expected_ctc       numeric(14,2) CHECK (expected_ctc >= 0),
    budget_ctc         numeric(14,2) CHECK (budget_ctc > 0),
    proposed_ctc       numeric(14,2) NOT NULL CHECK (proposed_ctc > 0),
    buyout_days        integer CHECK (buyout_days BETWEEN 1 AND 365),
    buyout_amount      numeric(14,2) CHECK (buyout_amount > 0), -- Paid once, outside the CTC
    joining_date       date          NOT NULL,
    justification      varchar(2000) NOT NULL,
    needed_approval    boolean       NOT NULL, -- False: not higher than what was already approved
    completed_on       timestamptz,
    created_on         timestamptz   NOT NULL DEFAULT now(),
    created_by_user_id integer       NOT NULL REFERENCES user_master,
    CONSTRAINT uq_salary_proposal_revision UNIQUE (application_id, revision_no),
    CONSTRAINT uq_salary_proposal_application UNIQUE (company_id, application_id, proposal_id),
    CONSTRAINT fk_salary_proposal_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id),
    CONSTRAINT ck_salary_proposal_buyout CHECK ((buyout_days IS NULL) = (buyout_amount IS NULL)),
    CONSTRAINT ck_salary_proposal_completed CHECK ((status = 'Pending') = (completed_on IS NULL))
);
CREATE UNIQUE INDEX ux_salary_proposal_pending ON salary_proposal (application_id) WHERE status = 'Pending';
CREATE UNIQUE INDEX ux_salary_proposal_approved ON salary_proposal (application_id) WHERE status = 'Approved';

CREATE TABLE salary_proposal_line (
    proposal_id    integer       NOT NULL REFERENCES salary_proposal,
    line_no        integer       NOT NULL,
    component_code varchar(20)   NOT NULL, -- Copied: a later change of the master never changes a proposal
    component_name varchar(150)  NOT NULL,
    component_kind varchar(20)   NOT NULL CHECK (component_kind IN ('Earning', 'Employer', 'Variable')),
    annual_amount  numeric(14,2) NOT NULL CHECK (annual_amount > 0),
    PRIMARY KEY (proposal_id, line_no)
);

CREATE TABLE salary_negotiation (
    negotiation_id     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer       NOT NULL,
    application_id     integer       NOT NULL,
    asked_ctc          numeric(14,2) CHECK (asked_ctc > 0),
    comments           varchar(2000) NOT NULL,
    created_on         timestamptz   NOT NULL DEFAULT now(),
    created_by_user_id integer       NOT NULL REFERENCES user_master,
    CONSTRAINT fk_salary_negotiation_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id)
);
CREATE INDEX ix_salary_negotiation ON salary_negotiation (application_id);

-- Management approves the hire itself. A higher salary makes it out of date.
CREATE TABLE hiring_approval (
    hiring_approval_id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer       NOT NULL,
    application_id     integer       NOT NULL,
    proposal_id        integer       NOT NULL,
    submission_no      integer       NOT NULL CHECK (submission_no > 0),
    status             varchar(20)   NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Approved', 'Rejected', 'SentBack', 'Superseded', 'Cancelled')),
    project            varchar(150)  NOT NULL,
    justification      varchar(2000) NOT NULL,
    completed_on       timestamptz,
    created_on         timestamptz   NOT NULL DEFAULT now(),
    created_by_user_id integer       NOT NULL REFERENCES user_master,
    CONSTRAINT uq_hiring_approval_no UNIQUE (application_id, submission_no),
    CONSTRAINT fk_hiring_approval_proposal FOREIGN KEY (company_id, application_id, proposal_id) REFERENCES salary_proposal (company_id, application_id, proposal_id),
    CONSTRAINT ck_hiring_approval_completed CHECK ((status = 'Pending') = (completed_on IS NULL))
);
CREATE UNIQUE INDEX ux_hiring_approval_live ON hiring_approval (application_id) WHERE status IN ('Pending', 'Approved');

-- ---------------------------------------------------------------- LOI and offer letters
CREATE TABLE letter_template (
    template_id        integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer REFERENCES company_master, -- NULL: every company
    letter_type        varchar(10)    NOT NULL CHECK (letter_type IN ('LOI', 'Offer')),
    template_name      varchar(150)   NOT NULL,
    body               varchar(20000) NOT NULL,
    signatory_name     varchar(150)   NOT NULL,
    signatory_title    varchar(150)   NOT NULL,
    is_active          boolean        NOT NULL DEFAULT true,
    created_on         timestamptz    NOT NULL DEFAULT now(),
    created_by_user_id integer REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer        NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX ux_letter_template_name ON letter_template (coalesce(company_id, 0), letter_type, lower(template_name));

CREATE TABLE offer_letter (
    letter_id          integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer     NOT NULL,
    application_id     integer     NOT NULL,
    letter_type        varchar(10) NOT NULL CHECK (letter_type IN ('LOI', 'Offer')),
    letter_no          varchar(50) NOT NULL,
    status             varchar(20) NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'PendingApproval', 'Approved', 'Released', 'Accepted', 'Declined', 'Negotiation', 'Expired', 'Withdrawn')),
    status_on          timestamptz NOT NULL DEFAULT now(),
    status_reason      varchar(500),
    version_no         integer     NOT NULL DEFAULT 1, -- The current version
    created_on         timestamptz NOT NULL DEFAULT now(),
    created_by_user_id integer     NOT NULL REFERENCES user_master,
    updated_on         timestamptz,
    updated_by_user_id integer REFERENCES user_master,
    row_version        integer     NOT NULL DEFAULT 1,
    CONSTRAINT uq_offer_letter_application UNIQUE (company_id, application_id, letter_id),
    CONSTRAINT fk_offer_letter_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id),
    CONSTRAINT ck_offer_letter_withdrawn CHECK (status <> 'Withdrawn' OR status_reason IS NOT NULL)
);
CREATE UNIQUE INDEX ux_offer_letter_no ON offer_letter (letter_no);
CREATE UNIQUE INDEX ux_offer_letter_live ON offer_letter (application_id, letter_type) WHERE status NOT IN ('Declined', 'Withdrawn');
CREATE INDEX ix_offer_letter_company ON offer_letter (company_id, status);

-- What was sent and what the candidate answered stay with the version it was about.
CREATE TABLE offer_letter_version (
    letter_id            integer      NOT NULL,
    version_no           integer      NOT NULL CHECK (version_no > 0),
    company_id           integer      NOT NULL,
    application_id       integer      NOT NULL,
    proposal_id          integer      NOT NULL,
    source               varchar(20)  NOT NULL CHECK (source IN ('Generated', 'Uploaded')),
    template_id          integer REFERENCES letter_template,
    file_id              uuid         NOT NULL,
    joining_date         date         NOT NULL,
    valid_until          date         NOT NULL,
    change_note          varchar(500),
    created_on           timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id   integer      NOT NULL REFERENCES user_master,
    released_on          timestamptz,
    released_by_user_id  integer REFERENCES user_master,
    response             varchar(20) CHECK (response IN ('Accepted', 'Declined', 'Negotiation')),
    responded_on         date,
    response_note        varchar(1000),
    response_by_user_id  integer REFERENCES user_master, -- Who recorded it
    signed_file_id       uuid,
    PRIMARY KEY (letter_id, version_no),
    CONSTRAINT fk_offer_letter_version_letter FOREIGN KEY (company_id, application_id, letter_id) REFERENCES offer_letter (company_id, application_id, letter_id),
    CONSTRAINT fk_offer_letter_version_proposal FOREIGN KEY (company_id, application_id, proposal_id) REFERENCES salary_proposal (company_id, application_id, proposal_id),
    CONSTRAINT fk_offer_letter_version_file FOREIGN KEY (company_id, file_id) REFERENCES stored_file (company_id, file_id),
    CONSTRAINT fk_offer_letter_version_signed FOREIGN KEY (company_id, signed_file_id) REFERENCES stored_file (company_id, file_id),
    CONSTRAINT ck_offer_letter_version_template CHECK ((source = 'Generated') = (template_id IS NOT NULL)),
    CONSTRAINT ck_offer_letter_version_release CHECK (num_nonnulls(released_on, released_by_user_id) IN (0, 2)),
    CONSTRAINT ck_offer_letter_version_response CHECK (num_nonnulls(response, responded_on, response_by_user_id) IN (0, 3) AND (response IS NULL OR released_on IS NOT NULL))
);

-- The position an accepted letter reserved. One position belongs to one person.
ALTER TABLE vacancy ADD CONSTRAINT uq_vacancy_company UNIQUE (company_id, vacancy_id);
ALTER TABLE application ADD COLUMN vacancy_id integer;
ALTER TABLE application ADD CONSTRAINT fk_application_vacancy FOREIGN KEY (company_id, vacancy_id) REFERENCES vacancy (company_id, vacancy_id);
CREATE UNIQUE INDEX ux_application_vacancy ON application (vacancy_id);

-- ---------------------------------------------------------------- background verification
CREATE TABLE background_check (
    background_check_id  integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id           integer     NOT NULL,
    application_id       integer     NOT NULL,
    status               varchar(20) NOT NULL DEFAULT 'InProgress' CHECK (status IN ('InProgress', 'Clear', 'Discrepancy', 'Exception', 'Stopped')),
    agency               varchar(150), -- Empty: done by our own people

    created_on           timestamptz NOT NULL DEFAULT now(),
    created_by_user_id   integer     NOT NULL REFERENCES user_master,
    updated_on           timestamptz,
    updated_by_user_id   integer REFERENCES user_master,
    row_version          integer     NOT NULL DEFAULT 1,
    CONSTRAINT uq_background_check_application UNIQUE (application_id),
    CONSTRAINT uq_background_check_company UNIQUE (company_id, background_check_id),
    CONSTRAINT fk_background_check_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id)
);

-- Results, exceptions and reopenings, one below the other. The audit log only says that something was decided,
-- because its readers may not see what was found.
CREATE TABLE background_check_decision (
    decision_id         integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id          integer       NOT NULL,
    background_check_id integer       NOT NULL,
    decision            varchar(20)   NOT NULL CHECK (decision IN ('Clear', 'Discrepancy', 'Exception', 'Reopened')),
    comments            varchar(2000) NOT NULL,
    created_on          timestamptz   NOT NULL DEFAULT now(),
    created_by_user_id  integer       NOT NULL REFERENCES user_master,
    CONSTRAINT fk_background_check_decision_check FOREIGN KEY (company_id, background_check_id) REFERENCES background_check (company_id, background_check_id)
);
CREATE INDEX ix_background_check_decision ON background_check_decision (background_check_id);

CREATE TABLE background_check_item (
    item_id               integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id            integer     NOT NULL,
    background_check_id   integer     NOT NULL,
    verification_check_id integer     NOT NULL REFERENCES verification_check_master,
    status                varchar(20) NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'InProgress', 'NeedsInformation', 'Clear', 'Discrepancy', 'NotPossible')),
    updated_on            timestamptz,
    updated_by_user_id    integer REFERENCES user_master,
    row_version           integer     NOT NULL DEFAULT 1,
    CONSTRAINT uq_background_check_item UNIQUE (background_check_id, verification_check_id),
    CONSTRAINT uq_background_check_item_company UNIQUE (company_id, item_id),
    CONSTRAINT fk_background_check_item_check FOREIGN KEY (company_id, background_check_id) REFERENCES background_check (company_id, background_check_id)
);

-- Findings are added, never overwritten.
CREATE TABLE background_check_finding (
    finding_id         integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer       NOT NULL,
    item_id            integer       NOT NULL,
    status             varchar(20)   NOT NULL,
    comments           varchar(2000) NOT NULL,
    file_id            uuid,
    created_on         timestamptz   NOT NULL DEFAULT now(),
    created_by_user_id integer       NOT NULL REFERENCES user_master,
    CONSTRAINT fk_background_check_finding_item FOREIGN KEY (company_id, item_id) REFERENCES background_check_item (company_id, item_id),
    CONSTRAINT fk_background_check_finding_file FOREIGN KEY (company_id, file_id) REFERENCES stored_file (company_id, file_id)
);
CREATE INDEX ix_background_check_finding ON background_check_finding (item_id);

CREATE TABLE reference_check (
    reference_check_id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id         integer      NOT NULL,
    application_id     integer      NOT NULL,
    referee_name       varchar(150) NOT NULL,
    organization       varchar(150) NOT NULL,
    relationship       varchar(100) NOT NULL,
    contact            varchar(200) NOT NULL,
    status             varchar(20)  NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Completed', 'NotReachable')),
    outcome            varchar(20) CHECK (outcome IN ('Positive', 'Mixed', 'Negative')),
    comments           varchar(2000),
    checked_on         timestamptz,
    checked_by_user_id integer REFERENCES user_master,
    created_on         timestamptz  NOT NULL DEFAULT now(),
    created_by_user_id integer      NOT NULL REFERENCES user_master,
    row_version        integer      NOT NULL DEFAULT 1,
    CONSTRAINT fk_reference_check_application FOREIGN KEY (company_id, application_id) REFERENCES application (company_id, application_id),
    CONSTRAINT ck_reference_check_outcome CHECK ((status = 'Completed') = (outcome IS NOT NULL)),
    CONSTRAINT ck_reference_check_checked CHECK (status = 'Pending' OR (comments IS NOT NULL AND checked_on IS NOT NULL AND checked_by_user_id IS NOT NULL))
);
CREATE INDEX ix_reference_check ON reference_check (application_id);

-- ---------------------------------------------------------------- history is not rewritten
CREATE FUNCTION is_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION '% is append-only', TG_TABLE_NAME;
END $$;
CREATE TRIGGER tr_salary_proposal_line_append_only BEFORE UPDATE OR DELETE ON salary_proposal_line FOR EACH ROW EXECUTE FUNCTION is_append_only();
CREATE TRIGGER tr_salary_negotiation_append_only BEFORE UPDATE OR DELETE ON salary_negotiation FOR EACH ROW EXECUTE FUNCTION is_append_only();
CREATE TRIGGER tr_background_check_decision_append_only BEFORE UPDATE OR DELETE ON background_check_decision FOR EACH ROW EXECUTE FUNCTION is_append_only();
CREATE TRIGGER tr_background_check_finding_append_only BEFORE UPDATE OR DELETE ON background_check_finding FOR EACH ROW EXECUTE FUNCTION is_append_only();

-- An approved amount can never become a different amount.
CREATE FUNCTION salary_proposal_terms_are_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.application_id, NEW.revision_no, NEW.proposed_ctc, NEW.buyout_days, NEW.buyout_amount, NEW.joining_date, NEW.justification)
       IS DISTINCT FROM (OLD.application_id, OLD.revision_no, OLD.proposed_ctc, OLD.buyout_days, OLD.buyout_amount, OLD.joining_date, OLD.justification) THEN
        RAISE EXCEPTION 'A salary proposal never changes. Add a new revision.';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER tr_salary_proposal_final BEFORE UPDATE ON salary_proposal FOR EACH ROW EXECUTE FUNCTION salary_proposal_terms_are_final();
