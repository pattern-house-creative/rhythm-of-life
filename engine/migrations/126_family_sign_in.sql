-- Family sign-in (docs/dev/family-accounts.md sections 4 to 7; docs/security.md, Signing in). Provisional number: the
-- family accounts work has two lanes, and the one merged second takes the next number. All of it is inert until a setting
-- turns it on: no row changes meaning, and an install with app.viewers off and no shared-account token answers exactly as
-- before.
--
-- 1. Screen logins. A screen code (the Members page, or rhythm viewer invite --screen) opens a session for a wall or
--    kitchen screen or a shared tablet: an app login with no person, marked screen, revocable on its own and lasting 30
--    days as a person's session does. It reads what the household view reads (Family and DEMO with memory scopes on).
--    The engine's rule that the one enabled app login with no person is the shared app token's holds: the index that
--    keeps it one now leaves screens out, and so does every check that tells the shared token's login apart.
-- 2. The shared-account token (rhythm token create <name> --shared-account): a harness token with no person, for the
--    household's shared AI account. Each call names the adult the AI takes to be typing (its speaker argument), the owner
--    when it names none, and is served by a login of its own for that adult (delegate_of names the token), made on first
--    use: role harness, bound to that adult, holding no token, refused at the door. So one call reads one adult's
--    Private and the Household, never two adults', and writes as that adult. Revoking the token ends them all.
-- 3. The guest door's owner side: a signed-in adult's session (an app login bound to a current person, within its 30
--    days) manages shares as the household view always could, and only shares of dashboards whose subject it reads
--    (share_visible): with memory scopes off that is every one, as before. A screen, an AI client and every other login
--    still may not. Guests see no change: the door's functions are not touched.
-- 4. The admin audit records screen and shared-account logins as it records every token kind.
--
-- Functions replaced in place (signatures kept, search path pinned again): admin_audit_principals, screen_login_is,
-- share_owner, share_for_owner, share_make, share_list, share_history, share_notes (122), share_history_page (125),
-- share_snapshot (124). New: share_visible.

DO $$
BEGIN
 IF to_regprocedure('share_owner(uuid)') IS NULL OR to_regprocedure('share_history_page(uuid,uuid,bigint,text)') IS NULL
   OR to_regprocedure('share_snapshot(uuid,uuid,integer,text,text)') IS NULL OR to_regprocedure('screen_login_is(uuid,uuid)') IS NULL THEN
   RAISE EXCEPTION 'Migration 126 needs migrations 122, 124 and 125: tell the maintainers';
 END IF;
 IF EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='principals' AND column_name IN ('screen','shared_account','delegate_of')
     AND table_schema=current_schema()) THEN
   RAISE EXCEPTION 'Migration 126 has run in part: tell the maintainers';
 END IF;
END $$;

-- ---- 1. screen logins ----

ALTER TABLE principals ADD COLUMN screen boolean NOT NULL DEFAULT false;
ALTER TABLE principals ADD CONSTRAINT principals_screen CHECK(NOT screen OR role='app' AND person_id IS NULL AND NOT terminal);
DROP INDEX principals_one_app;
CREATE UNIQUE INDEX principals_one_app ON principals(role) WHERE role='app' AND enabled AND person_id IS NULL AND NOT screen;

-- A code opens a person's session or a screen's, never both: a screen's names the screen (a label for the Members page and
-- rhythm viewer list) and no person.
ALTER TABLE viewer_codes ALTER COLUMN person_id DROP NOT NULL;
ALTER TABLE viewer_codes ADD COLUMN screen_name text CHECK(screen_name IS NULL OR screen_name ~ '^[a-z0-9][a-z0-9-]{0,23}$');
ALTER TABLE viewer_codes ADD CONSTRAINT viewer_codes_one_kind CHECK((person_id IS NULL)<>(screen_name IS NULL));

-- ---- 2. the shared-account token and its per-adult logins ----

ALTER TABLE principals ADD COLUMN shared_account boolean NOT NULL DEFAULT false;
ALTER TABLE principals ADD CONSTRAINT principals_shared_account CHECK(NOT shared_account
  OR role='harness' AND person_id IS NULL AND NOT terminal AND read_project IS NULL AND read_as IS NULL);
ALTER TABLE principals ADD COLUMN delegate_of uuid REFERENCES principals(id) ON DELETE CASCADE;
ALTER TABLE principals ADD CONSTRAINT principals_delegate CHECK(delegate_of IS NULL
  OR role='harness' AND person_id IS NOT NULL AND NOT terminal AND NOT shared_account AND read_project IS NULL AND read_as IS NULL);
