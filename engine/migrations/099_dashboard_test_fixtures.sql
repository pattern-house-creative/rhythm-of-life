-- The fixture mark belongs to the dashboard across revisions and restores. Existing dashboards start unmarked.
ALTER TABLE dashboards ADD COLUMN test boolean NOT NULL DEFAULT false;

-- Keep deletion evidence independently of the removed dashboard, its versions and its write history.
CREATE TABLE dashboard_deletions(
 dashboard_id uuid PRIMARY KEY, title text NOT NULL, test boolean NOT NULL,
 deleted_by uuid NOT NULL, deleted_at timestamptz NOT NULL DEFAULT now()
);
REVOKE ALL ON dashboard_deletions FROM PUBLIC;

CREATE OR REPLACE FUNCTION save_dashboard(p_principal uuid,p_dashboard uuid,p_restore int,p_version jsonb,p_stars text[] DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE target uuid:=coalesce(p_dashboard,gen_random_uuid()); numbered int:=1; earlier dashboard_versions; arranged jsonb;
  saved dashboards; landed text; declared jsonb; scoped boolean:=scopes_on(); person text;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['harness'],'Saving dashboards');
 IF p_version ? 'test' AND (p_dashboard IS NOT NULL OR jsonb_typeof(p_version->'test') <> 'boolean') THEN
   RAISE EXCEPTION 'A test mark is a boolean supplied only for a new dashboard' USING ERRCODE='22023';
 END IF;
 IF p_version ? 'layout' AND jsonb_typeof(p_version->'layout')<>'object' THEN
   RAISE EXCEPTION 'A layout is an object' USING ERRCODE='22023';
 END IF;
 IF scoped AND p_restore IS NULL THEN
   -- A saver cites only stars it reads now: those its feeds and writes name, and its layout's focus stars.
   IF NOT stars_readable((SELECT array_agg(s.star) FROM (
       SELECT n->>'graphId' AS star FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_version->'stars')='array' THEN p_version->'stars' ELSE '[]'::jsonb END) n
       UNION ALL
       SELECT btrim(p->'focus'->'near'->>'star') FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_version->'layout'->'parts')='array'
         THEN p_version->'layout'->'parts' ELSE '[]'::jsonb END) p WHERE p->>'kind'='map' AND p->'focus'->'near'->>'star' IS NOT NULL) s),p_stars) THEN
     RAISE EXCEPTION 'A dashboard names stars its saver reads' USING ERRCODE='22023';
   END IF;
   person:=(SELECT person_id FROM principals WHERE id=p_principal);
   IF EXISTS(SELECT 1 FROM jsonb_array_elements(coalesce(CASE WHEN jsonb_typeof(p_version->'feeds')='array' THEN p_version->'feeds' END,'[]'::jsonb)
       || coalesce(CASE WHEN jsonb_typeof(p_version->'writes')='array' THEN p_version->'writes' END,'[]'::jsonb)) f
     WHERE f->>'kind'='log' AND f->>'subject' IS DISTINCT FROM 'household' AND f->>'subject' IS DISTINCT FROM person) THEN
     RAISE EXCEPTION 'A log a dashboard reads or writes is your own or the household''s' USING ERRCODE='22023';
   END IF;
 END IF;
 IF p_dashboard IS NULL THEN
   IF p_restore IS NOT NULL THEN RAISE EXCEPTION 'Restoring needs a dashboard' USING ERRCODE='22023'; END IF;
   landed:=derived_subject(p_principal,dashboard_cites(p_version->'cited',p_version->'feeds',p_version->'writes'),NULL);
   INSERT INTO dashboards(id,created_by,subject_id,test,scope) VALUES(target,p_principal,landed,coalesce((p_version->>'test')::boolean,false),CASE WHEN landed='household' THEN 'shared' ELSE 'private' END);
   arranged:=p_version->'layout';
   declared:=p_version->'writes';
 ELSE
   SELECT * INTO saved FROM dashboards WHERE id=target FOR UPDATE;
   IF NOT FOUND OR NOT dashboard_readable(p_principal,target,p_stars) THEN RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002'; END IF;
   IF NOT may_change(p_principal,saved.subject_id,saved.created_by) THEN
     RAISE EXCEPTION 'Only its owner, the person who made it or an admin changes this dashboard' USING ERRCODE='42501';
   END IF;
   SELECT max(version)+1 INTO numbered FROM dashboard_versions WHERE dashboard_id=target;
   IF p_restore IS NOT NULL THEN
     SELECT * INTO earlier FROM dashboard_versions WHERE dashboard_id=target AND version=p_restore;
     IF NOT FOUND OR NOT dashboard_version_readable(p_principal,target,p_restore,p_stars) THEN
       RAISE EXCEPTION 'Unknown dashboard version' USING ERRCODE='P0002';
     END IF;
     landed:=derived_subject(p_principal,dashboard_cites(p_version->'cited',earlier.feeds,earlier.writes),saved.subject_id);
     declared:=earlier.writes;
   ELSE
     landed:=derived_subject(p_principal,dashboard_cites(p_version->'cited',p_version->'feeds',p_version->'writes'),saved.subject_id);
     declared:=p_version->'writes';
   END IF;
   -- A next version or a restore keeps its dashboard's subject unless it is an un-share by the dashboard's own author
   -- (memory.md section 5): only the person who made a Family dashboard takes it into their own private scope. Anyone
   -- else, an admin included, saves a new dashboard instead, so no one hides a Family dashboard from its author or
   -- Family. (derived_subject only narrows, so landed differs only for a Family dashboard going private.)
   IF scoped AND landed<>saved.subject_id AND NOT coalesce((SELECT a.person_id=landed AND c.person_id=landed
       FROM principals a,principals c WHERE a.id=saved.created_by AND c.id=p_principal),false) THEN
     RAISE EXCEPTION 'This version would make a Family dashboard private, which only the person who made it does; save it as a new dashboard, or name the household''s log' USING ERRCODE='22023';
   END IF;
   UPDATE dashboards SET updated_at=now(),subject_id=landed,scope=CASE WHEN landed='household' THEN 'shared' ELSE 'private' END WHERE id=target;
   arranged:=coalesce(p_version->'layout',(SELECT coalesce(l.layout,v.layout) FROM dashboard_versions v
     LEFT JOIN dashboard_layouts l ON l.dashboard_id=v.dashboard_id AND l.version=v.version
     WHERE v.dashboard_id=target AND v.version=numbered-1));
 END IF;
 IF scoped AND landed<>'household' AND EXISTS(SELECT 1 FROM jsonb_array_elements(
     coalesce(CASE WHEN jsonb_typeof(declared)='array' THEN declared END,'[]'::jsonb)) w
   WHERE w->>'kind'='log' AND w->>'subject' IS DISTINCT FROM landed) THEN
   RAISE EXCEPTION 'A private dashboard''s log writes are its owner''s' USING ERRCODE='22023';
 END IF;
 IF p_restore IS NOT NULL THEN
   IF p_version ? 'layout' THEN RAISE EXCEPTION 'A restore brings back that version''s own layout' USING ERRCODE='22023'; END IF;
   arranged:=coalesce((SELECT layout FROM dashboard_layouts WHERE dashboard_id=target AND version=p_restore),earlier.layout);
   INSERT INTO dashboard_versions(dashboard_id,version,title,description,html,feeds,stars,writes,note,restored_from,saved_by,layout)
   VALUES(target,numbered,earlier.title,earlier.description,earlier.html,earlier.feeds,earlier.stars,earlier.writes,p_version->>'note',p_restore,
     p_principal,arranged);
 ELSE
   INSERT INTO dashboard_versions(dashboard_id,version,title,description,html,feeds,stars,writes,note,saved_by,layout)
   VALUES(target,numbered,p_version->>'title',coalesce(p_version->>'description',''),p_version->>'html',p_version->'feeds',
     p_version->'stars',coalesce(p_version->'writes','[]'::jsonb),p_version->>'note',p_principal,arranged);
 END IF;
 RETURN jsonb_build_object('id',target,'version',numbered);
