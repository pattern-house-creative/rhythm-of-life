-- Dashboard sharing (docs/dev/sharing.md; docs/security.md, The guest door): one dashboard at a time, read-only, with
-- named people outside the household, through the share container behind Cloudflare Access. All of it is additive and
-- inert until sharing.enabled is on: the app has no app_sharing to make a share with, and POST /share is no route.
--
-- 1. Token kinds share-door and guest. share-door: the one token the share container holds, which the engine's door
--    takes only on POST /share. guest: an invited person's own engine login, tied to one share, holding no token (its
--    hash is of random bytes nobody keeps): it records their opens. The admin audit records a share-door token like the
--    other token kinds; a guest is no token and is recorded in the share's own history.
-- 2. dashboard_shares, dashboard_share_people and dashboard_share_history (add-only), changed only through the functions
--    below (checked_tables): the engine's login reads them and writes none.
-- 3. The owner's functions, for the app's own login alone (role app, the household view): share_make (of exactly the
--    version the person saw), share_add, share_remove, share_end, share_change_end, share_confirm, share_keep,
--    share_list, share_history, share_notes. No AI client, reader, plugin, hook or capture token can list, make or change
--    a share. Each that writes checks its caller first.
-- 4. The door's functions, for a share-door login alone: share_door_list and share_door_open. A guest never names a
--    dashboard, star or feed: the share names them. An unknown share and an email it does not name answer alike.
-- 5. Guests read the approved version alone. Every newer version is held from them until a person confirms it, whatever
--    it changes (its page, title, controls, feeds or stars: share_version_changes says which); a trigger records each held
--    version in the share's history. Deleting a dashboard ends its shares (a trigger), and their history stays.
-- 6. share_guest_emails: the emails on live shares, for the engine's Cloudflare allow-list sync.
--
-- It needs 108 (the token kinds as 108 left them). Nothing running changes meaning: no row is changed but the role check
-- and the audit trigger's list.

DO $$
DECLARE roles text[];
BEGIN
 SELECT array_agg(DISTINCT x[1] ORDER BY x[1]) INTO roles FROM pg_constraint c CROSS JOIN LATERAL regexp_matches(pg_get_constraintdef(c.oid),'''([^'']+)''','g') x
  WHERE c.conrelid='principals'::regclass AND c.conname='principals_role_check';
 IF roles IS DISTINCT FROM ARRAY['app','capture','harness','ingest','legacy','reader','system','work-hook'] THEN
   RAISE EXCEPTION 'Migration 122 expects the token roles migration 108 made: tell the maintainers';
 END IF;
 IF to_regclass('dashboard_shares') IS NOT NULL OR EXISTS(SELECT 1 FROM pg_proc WHERE pronamespace=current_schema()::regnamespace
   AND proname IN ('share_make','share_door_open','share_version_changes')) THEN
   RAISE EXCEPTION 'Migration 122 has run in part: tell the maintainers';
 END IF;
END $$;

SET CONSTRAINTS ALL IMMEDIATE;

-- ---- 1. the share-door and guest logins ----

ALTER TABLE principals DROP CONSTRAINT principals_role_check,
 ADD CONSTRAINT principals_role_check CHECK(role IN ('legacy','system','harness','app','ingest','capture','reader','work-hook','share-door','guest'));

-- 108's body, with share-door among the token kinds the admin audit records.
CREATE OR REPLACE FUNCTION admin_audit_principals() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE r principals:=CASE WHEN TG_OP='DELETE' THEN OLD ELSE NEW END; event text;
BEGIN
 IF NOT (r.role IN ('harness','ingest','legacy','capture','reader','work-hook','share-door') OR r.role='app' AND r.person_id IS NOT NULL) THEN RETURN NULL; END IF;
 event:=CASE WHEN TG_OP='INSERT' THEN 'token_made' WHEN TG_OP='DELETE' THEN 'token_deleted'
   WHEN NEW.enabled IS DISTINCT FROM OLD.enabled THEN CASE WHEN NEW.enabled THEN 'token_enabled' ELSE 'token_disabled' END END;
 IF event IS NOT NULL THEN
   PERFORM admin_event_row(event,r.person_id,r.id,jsonb_strip_nulls(jsonb_build_object('name',r.name,'role',r.role,'plugin',r.plugin,
     'terminal',CASE WHEN r.terminal THEN true END,'readProject',r.read_project,'readAs',r.read_as)));
 END IF;
 RETURN NULL;
