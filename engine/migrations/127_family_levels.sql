-- Family levels (docs/dev/family-accounts.md sections 4 (f), 5 and 7; docs/dev/memory.md sections 5 and 8;
-- docs/dev/sharing.md; docs/security.md, How an install switches on and The guest door): with per-person scopes on, a
-- thing is Private, Household or Shared with guests, and nobody picks single people inside the household. All of it
-- waits for memory.scopes: with scopes off, every install's mode, every function here answers as the one it replaces,
-- nothing lands differently, no row is written and every refusal is as before.
--
-- 1. The owner's reader (person_reader): a person's own login that holds no token, the terminal's (044), made when
--    first needed as the terminal makes it. What is read "as its owner" is read through it: a Household reader's
--    reads of a dashboard shared with the Household, and a guest's reads of a Private dashboard shared with guests.
-- 2. A person's new dashboard lands Private (save_dashboard): with scopes on, a new dashboard saved by a login bound to
--    a person lands in that person's scope, whatever it cites, unless its writes name the household's log (only a
--    Household dashboard writes that). A next version keeps or narrows its subject, never widens it, as before.
-- 3. Share with Household for a dashboard (dashboard_household_shares): its owner shares exactly the version they saw;
--    the Household (every member and the household view) reads that version alone, its feeds read as its owner, and
--    nothing else of the owner's: never its sources on the map or in search, other dashboards, connected accounts or
--    the knowledge under them. A newer version waits for its owner's confirm, as the guest door's does. Make private
--    takes it back, and the Household stops reading it at its next read. Recorded in the setup audit.
-- 4. Make private (make_memory_private, make_dashboard_private): a memory
--    its author takes back as built (048's share_memory); a memory or a dashboard nobody wrote is made the mover's
--    once (Make it mine), recorded in its history and the setup audit, and the other members see "moved to Private
--    by" the mover with its title for 14 days (private_moves, private_move_notices); a Household dashboard its author
--    wrote goes to its author's Private; one of the caller's own Private dashboards shared with the Household is taken
--    back.
-- 5. The level on every dashboard (dashboard_json): level private, household or guests, its owner, and for its owner
--    the Household share and the move that made it theirs; for a Household reader of a shared one, only that version.
-- 6. A guest share reads its approved version as the adult who made the share. With scopes off or for a
--    share made from the household view, its reader is the household app login. A screen never supplies the reader.
--
-- It needs 125 and 126. Functions replaced: save_dashboard (099), dashboard_version_readable and dashboard_readable
-- (027), read_dashboards, save_dashboard_layout and write_dashboard_log (027), dashboard_json (099), share_door_open
-- (122), share_reader(), share_guest_write, share_door_write_log and share_door_write_start (125);
-- checked_tables() is extended as 125 extends it. New: the tables dashboard_household_shares and private_moves (checked
-- tables: written only through the functions here), and the functions below. The number is provisional.

DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_proc WHERE pronamespace=current_schema()::regnamespace AND proname='share_guest_write') THEN
   RAISE EXCEPTION 'Migration 127 needs migration 125 (guest changes): tell the maintainers';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='principals' AND column_name='screen') THEN
   RAISE EXCEPTION 'Migration 127 needs migration 126 (family sign-in): tell the maintainers';
 END IF;
 IF to_regclass('dashboard_household_shares') IS NOT NULL OR to_regclass('private_moves') IS NOT NULL
   OR EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='dashboards' AND column_name='private_by')
   OR EXISTS(SELECT 1 FROM pg_proc WHERE pronamespace=current_schema()::regnamespace AND proname IN ('person_reader','make_dashboard_private')) THEN
   RAISE EXCEPTION 'Migration 127 has run in part: tell the maintainers';
 END IF;
END $$;

SET CONSTRAINTS ALL IMMEDIATE;

-- ---- 1. the owner's reader ----

-- A current person's enabled terminal login, or null: what a read "as its owner" reads through. Looked up only.
CREATE FUNCTION person_reader_of(p_person text) RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT p.id FROM principals p JOIN subjects s ON s.id=p.person_id AND s.kind='person' AND s.status='current'
 WHERE p.person_id=p_person AND p.terminal AND p.enabled ORDER BY p.created_at DESC LIMIT 1
$$;

-- The same, made now when the person has none, as rhythm remember makes it (Cli/TerminalLogin.cs): role harness, bound
-- to the person, marked terminal, its token hash of random bytes nobody keeps, refused at the door. One maker at a time
-- per person (the terminal's own lock), and only for a current person: null otherwise. The admin audit records it made
-- by the engine's job owner-reader, then the writer the transaction had named is named again.
CREATE FUNCTION person_reader(p_person text) RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE known uuid; v_name text; made uuid:=gen_random_uuid();
 was_channel text:=coalesce(current_setting('rhythm.audit_channel',true),'');
 was_actor text:=coalesce(current_setting('rhythm.audit_actor',true),'');
 was_job text:=coalesce(current_setting('rhythm.audit_job',true),'');
BEGIN
 known:=person_reader_of(p_person);
 IF known IS NOT NULL OR p_person IS NULL THEN RETURN known; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('terminal-login:'||p_person,0));
 PERFORM 1 FROM subjects WHERE id=p_person AND kind='person' AND status='current' FOR SHARE;
 IF NOT FOUND THEN RETURN NULL; END IF;
 known:=person_reader_of(p_person);
 IF known IS NOT NULL THEN RETURN known; END IF;
 v_name:='terminal-'||p_person;
 IF EXISTS(SELECT 1 FROM principals WHERE name=v_name AND enabled AND role<>'legacy') THEN
   v_name:=v_name||'-'||left(encode(sha256(convert_to(gen_random_uuid()::text,'UTF8')),'hex'),8);
 END IF;
 PERFORM set_config('rhythm.audit_channel','system',true),set_config('rhythm.audit_actor','',true),
   set_config('rhythm.audit_job','owner-reader',true);
 INSERT INTO principals(id,name,token_hash,role,person_id,terminal)
 VALUES(made,v_name,encode(sha256(convert_to(gen_random_uuid()::text||gen_random_uuid()::text||clock_timestamp()::text,'UTF8')),'hex'),
   'harness',p_person,true);
 PERFORM set_config('rhythm.audit_channel',was_channel,true),set_config('rhythm.audit_actor',was_actor,true),
   set_config('rhythm.audit_job',was_job,true);
 RETURN made;
END $$;

-- One row of the setup audit for a level change, named as the caller's own (app for the app's login, cli for the
-- terminal's, mcp for an AI client's), then the writer the transaction had named is named again. Ids and names only.
CREATE FUNCTION level_event(p_event text,p_person text,p_principal uuid,p_detail jsonb) RETURNS void LANGUAGE plpgsql AS $$
DECLARE login principals;
 was_channel text:=coalesce(current_setting('rhythm.audit_channel',true),'');
 was_actor text:=coalesce(current_setting('rhythm.audit_actor',true),'');
 was_job text:=coalesce(current_setting('rhythm.audit_job',true),'');
BEGIN
 SELECT * INTO login FROM principals WHERE id=p_principal;
 PERFORM set_config('rhythm.audit_channel',CASE WHEN login.role='app' THEN 'app' WHEN login.terminal THEN 'cli' ELSE 'mcp' END,true),
   set_config('rhythm.audit_actor',CASE WHEN login.terminal THEN '' ELSE coalesce(p_principal::text,'') END,true),
   set_config('rhythm.audit_job','',true);
 PERFORM admin_event_row(p_event,p_person,NULL,p_detail);
 PERFORM set_config('rhythm.audit_channel',was_channel,true),set_config('rhythm.audit_actor',was_actor,true),
   set_config('rhythm.audit_job',was_job,true);
END $$;

-- ---- 2. tables: a dashboard's Household share, and moves to Private ----

-- A Private dashboard its owner shared with the Household: the version the Household reads (approved_version) and who
-- shared it. One per dashboard; Make private deletes it, and the Household's next read finds nothing. With scopes off
-- nothing writes one, and none decides anything. Each change is in the setup audit (household_shared, household_confirmed,
-- household_unshared), written by the function that makes it.
CREATE TABLE dashboard_household_shares(
 dashboard_id uuid PRIMARY KEY REFERENCES dashboards ON DELETE CASCADE,
 person_id text NOT NULL REFERENCES subjects,
 approved_version integer NOT NULL CHECK(approved_version BETWEEN 1 AND 10000),
 shared_by uuid NOT NULL,
 shared_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 confirmed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 -- The version's layout as its owner had arranged it when they shared or confirmed it: the Household reads that, so a
 -- later re-arrangement reaches it only with the owner's next confirm.
 layout jsonb NOT NULL
);
REVOKE ALL ON dashboard_household_shares FROM PUBLIC;