END $$;

CREATE OR REPLACE FUNCTION dashboard_json(d dashboards,v dashboard_versions,p_code boolean,p_principal uuid,p_stars text[]) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT jsonb_build_object('id',d.id,'version',v.version,'latest',(SELECT max(version) FROM dashboard_versions WHERE dashboard_id=d.id),
   'test',d.test,'title',v.title,'description',v.description,'stars',v.stars,'note',v.note,'restoredFrom',v.restored_from,
   'savedAt',v.created_at,'createdAt',d.created_at,'updatedAt',d.updated_at,'writes',v.writes,
   'editsAllowed',jsonb_array_length(v.writes)>0 AND d.edits_allowed IS NOT NULL AND d.edits_allowed=v.writes,
   'corners',(SELECT coalesce(jsonb_agg(c.corner ORDER BY c.corner),'[]'::jsonb) FROM ambient_cards_of(p_principal) c
     WHERE c.dashboard_id=d.id),
   'versions',(SELECT jsonb_agg(jsonb_build_object('version',h.version,'note',h.note,'restoredFrom',h.restored_from,'savedAt',h.created_at)
     ORDER BY h.version DESC) FROM (SELECT * FROM dashboard_versions x WHERE x.dashboard_id=d.id
       AND (NOT scopes_on() OR dashboard_version_readable(p_principal,d.id,x.version,p_stars)) ORDER BY x.version DESC LIMIT 100) h),
   'layout',dashboard_cards_shown(coalesce(l.layout,v.layout),p_principal,p_stars),'layoutRevision',coalesce(l.revision,0),
   'layoutNote',l.note,'layoutSavedAt',l.saved_at)
   || CASE WHEN p_code THEN jsonb_build_object('feeds',v.feeds,'html',v.html) ELSE '{}'::jsonb END
 FROM (SELECT 1) one LEFT JOIN dashboard_layouts l ON l.dashboard_id=d.id AND l.version=v.version