CREATE UNIQUE INDEX principals_one_delegate ON principals(delegate_of,person_id) WHERE delegate_of IS NOT NULL AND enabled;

-- What a login is never changes: a screen, a shared-account token or one of its per-adult logins from when it is made.
CREATE FUNCTION principal_kind_unchanged() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NEW.screen IS DISTINCT FROM OLD.screen OR NEW.shared_account IS DISTINCT FROM OLD.shared_account
   OR NEW.delegate_of IS DISTINCT FROM OLD.delegate_of THEN
   RAISE EXCEPTION 'What a login is is set when it is made' USING ERRCODE='22023';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER principals_kind_unchanged BEFORE UPDATE OF screen,shared_account,delegate_of ON principals
 FOR EACH ROW EXECUTE FUNCTION principal_kind_unchanged();

-- ---- 4. the admin audit ----

-- 122's body, with screen sessions among the logins it records, and a screen, a shared-account token and a per-adult
-- login of one named as such.
CREATE OR REPLACE FUNCTION admin_audit_principals() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE r principals:=CASE WHEN TG_OP='DELETE' THEN OLD ELSE NEW END; event text;
BEGIN
 IF NOT (r.role IN ('harness','ingest','legacy','capture','reader','work-hook','share-door') OR r.role='app' AND (r.person_id IS NOT NULL OR r.screen)) THEN
   RETURN NULL; END IF;
 event:=CASE WHEN TG_OP='INSERT' THEN 'token_made' WHEN TG_OP='DELETE' THEN 'token_deleted'
   WHEN NEW.enabled IS DISTINCT FROM OLD.enabled THEN CASE WHEN NEW.enabled THEN 'token_enabled' ELSE 'token_disabled' END END;
 IF event IS NOT NULL THEN
   PERFORM admin_event_row(event,r.person_id,r.id,jsonb_strip_nulls(jsonb_build_object('name',r.name,'role',r.role,'plugin',r.plugin,
     'terminal',CASE WHEN r.terminal THEN true END,'readProject',r.read_project,'readAs',r.read_as,
     'screen',CASE WHEN r.screen THEN true END,'sharedAccount',CASE WHEN r.shared_account THEN true END,'delegateOf',r.delegate_of)));
 END IF;
 RETURN NULL;
END $$;

-- ---- 1. screens: a screen login is its own, as a person's session is ----

