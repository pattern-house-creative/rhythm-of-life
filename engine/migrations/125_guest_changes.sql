-- Guest changes on a shared dashboard (docs/dev/sharing.md, Guest changes; docs/security.md, The guest door): a share's
-- guests may make the dashboard's declared writes, when a person turned that on for the share in Settings > Sharing. Off
-- on every share, as 122 left them, and nothing here changes what anyone may do until a person turns it on.
--
-- 1. dashboard_shares.changes_version: the switch. Null is off. Otherwise the approved version whose declared writes a
--    person let this share's guests make; it holds only while that version is still the one guests read, so a version
--    confirmed since is off until a person turns it on again for it.
-- 2. dashboard_share_writes: each guest write asked for, by the guest's own login and the request's id the guest page
--    made, so a request is applied at most once: asked again, it answers what it answered the first time and changes
--    nothing. A Sheet or Doc change keeps the declaration it was begun under, so it is recorded against that once Google
--    made it. Changed only through the functions below (checked_tables).
-- 3. Five more events in a share's add-only history: changes_on, changes_off, change_begun (a guest's Sheet or Doc change
--    begun: who, which write, which file; written before Google is asked, so every such change is named even if it is
--    never recorded), changed (a guest's write made: who, what, the write's id) and change_undone (a person undid it).
--    Every event the history already takes stays, another migration's too (snapshot_made).
-- 4. share_changes_problem: why a version's writes are not a guest's to make, or null. Only log (never a t3-work- log,
--    the logs agent work reads), sheet and doc writes are; session, team and action writes never are, so neither is any
--    page that starts, stops or approves agent work, nor the Projects board dispatch uses.
-- 5. share_changes, the owner's switch, for the app's own login alone; share_json gains each share's changes, with the
--    Sheet and Doc changes still being made or whose outcome is unknown; share_history_page, the share's history a page
--    at a time (122's share_history shows only the newest 200), and one person's alone.
-- 6. The door's: share_door_changes (whether the guest page may offer changes), share_door_write (the check, which
--    writes nothing), share_door_write_log (a log write, whole), share_door_write_start, share_door_write_record,
--    share_door_write_failed and share_door_write_unknown (a Sheet or Doc write around the change the engine makes at
--    Google). Each checks it is the share door's login; a write's start and a log write lock the share first, so the
--    owner's off, remove and end wait for it, or it for them, and check that the share is live and names the email,
--    that its guest login is enabled, the switch, the kinds, the declaration and the dashboard's Allow edits, every
--    time. The write itself runs through the existing declared-write functions as the household view reads (the share's
--    reader, as a guest's reads do), then is recorded as the guest's own login, so the dashboard's history, its Undo and
--    the share's history name the guest. A guest's log entry says it is a guest's (its metadata's by), wherever it is
--    read.
-- 7. dashboard_share_change_undone: a trigger that adds change_undone to the share's history when a person undoes a
--    guest's write.
-- 8. dashboard_write_json (015's) marks a write a share's guest made by: guest, so the dashboard's history, which AI
--    clients read, tells an outsider's words from the household's. A file's title is cut to fit wherever a share lists
--    it (share_title_fit), and a guest is told fixed words, never a log's or a file's name.
--
-- It needs 122. Nothing running changes meaning: no existing row changes, every function 122 made but share_json is left
-- as it is, and dashboard_write_json only gains by on a guest's write.

DO $$
BEGIN
 IF to_regclass('dashboard_shares') IS NULL OR NOT EXISTS(SELECT 1 FROM pg_proc WHERE pronamespace=current_schema()::regnamespace
   AND proname='share_door_open') THEN
   RAISE EXCEPTION 'Migration 125 needs migration 122 (dashboard sharing): tell the maintainers';
 END IF;
 IF EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='dashboard_shares'
     AND column_name='changes_version') OR to_regclass('dashboard_share_writes') IS NOT NULL
   OR EXISTS(SELECT 1 FROM pg_proc WHERE pronamespace=current_schema()::regnamespace AND proname IN ('share_changes','share_door_write')) THEN
   RAISE EXCEPTION 'Migration 125 has run in part: tell the maintainers';
 END IF;
END $$;

SET CONSTRAINTS ALL IMMEDIATE;

-- ---- 1. the switch ----

ALTER TABLE dashboard_shares ADD COLUMN changes_version integer CHECK(changes_version BETWEEN 1 AND 10000);

-- ---- 2. each guest write asked for ----