-- How a person's dashboard came to be Private under these levels: landing (a new dashboard a person saved with scopes
-- on) or move (Make private took a Household one). rhythm scopes off is refused while one exists (Principals'
-- PrivateNative), as it is for a private memory. Null on every dashboard before this, and on one only narrowed to a
-- person by what it cites (027), which goes back to the household's model with its rows when scopes go off, as before.
ALTER TABLE dashboards ADD COLUMN private_by text CHECK(private_by IN ('landing','move'));

-- A memory or a dashboard nobody wrote that a person made theirs (Make it mine), once: who, when, and its title (a
-- memory's first line, a dashboard's title, at most 120 characters), which the other members are shown for 14 days
-- and which is then cleared. Gone with its record.
CREATE TABLE private_moves(
 id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
 kind text NOT NULL CHECK(kind IN ('memory','dashboard')),
 memory_id uuid UNIQUE REFERENCES memories ON DELETE CASCADE,
 dashboard_id uuid UNIQUE REFERENCES dashboards ON DELETE CASCADE,
 person_id text NOT NULL REFERENCES subjects,
 principal_id uuid,
 title text CHECK(title IS NULL OR char_length(title) BETWEEN 1 AND 120),
 at timestamptz NOT NULL DEFAULT clock_timestamp(),
 CHECK((kind='memory')=(memory_id IS NOT NULL) AND (kind='dashboard')=(dashboard_id IS NOT NULL))
);
CREATE INDEX private_moves_at ON private_moves(at DESC);
REVOKE ALL ON private_moves FROM PUBLIC;

DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['dashboard_household_shares','private_moves']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- ---- 3. reading a dashboard through its Household share ----

-- Whether p_principal reads version p_version of p_dashboard through its Household share: scopes on; the share names
-- exactly that version, which exists; its owner is still the dashboard's subject, a current person and a member of
-- Family; and the caller reads the Household but not the owner's own scope (the owner reads their dashboard as theirs).
CREATE FUNCTION dashboard_household_reads(p_principal uuid,p_dashboard uuid,p_version int) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT scopes_on() AND EXISTS(SELECT 1 FROM dashboard_household_shares h
     JOIN dashboards d ON d.id=h.dashboard_id AND d.subject_id=h.person_id
     JOIN subjects s ON s.id=h.person_id AND s.kind='person' AND s.status='current'
   WHERE h.dashboard_id=p_dashboard AND h.approved_version=p_version
     AND EXISTS(SELECT 1 FROM memberships m WHERE m.person_id=h.person_id)
     AND EXISTS(SELECT 1 FROM dashboard_versions v WHERE v.dashboard_id=h.dashboard_id AND v.version=h.approved_version)
     AND NOT reads_subject(p_principal,h.person_id))
   AND reads_subject(p_principal,'household')
$$;

-- 027's, and a version the caller reads through its dashboard's Household share. With scopes off exactly 027's.
CREATE OR REPLACE FUNCTION dashboard_version_readable(p_principal uuid,p_dashboard uuid,p_version int,p_stars text[]) RETURNS boolean
LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN NOT coalesce((SELECT reads_subject(p_principal,d.subject_id) FROM dashboards d WHERE d.id=p_dashboard),false)
     THEN dashboard_household_reads(p_principal,p_dashboard,p_version)
   WHEN NOT scopes_on() THEN true
   ELSE dashboard_version_stars(p_dashboard,p_version)<@coalesce(p_stars,'{}')
     AND NOT EXISTS(SELECT 1 FROM dashboard_versions v CROSS JOIN LATERAL jsonb_array_elements(
         coalesce(CASE WHEN jsonb_typeof(v.feeds)='array' THEN v.feeds END,'[]'::jsonb)
         || coalesce(CASE WHEN jsonb_typeof(v.writes)='array' THEN v.writes END,'[]'::jsonb)) f
       WHERE v.dashboard_id=p_dashboard AND v.version=p_version AND f->>'kind'='log'
         AND NOT reads_subject(p_principal,coalesce(f->>'subject',''))) END
$$;