END $$;

-- ---- 2. shares, their people and their history ----

-- One share: one dashboard, the version a person approved, who it says shared it and when it ends. A share is never
-- deleted: ended or past its end, it stays with its history (the app greys it for 30 days, then lists it no more).
CREATE TABLE dashboard_shares(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 dashboard_id uuid REFERENCES dashboards ON DELETE SET NULL,
 title text NOT NULL CHECK(char_length(title) BETWEEN 1 AND 120),
 from_name text NOT NULL CHECK(char_length(from_name) BETWEEN 1 AND 60),
 approved_version integer NOT NULL CHECK(approved_version BETWEEN 1 AND 10000),
 -- The newest version a person chose not to confirm: the share no longer reads Waiting for it, only for a newer one.
 -- Guests read approved_version alone, whatever is newer.
 kept_version integer CHECK(kept_version BETWEEN 1 AND 10000),
 shared_by uuid NOT NULL REFERENCES principals,
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 ends_at timestamptz NOT NULL,
 ended_at timestamptz,
 ended_why text CHECK(ended_why IN ('ended','deleted','restored')),
 CHECK((ended_at IS NULL)=(ended_why IS NULL))
);
CREATE INDEX dashboard_shares_open ON dashboard_shares(dashboard_id) WHERE ended_at IS NULL;

-- Each person a share names, by the email Cloudflare's code proves, with their own guest login. Removed, they stay as
-- the share's record; added again, they are a new row and a new login.
CREATE TABLE dashboard_share_people(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 share_id uuid NOT NULL REFERENCES dashboard_shares,
 email text NOT NULL CHECK(char_length(email) BETWEEN 3 AND 254 AND email=lower(email)),
 guest uuid NOT NULL UNIQUE REFERENCES principals,
 added_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 removed_at timestamptz,
 first_opened_at timestamptz,
 last_opened_at timestamptz
);
CREATE UNIQUE INDEX dashboard_share_people_live ON dashboard_share_people(share_id,email) WHERE removed_at IS NULL;
CREATE INDEX dashboard_share_people_email ON dashboard_share_people(email) WHERE removed_at IS NULL;

-- What happened to a share, add-only: made, a person added or removed, a first open, an open (at most hourly a person),
-- its end changed, a version held, confirmed or kept, ended. Shown under each share in Settings > Sharing; AI clients
-- read none of it.
CREATE TABLE dashboard_share_history(
 id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
 share_id uuid NOT NULL REFERENCES dashboard_shares,
 at timestamptz NOT NULL DEFAULT clock_timestamp(),
 event text NOT NULL CHECK(event IN ('made','person_added','person_removed','first_opened','opened','end_changed',
   'version_held','version_confirmed','version_kept','ended')),
 detail jsonb NOT NULL DEFAULT '{}'::jsonb CHECK(jsonb_typeof(detail)='object'),
 person uuid REFERENCES dashboard_share_people,
 by_principal uuid REFERENCES principals
);
CREATE INDEX dashboard_share_history_share ON dashboard_share_history(share_id,id);
REVOKE ALL ON dashboard_shares,dashboard_share_people,dashboard_share_history FROM PUBLIC;

CREATE FUNCTION dashboard_share_history_kept() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 RAISE EXCEPTION 'A share''s history is add-only' USING ERRCODE='42501';
END $$;
CREATE TRIGGER dashboard_share_history_add_only BEFORE UPDATE OR DELETE ON dashboard_share_history
 FOR EACH ROW EXECUTE FUNCTION dashboard_share_history_kept();
CREATE TRIGGER dashboard_share_history_no_truncate BEFORE TRUNCATE ON dashboard_share_history
 FOR EACH STATEMENT EXECUTE FUNCTION dashboard_share_history_kept();

-- Direct table writes cannot make up a share, a person on it or its history: only the functions below change them.
DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['dashboard_shares','dashboard_share_people','dashboard_share_history']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- ---- 3. versions: what a newer one changes ----