-- One row a request: the guest's login and the id the guest page made for it. ask is a SHA-256 (hex) of the write's name
-- and change as asked, so the same id with another change is refused rather than taken for this one. pending: a Sheet or
-- Doc change under way at Google, or one whose outcome the engine never learnt (unknown_at, when it learnt that; or
-- still pending well past the engine's own deadline): it stays pending, is never made again, and Settings > Sharing
-- lists it; done: made, with its write; refused: nothing was made, with why. declared and subject_id: a Sheet or Doc
-- change's declaration and the subject its record takes, as they were when it began.
CREATE TABLE dashboard_share_writes(
 guest uuid NOT NULL REFERENCES principals,
 request uuid NOT NULL,
 share_id uuid NOT NULL REFERENCES dashboard_shares,
 person uuid NOT NULL REFERENCES dashboard_share_people,
 dashboard_id uuid REFERENCES dashboards ON DELETE SET NULL,
 version integer NOT NULL CHECK(version BETWEEN 1 AND 10000),
 name text NOT NULL CHECK(char_length(name) BETWEEN 1 AND 40),
 ask text NOT NULL CHECK(ask ~ '^[0-9a-f]{64}$'),
 state text NOT NULL CHECK(state IN ('pending','done','refused')),
 write_id uuid REFERENCES dashboard_writes ON DELETE SET NULL,
 answer jsonb CHECK(answer IS NULL OR jsonb_typeof(answer)='object'),
 declared jsonb CHECK(declared IS NULL OR jsonb_typeof(declared)='object' AND declared->>'kind' IN ('sheet','doc')),
 subject_id text REFERENCES subjects,
 asked_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 done_at timestamptz,
 unknown_at timestamptz,
 PRIMARY KEY(guest,request),
 CHECK((state='pending')=(answer IS NULL) AND (state='pending')=(done_at IS NULL)),
 CHECK(unknown_at IS NULL OR state='pending')
);
CREATE INDEX dashboard_share_writes_share ON dashboard_share_writes(share_id,asked_at);
CREATE INDEX dashboard_share_writes_open ON dashboard_share_writes(share_id,asked_at DESC) WHERE state='pending';
REVOKE ALL ON dashboard_share_writes FROM PUBLIC;

DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['dashboard_share_writes']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- ---- 3. the history's new events ----

-- The check on event, found by what it says (122 wrote it inline; another migration may have written it again with events
-- of its own, as the dashboard snapshots one does), is written again with every event it takes and these, in 122's form
-- (event IN (...)): an event any migration allowed stays allowed, whichever runs first. snapshot_made is among them, so a
-- snapshot's history row is valid whether that migration ran before this one or not.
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
   RAISE EXCEPTION 'Migration 125 expects one check on a share history''s event, as 122 wrote it: tell the maintainers';
 END IF;
 IF c.events::text[] && ARRAY['changes_on','change_begun','changed'] THEN RAISE EXCEPTION 'Migration 125 has run in part: tell the maintainers'; END IF;
 SELECT array_agg(DISTINCT e ORDER BY e) INTO events FROM unnest(c.events::text[]||ARRAY['changes_on','changes_off','change_begun',
   'changed','change_undone','snapshot_made']) e;
 EXECUTE format('ALTER TABLE dashboard_share_history DROP CONSTRAINT %I',c.conname);
 EXECUTE format('ALTER TABLE dashboard_share_history ADD CONSTRAINT dashboard_share_history_event_check CHECK(event IN (%s))',
   (SELECT string_agg(quote_literal(e),',' ORDER BY e) FROM unnest(events) e));
END $$;

-- ---- 4. which writes a guest may make ----

-- Why the declared writes of that version are not a guest's to make, in words a person reads in Settings > Sharing; null
-- when every one is a log (not one of agent work's t3- logs), sheet or doc write, and the dashboard is not the Projects
-- board dispatch uses. Checked when the switch is turned on and again at every write.
CREATE FUNCTION share_changes_problem(p_dashboard uuid,p_version integer) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE
   WHEN v.version IS NULL THEN 'That version of the dashboard is gone'
   WHEN jsonb_array_length(v.writes)=0 THEN 'This version of the dashboard makes no changes'
   WHEN EXISTS(SELECT 1 FROM dispatch_settings k WHERE k.board=p_dashboard)
     THEN 'This is the Projects board dispatch uses: guests never approve agent work'
   WHEN EXISTS(SELECT 1 FROM jsonb_array_elements(v.writes) w WHERE w->>'kind' IN ('session','team'))
     THEN 'This page starts, stops or answers agent work: guests never make its changes'
   WHEN EXISTS(SELECT 1 FROM jsonb_array_elements(v.writes) w WHERE w->>'kind'='log' AND left(coalesce(w->>'log',''),3)='t3-')
     THEN 'This page writes a log agent work reads: guests never make its changes'
   WHEN EXISTS(SELECT 1 FROM jsonb_array_elements(v.writes) w WHERE w->>'kind'='action')
     THEN 'This page acts on a connected account: guests never make its changes'
   WHEN EXISTS(SELECT 1 FROM jsonb_array_elements(v.writes) w WHERE coalesce(w->>'kind','') NOT IN ('log','sheet','doc'))
     THEN 'This page makes a kind of change guests never make'
 END
 FROM (SELECT 1) one LEFT JOIN dashboard_versions v ON v.dashboard_id=p_dashboard AND v.version=p_version
$$;

-- Whether the dashboard's Allow edits covers exactly that version's writes (as dashboard_write_allowed reads it).
CREATE FUNCTION share_edits_allowed(p_dashboard uuid,p_version integer) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce((SELECT jsonb_array_length(v.writes)>0 AND d.edits_allowed IS NOT NULL AND d.edits_allowed=v.writes
   FROM dashboards d JOIN dashboard_versions v ON v.dashboard_id=d.id AND v.version=p_version WHERE d.id=p_dashboard),false)
$$;

-- A file's or tab's title cut to fit 200 UTF-16 units, as the app counts them, never splitting a character: one beyond
-- the Basic Multilingual Plane (an emoji) counts two. A star's title is the map's, as long as Drive lets it be, so a long
-- one is cut to fit, never refused: one odd title must never fail Settings > Sharing's list.
CREATE FUNCTION share_title_fit(p_title text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT left(p_title,200-char_length(regexp_replace(left(p_title,200),'[^\U00010000-\U0010FFFF]','','g')))
$$;

-- The title a version gives the star a write names (the file's), cut to fit, or null.
CREATE FUNCTION share_write_file(p_dashboard uuid,p_version integer,p_star text) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT share_title_fit(x->>'title') FROM dashboard_versions v CROSS JOIN LATERAL jsonb_array_elements(v.stars) x
 WHERE v.dashboard_id=p_dashboard AND v.version=p_version AND x->>'graphId'=p_star LIMIT 1
$$;

-- Where a guest's Sheet or Doc change stands, from its request: pending (still being made), unknown (the engine never
-- learnt whether Google made it, or it is still pending well past the engine's own deadline), made or refused.
CREATE FUNCTION share_write_outcome(p_state text,p_asked timestamptz,p_unknown timestamptz) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE p_state WHEN 'done' THEN 'made' WHEN 'refused' THEN 'refused' WHEN 'pending' THEN
   CASE WHEN p_unknown IS NOT NULL OR p_asked<clock_timestamp()-interval '2 minutes' THEN 'unknown' ELSE 'pending' END END
$$;

-- A share's changes as Settings > Sharing shows them: on (the switch is on for the version guests read), forVersion (the
-- version it was turned on for, which may be an earlier one), the declared writes of the version guests read (each file's
-- title cut to fit, share_title_fit), problem
-- (why guests can never make them, or null), editsAllowed (the dashboard's Allow edits covers them), and unsettled: the
-- guests' Sheet and Doc changes of the last 30 days still being made or whose outcome is unknown (newest first, at most
-- 20; unsettledCount, how many in all), each with who asked, the write, its file and when.
CREATE FUNCTION share_changes_json(s dashboard_shares) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT jsonb_build_object('on',s.changes_version IS NOT NULL AND s.changes_version=s.approved_version AND NOT share_ended(s),
   'forVersion',s.changes_version,
   'writes',coalesce((SELECT jsonb_agg(jsonb_build_object('name',w->>'name','kind',w->>'kind','log',w->>'log','star',w->>'star',
       'title',(SELECT share_title_fit(x->>'title') FROM jsonb_array_elements(v.stars) x WHERE x->>'graphId'=w->>'star' LIMIT 1)) ORDER BY o)
     FROM dashboard_versions v CROSS JOIN LATERAL jsonb_array_elements(v.writes) WITH ORDINALITY y(w,o)
     WHERE v.dashboard_id=s.dashboard_id AND v.version=s.approved_version),'[]'::jsonb),
   'problem',CASE WHEN s.dashboard_id IS NOT NULL THEN share_changes_problem(s.dashboard_id,s.approved_version) END,
   'editsAllowed',s.dashboard_id IS NOT NULL AND share_edits_allowed(s.dashboard_id,s.approved_version),
   'unsettled',coalesce((SELECT jsonb_agg(jsonb_build_object('email',p.email,'name',q.name,'kind',q.declared->>'kind',
       'file',share_write_file(q.dashboard_id,q.version,q.declared->>'star'),'askedAt',q.asked_at,
       'outcome',share_write_outcome(q.state,q.asked_at,q.unknown_at)) ORDER BY q.asked_at DESC)
     FROM (SELECT * FROM dashboard_share_writes r WHERE r.share_id=s.id AND r.state='pending'
       AND r.asked_at>clock_timestamp()-interval '30 days' ORDER BY r.asked_at DESC LIMIT 20) q
     JOIN dashboard_share_people p ON p.id=q.person),'[]'::jsonb),
   'unsettledCount',(SELECT count(*) FROM dashboard_share_writes r WHERE r.share_id=s.id AND r.state='pending'
     AND r.asked_at>clock_timestamp()-interval '30 days'))
$$;

-- ---- 5. the owner's switch ----

-- 122's share_json, with the share's changes (share_changes_json).
CREATE OR REPLACE FUNCTION share_json(p_share uuid) RETURNS jsonb LANGUAGE plpgsql STABLE AS $$
DECLARE s dashboard_shares; newest integer; waiting jsonb; ended boolean;
BEGIN
 SELECT * INTO s FROM dashboard_shares WHERE id=p_share;
 IF s.id IS NULL THEN RETURN NULL; END IF;
 ended:=share_ended(s);
 IF s.dashboard_id IS NOT NULL THEN
   SELECT max(version) INTO newest FROM dashboard_versions WHERE dashboard_id=s.dashboard_id;
   -- Every version newer than the approved one waits for a person, but one they chose to keep back.
   IF NOT ended AND newest>s.approved_version AND (s.kept_version IS NULL OR newest>s.kept_version) THEN
     waiting:=jsonb_build_object('version',newest,'changes',coalesce(share_version_changes(s.dashboard_id,s.approved_version,newest),
       jsonb_build_object('page',true,'title',true,'controls',true,'feeds','[]'::jsonb,'stars','[]'::jsonb)));
   END IF;
 END IF;
 RETURN jsonb_build_object('id',s.id,'dashboard',s.dashboard_id,'title',s.title,'from',s.from_name,
   'createdAt',s.created_at,'endsAt',s.ends_at,'endedAt',s.ended_at,
   'state',CASE WHEN ended THEN 'ended' WHEN waiting IS NOT NULL THEN 'waiting' ELSE 'live' END,
   'approvedVersion',s.approved_version,'servedVersion',s.approved_version,'newestVersion',newest,'waiting',waiting,
   'people',coalesce((SELECT jsonb_agg(jsonb_build_object('id',p.id,'email',p.email,'addedAt',p.added_at,'removedAt',p.removed_at,
       'firstOpenedAt',p.first_opened_at,'lastOpenedAt',p.last_opened_at) ORDER BY p.removed_at IS NOT NULL,p.added_at,p.email)
     FROM dashboard_share_people p WHERE p.share_id=s.id),'[]'::jsonb),
   'changes',share_changes_json(s));
END $$;

-- The switch, set by a person in Settings > Sharing (the app's own login alone): on lets this share's guests make the
-- declared writes of p_version, the version guests read now (the one the person saw), while it stays that version; it
-- needs those writes to be ones a guest may make and the dashboard's Allow edits on for them. Off stops their next write
-- at once; reading goes on.
CREATE FUNCTION share_changes(p_principal uuid,p_share uuid,p_version integer,p_on boolean) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE s dashboard_shares; problem text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 s:=share_for_owner(p_principal,p_share);
 IF p_on IS NULL THEN RAISE EXCEPTION 'Say on or off' USING ERRCODE='22023'; END IF;
 IF NOT p_on THEN
   IF s.changes_version IS NOT NULL THEN
     UPDATE dashboard_shares SET changes_version=NULL WHERE id=s.id;
     INSERT INTO dashboard_share_history(share_id,event,detail,by_principal)
       VALUES(s.id,'changes_off',jsonb_build_object('version',s.changes_version),p_principal);
   END IF;
   RETURN share_json(s.id);
 END IF;
 IF share_ended(s) THEN RAISE EXCEPTION 'This share has ended' USING ERRCODE='55000'; END IF;
 IF p_version IS DISTINCT FROM s.approved_version THEN
   RAISE EXCEPTION 'Guests read version % of this dashboard now; reload Sharing',s.approved_version USING ERRCODE='55000'; END IF;
 IF s.changes_version=s.approved_version THEN RETURN share_json(s.id); END IF;
 problem:=share_changes_problem(s.dashboard_id,s.approved_version);
 IF problem IS NOT NULL THEN RAISE EXCEPTION '%',problem USING ERRCODE='55000'; END IF;
 IF NOT share_edits_allowed(s.dashboard_id,s.approved_version) THEN
   RAISE EXCEPTION 'Turn on Allow edits for version % of the dashboard first: guests'' changes need it too',s.approved_version
     USING ERRCODE='55000'; END IF;
 UPDATE dashboard_shares SET changes_version=s.approved_version WHERE id=s.id;
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal)
   VALUES(s.id,'changes_on',jsonb_build_object('version',s.approved_version),p_principal);
 RETURN share_json(s.id);
END $$;

-- A share's history a page at a time, newest first, for whoever may manage shares (as 122's share_history): 100 entries
-- before the entry p_before names (from the newest when null), and next, the cursor for the page after (null at the
-- oldest), so every entry stays reachable however many follow it. p_email: that person's entries alone (added, removed,
-- opened, their changes). A change_begun entry carries outcome (share_write_outcome) and a changed one undone, as they
-- stand now.
CREATE FUNCTION share_history_page(p_principal uuid,p_share uuid,p_before bigint DEFAULT NULL,p_email text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE e text:=nullif(lower(btrim(coalesce(p_email,''))),''); page jsonb; last bigint; more boolean;
BEGIN
 PERFORM share_owner(p_principal);
 IF NOT EXISTS(SELECT 1 FROM dashboard_shares WHERE id=p_share) THEN RAISE EXCEPTION 'That share does not exist' USING ERRCODE='P0002'; END IF;
 IF p_before IS NOT NULL AND p_before<1 THEN RAISE EXCEPTION 'before is an entry of the history' USING ERRCODE='22023'; END IF;
 SELECT coalesce(jsonb_agg(jsonb_build_object('at',h.at,'event',h.event,'detail',h.detail)
     || CASE h.event
          WHEN 'change_begun' THEN jsonb_build_object('outcome',(SELECT share_write_outcome(q.state,q.asked_at,q.unknown_at)
            FROM dashboard_share_writes q WHERE q.guest=h.by_principal AND q.request::text=h.detail->>'request'))
          WHEN 'changed' THEN jsonb_build_object('undone',(SELECT w.undone_at IS NOT NULL FROM dashboard_writes w
            WHERE w.id::text=h.detail->>'write'))
          ELSE '{}'::jsonb END ORDER BY h.id DESC) FILTER (WHERE h.n<=100),'[]'::jsonb),
   min(h.id) FILTER (WHERE h.n<=100), count(*)>100
 INTO page,last,more
 FROM (SELECT x.*,row_number() OVER (ORDER BY x.id DESC) n FROM dashboard_share_history x
   WHERE x.share_id=p_share AND (p_before IS NULL OR x.id<p_before)
     AND (e IS NULL OR x.person IN (SELECT id FROM dashboard_share_people WHERE share_id=p_share AND email=e))
   ORDER BY x.id DESC LIMIT 101) h;
 RETURN jsonb_build_object('history',page,'next',CASE WHEN more THEN last END);
END $$;

-- ---- 6. the door's ----

-- The household view a guest reads and writes as: the app's own login with no person (as share_door_open reads it).
CREATE FUNCTION share_reader() RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT id FROM principals WHERE role='app' AND person_id IS NULL AND enabled AND NOT terminal ORDER BY created_at DESC LIMIT 1
$$;

-- Whether this email's guest page may offer changes now: the share names it and is live, its guest login is enabled, the
-- switch is on for the version guests read, those writes are a guest's to make and Allow edits covers them. False for
-- anything else, an unknown share included. What the page shows; every write is checked again.
CREATE FUNCTION share_door_changes(p_principal uuid,p_share uuid,p_email text) RETURNS boolean LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE e text:=lower(btrim(coalesce(p_email,''))); s dashboard_shares;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['share-door']) THEN
   RAISE EXCEPTION 'Reading shares is not available to this login' USING ERRCODE='42501'; END IF;
 PERFORM share_door(p_principal);
 SELECT * INTO s FROM dashboard_shares WHERE id=p_share;
 RETURN s.id IS NOT NULL AND NOT share_ended(s)
   AND EXISTS(SELECT 1 FROM dashboard_share_people p JOIN principals g ON g.id=p.guest AND g.enabled
     WHERE p.share_id=s.id AND p.email=e AND p.removed_at IS NULL)
   AND s.changes_version IS NOT NULL AND s.changes_version=s.approved_version
   AND share_changes_problem(s.dashboard_id,s.approved_version) IS NULL
   AND share_edits_allowed(s.dashboard_id,s.approved_version);
END $$;

-- A guest's write, checked: called by the door's functions below (each checks its caller first). Null for an unknown share
-- or one that does not name this email now (never, or removed), or whose guest login is disabled: the endpoint's 404, as
-- for a read. {state: ended, from} for one that names it and ended or is past its end. For a request this guest asked
-- before: {state: replayed, answer} (what it answered then), {state: pending} (still under way, or never learnt), or
-- {state: reused} (that id was this guest's for another write). {state: refused, code, reason} for a write guests may not
-- make now: changes_off (the switch), not_allowed (share_changes_problem, which only Settings > Sharing words: the guest is
-- told a fixed sentence), not_declared (no such write in the version guests read), edits_off (Allow edits). Otherwise {state: write, declared, dashboard, version, reader, guest, person, email}:
-- the declared write of the version guests read, to be made as the reader and recorded as the guest.
CREATE FUNCTION share_guest_write(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_name text,p_ask text) RETURNS jsonb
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
 reader:=share_reader();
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

-- The check alone, for the endpoint to learn what kind of write it is, whose login makes it and as which reader (or why
-- there is none): {state: write, kind, guest, reader}, or anything else as share_guest_write. It writes nothing.
CREATE FUNCTION share_door_write(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_name text,p_ask text) RETURNS jsonb
LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE c jsonb;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['share-door']) THEN
   RAISE EXCEPTION 'Writing to shares is not available to this login' USING ERRCODE='42501'; END IF;
 c:=share_guest_write(p_principal,p_share,p_email,p_request,p_name,p_ask);
 RETURN CASE WHEN c->>'state'='write' THEN jsonb_build_object('state','write','kind',c->'declared'->>'kind','guest',c->'guest','reader',c->'reader')
   ELSE c END;
END $$;

-- What a guest is told a write did, kept as its answer, in fixed words: for a log entry what kind it was, and for a Sheet
-- or Doc change which cells or which part, never the log's, the file's or the tab's name (the dashboard's history, which
-- only its readers see, keeps the summary that names them).
CREATE FUNCTION share_guest_summary(w dashboard_writes) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE
   WHEN w.kind='log' AND w.after ? 'value' THEN 'Added a number'
   WHEN w.kind='log' AND w.after ? 'check' THEN 'Added a check-off'
   WHEN w.kind='log' THEN 'Added a note'
   WHEN w.kind='sheet' AND w.target ? 'appended' THEN 'Added a row'
   WHEN w.kind='sheet' THEN 'Set '||coalesce(nullif(regexp_replace(regexp_replace(coalesce(w.target->>'range',''),'^.*!',''),
     '^([A-Z]+[0-9]+):\1$','\1'),''),'cells')
   WHEN w.kind='doc' AND w.target ? 'append' THEN 'Added to the end'
   WHEN w.kind='doc' AND w.target ? 'section' THEN 'Rewrote a section'
   WHEN w.kind='doc' THEN 'Set a table cell'
   ELSE 'Changed it' END