-- The version a reader reads when it names none: the Household's shared one for a reader through the Household share,
-- else the newest (027's).
CREATE FUNCTION dashboard_served(p_principal uuid,p_dashboard uuid) RETURNS integer LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN h.dashboard_id IS NOT NULL AND dashboard_household_reads(p_principal,p_dashboard,h.approved_version) THEN h.approved_version
   ELSE (SELECT max(version) FROM dashboard_versions WHERE dashboard_id=p_dashboard) END
 FROM (SELECT 1) one LEFT JOIN dashboard_household_shares h ON h.dashboard_id=p_dashboard
$$;

-- 027's, read through the version the reader is served.
CREATE OR REPLACE FUNCTION dashboard_readable(p_principal uuid,p_dashboard uuid,p_stars text[]) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT dashboard_version_readable(p_principal,p_dashboard,dashboard_served(p_principal,p_dashboard),p_stars)
$$;

-- A dashboard's level, with scopes on: guests while a guest share of it is live, else household when it is the
-- household's or shared with the Household, else private.
CREATE FUNCTION dashboard_level(p_dashboard uuid) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN EXISTS(SELECT 1 FROM dashboard_shares s WHERE s.dashboard_id=d.id AND NOT share_ended(s)) THEN 'guests'
   WHEN d.subject_id='household' OR EXISTS(SELECT 1 FROM dashboard_household_shares h WHERE h.dashboard_id=d.id AND h.person_id=d.subject_id)
     THEN 'household'
   ELSE 'private' END
 FROM dashboards d WHERE d.id=p_dashboard
$$;

-- For a board started by the household login, its first version saved by a person establishes its author.
CREATE FUNCTION dashboard_private_author(d dashboards) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT coalesce((SELECT person_id FROM principals WHERE id=d.created_by),
   (SELECT p.person_id FROM dashboard_versions v JOIN principals p ON p.id=v.saved_by
    WHERE v.dashboard_id=d.id AND p.person_id IS NOT NULL ORDER BY v.version LIMIT 1))
$$;

-- The same set of live shares is counted in the confirmation and ended under the dashboard lock.
CREATE FUNCTION dashboard_other_shares(p_dashboard uuid,p_person text) RETURNS SETOF uuid LANGUAGE sql STABLE AS $$
 SELECT s.id FROM dashboard_shares s JOIN principals p ON p.id=s.shared_by
 WHERE s.dashboard_id=p_dashboard AND NOT share_ended(s) AND p.person_id IS DISTINCT FROM p_person
$$;

-- Called under the dashboard's row lock, which share_make also takes. End and audit each share in the same
-- transaction as the move. Existing guest writes holding a share lock finish before its end is recorded.
CREATE FUNCTION end_other_dashboard_shares(p_dashboard uuid,p_person text,p_principal uuid) RETURNS integer LANGUAGE plpgsql AS $$
DECLARE ended uuid; total integer:=0;
BEGIN
 FOR ended IN UPDATE dashboard_shares SET ended_at=clock_timestamp(),ended_why='ended'
   WHERE id IN (SELECT dashboard_other_shares(p_dashboard,p_person)) AND ended_at IS NULL RETURNING id LOOP
   UPDATE principals SET enabled=false WHERE id IN (SELECT guest FROM dashboard_share_people WHERE share_id=ended);
   INSERT INTO dashboard_share_history(share_id,event,detail,by_principal)
   VALUES(ended,'ended',jsonb_build_object('why','made private','by',p_person),p_principal);
   total:=total+1;
 END LOOP;
 RETURN total;
END $$;

-- Preserve the ordinary card checks. A map focus can name a star the owner sees but this member does not.
CREATE FUNCTION household_layout_shown(p_layout jsonb,p_principal uuid,p_stars text[]) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT jsonb_set(p_layout,'{parts}',(SELECT jsonb_agg(CASE
   WHEN part->>'kind'='map' AND part#>>'{focus,near,star}' IS NOT NULL
     AND NOT stars_readable(ARRAY[btrim(part#>>'{focus,near,star}')],p_stars)
   THEN jsonb_set(part,'{focus}',coalesce(nullif((part->'focus')-'near','{}'::jsonb),'null'::jsonb))
   ELSE part END ORDER BY n)
   FROM jsonb_array_elements(dashboard_cards_shown(p_layout,p_principal,p_stars)->'parts') WITH ORDINALITY x(part,n)))
$$;

-- 099's, and with scopes on the level: {level, owner (the person whose Private it is, else null)}; for a reader of
-- its owner's scope also household ({version, sharedAt, waiting: the newest version when newer} while shared with the
-- Household) and moved ({by, at} when it was made the owner's from the household's). A reader through the Household
-- share is served that version alone: latest is it, its versions are it, no stars or writes (it writes nothing from it
-- and is never pointed at its sources), and readAs owner, which the engine reads its feeds as (DashboardStore.Feeds).
-- With scopes off exactly 099's.
CREATE OR REPLACE FUNCTION dashboard_json(d dashboards,v dashboard_versions,p_code boolean,p_principal uuid,p_stars text[]) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN NOT scopes_on() THEN b.base
   WHEN NOT reads_subject(p_principal,d.subject_id) AND dashboard_household_reads(p_principal,d.id,v.version)
     THEN b.base||jsonb_build_object('latest',v.version,'stars','[]'::jsonb,'writes','[]'::jsonb,'editsAllowed',false,
       'level',dashboard_level(d.id),'owner',d.subject_id,'readAs','owner',
       'layout',(SELECT household_layout_shown(h.layout,p_principal,p_stars) FROM dashboard_household_shares h WHERE h.dashboard_id=d.id),
       'layoutRevision',0,'layoutNote',NULL,'layoutSavedAt',NULL)
   ELSE b.base||jsonb_build_object('level',dashboard_level(d.id),'owner',CASE WHEN d.subject_id<>'household' THEN d.subject_id END,
       'household',(SELECT jsonb_build_object('version',h.approved_version,'sharedAt',h.shared_at,
           'waiting',CASE WHEN b.newest>h.approved_version THEN b.newest END)
         FROM dashboard_household_shares h WHERE h.dashboard_id=d.id AND h.person_id=d.subject_id),
       'moved',(SELECT jsonb_build_object('by',m.person_id,'at',m.at) FROM private_moves m WHERE m.dashboard_id=d.id))
     || coalesce((SELECT jsonb_build_object('privateMove',jsonb_build_object('notice',a.author IS NULL,
           'endingGuestShares',(SELECT count(*) FROM dashboard_other_shares(d.id,p.person_id))))
         FROM principals p CROSS JOIN LATERAL (SELECT dashboard_private_author(d) AS author) a
         WHERE d.subject_id='household' AND p.id=p_principal AND p.person_id IS NOT NULL
           AND reads_subject(p.id,p.person_id) AND (a.author IS NULL OR a.author=p.person_id)),'{}'::jsonb) END
 FROM (SELECT jsonb_build_object('id',d.id,'version',v.version,'latest',n.newest,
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
   || CASE WHEN p_code THEN jsonb_build_object('feeds',v.feeds,'html',v.html) ELSE '{}'::jsonb END AS base,
   n.newest
   FROM (SELECT max(version) AS newest FROM dashboard_versions WHERE dashboard_id=d.id) n
   LEFT JOIN dashboard_layouts l ON l.dashboard_id=d.id AND l.version=v.version) b
$$;

-- 027's, with each dashboard read at the version its reader is served (dashboard_served): the newest, or for a reader
-- through the Household share the shared one. With scopes off exactly 027's.
CREATE OR REPLACE FUNCTION read_dashboards(p_principal uuid,p_dashboard uuid,p_version int,p_code boolean,p_stars text[] DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['harness','app'],'Reading dashboards');
 IF p_dashboard IS NULL THEN
   IF p_version IS NOT NULL OR p_code THEN RAISE EXCEPTION 'A version needs a dashboard' USING ERRCODE='22023'; END IF;
   RETURN (SELECT coalesce(jsonb_agg(dashboard_json(d,v,false,p_principal,p_stars) ORDER BY d.updated_at DESC,d.id),'[]'::jsonb)
     FROM (SELECT * FROM dashboards x WHERE dashboard_readable(p_principal,x.id,p_stars) ORDER BY x.updated_at DESC,x.id LIMIT 100) d
     JOIN dashboard_versions v ON v.dashboard_id=d.id AND v.version=dashboard_served(p_principal,d.id));
 END IF;
 RETURN (SELECT dashboard_json(d,v,coalesce(p_code,false),p_principal,p_stars) FROM dashboards d JOIN dashboard_versions v ON v.dashboard_id=d.id
   WHERE d.id=p_dashboard AND v.version=coalesce(p_version,dashboard_served(p_principal,d.id))
     AND dashboard_readable(p_principal,d.id,p_stars) AND dashboard_version_readable(p_principal,d.id,v.version,p_stars));
END $$;

-- The login a reader reads a version's feeds as: itself when it reads the dashboard's subject (and with scopes off);
-- for a reader through the Household share, the owner's reader (made now when needed), so the Household reads that
-- version's own feeds as its owner and nothing else; null otherwise.
CREATE FUNCTION dashboard_feeds_reader(p_principal uuid,p_dashboard uuid,p_version int) RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE subject text;
BEGIN
 SELECT d.subject_id INTO subject FROM dashboards d WHERE d.id=p_dashboard;
 IF NOT FOUND THEN RETURN NULL; END IF;
 IF NOT scopes_on() OR reads_subject(p_principal,subject) THEN RETURN p_principal; END IF;
 IF dashboard_household_reads(p_principal,p_dashboard,p_version) THEN RETURN person_reader(subject); END IF;
 RETURN NULL;
END $$;

-- 027's layout writer. Authorize before returning even a stale layout to an arranger.
CREATE OR REPLACE FUNCTION save_dashboard_layout(p_principal uuid,p_dashboard uuid,p_version int,p_base int,p_layout jsonb,p_note text,
  p_stars text[] DEFAULT NULL,p_cited jsonb DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE newest int; arranged jsonb; revised int; saved dashboards;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['app','harness'],'Arranging dashboards');
 IF p_base IS NULL AND principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'A screen arranges from the layout revision it read' USING ERRCODE='22023';
 END IF;
 IF p_layout IS NULL OR jsonb_typeof(p_layout)<>'object' OR length(p_layout::text)>8000 THEN
   RAISE EXCEPTION 'A layout is an object of at most 8000 characters' USING ERRCODE='22023';
 END IF;
 IF p_note IS NULL OR length(btrim(p_note)) NOT BETWEEN 1 AND 500 THEN
   RAISE EXCEPTION 'A layout''s note is 1-500 characters' USING ERRCODE='22023';
 END IF;
 IF p_base<0 THEN RAISE EXCEPTION 'A layout revision is 0 or more' USING ERRCODE='22023'; END IF;
 SELECT * INTO saved FROM dashboards WHERE id=p_dashboard FOR UPDATE;
 IF NOT FOUND OR NOT dashboard_readable(p_principal,p_dashboard,p_stars) THEN RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002'; END IF;
 IF scopes_on() AND NOT reads_subject(p_principal,saved.subject_id) THEN
   RAISE EXCEPTION 'Only its owner arranges a dashboard shared with the Household' USING ERRCODE='42501',HINT='household_arrangement';
 END IF;
 SELECT max(version) INTO newest FROM dashboard_versions WHERE dashboard_id=p_dashboard;
 IF p_version IS DISTINCT FROM newest THEN
   IF NOT EXISTS(SELECT 1 FROM dashboard_versions WHERE dashboard_id=p_dashboard AND version=p_version) THEN
     RAISE EXCEPTION 'Unknown dashboard version' USING ERRCODE='P0002';
   END IF;
   RAISE EXCEPTION 'Only the newest version is arranged' USING ERRCODE='22023';
 END IF;
 SELECT a.layout,a.revision INTO arranged,revised FROM dashboard_layout(p_dashboard,newest) a;
 IF p_base IS NOT NULL AND p_base<>revised THEN
   RETURN jsonb_build_object('id',p_dashboard,'version',newest,'layout',dashboard_cards_shown(arranged,p_principal,p_stars),
     'layoutRevision',revised,'saved',false);
 END IF;
 IF principal_has_role(p_principal,ARRAY['app']) AND layout_identity(p_layout) IS DISTINCT FROM layout_identity(arranged) THEN
   RAISE EXCEPTION 'A screen only moves, resizes or refocuses the parts a dashboard has' USING ERRCODE='22023';
 END IF;
 IF layout_identity(p_layout) IS DISTINCT FROM layout_identity(arranged) AND NOT may_change(p_principal,saved.subject_id,saved.created_by) THEN
   RAISE EXCEPTION 'Only its owner, the person who made it or an admin changes this dashboard''s parts' USING ERRCODE='42501';
 END IF;
 IF NOT stars_readable((SELECT array_agg(btrim(p->'focus'->'near'->>'star')) FROM jsonb_array_elements(
     CASE WHEN jsonb_typeof(p_layout->'parts')='array' THEN p_layout->'parts' ELSE '[]'::jsonb END) p
     WHERE p->>'kind'='map' AND p->'focus'->'near'->>'star' IS NOT NULL),p_stars) THEN
   RAISE EXCEPTION 'A map part focuses on a star you can read' USING ERRCODE='22023';
 END IF;
 -- A layout never narrows a dashboard (memory.md section 8): a Family dashboard's map focused on a person's private star
 -- would hide it from its author and Family, so whoever saves it (its author and an admin included, arranging or
 -- composing) focuses its maps only on stars that land it where it is, as derived_subject finds from p_cited: Family's,
 -- DEMO ones, a person's that a source share lets Family read. Without p_cited (an engine that passes none) the
 -- function can't tell a private star from a Family one, so a saver bound to a person focuses a Family dashboard's maps
 -- only on stars the dashboard names already. A saver with no person reads only what Family reads (and the stars it
 -- names are among them, checked above), so it refocuses freely either way: the household view's screens do.
 IF scopes_on() AND p_cited IS NOT NULL AND derived_subject(p_principal,p_cited,saved.subject_id)<>saved.subject_id THEN
   RAISE EXCEPTION 'A Family dashboard''s map is focused only on stars Family reads' USING ERRCODE='22023';
 END IF;
 IF scopes_on() AND p_cited IS NULL AND saved.subject_id='household' AND (SELECT person_id FROM principals WHERE id=p_principal) IS NOT NULL
   AND NOT coalesce((SELECT array_agg(btrim(p->'focus'->'near'->>'star')) FROM jsonb_array_elements(
     CASE WHEN jsonb_typeof(p_layout->'parts')='array' THEN p_layout->'parts' ELSE '[]'::jsonb END) p
     WHERE p->>'kind'='map' AND p->'focus'->'near'->>'star' IS NOT NULL),'{}')<@dashboard_version_stars(p_dashboard,newest) THEN
   RAISE EXCEPTION 'A Family dashboard''s map is focused only on stars the dashboard names already' USING ERRCODE='22023';
 END IF;
 INSERT INTO dashboard_layouts(dashboard_id,version,revision,layout,note,saved_by)
 VALUES(p_dashboard,newest,revised+1,p_layout,btrim(p_note),p_principal)
 ON CONFLICT(dashboard_id,version) DO UPDATE SET revision=excluded.revision,layout=excluded.layout,note=excluded.note,
   saved_by=excluded.saved_by,saved_at=now();
 RETURN jsonb_build_object('id',p_dashboard,'version',newest,'layout',p_layout,'layoutRevision',revised+1,'saved',true);
END $$;

-- ---- 4. a person's new dashboard lands Private ----

-- 099's, and with scopes on a new dashboard saved by a login bound to a person lands in that person's scope (Private),
-- unless its writes name the household's log or it is marked the household's (household: true, the terminal's starter
-- pages): such a dashboard is the household's, as before (the narrowest of what it cites). Everything else as 099's;
-- with scopes off exactly 099's, but for that mark's shape (a boolean, on a new dashboard), which only the starter sends.
CREATE OR REPLACE FUNCTION save_dashboard(p_principal uuid,p_dashboard uuid,p_restore int,p_version jsonb,p_stars text[] DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE target uuid:=coalesce(p_dashboard,gen_random_uuid()); numbered int:=1; earlier dashboard_versions; arranged jsonb;
  saved dashboards; landed text; declared jsonb; scoped boolean; person text;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['harness'],'Saving dashboards');
 scoped:=lock_memory_scopes();
 IF p_version ? 'test' AND (p_dashboard IS NOT NULL OR jsonb_typeof(p_version->'test') <> 'boolean') THEN
   RAISE EXCEPTION 'A test mark is a boolean supplied only for a new dashboard' USING ERRCODE='22023';
 END IF;
 IF p_version ? 'layout' AND jsonb_typeof(p_version->'layout')<>'object' THEN
   RAISE EXCEPTION 'A layout is an object' USING ERRCODE='22023';
 END IF;
 IF p_version ? 'household' AND (p_dashboard IS NOT NULL OR jsonb_typeof(p_version->'household')<>'boolean') THEN
   RAISE EXCEPTION 'A household mark is a boolean supplied only for a new dashboard' USING ERRCODE='22023';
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
   -- Private by default (docs/dev/family-accounts.md section 5): a person's new dashboard is theirs until they share it,
   -- unless it writes the household's log, which only a Household dashboard does, or its saver marks it the household's
   -- (household: true, which only the terminal's starter pages send: no tool or route passes it).
   IF scoped AND person IS NOT NULL AND landed='household' AND reads_subject(p_principal,person)
     AND NOT coalesce((p_version->>'household')::boolean,false)
     AND NOT EXISTS(SELECT 1 FROM jsonb_array_elements(coalesce(CASE WHEN jsonb_typeof(p_version->'writes')='array' THEN p_version->'writes' END,'[]'::jsonb)) w
       WHERE w->>'kind'='log' AND w->>'subject'='household') THEN
     landed:=person;
   END IF;
   INSERT INTO dashboards(id,created_by,subject_id,test,scope,private_by)
   VALUES(target,p_principal,landed,coalesce((p_version->>'test')::boolean,false),CASE WHEN landed='household' THEN 'shared' ELSE 'private' END,
     CASE WHEN scoped AND person=landed THEN 'landing' END);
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
   IF scoped AND saved.subject_id='household' AND landed<>saved.subject_id THEN
     IF EXISTS(SELECT 1 FROM dispatch_settings WHERE board=target) THEN
       RAISE EXCEPTION 'The Projects board dispatch uses stays in the Household' USING ERRCODE='22023';
     END IF;
     PERFORM end_other_dashboard_shares(target,landed,p_principal);
   END IF;
   UPDATE dashboards SET updated_at=now(),subject_id=landed,scope=CASE WHEN landed='household' THEN 'shared' ELSE 'private' END,
     private_by=CASE WHEN scoped AND saved.subject_id='household' AND landed<>saved.subject_id THEN 'move' ELSE private_by END WHERE id=target;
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

-- ---- 5. Share with Household, and Make private ----

-- What a level change answers: the dashboard's id, its level, its owner, the Household's version (or null), and how
-- (shared, confirmed, unshared, mine, taken_back, unchanged).
CREATE FUNCTION dashboard_level_json(p_dashboard uuid,p_how text) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT jsonb_build_object('id',d.id,'level',dashboard_level(d.id),'owner',CASE WHEN d.subject_id<>'household' THEN d.subject_id END,
   'householdVersion',(SELECT h.approved_version FROM dashboard_household_shares h WHERE h.dashboard_id=d.id AND h.person_id=d.subject_id),
   'how',p_how)
 FROM dashboards d WHERE d.id=p_dashboard
$$;

-- Share with Household: the owner of a Private dashboard shares version p_version (the one they saw) with the
-- Household, or, once shared, confirms the dashboard's newest version, which the Household reads from then on; a
-- version already shared answers unchanged. Only the person whose Private it is, a member of Family; a Household
-- dashboard answers unchanged (the Household reads it already). Refused with scopes off (scopes_off), for a version
-- that isn't the dashboard's or the caller's to read (22023), and for one older than what the Household reads (55000).
CREATE FUNCTION share_dashboard_household(p_principal uuid,p_dashboard uuid,p_version int,p_stars text[] DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE saved dashboards; person text; h dashboard_household_shares; newest int; shared_layout jsonb;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['harness','app'],'Sharing dashboards with the Household');
 IF NOT lock_memory_scopes() THEN
   RAISE EXCEPTION 'Sharing with the Household waits until per-person scopes are on: with them off every dashboard is the household''s already'
     USING ERRCODE='22023',HINT='scopes_off';
 END IF;
 SELECT * INTO saved FROM dashboards WHERE id=p_dashboard FOR UPDATE;
 IF NOT FOUND OR NOT reads_subject(p_principal,saved.subject_id) THEN
   RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002';
 END IF;
 IF saved.subject_id='household' THEN
   IF NOT dashboard_readable(p_principal,p_dashboard,p_stars) THEN RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002'; END IF;
   RETURN dashboard_level_json(saved.id,'unchanged');
 END IF;
 person:=(SELECT person_id FROM principals WHERE id=p_principal);
 IF person IS DISTINCT FROM saved.subject_id THEN
   RAISE EXCEPTION 'Only its owner shares a Private dashboard with the Household' USING ERRCODE='42501';
 END IF;
 IF NOT reads_subject(p_principal,'household') THEN
   RAISE EXCEPTION 'Only a member of Family shares with the Household' USING ERRCODE='42501';
 END IF;
 IF p_version IS NULL OR NOT EXISTS(SELECT 1 FROM dashboard_versions WHERE dashboard_id=p_dashboard AND version=p_version)
   OR NOT dashboard_version_readable(p_principal,p_dashboard,p_version,p_stars) THEN
   RAISE EXCEPTION 'That version is not one of this dashboard''s' USING ERRCODE='22023';
 END IF;
 SELECT max(version) INTO newest FROM dashboard_versions WHERE dashboard_id=p_dashboard;
 SELECT * INTO h FROM dashboard_household_shares WHERE dashboard_id=p_dashboard FOR UPDATE;
 SELECT layout INTO shared_layout FROM dashboard_layout(p_dashboard,p_version);
 IF h.dashboard_id IS NULL THEN
   INSERT INTO dashboard_household_shares(dashboard_id,person_id,approved_version,shared_by,layout)
   VALUES(p_dashboard,person,p_version,p_principal,shared_layout);
   PERFORM level_event('household_shared',person,p_principal,jsonb_build_object('dashboard',p_dashboard,'version',p_version));
   RETURN dashboard_level_json(p_dashboard,'shared');
 END IF;
 IF h.approved_version=p_version THEN RETURN dashboard_level_json(p_dashboard,'unchanged'); END IF;
 IF p_version<>newest OR p_version<h.approved_version THEN
   RAISE EXCEPTION 'Only the dashboard''s newest version can be confirmed for the Household; read it again' USING ERRCODE='55000';
 END IF;
 UPDATE dashboard_household_shares SET approved_version=p_version,shared_by=p_principal,confirmed_at=clock_timestamp(),layout=shared_layout
 WHERE dashboard_id=p_dashboard;
 PERFORM level_event('household_confirmed',person,p_principal,jsonb_build_object('dashboard',p_dashboard,'version',p_version));
 RETURN dashboard_level_json(p_dashboard,'confirmed');
END $$;

-- A title as a move keeps it: one line, at most 120 characters, or none.
CREATE FUNCTION private_move_title(p_text text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT nullif(left(btrim(regexp_replace(split_part(ltrim(left(coalesce(p_text,''),2048),E' \n\t\r'),chr(10),1),'[[:cntrl:]]',' ','g'),E'#>*- \r\t'),120),'')
$$;

-- Moves older than 14 days keep who and when, not the title.
CREATE FUNCTION private_moves_forget_titles() RETURNS void LANGUAGE sql AS $$
 UPDATE private_moves SET title=NULL WHERE title IS NOT NULL AND at<=clock_timestamp()-interval '14 days'
$$;

-- Make private, for a dashboard: the caller's own Private dashboard shared with the Household
-- is taken back (unshared); a Household dashboard nobody wrote is made the caller's once (mine), the other members told
-- for 14 days; a Household dashboard the caller wrote goes to its author's Private (taken_back); one already Private and
-- unshared answers unchanged. Only its mover's guest shares stay. A household corner showing it
-- is cleared, since the household's corners show Family dashboards only. Refused with scopes off (scopes_off), to a
-- login with no person (42501), for someone else's Household dashboard (42501), and as unknown for one the caller
-- doesn't read as its own or the household's.
CREATE FUNCTION make_dashboard_private(p_principal uuid,p_dashboard uuid,p_stars text[] DEFAULT NULL,p_expected_ends integer DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE saved dashboards; person text; author text; how text; newest dashboard_versions; shared integer; ended integer;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['harness','app'],'Making dashboards private');
 IF NOT lock_memory_scopes() THEN
   RAISE EXCEPTION 'Making a dashboard private waits until per-person scopes are on: with them off every dashboard is the household''s'
     USING ERRCODE='22023',HINT='scopes_off';
 END IF;
 SELECT * INTO saved FROM dashboards WHERE id=p_dashboard FOR UPDATE;
 IF NOT FOUND OR NOT reads_subject(p_principal,saved.subject_id) THEN
   RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002';
 END IF;
 person:=(SELECT q.person_id FROM principals q WHERE q.id=p_principal);
 IF person IS NULL OR NOT reads_subject(p_principal,person) THEN
   RAISE EXCEPTION 'This login speaks for no person, so it has no Private to move a dashboard into' USING ERRCODE='42501';
 END IF;
 PERFORM private_moves_forget_titles();
 IF saved.subject_id=person THEN
   DELETE FROM dashboard_household_shares WHERE dashboard_id=p_dashboard RETURNING approved_version INTO shared;
   how:=CASE WHEN shared IS NOT NULL THEN 'unshared' ELSE 'unchanged' END;
   IF how='unshared' THEN
     PERFORM level_event('household_unshared',person,p_principal,jsonb_build_object('dashboard',p_dashboard,'version',shared));
   END IF;
   RETURN dashboard_level_json(p_dashboard,how);
 END IF;
 IF saved.subject_id<>'household' THEN RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002'; END IF;
 author:=dashboard_private_author(saved);
 IF author IS NULL THEN
   IF NOT dashboard_readable(p_principal,p_dashboard,p_stars) THEN RAISE EXCEPTION 'Unknown dashboard' USING ERRCODE='P0002'; END IF;
   how:='mine';
 ELSIF author=person THEN how:='taken_back';
 ELSE RAISE EXCEPTION 'Only the person who made this dashboard makes it private' USING ERRCODE='42501';
 END IF;
 SELECT * INTO STRICT newest FROM dashboard_versions WHERE dashboard_id=p_dashboard ORDER BY version DESC LIMIT 1;
 IF EXISTS(SELECT 1 FROM dispatch_settings WHERE board=p_dashboard) THEN
   RAISE EXCEPTION 'The Projects board dispatch uses stays in the Household' USING ERRCODE='22023';
 END IF;
 IF EXISTS(SELECT 1 FROM jsonb_array_elements(newest.writes) w WHERE w->>'kind'='log' AND w->>'subject' IS DISTINCT FROM person) THEN
   RAISE EXCEPTION 'This dashboard writes a log outside your Private and must stay in the Household' USING ERRCODE='22023';
 END IF;
 ended:=end_other_dashboard_shares(p_dashboard,person,p_principal);
 IF p_expected_ends IS NOT NULL AND p_expected_ends<>ended THEN
   RAISE EXCEPTION 'Guest sharing changed. Reopen the dashboard to see how many guest shares will end' USING ERRCODE='55000';
 END IF;
 UPDATE dashboards SET subject_id=person,scope='private',private_by='move' WHERE id=p_dashboard;
 DELETE FROM ambient_cards WHERE dashboard_id=p_dashboard AND subject_id='household';
 IF how='mine' THEN
   INSERT INTO private_moves(kind,dashboard_id,person_id,principal_id,title)
   VALUES('dashboard',p_dashboard,person,p_principal,private_move_title(newest.title));
 END IF;
 PERFORM level_event('made_private',person,p_principal,jsonb_build_object('kind','dashboard','id',p_dashboard,'how',how));
 RETURN dashboard_level_json(p_dashboard,how);
END $$;

-- Make it mine, for a memory nobody wrote: share_memory's take-back (048), into the caller's own Private instead of an
-- author's, the caller becoming its author. Recorded in its history as an un-share (madeMine true in its detail), in
-- the setup audit (made_private) and in private_moves, which the other members read for 14 days. Only through make_memory_private.
CREATE FUNCTION make_memory_mine(p_principal uuid,p_memory uuid,p_expected integer,p_channel text,p_client text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; channel text; landing text; own boolean; m memories; n memories; was memory_projects; known memory_projects;
 project jsonb; v_project uuid; v_left boolean:=false; changed text[]; dropped integer; detail jsonb; result jsonb;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501';
 END IF;
 scoped:=lock_memory_scopes();
 channel:=memory_channel(p_principal,p_channel,p_client);
 IF NOT scoped THEN
   RAISE EXCEPTION 'Making a memory private waits until per-person scopes are on: with them off every memory is the household''s'
     USING ERRCODE='22023',HINT='scopes_off';
 END IF;
 m:=memory_for_change(p_principal,p_memory,NULL,scoped);
 landing:=(SELECT q.person_id FROM principals q WHERE q.id=p_principal);
 IF landing IS NULL THEN
   RAISE EXCEPTION 'This login speaks for no person, so it has no Private to move a memory into' USING ERRCODE='42501';
 END IF;
 IF m.subject_id=landing THEN RETURN memory_reply(m,scoped)||jsonb_build_object('unchanged',true); END IF;
 IF m.subject_id<>'household' OR m.author_id IS NOT NULL THEN
   RAISE EXCEPTION 'A person wrote this memory: its author makes it private' USING ERRCODE='42501';
 END IF;
 IF p_expected IS NOT NULL AND p_expected<>m.revision THEN
   RAISE EXCEPTION 'The memory changed since revision %: it is at revision % now; read it again and retry',p_expected,m.revision
     USING ERRCODE='40001';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM subjects s WHERE s.id=landing AND s.kind='person' AND s.status='current') THEN
   RAISE EXCEPTION 'This login speaks for no current person, so it has no Private to move a memory into' USING ERRCODE='42501';
 END IF;
 IF channel='mcp' AND m.capsule IS NOT NULL THEN
   RAISE EXCEPTION 'This memory fills a capsule slot, which a person changes from the app or the terminal, never an AI client: a person takes it out of its slot first'
     USING ERRCODE='42501';
 END IF;
 IF EXISTS(SELECT 1 FROM made_links l JOIN resources r ON r.id=CASE WHEN l.source_id=m.id THEN l.target_id ELSE l.source_id END
     JOIN subjects s ON s.id=r.subject_id AND s.kind='person'
     WHERE (l.source_id=m.id OR l.target_id=m.id) AND r.subject_id<>landing) THEN
   RAISE EXCEPTION 'This memory is linked to a record in another person''s private scope, and two people''s private records never link: it stays in Family'
     USING ERRCODE='22023';
 END IF;
 own:=memory_own_channel(p_principal,channel);
 IF m.project_id IS NOT NULL THEN
   SELECT p.* INTO was FROM memory_projects p WHERE p.id=m.project_id;
   PERFORM memory_project_lock(landing);
   SELECT p.* INTO known FROM memory_projects p WHERE p.subject_id=landing
     AND (p.slug=was.slug OR EXISTS(SELECT 1 FROM memory_project_aliases a WHERE a.project_id=p.id AND a.alias=was.slug))
     ORDER BY p.slug=was.slug DESC LIMIT 1;
   v_left:=CASE WHEN known.id IS NOT NULL THEN known.held AND m.hold IS NULL AND NOT own
     ELSE m.hold IS NULL AND NOT own AND memory_screen(replace(was.slug,'-',' '))->>'reason' IS NOT NULL END;
 END IF;
 PERFORM private_moves_forget_titles();
 PERFORM memory_retire_moved(m);
 UPDATE memories SET project_id=NULL,capsule=NULL,capsule_slot=NULL WHERE id=m.id
   AND (project_id IS NOT NULL OR capsule IS NOT NULL);
 -- Its author first, while it is still Family's (a private memory's author is its owner, 025), then the move.
 UPDATE memories SET author_id=landing WHERE id=m.id;
 UPDATE resources SET subject_id=landing,scope='private' WHERE id=m.id AND provider='memory' AND relationship_snapshot IS NULL;
 IF m.project_id IS NOT NULL AND NOT v_left THEN
   project:=memory_project(p_principal,landing,landing,was.slug,channel,p_client);
   v_project:=(project->>'id')::uuid;
 END IF;
 UPDATE memories SET project_id=v_project,revision=revision+1,updated_at=greatest(now(),updated_at) WHERE id=m.id RETURNING * INTO n;
 DELETE FROM resources WHERE provider='memory' AND relationship_snapshot IS NOT NULL AND id<>m.id
   AND external_id=memory_star_external(m.id);
 GET DIAGNOSTICS dropped=ROW_COUNT;
 changed:=ARRAY['scope','author']||CASE WHEN m.project_id IS NOT NULL THEN ARRAY['project'] ELSE '{}'::text[] END
   ||CASE WHEN m.capsule IS NOT NULL THEN ARRAY['capsule'] ELSE '{}'::text[] END;
 detail:=jsonb_build_object('from',m.subject_id,'to',n.subject_id,'fields',to_jsonb(changed),'project_left',v_left,'stars',dropped,
   'madeMine',true);
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(n.id,n.subject_id,n.revision,'unshared',p_principal,channel,p_client,detail);
 INSERT INTO private_moves(kind,memory_id,person_id,principal_id,title)
 VALUES('memory',n.id,landing,p_principal,private_move_title(n.content));
 PERFORM level_event('made_private',landing,p_principal,jsonb_build_object('kind','memory','id',n.id,'how','mine'));
 result:=memory_reply(n,scoped)||jsonb_build_object('changed',to_jsonb(changed),'projectLeft',v_left,'madeMine',true);
 IF coalesce((project->>'created')::boolean,false) THEN
   result:=result||jsonb_build_object('project',jsonb_build_object('id',project->'id','slug',project->'slug','created',true));
 END IF;
 RETURN result;
END $$;

-- Make private, for a memory: one written by a person goes back to its author's Private through 048's take-back (its
-- author or a Family admin may); one nobody wrote is made the caller's (make_memory_mine). A private one answers
-- unchanged (048). Refused with scopes off.
CREATE FUNCTION make_memory_private(p_principal uuid,p_memory uuid,p_expected integer,p_channel text,p_client text DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501';
 END IF;
 SELECT * INTO m FROM memories WHERE id=p_memory;
 IF FOUND AND scopes_on() AND m.subject_id='household' AND m.author_id IS NULL THEN
   RETURN make_memory_mine(p_principal,p_memory,p_expected,p_channel,p_client);
 END IF;
 RETURN share_memory(p_principal,p_memory,'private',p_expected,p_channel,p_client);
END $$;

-- The moves to Private the caller is told of: those of the last 14 days by anyone but the caller's own person, newest
-- first, at most 50, {kind, title, by, at}; none with scopes off or for a caller that doesn't read the Household.
CREATE FUNCTION private_move_notices(p_principal uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['harness','app'],'Reading moves to Private');
 IF NOT scopes_on() OR NOT reads_subject(p_principal,'household') THEN RETURN '[]'::jsonb; END IF;
 PERFORM private_moves_forget_titles();
 RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('kind',x.kind,'title',x.title,'by',x.person_id,'at',x.at) ORDER BY x.at DESC,x.id DESC)
   FROM (SELECT * FROM private_moves m WHERE m.at>clock_timestamp()-interval '14 days' AND m.title IS NOT NULL
     AND m.person_id IS DISTINCT FROM (SELECT person_id FROM principals WHERE id=p_principal)
     ORDER BY m.at DESC,m.id DESC LIMIT 50) x),'[]'::jsonb);
END $$;

-- ---- 6. a share with guests reads as its sharer ----

-- 125's, never a screen's login: since 126 a screen's session is an app login with no person too, and the newest one
-- must not become what a Household dashboard's guests read as. The household's own app login, as before.
CREATE OR REPLACE FUNCTION share_reader() RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT id FROM principals WHERE role='app' AND person_id IS NULL AND enabled AND NOT terminal AND NOT screen ORDER BY created_at DESC LIMIT 1
$$;

-- The reader follows the share's maker. Even a previously expired share needs a reader of its dashboard's
-- current subject. A Household share of the dashboard is never authority to pass its owner's identity to a guest.
CREATE FUNCTION share_reader(p_share uuid) RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT r.reader FROM dashboard_shares s JOIN principals p ON p.id=s.shared_by JOIN dashboards d ON d.id=s.dashboard_id
 CROSS JOIN LATERAL (SELECT CASE WHEN scopes_on() AND p.person_id IS NOT NULL THEN person_reader_of(p.person_id)
   ELSE share_reader() END AS reader) r
 WHERE s.id=p_share AND reads_subject(r.reader,d.subject_id)
$$;

-- A view or feed read can create the sharer's tokenless reader before looking it up.
CREATE FUNCTION share_reader_made(p_share uuid) RETURNS uuid LANGUAGE plpgsql AS $$
BEGIN
 IF scopes_on() THEN
   PERFORM person_reader(p.person_id) FROM dashboard_shares s JOIN principals p ON p.id=s.shared_by
     WHERE s.id=p_share AND p.person_id IS NOT NULL;
 END IF;
 RETURN share_reader(p_share);
END $$;

-- 122's door checks with the share's reader. With scopes off the household reader serves every share.
CREATE OR REPLACE FUNCTION share_door_open(p_principal uuid,p_share uuid,p_email text,p_op text) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE e text:=lower(btrim(coalesce(p_email,''))); s dashboard_shares; p dashboard_share_people; served integer; reader uuid;
 first boolean:=false; v dashboard_versions;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['share-door']) THEN
   RAISE EXCEPTION 'Reading shares is not available to this login' USING ERRCODE='42501'; END IF;
 PERFORM share_door(p_principal);
 IF p_op NOT IN ('view','feeds') THEN RAISE EXCEPTION 'op is view or feeds' USING ERRCODE='22023'; END IF;
 SELECT * INTO s FROM dashboard_shares WHERE id=p_share;
 IF s.id IS NULL THEN RETURN NULL; END IF;
 SELECT x.* INTO p FROM dashboard_share_people x WHERE x.share_id=s.id AND x.email=e AND x.removed_at IS NULL;
 IF p.id IS NULL THEN RETURN NULL; END IF;
 IF share_ended(s) THEN RETURN jsonb_build_object('state','ended','from',s.from_name); END IF;
 IF NOT EXISTS(SELECT 1 FROM principals g WHERE g.id=p.guest AND g.enabled) THEN RETURN NULL; END IF;
 served:=share_served_version(s);
 SELECT * INTO v FROM dashboard_versions WHERE dashboard_id=s.dashboard_id AND version=served;
 reader:=share_reader_made(s.id);
 IF v.version IS NULL OR reader IS NULL THEN RETURN jsonb_build_object('state','unavailable'); END IF;
 IF p_op='view' THEN
   first:=p.first_opened_at IS NULL;
   UPDATE dashboard_share_people SET first_opened_at=coalesce(first_opened_at,clock_timestamp()),last_opened_at=clock_timestamp() WHERE id=p.id;
   UPDATE principals SET last_used_at=clock_timestamp() WHERE id=p.guest;
   IF first THEN
     INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal) VALUES(s.id,'first_opened',jsonb_build_object('email',p.email),p.id,p.guest);
   ELSIF NOT EXISTS(SELECT 1 FROM dashboard_share_history h WHERE h.person=p.id AND h.event IN ('first_opened','opened') AND h.at>clock_timestamp()-interval '1 hour') THEN
     INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal) VALUES(s.id,'opened',jsonb_build_object('email',p.email),p.id,p.guest);
   END IF;
 END IF;
 RETURN jsonb_build_object('state','live','dashboard',s.dashboard_id,'version',served,'reader',reader,'title',v.title,'from',s.from_name,
   'endsAt',s.ends_at,'firstVisit',first,'guest',p.guest,
   'controls',CASE WHEN p_op='view' THEN coalesce((SELECT c.manifest FROM dashboard_controls c WHERE c.dashboard=s.dashboard_id AND c.version=served),'[]'::jsonb) END);