-- 029's, with a screen session told apart from the household view: its screens are its own, as a person's session's are.
CREATE OR REPLACE FUNCTION screen_login_is(p_principal uuid,p_login uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT p_login IS NOT DISTINCT FROM p_principal
   OR EXISTS(SELECT 1 FROM principals r WHERE r.id=p_principal AND r.role='app' AND r.person_id IS NULL AND NOT r.screen)
     AND (p_login IS NULL OR EXISTS(SELECT 1 FROM principals o WHERE o.id=p_login AND o.role='app' AND o.person_id IS NULL AND NOT o.screen))
$$;

-- ---- 3. the guest door's owner side ----

-- The calling login, when it may manage shares: the app's own login with no person (the household view), or a signed-in
-- adult's session (an app login bound to a current person, within its 30 days). A screen, an AI client and every other
-- kind of login may not.
CREATE OR REPLACE FUNCTION share_owner(p_principal uuid) RETURNS uuid LANGUAGE plpgsql STABLE AS $$
DECLARE who uuid;
BEGIN
 SELECT p.id INTO who FROM principals p WHERE p.id=p_principal AND p.role='app' AND p.enabled AND NOT p.terminal AND NOT p.screen
   AND (p.person_id IS NULL
     OR p.created_at>now()-interval '30 days' AND EXISTS(SELECT 1 FROM subjects s WHERE s.id=p.person_id AND s.status='current'));
 IF who IS NULL THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 RETURN who;
END $$;

-- Whether a login that may manage shares sees this one: the share's dashboard's subject is one it reads (with memory
-- scopes off, every one); a share whose dashboard was deleted, when it was made by the same person's login, or by a
-- login with no person and the caller reads Family.
CREATE FUNCTION share_visible(p_principal uuid,s dashboard_shares) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN s.dashboard_id IS NOT NULL
   THEN coalesce((SELECT reads_subject(p_principal,d.subject_id) FROM dashboards d WHERE d.id=s.dashboard_id),false)
   ELSE coalesce((SELECT b.person_id IS NOT DISTINCT FROM c.person_id OR b.person_id IS NULL AND reads_subject(p_principal,'household')
     FROM principals b,principals c WHERE b.id=s.shared_by AND c.id=p_principal),false) END
$$;

-- 122's, with a share the caller does not see answered as one that does not exist.
CREATE OR REPLACE FUNCTION share_for_owner(p_principal uuid,p_share uuid) RETURNS dashboard_shares LANGUAGE plpgsql AS $$
DECLARE s dashboard_shares;
BEGIN
 PERFORM share_owner(p_principal);
 SELECT * INTO s FROM dashboard_shares WHERE id=p_share FOR UPDATE;
 IF s.id IS NULL OR NOT share_visible(p_principal,s) THEN RAISE EXCEPTION 'That share does not exist' USING ERRCODE='P0002'; END IF;
 RETURN s;
END $$;

-- 122's, with a dashboard whose subject the caller does not read answered as one that does not exist.
CREATE OR REPLACE FUNCTION share_make(p_principal uuid,p_dashboard uuid,p_version integer,p_emails text[],p_from text,p_ends timestamptz) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE who uuid; approved dashboard_versions; made uuid:=gen_random_uuid(); f text:=btrim(coalesce(p_from,'')); subject text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 who:=share_owner(p_principal);
 SELECT d.subject_id INTO subject FROM dashboards d WHERE d.id=p_dashboard FOR UPDATE;
 IF NOT FOUND OR NOT reads_subject(who,subject) THEN RAISE EXCEPTION 'That dashboard does not exist' USING ERRCODE='P0002'; END IF;
 IF char_length(f) NOT BETWEEN 1 AND 60 OR f ~ '[[:cntrl:]]' THEN RAISE EXCEPTION 'From is 1 to 60 characters' USING ERRCODE='22023'; END IF;
 PERFORM share_check_end(p_ends);
 IF EXISTS(SELECT 1 FROM dashboard_shares s WHERE s.dashboard_id=p_dashboard AND NOT share_ended(s)) THEN
   RAISE EXCEPTION 'This dashboard is shared already: add people to its share in Settings > Sharing' USING ERRCODE='55000'; END IF;
 SELECT * INTO approved FROM dashboard_versions WHERE dashboard_id=p_dashboard AND version=p_version;
 IF approved.version IS NULL THEN RAISE EXCEPTION 'That version is not one of this dashboard''s' USING ERRCODE='22023'; END IF;
 INSERT INTO dashboard_shares(id,dashboard_id,title,from_name,approved_version,shared_by,ends_at)
   VALUES(made,p_dashboard,approved.title,f,approved.version,who,p_ends);
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal)
   VALUES(made,'made',jsonb_build_object('version',approved.version,'endsAt',p_ends,'from',f),who);
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal)
   SELECT made,'version_held',jsonb_build_object('version',v.version),who FROM dashboard_versions v
   WHERE v.dashboard_id=p_dashboard AND v.version>approved.version ORDER BY v.version;
 PERFORM share_people_add(made,p_emails,who);
 RETURN share_json(made);
END $$;

-- 122's, with only the shares the caller sees.
CREATE OR REPLACE FUNCTION share_list(p_principal uuid,p_dashboard uuid) RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
BEGIN
 PERFORM share_owner(p_principal);
 RETURN coalesce((SELECT jsonb_agg(share_json(s.id) ORDER BY share_ended(s),s.created_at DESC,s.id)
   FROM dashboard_shares s
   WHERE (p_dashboard IS NULL OR s.dashboard_id=p_dashboard) AND share_visible(p_principal,s)
     AND (NOT share_ended(s) OR least(coalesce(s.ended_at,s.ends_at),s.ends_at)>clock_timestamp()-interval '30 days')),'[]'::jsonb);
END $$;

CREATE OR REPLACE FUNCTION share_history(p_principal uuid,p_share uuid) RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
BEGIN
 PERFORM share_owner(p_principal);
 IF NOT EXISTS(SELECT 1 FROM dashboard_shares s WHERE s.id=p_share AND share_visible(p_principal,s)) THEN
   RAISE EXCEPTION 'That share does not exist' USING ERRCODE='P0002'; END IF;
 RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('at',h.at,'event',h.event,'detail',h.detail) ORDER BY h.id DESC)
   FROM (SELECT * FROM dashboard_share_history WHERE share_id=p_share ORDER BY id DESC LIMIT 200) h),'[]'::jsonb);