$$;

-- 015's dashboard_write_json, with by: guest on a write a share's guest made (written_by is a guest's own login): every
-- reader of the dashboard's history, AI clients through dashboard_history among them, can tell an outsider's words (a log
-- note, Sheet values, Doc text: after) from the household's. Nothing else changes.
CREATE OR REPLACE FUNCTION dashboard_write_json(p_write uuid) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT jsonb_build_object('id',w.id,'dashboard',w.dashboard_id,'version',w.version,'name',w.name,'kind',w.kind,'target',w.target,
   'summary',w.summary,'before',w.before,'after',w.after,'writtenAt',w.written_at,'undoneAt',w.undone_at)
   || CASE WHEN EXISTS(SELECT 1 FROM dashboard_share_people p WHERE p.guest=w.written_by) THEN jsonb_build_object('by','guest') ELSE '{}'::jsonb END
 FROM dashboard_writes w WHERE w.id=p_write
$$;

-- A write made: recorded as the guest's own login (written_by), the request done with its answer, and the share's history
-- naming the guest and the change. A log entry says in its metadata that a guest wrote it (by: guest), so every reader of
-- it, AI clients among them, can tell. The answer a guest gets, now and when they ask again: {ok, write: {name, kind,
-- summary, writtenAt}}, the summary as share_guest_summary words it.
CREATE FUNCTION share_guest_written(c jsonb,p_request uuid,p_ask text,p_write uuid) RETURNS jsonb LANGUAGE plpgsql AS $$
DECLARE w dashboard_writes; v_answer jsonb;
BEGIN
 UPDATE dashboard_writes SET written_by=(c->>'guest')::uuid WHERE id=p_write RETURNING * INTO w;
 IF w.id IS NULL THEN RAISE EXCEPTION 'The write was not recorded' USING ERRCODE='P0002'; END IF;
 IF w.kind='log' AND w.entry IS NOT NULL THEN
   UPDATE resources SET metadata=metadata||jsonb_build_object('by','guest') WHERE id=w.entry AND provider='log';
 END IF;
 v_answer:=jsonb_build_object('ok',true,'write',jsonb_build_object('name',w.name,'kind',w.kind,'summary',share_guest_summary(w),
   'writtenAt',w.written_at));
 INSERT INTO dashboard_share_writes(guest,request,share_id,person,dashboard_id,version,name,ask,state,write_id,answer,done_at)
   VALUES((c->>'guest')::uuid,p_request,(c->>'share')::uuid,(c->>'person')::uuid,w.dashboard_id,w.version,w.name,p_ask,'done',w.id,v_answer,clock_timestamp())
   ON CONFLICT(guest,request) DO UPDATE SET state='done',write_id=excluded.write_id,answer=excluded.answer,done_at=excluded.done_at
   WHERE dashboard_share_writes.state='pending';
 INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal)
   VALUES((c->>'share')::uuid,'changed',jsonb_build_object('email',c->>'email','name',w.name,'kind',w.kind,'summary',w.summary,
     'write',w.id,'request',p_request),(c->>'person')::uuid,(c->>'guest')::uuid);
 RETURN jsonb_build_object('state','done','answer',v_answer);