END $$;

-- 125's guest-change checks using the same reader as the guest's view.
CREATE OR REPLACE FUNCTION share_guest_write(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_name text,p_ask text) RETURNS jsonb
LANGUAGE plpgsql STABLE AS $$
DECLARE e text:=lower(btrim(coalesce(p_email,''))); s dashboard_shares; p dashboard_share_people; asked dashboard_share_writes;
 v dashboard_versions; declared jsonb; reader uuid; problem text;
BEGIN
 PERFORM share_door(p_principal);
 IF p_request IS NULL OR p_name IS NULL OR char_length(p_name) NOT BETWEEN 1 AND 40 OR coalesce(p_ask,'') !~ '^[0-9a-f]{64}$' THEN
   RAISE EXCEPTION 'A guest''s write names its request, its write and what it asks' USING ERRCODE='22023'; END IF;
 SELECT * INTO s FROM dashboard_shares WHERE id=p_share;
 IF s.id IS NULL THEN RETURN NULL; END IF;
 SELECT x.* INTO p FROM dashboard_share_people x WHERE x.share_id=s.id AND x.email=e AND x.removed_at IS NULL;
 IF p.id IS NULL THEN RETURN NULL; END IF;
 IF share_ended(s) THEN RETURN jsonb_build_object('state','ended','from',s.from_name); END IF;
 IF NOT EXISTS(SELECT 1 FROM principals g WHERE g.id=p.guest AND g.enabled) THEN RETURN NULL; END IF;
 SELECT * INTO asked FROM dashboard_share_writes WHERE guest=p.guest AND request=p_request;
 IF asked.guest IS NOT NULL THEN
   IF asked.share_id<>s.id OR asked.ask<>p_ask THEN RETURN jsonb_build_object('state','reused'); END IF;
   IF asked.state='pending' THEN RETURN jsonb_build_object('state','pending'); END IF;
   RETURN jsonb_build_object('state','replayed','answer',asked.answer);
 END IF;
 SELECT * INTO v FROM dashboard_versions WHERE dashboard_id=s.dashboard_id AND version=s.approved_version;
 reader:=share_reader(s.id);
 IF v.version IS NULL OR reader IS NULL THEN RETURN jsonb_build_object('state','unavailable'); END IF;
 IF s.changes_version IS NULL OR s.changes_version<>s.approved_version THEN
   RETURN jsonb_build_object('state','refused','code','changes_off','reason','Changes are off for guests on this share.'); END IF;
 problem:=share_changes_problem(s.dashboard_id,s.approved_version);
 IF problem IS NOT NULL THEN
   RETURN jsonb_build_object('state','refused','code','not_allowed','reason','That change isn''t allowed now, so nothing was written.'); END IF;
 SELECT w INTO declared FROM jsonb_array_elements(v.writes) w WHERE w->>'name'=p_name;
 IF declared IS NULL THEN
   RETURN jsonb_build_object('state','refused','code','not_declared','reason','This page declares no change by that name.'); END IF;
 IF NOT share_edits_allowed(s.dashboard_id,s.approved_version) THEN
   RETURN jsonb_build_object('state','refused','code','edits_off','reason','Edits are off on this dashboard for now.'); END IF;
 RETURN jsonb_build_object('state','write','declared',declared,'dashboard',s.dashboard_id,'version',s.approved_version,
   'reader',reader,'guest',p.guest,'person',p.id,'email',p.email,'share',s.id);
