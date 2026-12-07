-- A dashboard page may hold 2,000,000 characters, up from 300,000 (docs/dev/migration-compat.md, 120): room for a 3D
-- library such as three.js and the page's own code. The engine (DashboardDraft.MaxHtml) and the app say the same.
--
-- 1. dashboard_versions' check on its page, which 013 wrote inline (length(html) BETWEEN 1 AND 300000), is replaced by
--    dashboard_versions_html_check, length(html) BETWEEN 1 AND 2000000. It is found by what it says, whatever its name.
--    Every saved version keeps its whole page; none changes.
-- 2. studio_change: 075's body, line for line, but for its one bound on an update's draft. 075 refused a payload whose text
--    was over 350000 characters (300,000 for the page and 50,000 for the rest), so a page with many quotes or line ends,
--    which its text writes as two characters each, was refused below the page limit. Now the page is held to the same
--    2,000,000 characters as a saved version's, and everything else in the payload to 075's 350000, so no draft 075 took
--    is refused. Its search path is pinned again and public execution revoked, as 076 left it.
--
-- It follows 075 and 076 (Studio) and needs nothing newer. An engine of the release before refuses a page over 300,000
-- characters itself and never sends one; nothing needs pausing.

DO $$ DECLARE checks int; BEGIN
 IF to_regclass('dashboard_versions') IS NULL OR to_regclass('studio_sessions') IS NULL
   OR to_regprocedure('studio_change(uuid,uuid,text,text,uuid,integer,jsonb,text[])') IS NULL THEN
   RAISE EXCEPTION 'Migration 120 follows 075 (Studio): upgrade to it first'; END IF;
 SELECT count(*) INTO checks FROM pg_constraint
 WHERE conrelid='dashboard_versions'::regclass AND contype='c' AND pg_get_constraintdef(oid) ~ 'length\(html\)';
 IF checks<>1 THEN
   RAISE EXCEPTION 'dashboard_versions has % checks on its page, not the one this migration knows: tell the maintainers',checks; END IF;
 IF (SELECT pg_get_constraintdef(oid) FROM pg_constraint
     WHERE conrelid='dashboard_versions'::regclass AND contype='c' AND pg_get_constraintdef(oid) ~ 'length\(html\)') !~ '300000' THEN
   RAISE EXCEPTION 'dashboard_versions'' page check is not 013''s (300000): migration 120 has run, tell the maintainers'; END IF;
 IF (SELECT prosrc FROM pg_proc WHERE oid=to_regprocedure('studio_change(uuid,uuid,text,text,uuid,integer,jsonb,text[])')) !~ 'length\(p_payload::text\)>350000' THEN
   RAISE EXCEPTION 'studio_change''s bound on a draft is not 075''s: migration 120 has run in part, tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The page check, by its own name now. Adding it reads every saved version once; each is 300,000 characters or fewer.
DO $$ BEGIN
 EXECUTE format('ALTER TABLE dashboard_versions DROP CONSTRAINT %I, ADD CONSTRAINT dashboard_versions_html_check CHECK(length(html) BETWEEN 1 AND 2000000)',
   (SELECT conname FROM pg_constraint WHERE conrelid='dashboard_versions'::regclass AND contype='c' AND pg_get_constraintdef(oid) ~ 'length\(html\)'));
END $$;