-- What version p_to changes from version p_from, for the person who confirms it: {page, title, controls (true when it
-- differs), feeds: [{name, kind, star, title}] (each feed whose reading, everything but its name, no feed of p_from has),
-- stars: [{graphId, title}] (each star p_from doesn't name)}. Null when either version is gone. Nothing here decides what
-- guests read: they read the approved version alone, and every newer one waits for a person.
CREATE FUNCTION share_version_changes(p_dashboard uuid,p_from integer,p_to integer) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT jsonb_build_object(
  'page',a.html IS DISTINCT FROM t.html,
  'title',a.title IS DISTINCT FROM t.title,
  'controls',(SELECT c.manifest FROM dashboard_controls c WHERE c.dashboard=a.dashboard_id AND c.version=a.version)
     IS DISTINCT FROM (SELECT c.manifest FROM dashboard_controls c WHERE c.dashboard=t.dashboard_id AND c.version=t.version),
  'feeds',coalesce((SELECT jsonb_agg(jsonb_build_object('name',f->>'name','kind',f->>'kind','star',f->>'star',
       'title',(SELECT x->>'title' FROM jsonb_array_elements(t.stars) x WHERE x->>'graphId'=f->>'star' LIMIT 1)) ORDER BY o)
     FROM jsonb_array_elements(t.feeds) WITH ORDINALITY y(f,o)
     WHERE NOT EXISTS(SELECT 1 FROM jsonb_array_elements(a.feeds) g WHERE (g-'name')=(f-'name'))),'[]'::jsonb),
  'stars',coalesce((SELECT jsonb_agg(jsonb_build_object('graphId',x->>'graphId','title',x->>'title') ORDER BY o)
     FROM jsonb_array_elements(t.stars) WITH ORDINALITY z(x,o)
     WHERE NOT EXISTS(SELECT 1 FROM jsonb_array_elements(a.stars) w WHERE w->>'graphId'=x->>'graphId')),'[]'::jsonb))
 FROM dashboard_versions a JOIN dashboard_versions t ON t.dashboard_id=a.dashboard_id AND t.version=p_to
 WHERE a.dashboard_id=p_dashboard AND a.version=p_from
$$;

-- The version guests read: the approved one, while it exists. Null when the dashboard is gone.
CREATE FUNCTION share_served_version(s dashboard_shares) RETURNS integer LANGUAGE sql STABLE AS $$
 SELECT v.version FROM dashboard_versions v WHERE v.dashboard_id=s.dashboard_id AND v.version=s.approved_version
$$;

-- Ended by a person, its dashboard deleted, or past its end.
CREATE FUNCTION share_ended(s dashboard_shares) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT s.ended_at IS NOT NULL OR s.dashboard_id IS NULL OR s.ends_at<=clock_timestamp()
$$;

-- A share as the app shows it (docs/dev/sharing.md, Share), without its link, which the engine adds from the settings.
CREATE FUNCTION share_json(p_share uuid) RETURNS jsonb LANGUAGE plpgsql STABLE AS $$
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
     FROM dashboard_share_people p WHERE p.share_id=s.id),'[]'::jsonb));
END $$;

-- ---- 4. the owner's functions: the app's own login alone ----

-- The calling login, when it may manage shares: the app's own login with no person (the household view). A viewer
-- session (an app login bound to a person, refused by this version anyway) and every other kind of login may not.
CREATE FUNCTION share_owner(p_principal uuid) RETURNS uuid LANGUAGE plpgsql STABLE AS $$
DECLARE who uuid;
BEGIN
 SELECT p.id INTO who FROM principals p WHERE p.id=p_principal AND p.role='app' AND p.person_id IS NULL AND p.enabled AND NOT p.terminal;
 IF who IS NULL THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 RETURN who;
END $$;

-- An address as a share keeps it: trimmed, lower case, one @, a dot in its domain, no space or control character.
CREATE FUNCTION share_email(p_email text) RETURNS text LANGUAGE plpgsql IMMUTABLE AS $$
DECLARE e text:=lower(btrim(coalesce(p_email,'')));
BEGIN
 IF char_length(e) NOT BETWEEN 3 AND 254 OR e !~ '^[a-z0-9.!#$%&''*+/=?^_`{|}~-]{1,64}@[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$' THEN
   RAISE EXCEPTION '% is not an email address',left(btrim(coalesce(p_email,'')),80) USING ERRCODE='22023';
 END IF;
 RETURN e;
END $$;

