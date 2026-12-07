-- Still snapshots of a dashboard (docs/dev/sharing.md, Snapshots; design 6.7): the app makes a PNG or a PDF of a
-- dashboard's page in the person's browser and saves it to their device. Nothing of it reaches the engine but this: when
-- the dashboard has a share now, that share's add-only history notes that a snapshot was saved, with the title of the
-- version it showed, that version, its format and its width. Never the image.
--
-- 1. dashboard_share_history's event check takes 'snapshot_made' too, whatever other events it takes by now.
-- 2. share_snapshot, for the app's own login alone (as every owner's function of 122): notes it in the history of the
--    dashboard's share that has not ended, and answers {recorded: true}; a dashboard with no share now notes nothing and
--    answers {recorded: false}.
--
-- It needs 122. No row is changed; nothing running changes meaning.

DO $$
BEGIN
 IF to_regclass('dashboard_share_history') IS NULL OR to_regclass('dashboard_shares') IS NULL THEN
   RAISE EXCEPTION 'Migration 124 needs migration 122 (dashboard sharing): tell the maintainers';
 END IF;
 IF to_regprocedure('share_owner(uuid)') IS NULL OR to_regprocedure('share_ended(dashboard_shares)') IS NULL THEN
   RAISE EXCEPTION 'Migration 124 needs migration 122 (dashboard sharing): tell the maintainers';
 END IF;
 IF to_regprocedure('share_snapshot(uuid,uuid,integer,text,text)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 124 has run in part: tell the maintainers';
 END IF;
END $$;

-- ---- 1. the history's events ----

-- The check on event, found by what it says (122 wrote it inline; a later migration may have written it again, with
-- events of its own), is written again with every event it takes and 'snapshot_made', in 122's form (event IN (...)).
-- Adding it reads every history row once; each keeps its event.
DO $$
DECLARE c record; events text[];
BEGIN
 SELECT k.conname, array_agg(DISTINCT e ORDER BY e) AS events INTO c
   FROM pg_constraint k CROSS JOIN LATERAL regexp_matches(pg_get_constraintdef(k.oid),'''([^'']+)''','g') x
   CROSS JOIN LATERAL unnest(string_to_array(btrim(x[1],'{}'),',')) e
   WHERE k.conrelid='dashboard_share_history'::regclass AND k.contype='c' AND pg_get_constraintdef(k.oid) ~ '^CHECK \(\(event = ANY'
   GROUP BY k.conname;
 IF c.conname IS NULL OR (SELECT count(*) FROM pg_constraint k WHERE k.conrelid='dashboard_share_history'::regclass AND k.contype='c'
     AND pg_get_constraintdef(k.oid) ~ '\mevent\M')<>1 OR NOT c.events::text[] @> ARRAY['made','ended'] THEN
   RAISE EXCEPTION 'Migration 124 expects one check on a share history''s event, as 122 wrote it: tell the maintainers';
 END IF;
 IF 'snapshot_made'=ANY(c.events::text[]) THEN RAISE EXCEPTION 'Migration 124 has run in part: tell the maintainers'; END IF;
 SELECT array_agg(e ORDER BY e) INTO events FROM unnest(array_append(c.events::text[],'snapshot_made'::text)) e;
 EXECUTE format('ALTER TABLE dashboard_share_history DROP CONSTRAINT %I',c.conname);
 EXECUTE format('ALTER TABLE dashboard_share_history ADD CONSTRAINT dashboard_share_history_event_check CHECK(event IN (%s))',
   (SELECT string_agg(quote_literal(e),',' ORDER BY e) FROM unnest(events) e));
END $$;

-- ---- 2. a snapshot saved ----

-- A still snapshot of version p_version of a dashboard, saved in the app as p_format (png or pdf) at p_width (phone or
-- desktop): noted in the history of the dashboard's share that has not ended (not ended, not past its end), with that
-- version's title. A dashboard with no such share notes nothing. A version that is not one of this dashboard's is
-- refused, as is a format or width that is not one of these. The image never reaches the engine.
CREATE FUNCTION share_snapshot(p_principal uuid,p_dashboard uuid,p_version integer,p_format text,p_width text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE who uuid; v dashboard_versions; s uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 who:=share_owner(p_principal);
 IF p_format IS NULL OR p_format NOT IN ('png','pdf') THEN RAISE EXCEPTION 'A snapshot is saved as a PNG or a PDF' USING ERRCODE='22023'; END IF;
 IF p_width IS NULL OR p_width NOT IN ('phone','desktop') THEN RAISE EXCEPTION 'A snapshot is of phone or desktop width' USING ERRCODE='22023'; END IF;
 IF NOT EXISTS(SELECT 1 FROM dashboards WHERE id=p_dashboard) THEN RAISE EXCEPTION 'That dashboard does not exist' USING ERRCODE='P0002'; END IF;
 SELECT * INTO v FROM dashboard_versions WHERE dashboard_id=p_dashboard AND version=p_version;
 IF v.version IS NULL THEN RAISE EXCEPTION 'That version is not one of this dashboard''s' USING ERRCODE='22023'; END IF;
 SELECT x.id INTO s FROM dashboard_shares x WHERE x.dashboard_id=p_dashboard AND NOT share_ended(x) ORDER BY x.created_at DESC, x.id LIMIT 1;
 IF s IS NULL THEN RETURN jsonb_build_object('recorded',false); END IF;
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal)
   VALUES(s,'snapshot_made',jsonb_build_object('title',v.title,'version',v.version,'format',p_format,'width',p_width),who);
 RETURN jsonb_build_object('recorded',true);
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION share_snapshot(uuid,uuid,integer,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 REVOKE ALL ON FUNCTION share_snapshot(uuid,uuid,integer,text,text) FROM PUBLIC;
END $$;

DO $$
DECLARE live integer;
BEGIN
 SELECT count(*) INTO live FROM dashboard_shares s WHERE NOT share_ended(s);
 RAISE NOTICE 'dashboard snapshots: % share(s) live or waiting now, none changed; a snapshot saved of a shared dashboard is noted in its share''s history as snapshot_made', live;
END $$;