END $$;

-- Both entry points validate the caller first. The common writer checks the dashboard, declaration, edit grant,
-- log scope and entry, including when a share's reader is the sharer's tokenless harness principal.
CREATE FUNCTION write_dashboard_log_entry(p_principal uuid,p_dashboard uuid,p_version int,p_name text,p_entry jsonb,p_stars text[] DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql AS $$
DECLARE declared jsonb; written uuid:=gen_random_uuid();
  record uuid:=gen_random_uuid(); who text; subject_kind text; logged text; day date; entry_title text; dashboard_subject text;
BEGIN
 -- The app writer and the share door are checked definer entry points. The ordinary engine login
 -- has EXECUTE on all functions, so accepting this internal call also requires their effective owner.
 IF current_user IS DISTINCT FROM (SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid='dashboard_writes'::regclass) THEN
   RAISE EXCEPTION 'A log entry needs a checked dashboard or guest writer' USING ERRCODE='42501';
 END IF;
 dashboard_subject:=dashboard_write_scope(p_principal,p_dashboard,p_version,p_stars);
 declared:=dashboard_write_allowed(p_dashboard,p_version,p_name);
 IF declared->>'kind'<>'log' THEN RAISE EXCEPTION 'Not a log write' USING ERRCODE='22023'; END IF;
 who:=declared->>'subject'; logged:=declared->>'log';
 SELECT kind INTO subject_kind FROM subjects WHERE id=who AND kind IN ('person','household');
 IF NOT FOUND THEN RAISE EXCEPTION 'Unknown subject' USING ERRCODE='22023'; END IF;
 IF scopes_on() AND NOT (reads_subject(p_principal,who)
   AND (who='household' OR who IS NOT DISTINCT FROM (SELECT person_id FROM principals WHERE id=p_principal))) THEN
   RAISE EXCEPTION 'This log is someone else''s' USING ERRCODE='42501';
 END IF;
 -- No wider than its dashboard: a private dashboard's log writes are its owner's, also from a version saved before
 -- the dashboard went private (memory.md section 5).
 IF scopes_on() AND dashboard_subject<>'household' AND who IS DISTINCT FROM dashboard_subject THEN
   RAISE EXCEPTION 'A private dashboard''s log writes are its owner''s' USING ERRCODE='22023';
 END IF;
 day:=(p_entry->>'date')::date;
 IF day NOT BETWEEN install_today()-400 AND install_today()+1 THEN
   RAISE EXCEPTION 'A log date is within the last 400 days' USING ERRCODE='22023';
 END IF;
 entry_title:=coalesce(p_entry->>'metric',p_entry->>'check','note');
 INSERT INTO resources(id,subject_id,provider,external_id,kind,scope,title,content,checksum,source_updated_at,status,local_date,timezone,metadata)
 VALUES(record,who,'log',logged||':'||record,'log-entry',CASE WHEN subject_kind='household' THEN 'shared' ELSE 'private' END,
   initcap(replace(logged,'-',' '))||' log Â· '||entry_title,'',md5(p_entry::text),now(),'current',day,install_timezone(),
   -- The note stays in metadata: a record with text of its own would show as a document star of its own.
   jsonb_build_object('log',logged,'dashboard',p_dashboard,'version',p_version,'write',written,
     'type',CASE WHEN p_entry ? 'value' THEN 'number' WHEN p_entry ? 'check' THEN 'check' ELSE 'note' END)
     || CASE WHEN p_entry ? 'note' THEN jsonb_build_object('note',p_entry->>'note') ELSE '{}'::jsonb END);
 IF p_entry ? 'value' THEN
   INSERT INTO measurements(resource_id,metric,sample_key,observed_at,local_date,value,unit,quality)
   VALUES(record,p_entry->>'metric','value',now(),day,(p_entry->>'value')::double precision,p_entry->>'unit','reported');
 ELSIF p_entry ? 'check' THEN
   INSERT INTO measurements(resource_id,metric,sample_key,observed_at,local_date,value,unit,quality)
   VALUES(record,p_entry->>'check','value',now(),day,1,'done','reported');
 END IF;
 INSERT INTO dashboard_writes(id,dashboard_id,version,name,kind,target,summary,before,after,entry,written_by,subject_id)
 VALUES(written,p_dashboard,p_version,p_name,'log',jsonb_build_object('log',logged,'subject',who),
   left(initcap(replace(logged,'-',' '))||' log: '||CASE
     WHEN p_entry ? 'value' THEN (p_entry->>'metric')||' '||(p_entry->>'value')||' '||(p_entry->>'unit')
     WHEN p_entry ? 'check' THEN (p_entry->>'check')||' done'
     ELSE 'note' END||' for '||to_char(day,'Mon FMDD'),300),
   NULL,p_entry,record,p_principal,who);
 RETURN dashboard_write_json(written);
END $$;

CREATE OR REPLACE FUNCTION write_dashboard_log(p_principal uuid,p_dashboard uuid,p_version int,p_name text,p_entry jsonb,p_stars text[] DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['app'],'Writing from a dashboard');
 RETURN write_dashboard_log_entry(p_principal,p_dashboard,p_version,p_name,p_entry,p_stars);
END $$;

CREATE OR REPLACE FUNCTION share_door_write_log(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_name text,p_ask text,p_entry jsonb,
  p_stars text[] DEFAULT NULL) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE c jsonb; w jsonb;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['share-door']) THEN
   RAISE EXCEPTION 'Writing to shares is not available to this login' USING ERRCODE='42501'; END IF;
 PERFORM 1 FROM dashboard_shares WHERE id=p_share FOR SHARE;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-share-write:'||coalesce(p_request::text,''),0));
 c:=share_guest_write(p_principal,p_share,p_email,p_request,p_name,p_ask);
 IF c IS NULL OR c->>'state'<>'write' THEN RETURN c; END IF;
 IF c->'declared'->>'kind'<>'log' THEN RAISE EXCEPTION 'Not a log write' USING ERRCODE='22023'; END IF;
 w:=write_dashboard_log_entry((c->>'reader')::uuid,(c->>'dashboard')::uuid,(c->>'version')::integer,p_name,p_entry,p_stars);
 RETURN share_guest_written(c,p_request,p_ask,(w->>'id')::uuid);
