-- Household tickets are team records (docs/security.md, Household tickets are team records; docs/dev/memory.md section 5;
-- docs/dev/work-layer.md, Who may change a ticket). With per-person scopes on, an ordinary Family memory
-- remains under its author or a Family admin. For a Family work item, this migration permits the
-- following collaborative changes by a login that can read Family.
--
-- 1. memory_team_record(principal, memory, scoped): whether this login changes this memory as a team record. Only with
--    scopes on, only a Family (household, shared) memory that is a work item (a memory_work row), not held for review
--    and in no capsule slot (a charter, the standing rules for agents or any other slot keeps its own rules), and only
--    for an enabled AI client's or app login (harness, app) that reads Family: a person's own, one with no person, and
--    the app's. Scopes off changes nothing: every such login may change every memory then already.
-- 2. memory_for_team_change(principal, memory, expected, scoped, team): 033's memory_for_change for the team-record
--    writers. It locks the memory as memory_for_change does (its resources row, then the memory), then asks
--    memory_for_change as with scopes off when the memory is a team record and the change is one a team record allows
--    (team), so the caller's real read scope, the trash and the expected revision are still checked there. A change a
--    team record does not allow (an update that names its project, kind, importance or volatility), from a login that is
--    not its author or a Family admin, is refused in words that say what a team record allows.
-- 3. dispatch_work_for_team_change(principal, ticket, expected, scoped): 131's dispatch_work_for_change for update_work,
--    the same way. Claims, releases, reports and lane joins keep 131's (the author lock, or a dispatched worker's
--    confirmed action).
-- 4. Replaced in place, one line each, the rest of each body as it is now: update_memory (its words and tags: content,
--    tags and the hashtags its words carry), append_memory and update_memory_work (type, state, priority and assignee)
--    take memory_for_team_change or dispatch_work_for_team_change; link_memories (link from it) and infer_memory_links
--    (the links a save draws from it) accept a team record as their source too. Each refuses to run if its line is not
--    there exactly once.
--
-- What keeps its rules: Good to go and the approval (the Projects board's own check, 106's work_board_choice); the
-- status rule for a ticket in a lane or approved (update_memory_work's evidence check, unchanged); claims and model pins;
-- the app's status menu and Delete (112's work_owner_state_refusal: they also end dispatch work); a charter and the
-- standing rules (a slot is never a team record, and 132's and 145's guards on memory_events are untouched); hold for
-- review (a held ticket is never a team record); its status, validity, slot, scope, project, the trash, unlink, undo
-- and every other writer (memory_for_change and memory_may_change are unchanged); a Private ticket (its owner's only); a
-- Family memory that is no work item (its author's lock). The author column never changes: history (memory_events)
-- records the login, channel and client of each change, and undo is undo_memory's as before (its author or a Family
-- admin puts any change back; a person, the changes they made).
--
-- It follows migration 145 and changes no row: nothing is backfilled, no ticket moves, so dispatch need not be paused.

DO $$ BEGIN
 IF to_regprocedure('standing_rules()') IS NULL OR to_regprocedure('memory_in_agent_rules(uuid)') IS NULL
   OR to_regprocedure('dispatch_work_for_change(uuid,uuid,integer,boolean)') IS NULL THEN
   RAISE EXCEPTION 'Migration 146 follows 145 (standing rules): upgrade to it first'; END IF;
 IF to_regprocedure('memory_team_record(uuid,memories,boolean)') IS NOT NULL
   OR to_regprocedure('memory_for_team_change(uuid,uuid,integer,boolean,boolean)') IS NOT NULL
   OR to_regprocedure('dispatch_work_for_team_change(uuid,uuid,integer,boolean)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 146 has run already, or in part: tell the maintainers'; END IF;
END $$;

-- 1. Whether a login changes a memory as a team record.
CREATE FUNCTION memory_team_record(p_principal uuid,m memories,p_scoped boolean) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce(p_scoped AND m.subject_id='household' AND m.scope='shared' AND m.hold IS NULL AND m.capsule IS NULL
   AND EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id)
   AND principal_has_role(p_principal,ARRAY['harness','app']) AND reads_subject(p_principal,'household'),false)
$$;

-- 2. The memory a team-record writer changes, locked for it.
CREATE FUNCTION memory_for_team_change(p_principal uuid,p_memory uuid,p_expected integer,p_scoped boolean,p_team boolean)
RETURNS memories LANGUAGE plpgsql AS $$
DECLARE m memories;
BEGIN
 PERFORM 1 FROM resources r WHERE r.id=p_memory AND r.provider='memory' AND r.relationship_snapshot IS NULL FOR UPDATE;
 SELECT * INTO m FROM memories WHERE id=p_memory FOR UPDATE;
 IF memory_team_record(p_principal,m,p_scoped) THEN
   IF p_team THEN RETURN memory_for_change(p_principal,p_memory,p_expected,false); END IF;
   IF NOT memory_may_change(p_principal,m.subject_id,m.author_id,p_scoped) THEN
     -- An unknown memory, or one in the trash, answers as memory_for_change answers it, first.
     PERFORM memory_for_change(p_principal,p_memory,NULL,false);
     RAISE EXCEPTION 'On a Family ticket anyone who reads Family may change its words and tags, append to it, change its work fields and link from it; its project, kind, importance and volatility only its author or a Family admin'
       USING ERRCODE='42501';
   END IF;
 END IF;
 RETURN memory_for_change(p_principal,p_memory,p_expected,p_scoped);
END $$;

-- 3. update_work's: a dispatched worker's confirmed action as 131 decides it, else a team record as above.
CREATE FUNCTION dispatch_work_for_team_change(p uuid,t uuid,revision integer,scoped boolean) RETURNS memories LANGUAGE plpgsql AS $$
DECLARE m memories;
BEGIN
 PERFORM 1 FROM resources r WHERE r.id=t AND r.provider='memory' AND r.relationship_snapshot IS NULL FOR UPDATE;
 SELECT * INTO m FROM memories WHERE id=t FOR UPDATE;
 RETURN dispatch_work_for_change(p,t,revision,scoped AND NOT memory_team_record(p,m,scoped));
END $$;

-- 4. The four writers and the links a save draws, one line each.
DO $$ DECLARE fn regprocedure; def text; anchor text; replacement text;
BEGIN
 FOR fn,anchor,replacement IN VALUES
   ('update_memory(uuid,uuid,jsonb,integer,text,text,text)'::regprocedure,
    'm:=memory_for_change(p_principal,p_memory,p_expected,scoped);',
    'm:=memory_for_team_change(p_principal,p_memory,p_expected,scoped,
   NOT EXISTS(SELECT 1 FROM jsonb_object_keys(p_change) k WHERE k NOT IN (''content'',''tags'',''hashtags'')));'),
   ('append_memory(uuid,uuid,text,integer,text,text,text)'::regprocedure,
    'm:=memory_for_change(p_principal,p_memory,p_expected,scoped);',
    'm:=memory_for_team_change(p_principal,p_memory,p_expected,scoped,true);'),
   ('update_memory_work(uuid,uuid,jsonb,integer,text,text)'::regprocedure,
    'm:=dispatch_work_for_change(p_principal,p_memory,p_expected,scoped);',
    'm:=dispatch_work_for_team_change(p_principal,p_memory,p_expected,scoped);'),
   ('link_memories(uuid,uuid,uuid,text,double precision,text,text,boolean)'::regprocedure,
    'IF NOT memory_may_change(p_principal,s.subject_id,s.author_id,scoped) THEN',
    'IF NOT memory_may_change(p_principal,s.subject_id,s.author_id,scoped) AND NOT memory_team_record(p_principal,s,scoped) THEN'),
   ('infer_memory_links(uuid,uuid,integer,text,text,double precision,text,text)'::regprocedure,
    'OR NOT memory_may_change(p_principal,m.subject_id,m.author_id,scoped) THEN',
    'OR NOT (memory_may_change(p_principal,m.subject_id,m.author_id,scoped) OR memory_team_record(p_principal,m,scoped)) THEN')
 LOOP
   def:=pg_get_functiondef(fn);
   IF (length(def)-length(replace(def,anchor,'')))/length(anchor)<>1 THEN
     RAISE EXCEPTION 'Migration 146 found an unexpected %: tell the maintainers',fn; END IF;
   EXECUTE replace(def,anchor,replacement);
 END LOOP;
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION memory_team_record(uuid,memories,boolean) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_for_team_change(uuid,uuid,integer,boolean,boolean) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION dispatch_work_for_team_change(uuid,uuid,integer,boolean) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION memory_team_record(uuid,memories,boolean),memory_for_team_change(uuid,uuid,integer,boolean,boolean),
 dispatch_work_for_team_change(uuid,uuid,integer,boolean) FROM PUBLIC;

-- What it found, for a rehearsal: the Family work items that are team records now (with scopes on), and how many a person
-- wrote, which until now only their author or a Family admin changed.
DO $$ DECLARE items bigint; written bigint; BEGIN
 SELECT count(*),count(*) FILTER (WHERE m.author_id IS NOT NULL) INTO items,written FROM memories m JOIN memory_work w ON w.memory_id=m.id
 WHERE m.subject_id='household' AND m.scope='shared' AND m.hold IS NULL AND m.capsule IS NULL;
 RAISE NOTICE 'team records: % Family work item(s), % of them written by a person, may be changed by any login that reads Family once per-person scopes are on (words, tags, work fields, append, links); no row changed',
   items,written;
END $$;