$$;

CREATE FUNCTION set_dashboard_test(p_principal uuid,p_dashboard uuid,p_test boolean,p_stars text[] DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE saved dashboards;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['app'],'Changing a dashboard test mark');
 SELECT * INTO saved FROM dashboards WHERE id=p_dashboard FOR UPDATE;
 IF NOT FOUND OR NOT dashboard_readable(p_principal,p_dashboard,p_stars) THEN
   RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002';
 END IF;
 IF NOT may_change(p_principal,saved.subject_id,saved.created_by) THEN
   RAISE EXCEPTION 'Only its owner, the person who made it or an admin changes this dashboard' USING ERRCODE='42501';
 END IF;
 UPDATE dashboards SET test=p_test WHERE id=p_dashboard;
 RETURN jsonb_build_object('id',p_dashboard,'test',p_test);
END $$;

CREATE OR REPLACE FUNCTION delete_dashboard(p_principal uuid,p_dashboard uuid,p_title text,p_stars text[] DEFAULT NULL) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE named text; versions int; writes int; cards int; saved dashboards;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['harness'],'Deleting dashboards');
 SELECT * INTO saved FROM dashboards WHERE id=p_dashboard FOR UPDATE;
 IF NOT FOUND OR NOT dashboard_readable(p_principal,p_dashboard,p_stars) THEN RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002'; END IF;
 IF NOT may_change(p_principal,saved.subject_id,saved.created_by) THEN
   RAISE EXCEPTION 'Only its owner, the person who made it or an admin deletes this dashboard' USING ERRCODE='42501';
 END IF;
 SELECT title INTO named FROM dashboard_versions WHERE dashboard_id=p_dashboard ORDER BY version DESC LIMIT 1;
 IF (NOT saved.test OR p_title IS NOT NULL) AND named IS DISTINCT FROM p_title THEN RAISE EXCEPTION 'The title does not match the dashboard' USING ERRCODE='22023'; END IF;
 SELECT count(*) INTO versions FROM dashboard_versions WHERE dashboard_id=p_dashboard;
 SELECT count(*) INTO writes FROM dashboard_writes WHERE dashboard_id=p_dashboard AND reads_subject(p_principal,subject_id);
 SELECT count(*) INTO cards FROM ambient_cards WHERE dashboard_id=p_dashboard AND reads_subject(p_principal,subject_id);
 INSERT INTO dashboard_deletions(dashboard_id,title,test,deleted_by) VALUES(p_dashboard,named,saved.test,p_principal);
 DELETE FROM dashboards WHERE id=p_dashboard;
 RETURN jsonb_build_object('id',p_dashboard,'title',named,'versions',versions,'writes',writes,'corners',cards);
END $$;

DO $$
DECLARE f text;
BEGIN
 FOREACH f IN ARRAY ARRAY['save_dashboard(uuid,uuid,int,jsonb,text[])','dashboard_json(dashboards,dashboard_versions,boolean,uuid,text[])',
   'set_dashboard_test(uuid,uuid,boolean,text[])','delete_dashboard(uuid,uuid,text,text[])']
 LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',f,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END $$;