END $$;

-- A log write, whole, in one transaction: the share locked (so the owner's off, remove and end wait for it, or it for
-- them), checked, made as the household view through write_dashboard_log (the dashboard's declaration, its Allow edits,
-- its scope and the log's own rules), recorded as the guest. p_stars: the stars the reader reads now (scopes on). A second
-- call with the same request waits for the first, then answers as it did.
CREATE FUNCTION share_door_write_log(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_name text,p_ask text,p_entry jsonb,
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
 w:=write_dashboard_log((c->>'reader')::uuid,(c->>'dashboard')::uuid,(c->>'version')::integer,p_name,p_entry,p_stars);
 RETURN share_guest_written(c,p_request,p_ask,(w->>'id')::uuid);
END $$;

-- A Sheet or Doc write begun: the share locked as for a log write, checked, the writer's own checks run as the household
-- view (begin_dashboard_write: the dashboard and version it reads, the author rule, the declaration and Allow edits), the
-- request kept pending with that declaration and the subject its record takes, and change_begun added to the share's
-- history (who, which write, which file), all before Google is asked: so the same request is never made twice, and every
-- change begun is named, even one never recorded. {state: write, declared, kind} to go on with; anything else as
-- share_guest_write.
CREATE FUNCTION share_door_write_start(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_name text,p_ask text,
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
 v_declared:=begin_dashboard_write(v_reader,v_dashboard,v_version,p_name,p_stars);
 IF v_declared->>'kind' NOT IN ('sheet','doc') THEN RAISE EXCEPTION 'Not a Sheet or Doc write' USING ERRCODE='22023'; END IF;
 v_subject:=dashboard_write_scope(v_reader,v_dashboard,v_version,p_stars);
 INSERT INTO dashboard_share_writes(guest,request,share_id,person,dashboard_id,version,name,ask,state,declared,subject_id)
   VALUES((c->>'guest')::uuid,p_request,(c->>'share')::uuid,(c->>'person')::uuid,v_dashboard,v_version,p_name,p_ask,'pending',
     v_declared,v_subject);
 INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal)
   VALUES((c->>'share')::uuid,'change_begun',jsonb_build_object('email',c->>'email','name',p_name,'kind',v_declared->>'kind',
     'file',share_write_file(v_dashboard,v_version,v_declared->>'star'),'request',p_request),(c->>'person')::uuid,(c->>'guest')::uuid);
 RETURN jsonb_build_object('state','write','kind',v_declared->>'kind','declared',v_declared,'reader',c->'reader','guest',c->'guest',
   'dashboard',c->'dashboard','version',c->'version');
END $$;

-- The pending request of this guest on this share, locked; refused when there is none.
CREATE FUNCTION share_guest_pending(p_share uuid,p_email text,p_request uuid) RETURNS dashboard_share_writes LANGUAGE plpgsql AS $$
DECLARE q dashboard_share_writes;
BEGIN
 SELECT r.* INTO q FROM dashboard_share_writes r JOIN dashboard_share_people p ON p.id=r.person
   WHERE r.request=p_request AND r.share_id=p_share AND p.email=lower(btrim(coalesce(p_email,''))) AND r.state='pending'
   FOR UPDATE OF r;
 IF q.guest IS NULL THEN RAISE EXCEPTION 'No change is under way for that request' USING ERRCODE='P0002'; END IF;
 RETURN q;
END $$;

-- The Sheet or Doc change the engine made at Google for a pending request, recorded as the guest's own write against the
-- declaration and subject kept when it began: nothing is checked again (the switch, the person, the share's end, Allow
-- edits, the scope), since the change is made and the owner's Undo needs its record. Refused only for a request not
-- pending or a dashboard deleted since.
CREATE FUNCTION share_door_write_record(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_target jsonb,p_summary text,
  p_before jsonb,p_after jsonb) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE q dashboard_share_writes; written uuid:=gen_random_uuid();
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['share-door']) THEN
   RAISE EXCEPTION 'Writing to shares is not available to this login' USING ERRCODE='42501'; END IF;
 PERFORM share_door(p_principal);
 q:=share_guest_pending(p_share,p_email,p_request);
 IF q.dashboard_id IS NULL OR q.declared IS NULL OR q.subject_id IS NULL THEN
   RAISE EXCEPTION 'The dashboard can''t be written now' USING ERRCODE='55000'; END IF;
 INSERT INTO dashboard_writes(id,dashboard_id,version,name,kind,target,summary,before,after,written_by,subject_id)
   VALUES(written,q.dashboard_id,q.version,q.name,q.declared->>'kind',p_target,p_summary,p_before,p_after,q.guest,q.subject_id);
 RETURN share_guest_written(jsonb_build_object('guest',q.guest,'share',q.share_id,'person',q.person,
   'email',(SELECT email FROM dashboard_share_people WHERE id=q.person)),p_request,q.ask,written);
END $$;

-- A pending request that made no change (Google refused it, the file changed since the page read it, the change was not
-- one the write takes, nothing was sent): refused, with why, which a guest asking again is told.
CREATE FUNCTION share_door_write_failed(p_principal uuid,p_share uuid,p_email text,p_request uuid,p_reason text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE q dashboard_share_writes; v_answer jsonb:=jsonb_build_object('ok',false,'reason',left(coalesce(nullif(btrim(p_reason),''),'Nothing was changed.'),400));
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['share-door']) THEN
   RAISE EXCEPTION 'Writing to shares is not available to this login' USING ERRCODE='42501'; END IF;
 PERFORM share_door(p_principal);
 q:=share_guest_pending(p_share,p_email,p_request);
 UPDATE dashboard_share_writes SET state='refused',answer=v_answer,done_at=clock_timestamp() WHERE guest=q.guest AND request=q.request;
 RETURN jsonb_build_object('state','refused','answer',v_answer);
END $$;

-- A pending request whose outcome the engine can't know (Google got the change and never answered, or its record
-- failed): kept pending, so it is never made again, and marked unknown, so Settings > Sharing lists it as such.
CREATE FUNCTION share_door_write_unknown(p_principal uuid,p_share uuid,p_email text,p_request uuid) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE q dashboard_share_writes;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['share-door']) THEN
   RAISE EXCEPTION 'Writing to shares is not available to this login' USING ERRCODE='42501'; END IF;
 PERFORM share_door(p_principal);
 q:=share_guest_pending(p_share,p_email,p_request);
 UPDATE dashboard_share_writes SET unknown_at=coalesce(unknown_at,clock_timestamp()) WHERE guest=q.guest AND request=q.request;
 RETURN jsonb_build_object('state','pending');