-- The people of a share, one guest login each; the addresses already on it are left as they are. How many were added.
CREATE FUNCTION share_people_add(p_share uuid,p_emails text[],p_by uuid) RETURNS integer LANGUAGE plpgsql AS $$
DECLARE e text; added integer:=0; person uuid; login uuid;
BEGIN
 IF p_emails IS NULL OR cardinality(p_emails) NOT BETWEEN 1 AND 20 THEN
   RAISE EXCEPTION 'Name 1 to 20 email addresses' USING ERRCODE='22023'; END IF;
 FOR e IN SELECT DISTINCT share_email(x) FROM unnest(p_emails) x LOOP
   CONTINUE WHEN EXISTS(SELECT 1 FROM dashboard_share_people WHERE share_id=p_share AND email=e AND removed_at IS NULL);
   login:=gen_random_uuid(); person:=gen_random_uuid();
   INSERT INTO principals(id,name,token_hash,role)
     VALUES(login,'guest:'||person::text,encode(sha256(convert_to(gen_random_uuid()::text||gen_random_uuid()::text||clock_timestamp()::text,'UTF8')),'hex'),'guest');
   INSERT INTO dashboard_share_people(id,share_id,email,guest) VALUES(person,p_share,e,login);
   INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal) VALUES(p_share,'person_added',jsonb_build_object('email',e),person,p_by);
   added:=added+1;
 END LOOP;
 IF (SELECT count(*) FROM dashboard_share_people WHERE share_id=p_share AND removed_at IS NULL)>20 THEN
   RAISE EXCEPTION 'A share names at most 20 people' USING ERRCODE='55000'; END IF;
 RETURN added;
END $$;

-- The share, locked, when the caller may change it; refused when it is unknown.
CREATE FUNCTION share_for_owner(p_principal uuid,p_share uuid) RETURNS dashboard_shares LANGUAGE plpgsql AS $$
DECLARE s dashboard_shares;
BEGIN
 PERFORM share_owner(p_principal);
 SELECT * INTO s FROM dashboard_shares WHERE id=p_share FOR UPDATE;
 IF s.id IS NULL THEN RAISE EXCEPTION 'That share does not exist' USING ERRCODE='P0002'; END IF;
 RETURN s;
END $$;

-- An end a person sets: in the future, and at most a year from now (the engine holds it to sharing.maxDays first).
CREATE FUNCTION share_check_end(p_ends timestamptz) RETURNS void LANGUAGE plpgsql STABLE AS $$
BEGIN
 IF p_ends IS NULL OR p_ends<=clock_timestamp() OR p_ends>clock_timestamp()+interval '367 days' THEN
   RAISE EXCEPTION 'A share ends in the future, within a year' USING ERRCODE='22023'; END IF;
END $$;

-- A new share of exactly the version of the dashboard the person saw in the Share sheet (p_version), with the people
-- named: guests read that version, and every newer one, already saved or not, waits for a person's Confirm. A version
-- that is not one of this dashboard's is refused. A dashboard has one share at a time: one that is live (not ended, not
-- past its end) is refused, and people are added to it instead.
CREATE FUNCTION share_make(p_principal uuid,p_dashboard uuid,p_version integer,p_emails text[],p_from text,p_ends timestamptz) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE who uuid; approved dashboard_versions; made uuid:=gen_random_uuid(); f text:=btrim(coalesce(p_from,''));
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 who:=share_owner(p_principal);
 PERFORM 1 FROM dashboards WHERE id=p_dashboard FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'That dashboard does not exist' USING ERRCODE='P0002'; END IF;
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
 -- Each version already newer than the one shared is held from guests from the start.
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal)
   SELECT made,'version_held',jsonb_build_object('version',v.version),who FROM dashboard_versions v
   WHERE v.dashboard_id=p_dashboard AND v.version>approved.version ORDER BY v.version;
 PERFORM share_people_add(made,p_emails,who);
 RETURN share_json(made);
END $$;

CREATE FUNCTION share_add(p_principal uuid,p_share uuid,p_emails text[]) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE s dashboard_shares;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 s:=share_for_owner(p_principal,p_share);
 IF share_ended(s) THEN RAISE EXCEPTION 'This share has ended: share the dashboard again' USING ERRCODE='55000'; END IF;
 PERFORM share_people_add(s.id,p_emails,p_principal);
 RETURN share_json(s.id);
END $$;

