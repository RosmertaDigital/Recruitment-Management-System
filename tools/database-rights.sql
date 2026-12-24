-- What the website may do in the database. Run it as the owner after every migration; running it again changes nothing.
-- The tests run the whole application with exactly these rights, so a missing one fails there first.
GRANT USAGE ON SCHEMA public TO rms_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO rms_app;

-- History can be added to and never changed. Triggers refuse it as well.
REVOKE UPDATE, DELETE ON audit_log, candidate_event, joining_deferral, salary_proposal_line, salary_negotiation, background_check_decision, background_check_finding FROM rms_app;
-- Merging two records of one person moves the timeline to the record that is kept. Nothing else in an entry can change.
GRANT UPDATE (candidate_id) ON candidate_event TO rms_app;

-- Only migrations write these.
REVOKE INSERT, UPDATE, DELETE ON schema_migration, permission_master FROM rms_app;
