-- Found by timing every page on five years of data (60,000 candidates, 90,000 applications).
-- The stage of an application is worked out from its interviews and letters, and neither could be found by application.
CREATE INDEX ix_interview_application ON interview (application_id);
CREATE INDEX ix_offer_letter_application ON offer_letter (application_id, letter_type);
-- Reports ask which stages an application reached.
CREATE INDEX ix_candidate_event_stage ON candidate_event (application_id, to_status, created_on) WHERE to_status IS NOT NULL;
CREATE INDEX ix_upload_link_application ON upload_link (application_id);