-- A person taken off a share: their guest login is disabled, so their next read is refused.
CREATE FUNCTION share_remove(p_principal uuid,p_share uuid,p_person uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE s dashboard_shares; p dashboard_share_people;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 s:=share_for_owner(p_principal,p_share);
 UPDATE dashboard_share_people SET removed_at=clock_timestamp() WHERE id=p_person AND share_id=s.id AND removed_at IS NULL RETURNING * INTO p;
 IF p.id IS NULL THEN RAISE EXCEPTION 'That person is not on this share' USING ERRCODE='P0002'; END IF;
 UPDATE principals SET enabled=false WHERE id=p.guest;
 INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal) VALUES(s.id,'person_removed',jsonb_build_object('email',p.email),p.id,p_principal);
 RETURN share_json(s.id);
END $$;

-- A share ended at once: every guest login of it disabled, so the next read is refused whatever Cloudflare still allows.
CREATE FUNCTION share_end(p_principal uuid,p_share uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE s dashboard_shares;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 s:=share_for_owner(p_principal,p_share);
 IF s.ended_at IS NOT NULL THEN RETURN share_json(s.id); END IF;
 UPDATE dashboard_shares SET ended_at=clock_timestamp(),ended_why='ended' WHERE id=s.id;
 UPDATE principals SET enabled=false WHERE id IN (SELECT guest FROM dashboard_share_people WHERE share_id=s.id);
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal) VALUES(s.id,'ended',jsonb_build_object('why','ended'),p_principal);
 RETURN share_json(s.id);
END $$;

-- A new end for a share a person has not ended: an earlier one, or later, which also opens one past its end again.
CREATE FUNCTION share_change_end(p_principal uuid,p_share uuid,p_ends timestamptz) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE s dashboard_shares;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 s:=share_for_owner(p_principal,p_share);
 IF s.ended_at IS NOT NULL OR s.dashboard_id IS NULL THEN RAISE EXCEPTION 'This share has ended: share the dashboard again' USING ERRCODE='55000'; END IF;
 PERFORM share_check_end(p_ends);
 IF EXISTS(SELECT 1 FROM dashboard_shares o WHERE o.dashboard_id=s.dashboard_id AND o.id<>s.id AND NOT share_ended(o)) THEN
   RAISE EXCEPTION 'This dashboard has a newer share: change that one' USING ERRCODE='55000'; END IF;
 UPDATE dashboard_shares SET ends_at=p_ends WHERE id=s.id;
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal) VALUES(s.id,'end_changed',jsonb_build_object('endsAt',p_ends),p_principal);
 RETURN share_json(s.id);
END $$;

-- The waiting version (the dashboard's newest) confirmed: guests read it from now on.
CREATE FUNCTION share_confirm(p_principal uuid,p_share uuid,p_version integer) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE s dashboard_shares; newest dashboard_versions;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 s:=share_for_owner(p_principal,p_share);
 IF share_ended(s) THEN RAISE EXCEPTION 'This share has ended' USING ERRCODE='55000'; END IF;
 SELECT * INTO newest FROM dashboard_versions WHERE dashboard_id=s.dashboard_id ORDER BY version DESC LIMIT 1;
 IF newest.version IS DISTINCT FROM p_version OR p_version<=s.approved_version THEN
   RAISE EXCEPTION 'Only the dashboard''s newest version can be confirmed; reload Sharing' USING ERRCODE='55000'; END IF;
 UPDATE dashboard_shares SET approved_version=newest.version,kept_version=NULL,title=newest.title WHERE id=s.id;
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal) VALUES(s.id,'version_confirmed',jsonb_build_object('version',newest.version),p_principal);
 RETURN share_json(s.id);
END $$;

-- The waiting version kept from guests: they read the approved one, and the share waits only for a newer version.
CREATE FUNCTION share_keep(p_principal uuid,p_share uuid,p_version integer) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE s dashboard_shares; newest integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'Sharing is managed only from the app' USING ERRCODE='42501'; END IF;
 s:=share_for_owner(p_principal,p_share);
 IF share_ended(s) THEN RAISE EXCEPTION 'This share has ended' USING ERRCODE='55000'; END IF;
 SELECT max(version) INTO newest FROM dashboard_versions WHERE dashboard_id=s.dashboard_id;
 IF newest IS DISTINCT FROM p_version OR p_version<=s.approved_version THEN
   RAISE EXCEPTION 'Only the dashboard''s newest version can be kept back; reload Sharing' USING ERRCODE='55000'; END IF;
 UPDATE dashboard_shares SET kept_version=newest WHERE id=s.id;
 INSERT INTO dashboard_share_history(share_id,event,detail,by_principal) VALUES(s.id,'version_kept',jsonb_build_object('version',newest),p_principal);
 RETURN share_json(s.id);
