-- A collection reader is a distinct credential. The harness tools and OAuth consent require the harness role.
ALTER TABLE principals DROP CONSTRAINT principals_role_check;
ALTER TABLE principals ADD CONSTRAINT principals_role_check CHECK(role IN ('legacy','system','harness','app','ingest','capture','reader'));
ALTER TABLE principals ADD COLUMN read_project uuid REFERENCES memory_projects(id) ON DELETE SET NULL;
ALTER TABLE principals ADD CONSTRAINT principals_read_project CHECK(read_project IS NULL OR role='reader');

-- Keep the operator's token creation and revocation audit for the new role as well.
CREATE OR REPLACE FUNCTION admin_audit_principals() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE r principals:=CASE WHEN TG_OP='DELETE' THEN OLD ELSE NEW END; event text;
BEGIN
 IF NOT (r.role IN ('harness','ingest','legacy','capture','reader') OR r.role='app' AND r.person_id IS NOT NULL) THEN RETURN NULL; END IF;
 event:=CASE WHEN TG_OP='INSERT' THEN 'token_made' WHEN TG_OP='DELETE' THEN 'token_deleted'
   WHEN NEW.enabled IS DISTINCT FROM OLD.enabled THEN CASE WHEN NEW.enabled THEN 'token_enabled' ELSE 'token_disabled' END END;
 IF event IS NOT NULL THEN
   PERFORM admin_event_row(event,r.person_id,r.id,jsonb_strip_nulls(jsonb_build_object('name',r.name,'role',r.role,'plugin',r.plugin,
     'terminal',CASE WHEN r.terminal THEN true END,'readProject',r.read_project)));
 END IF;
 RETURN NULL;
END $$;
DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION admin_audit_principals() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
