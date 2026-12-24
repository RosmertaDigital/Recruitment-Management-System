-- A consent refers to the version of the notice the person was shown. If a published version could be
-- changed, nobody could prove later what they agreed to. A new text is always a new version.
CREATE FUNCTION privacy_notice_is_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'A published privacy notice cannot be changed. Publish a new version.';
END $$;
CREATE TRIGGER tr_privacy_notice_final BEFORE UPDATE OR DELETE ON privacy_notice FOR EACH ROW EXECUTE FUNCTION privacy_notice_is_final();