END $$;

CREATE OR REPLACE FUNCTION share_notes(p_principal uuid,p_since timestamptz) RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
BEGIN
 PERFORM share_owner(p_principal);
 RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('at',x.at,'share',x.share_id,'title',x.title,'email',x.email) ORDER BY x.at,x.id)
   FROM (SELECT h.id,h.at,h.share_id,s.title,h.detail->>'email' AS email FROM dashboard_share_history h JOIN dashboard_shares s ON s.id=h.share_id
     WHERE h.event='first_opened' AND h.at>coalesce(p_since,clock_timestamp()-interval '1 day') AND share_visible(p_principal,s)
     ORDER BY h.at,h.id LIMIT 20) x),'[]'::jsonb);
END $$;

-- 125's, with a share the caller does not see answered as one that does not exist.
CREATE OR REPLACE FUNCTION share_history_page(p_principal uuid,p_share uuid,p_before bigint DEFAULT NULL,p_email text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE e text:=nullif(lower(btrim(coalesce(p_email,''))),''); page jsonb; last bigint; more boolean;
BEGIN
 PERFORM share_owner(p_principal);
 IF NOT EXISTS(SELECT 1 FROM dashboard_shares s WHERE s.id=p_share AND share_visible(p_principal,s)) THEN
   RAISE EXCEPTION 'That share does not exist' USING ERRCODE='P0002'; END IF;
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

-- 124's, with a dashboard whose subject the caller does not read answered as one that does not exist.
CREATE OR REPLACE FUNCTION share_snapshot(p_principal uuid,p_dashboard uuid,p_version integer,p_format text,p_width text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE who uuid; v dashboard_versions; s uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 who:=share_owner(p_principal);
 IF p_format IS NULL OR p_format NOT IN ('png','pdf') THEN RAISE EXCEPTION 'A snapshot is saved as a PNG or a PDF' USING ERRCODE='22023'; END IF;
 IF p_width IS NULL OR p_width NOT IN ('phone','desktop') THEN RAISE EXCEPTION 'A snapshot is of phone or desktop width' USING ERRCODE='22023'; END IF;
 IF NOT EXISTS(SELECT 1 FROM dashboards d WHERE d.id=p_dashboard AND reads_subject(who,d.subject_id)) THEN
   RAISE EXCEPTION 'That dashboard does not exist' USING ERRCODE='P0002'; END IF;
 SELECT * INTO v FROM dashboard_versions WHERE dashboard_id=p_dashboard AND version=p_version;
 IF v.version IS NULL THEN RAISE EXCEPTION 'That version is not one of this dashboard''s' USING ERRCODE='22023'; END IF;
 SELECT x.id INTO s FROM dashboard_shares x WHERE x.dashboard_id=p_dashboard AND NOT share_ended(x) ORDER BY x.created_at DESC, x.id LIMIT 1;
 IF s IS NULL THEN RETURN jsonb_build_object('recorded',false); END IF;
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal)
   VALUES(s,'snapshot_made',jsonb_build_object('title',v.title,'version',v.version,'format',p_format,'width',p_width),who);
 RETURN jsonb_build_object('recorded',true);
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'principal_kind_unchanged()'::regprocedure,
  'admin_audit_principals()'::regprocedure,
  'screen_login_is(uuid,uuid)'::regprocedure,
  'share_owner(uuid)'::regprocedure,
  'share_visible(uuid,dashboard_shares)'::regprocedure,
  'share_for_owner(uuid,uuid)'::regprocedure,
  'share_make(uuid,uuid,integer,text[],text,timestamptz)'::regprocedure,
  'share_list(uuid,uuid)'::regprocedure,
  'share_history(uuid,uuid)'::regprocedure,
  'share_notes(uuid,timestamptz)'::regprocedure,
  'share_history_page(uuid,uuid,bigint,text)'::regprocedure,
  'share_snapshot(uuid,uuid,integer,text,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

DO $$
DECLARE sessions integer;
BEGIN
 SELECT count(*) INTO sessions FROM principals WHERE role='app' AND person_id IS NOT NULL AND enabled;
 RAISE NOTICE 'family sign-in: % viewer session(s) enabled now, none changed; screen codes, the shared-account token and a signed-in adult''s shares wait for app.viewers and token create', sessions;
END $$;