END $$;

-- Shares as Settings > Sharing lists them: live and waiting first, then those ended in the last 30 days, newest first;
-- with p_dashboard, that dashboard's only.
CREATE FUNCTION share_list(p_principal uuid,p_dashboard uuid) RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
BEGIN
 PERFORM share_owner(p_principal);
 RETURN coalesce((SELECT jsonb_agg(share_json(s.id) ORDER BY share_ended(s),s.created_at DESC,s.id)
   FROM dashboard_shares s
   WHERE (p_dashboard IS NULL OR s.dashboard_id=p_dashboard)
     AND (NOT share_ended(s) OR least(coalesce(s.ended_at,s.ends_at),s.ends_at)>clock_timestamp()-interval '30 days')),'[]'::jsonb);
END $$;

CREATE FUNCTION share_history(p_principal uuid,p_share uuid) RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
BEGIN
 PERFORM share_owner(p_principal);
 IF NOT EXISTS(SELECT 1 FROM dashboard_shares WHERE id=p_share) THEN RAISE EXCEPTION 'That share does not exist' USING ERRCODE='P0002'; END IF;
 RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('at',h.at,'event',h.event,'detail',h.detail) ORDER BY h.id DESC)
   FROM (SELECT * FROM dashboard_share_history WHERE share_id=p_share ORDER BY id DESC LIMIT 200) h),'[]'::jsonb);
END $$;

-- First opens since p_since (the last day when null), oldest first, at most 20: what open screens note.
CREATE FUNCTION share_notes(p_principal uuid,p_since timestamptz) RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
BEGIN
 PERFORM share_owner(p_principal);
 RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('at',x.at,'share',x.share_id,'title',x.title,'email',x.email) ORDER BY x.at,x.id)
   FROM (SELECT h.id,h.at,h.share_id,s.title,h.detail->>'email' AS email FROM dashboard_share_history h JOIN dashboard_shares s ON s.id=h.share_id
     WHERE h.event='first_opened' AND h.at>coalesce(p_since,clock_timestamp()-interval '1 day') ORDER BY h.at,h.id LIMIT 20) x),'[]'::jsonb);
END $$;

-- ---- 5. the share door's functions: a share-door login alone ----

CREATE FUNCTION share_door(p_principal uuid) RETURNS void LANGUAGE plpgsql STABLE AS $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM principals p WHERE p.id=p_principal AND p.role='share-door' AND p.enabled AND NOT p.terminal
     AND (p.expires_at IS NULL OR p.expires_at>clock_timestamp())) THEN
   RAISE EXCEPTION 'Reading shares is not available to this login' USING ERRCODE='42501'; END IF;
END $$;

-- The live shares that name this email, for the share address's own page: titles, who shared and when each ends.
CREATE FUNCTION share_door_list(p_principal uuid,p_email text) RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE e text:=lower(btrim(coalesce(p_email,'')));
BEGIN
 PERFORM share_door(p_principal);
 RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('id',s.id,'title',coalesce(v.title,s.title),'from',s.from_name,'endsAt',s.ends_at)
     ORDER BY s.created_at DESC,s.id)
   FROM dashboard_shares s JOIN dashboard_share_people p ON p.share_id=s.id AND p.email=e AND p.removed_at IS NULL
   JOIN principals g ON g.id=p.guest AND g.enabled
   LEFT JOIN dashboard_versions v ON v.dashboard_id=s.dashboard_id AND v.version=share_served_version(s)
   WHERE NOT share_ended(s)),'[]'::jsonb);
END $$;

-- One share opened by a guest (op view) or read again (op feeds). Null for an unknown share, or one that does not name
-- this email now (never named, or removed): the same answer, whatever the reason. {state: ended, from} for a share that
-- names it and ended or is past its end. Otherwise {state: live, dashboard, version, reader, title, from, endsAt,
-- firstVisit, controls (view), guest}: what the engine reads for the guest, as the household view (reader, the app's
-- own login). A view records the person's open: the first one once, and an open in the history at most hourly.
CREATE FUNCTION share_door_open(p_principal uuid,p_share uuid,p_email text,p_op text) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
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
 SELECT id INTO reader FROM principals WHERE role='app' AND person_id IS NULL AND enabled AND NOT terminal ORDER BY created_at DESC LIMIT 1;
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