END $$;

-- ---- 7. a person undoes a guest's change ----

-- When a person undoes a write a guest made, the share's history says so, naming the guest and the change. A trigger
-- function, called by no one: it only adds a history row for the write that fired it.
CREATE FUNCTION dashboard_share_change_undone() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal)
 SELECT p.share_id,'change_undone',jsonb_build_object('email',p.email,'name',NEW.name,'kind',NEW.kind,'summary',NEW.summary,'write',NEW.id),
   p.id,NEW.undone_by
 FROM dashboard_share_people p WHERE p.guest=NEW.written_by;
 RETURN NULL;
END $$;
CREATE TRIGGER dashboard_share_change_undone AFTER UPDATE OF undone_at ON dashboard_writes
 FOR EACH ROW WHEN (OLD.undone_at IS NULL AND NEW.undone_at IS NOT NULL) EXECUTE FUNCTION dashboard_share_change_undone();

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'share_changes_problem(uuid,integer)'::regprocedure,
  'share_edits_allowed(uuid,integer)'::regprocedure,
  'share_title_fit(text)'::regprocedure,
  'share_write_file(uuid,integer,text)'::regprocedure,
  'share_write_outcome(text,timestamptz,timestamptz)'::regprocedure,
  'share_changes_json(dashboard_shares)'::regprocedure,
  'share_json(uuid)'::regprocedure,
  'share_changes(uuid,uuid,integer,boolean)'::regprocedure,
  'share_history_page(uuid,uuid,bigint,text)'::regprocedure,
  'share_reader()'::regprocedure,
  'share_door_changes(uuid,uuid,text)'::regprocedure,
  'share_guest_write(uuid,uuid,text,uuid,text,text)'::regprocedure,
  'share_door_write(uuid,uuid,text,uuid,text,text)'::regprocedure,
  'share_guest_summary(dashboard_writes)'::regprocedure,
  'dashboard_write_json(uuid)'::regprocedure,
  'share_guest_written(jsonb,uuid,text,uuid)'::regprocedure,
  'share_door_write_log(uuid,uuid,text,uuid,text,text,jsonb,text[])'::regprocedure,
  'share_door_write_start(uuid,uuid,text,uuid,text,text,text[])'::regprocedure,
  'share_guest_pending(uuid,text,uuid)'::regprocedure,
  'share_door_write_record(uuid,uuid,text,uuid,jsonb,text,jsonb,jsonb)'::regprocedure,
  'share_door_write_failed(uuid,uuid,text,uuid,text)'::regprocedure,
  'share_door_write_unknown(uuid,uuid,text,uuid)'::regprocedure,
  'dashboard_share_change_undone()'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

DO $$ BEGIN
 RAISE NOTICE 'guest changes: % share(s), none with guest changes on; each stays off until a person turns it on in Settings > Sharing',
   (SELECT count(*) FROM dashboard_shares);
END $$;