END $$;

CREATE OR REPLACE FUNCTION share_door_write_start(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_name text,p_ask text,
  p_stars text[] DEFAULT NULL) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE c jsonb; v_declared jsonb; v_subject text; v_reader uuid; v_dashboard uuid; v_version integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['share-door']) THEN
   RAISE EXCEPTION 'Writing to shares is not available to this login' USING ERRCODE='42501'; END IF;
 PERFORM 1 FROM dashboard_shares WHERE id=p_share FOR SHARE;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-share-write:'||coalesce(p_request::text,''),0));
 c:=share_guest_write(p_principal,p_share,p_email,p_request,p_name,p_ask);
 IF c IS NULL OR c->>'state'<>'write' THEN RETURN c; END IF;
 IF c->'declared'->>'kind' NOT IN ('sheet','doc') THEN RAISE EXCEPTION 'Not a Sheet or Doc write' USING ERRCODE='22023'; END IF;
 v_reader:=(c->>'reader')::uuid; v_dashboard:=(c->>'dashboard')::uuid; v_version:=(c->>'version')::integer;
 v_subject:=dashboard_write_scope(v_reader,v_dashboard,v_version,p_stars);
 v_declared:=dashboard_write_allowed(v_dashboard,v_version,p_name);
 IF v_declared->>'kind' NOT IN ('sheet','doc') THEN RAISE EXCEPTION 'Not a Sheet or Doc write' USING ERRCODE='22023'; END IF;
 INSERT INTO dashboard_share_writes(guest,request,share_id,person,dashboard_id,version,name,ask,state,declared,subject_id)
   VALUES((c->>'guest')::uuid,p_request,(c->>'share')::uuid,(c->>'person')::uuid,v_dashboard,v_version,p_name,p_ask,'pending',
     v_declared,v_subject);
 INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal)
   VALUES((c->>'share')::uuid,'change_begun',jsonb_build_object('email',c->>'email','name',p_name,'kind',v_declared->>'kind',
     'file',share_write_file(v_dashboard,v_version,v_declared->>'star'),'request',p_request),(c->>'person')::uuid,(c->>'guest')::uuid);
 RETURN jsonb_build_object('state','write','kind',v_declared->>'kind','declared',v_declared,'reader',c->'reader','guest',c->'guest',
   'dashboard',c->'dashboard','version',c->'version');
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'person_reader_of(text)'::regprocedure,
  'person_reader(text)'::regprocedure,
  'level_event(text,text,uuid,jsonb)'::regprocedure,
  'dashboard_household_reads(uuid,uuid,int)'::regprocedure,
  'dashboard_version_readable(uuid,uuid,int,text[])'::regprocedure,
  'dashboard_served(uuid,uuid)'::regprocedure,
  'dashboard_readable(uuid,uuid,text[])'::regprocedure,
  'dashboard_level(uuid)'::regprocedure,
  'dashboard_private_author(dashboards)'::regprocedure,
  'dashboard_other_shares(uuid,text)'::regprocedure,
  'end_other_dashboard_shares(uuid,text,uuid)'::regprocedure,
  'household_layout_shown(jsonb,uuid,text[])'::regprocedure,
  'dashboard_json(dashboards,dashboard_versions,boolean,uuid,text[])'::regprocedure,
  'read_dashboards(uuid,uuid,int,boolean,text[])'::regprocedure,
  'dashboard_feeds_reader(uuid,uuid,int)'::regprocedure,
  'save_dashboard_layout(uuid,uuid,int,int,jsonb,text,text[],jsonb)'::regprocedure,
  'save_dashboard(uuid,uuid,int,jsonb,text[])'::regprocedure,
  'dashboard_level_json(uuid,text)'::regprocedure,
  'share_dashboard_household(uuid,uuid,int,text[])'::regprocedure,
  'private_move_title(text)'::regprocedure,
  'private_moves_forget_titles()'::regprocedure,
  'make_dashboard_private(uuid,uuid,text[],int)'::regprocedure,
  'make_memory_mine(uuid,uuid,integer,text,text)'::regprocedure,
  'make_memory_private(uuid,uuid,integer,text,text)'::regprocedure,
  'private_move_notices(uuid)'::regprocedure,
  'share_reader()'::regprocedure,
  'share_reader(uuid)'::regprocedure,
  'share_reader_made(uuid)'::regprocedure,
  'share_door_open(uuid,uuid,text,text)'::regprocedure,
  'share_guest_write(uuid,uuid,text,uuid,text,text)'::regprocedure,
  'write_dashboard_log_entry(uuid,uuid,int,text,jsonb,text[])'::regprocedure,
  'write_dashboard_log(uuid,uuid,int,text,jsonb,text[])'::regprocedure,
  'share_door_write_log(uuid,uuid,text,uuid,text,text,jsonb,text[])'::regprocedure,
  'share_door_write_start(uuid,uuid,text,uuid,text,text,text[])'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;