-- 2. 075's studio_change, with an update's draft held to a page of 2,000,000 characters and 350000 for the rest.
CREATE OR REPLACE FUNCTION studio_change(p_principal uuid,p_id uuid,p_screen text,p_op text,p_request uuid,p_expected int,
 p_payload jsonb,p_stars text[] DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE s studio_sessions; role text; prior studio_requests; reply jsonb; fp text; d uuid; v int; l int;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['harness','app'],'Studio');
 SELECT r.role INTO role FROM principals r WHERE r.id=p_principal;
 IF p_op='begin' THEN
   IF role<>'harness' OR p_screen IS NULL THEN RAISE EXCEPTION 'Only an agent starts Studio' USING ERRCODE='42501'; END IF;
   PERFORM 1 FROM screens WHERE id=p_screen AND seen_at>now()-interval '60 seconds' FOR UPDATE;
   IF NOT FOUND THEN RAISE EXCEPTION 'Target screen is not open' USING ERRCODE='P0002'; END IF;
   IF NOT EXISTS(SELECT 1 FROM studio_sessions WHERE id=p_id) THEN
     d:=(p_payload->>'dashboard')::uuid;
     IF d IS NOT NULL THEN
       IF NOT dashboard_readable(p_principal,d,p_stars) THEN RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002'; END IF;
       SELECT max(version) INTO v FROM dashboard_versions WHERE dashboard_id=d;
       SELECT coalesce(revision,0) INTO l FROM dashboard_layouts WHERE dashboard_id=d AND version=v;
     END IF;
     UPDATE studio_sessions SET status='canceled' WHERE screen=p_screen AND status='active' AND expires_at<=now();
     IF EXISTS(SELECT 1 FROM studio_sessions WHERE screen=p_screen AND status='active') THEN
       RAISE EXCEPTION 'This screen already has an active Studio session' USING ERRCODE='22023';
     END IF;
     INSERT INTO studio_sessions(id,owner,screen,dashboard,base_version,base_layout)
       VALUES(p_id,p_principal,p_screen,d,coalesce(v,0),coalesce(l,0));
   END IF;
 END IF;
 SELECT * INTO s FROM studio_sessions WHERE id=p_id FOR UPDATE;
 s:=studio_access(p_principal,p_id,p_screen,p_stars);
 IF p_op='begin' AND (s.screen IS DISTINCT FROM p_screen OR s.dashboard IS DISTINCT FROM (p_payload->>'dashboard')::uuid) THEN
   RAISE EXCEPTION 'The session target is immutable' USING ERRCODE='22023'; END IF;
 IF s.status='active' AND s.expires_at<=now() THEN
   UPDATE studio_sessions SET status='canceled' WHERE id=p_id; s.status:='canceled';
 END IF;
 IF p_op='read' THEN RETURN to_jsonb(s)-'owner'; END IF;
 IF p_request IS NULL THEN RAISE EXCEPTION 'requestId is required' USING ERRCODE='22023'; END IF;
 fp:=md5(jsonb_build_array(p_op,p_expected,coalesce(p_payload->'fingerprint',p_payload))::text);
 SELECT * INTO prior FROM studio_requests WHERE session=p_id AND request=p_request;
 IF FOUND THEN
   IF prior.fingerprint<>fp THEN RAISE EXCEPTION 'requestId was used for another operation' USING ERRCODE='22023'; END IF;
   RETURN (to_jsonb(s)-'owner')||jsonb_build_object('replayed',true,'appliedRevision',prior.reply->'revision');
 END IF;
 IF s.status<>'active' OR s.expires_at<=now() THEN RAISE EXCEPTION 'Studio session has ended' USING ERRCODE='22023'; END IF;
 IF p_op NOT IN ('begin','cancel','discard','feedback') AND p_expected IS DISTINCT FROM s.revision THEN
   RAISE EXCEPTION 'Draft revision changed; read Studio again' USING ERRCODE='22023';
 END IF;
 IF role='harness' AND p_op IN ('validate','feedback') THEN RAISE EXCEPTION 'Only the target screen reports this' USING ERRCODE='42501'; END IF;
 IF role='app' AND p_op IN ('begin','update','progress') THEN RAISE EXCEPTION 'Only the owning agent supplies drafts' USING ERRCODE='42501'; END IF;
 CASE p_op
 WHEN 'begin' THEN NULL;
 WHEN 'update' THEN
   IF s.revision>=100 OR p_payload->'draft' IS NULL OR length(p_payload->'draft'->>'html')>2000000
     OR length((p_payload #- '{draft,html}')::text)>350000 THEN
     RAISE EXCEPTION 'Draft exceeds the session limits' USING ERRCODE='22023'; END IF;
   s.revision:=s.revision+1; s.candidate:=p_payload->'draft'; s.controls:=coalesce(p_payload->'controls','[]');
 WHEN 'progress' THEN NULL;
 WHEN 'validate' THEN
   IF s.candidate IS NULL THEN RAISE EXCEPTION 'No candidate to validate' USING ERRCODE='22023'; END IF;
   IF p_payload->>'ok'='true' THEN s.valid_revision:=s.revision; s.preview:=s.candidate; s.preview_controls:=s.controls;
   ELSIF s.valid_revision=s.revision THEN s.valid_revision:=0; END IF;
 WHEN 'feedback' THEN
   IF jsonb_array_length(s.feedback)>=100 THEN RAISE EXCEPTION 'Feedback queue is full' USING ERRCODE='22023'; END IF;
   s.feedback_seq:=s.feedback_seq+1;
   s.feedback:=s.feedback||jsonb_build_array(jsonb_build_object('seq',s.feedback_seq,'text',p_payload->>'text','at',clock_timestamp()));
 WHEN 'cancel' THEN s.status:='canceled';
 WHEN 'discard' THEN s.status:='discarded';
 ELSE RAISE EXCEPTION 'Unknown Studio operation' USING ERRCODE='22023';
 END CASE;
 s.events:=s.events||jsonb_build_array(jsonb_build_object('seq',jsonb_array_length(s.events)+1,'op',p_op,'revision',s.revision,
   'at',clock_timestamp(),'message',p_payload->>'message','ok',p_payload->'ok'));
 IF jsonb_array_length(s.events)>400 THEN RAISE EXCEPTION 'Studio event limit reached' USING ERRCODE='22023'; END IF;
 UPDATE studio_sessions SET revision=s.revision,valid_revision=s.valid_revision,status=s.status,candidate=s.candidate,preview=s.preview,
 controls=s.controls,preview_controls=s.preview_controls,events=s.events,feedback=s.feedback,feedback_seq=s.feedback_seq,updated_at=clock_timestamp() WHERE id=p_id;
 reply:=to_jsonb(s)-'owner';
 INSERT INTO studio_requests VALUES(p_id,p_request,fp,jsonb_build_object('revision',s.revision,'status',s.status));
 RETURN reply;
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION studio_change(uuid,uuid,text,text,uuid,integer,jsonb,text[]) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 REVOKE ALL ON FUNCTION studio_change(uuid,uuid,text,text,uuid,integer,jsonb,text[]) FROM PUBLIC;
END $$;

-- What it found, so a rehearsal can be checked by eye: how many saved versions there are, the longest page among them in
-- characters (each stays as it was), and how many Studio drafts are open.
DO $$ DECLARE versions bigint; longest int; open_drafts bigint; BEGIN
 SELECT count(*),coalesce(max(length(html)),0) INTO versions,longest FROM dashboard_versions;
 SELECT count(*) INTO open_drafts FROM studio_sessions WHERE status='active';
 RAISE NOTICE 'page limit: a dashboard page may hold 2000000 characters now; % saved version(s), the longest % characters, none changed; % open Studio draft(s)',
   versions,longest,open_drafts;
END $$;