-- ---- 6. the allow-list sync ----

-- Every email a live share names now, for the engine's own job that keeps Cloudflare's Access policy matched to them.
CREATE FUNCTION share_guest_emails() RETURNS text[] LANGUAGE sql STABLE AS $$
 SELECT coalesce(array_agg(DISTINCT p.email ORDER BY p.email),'{}')
 FROM dashboard_shares s JOIN dashboard_share_people p ON p.share_id=s.id AND p.removed_at IS NULL
 WHERE NOT share_ended(s)
$$;

-- ---- triggers: a version held, a dashboard deleted ----

-- Every new version of a shared dashboard is held from its guests until a person confirms it: its share's history says so.
-- A trigger function, called by no one (no caller to check): it only adds history rows.
CREATE FUNCTION dashboard_share_version_saved() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 INSERT INTO dashboard_share_history(share_id,event,detail)
 SELECT s.id,'version_held',jsonb_build_object('version',NEW.version) FROM dashboard_shares s
 WHERE s.dashboard_id=NEW.dashboard_id AND NOT share_ended(s) AND NEW.version>s.approved_version;
 RETURN NULL;
END $$;
CREATE TRIGGER dashboard_share_version AFTER INSERT ON dashboard_versions FOR EACH ROW EXECUTE FUNCTION dashboard_share_version_saved();

-- Deleting a dashboard ends its shares, with their guest logins; the shares and their history stay. A trigger function,
-- called by no one: it ends only the deleted dashboard's shares.
CREATE FUNCTION dashboard_share_deleted() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 WITH ended AS (UPDATE dashboard_shares SET ended_at=clock_timestamp(),ended_why='deleted'
   WHERE dashboard_id=OLD.id AND ended_at IS NULL RETURNING id)
 INSERT INTO dashboard_share_history(share_id,event,detail) SELECT id,'ended',jsonb_build_object('why','dashboard deleted') FROM ended;
 UPDATE principals SET enabled=false WHERE enabled AND id IN (SELECT p.guest FROM dashboard_share_people p JOIN dashboard_shares s ON s.id=p.share_id
   WHERE s.dashboard_id=OLD.id);
 RETURN OLD;
END $$;
CREATE TRIGGER dashboard_share_end BEFORE DELETE ON dashboards FOR EACH ROW EXECUTE FUNCTION dashboard_share_deleted();

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'admin_audit_principals()'::regprocedure,
  'dashboard_share_history_kept()'::regprocedure,
  'share_version_changes(uuid,integer,integer)'::regprocedure,
  'share_served_version(dashboard_shares)'::regprocedure,
  'share_ended(dashboard_shares)'::regprocedure,
  'share_json(uuid)'::regprocedure,
  'share_owner(uuid)'::regprocedure,
  'share_email(text)'::regprocedure,
  'share_people_add(uuid,text[],uuid)'::regprocedure,
  'share_for_owner(uuid,uuid)'::regprocedure,
  'share_check_end(timestamptz)'::regprocedure,
  'share_make(uuid,uuid,integer,text[],text,timestamptz)'::regprocedure,
  'share_add(uuid,uuid,text[])'::regprocedure,
  'share_remove(uuid,uuid,uuid)'::regprocedure,
  'share_end(uuid,uuid)'::regprocedure,
  'share_change_end(uuid,uuid,timestamptz)'::regprocedure,
  'share_confirm(uuid,uuid,integer)'::regprocedure,
  'share_keep(uuid,uuid,integer)'::regprocedure,
  'share_list(uuid,uuid)'::regprocedure,
  'share_history(uuid,uuid)'::regprocedure,
  'share_notes(uuid,timestamptz)'::regprocedure,
  'share_door(uuid)'::regprocedure,
  'share_door_list(uuid,text)'::regprocedure,
  'share_door_open(uuid,uuid,text,text)'::regprocedure,
  'share_guest_emails()'::regprocedure,
  'dashboard_share_version_saved()'::regprocedure,
  'dashboard_share_deleted()'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;
