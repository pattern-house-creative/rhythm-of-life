-- The authenticated reader keeps its own hash, expiry and revocation. Its approved read identity is immutable
-- through the token CLI and never follows a newly issued token that happens to reuse the same name.
ALTER TABLE principals ADD COLUMN read_as uuid REFERENCES principals(id) ON DELETE SET NULL;
ALTER TABLE principals ADD CONSTRAINT principals_read_as CHECK(read_as IS NULL OR
    (role='reader' AND read_project IS NULL AND read_as<>id));

-- Record the approved visibility binding alongside the issued reader's own identity.
CREATE OR REPLACE FUNCTION admin_audit_principals() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE r principals:=CASE WHEN TG_OP='DELETE' THEN OLD ELSE NEW END; event text;
BEGIN
 IF NOT (r.role IN ('harness','ingest','legacy','capture','reader') OR r.role='app' AND r.person_id IS NOT NULL) THEN RETURN NULL; END IF;
 event:=CASE WHEN TG_OP='INSERT' THEN 'token_made' WHEN TG_OP='DELETE' THEN 'token_deleted'
   WHEN NEW.enabled IS DISTINCT FROM OLD.enabled THEN CASE WHEN NEW.enabled THEN 'token_enabled' ELSE 'token_disabled' END END;
 IF event IS NOT NULL THEN
   PERFORM admin_event_row(event,r.person_id,r.id,jsonb_strip_nulls(jsonb_build_object('name',r.name,'role',r.role,'plugin',r.plugin,
     'terminal',CASE WHEN r.terminal THEN true END,'readProject',r.read_project,'readAs',r.read_as)));
 END IF;
 RETURN NULL;
END $$;
DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION admin_audit_principals() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
