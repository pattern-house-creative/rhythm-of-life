-- From the ideas inbox (docs/dev/grill.md, An idea; docs/dev/dispatch.md, A bug the owner reports). Provisional number: it
-- follows 135. The grill starts from a jotted idea, its verdict is kept as a decision with a date, and Rhythm brings it
-- back on that date; and a bug the owner reports themselves needs no Good to go. The engine judges nothing: an AI client runs
-- the grill and says the verdict; Rhythm knows only that a grill ends in go, test first, park or drop, keeps what each one
-- hands over, and counts how the person's look-backs turned out.
--
-- 1. An idea: a memory that is no work item, in the ideas inbox (the project project-ideas, or tagged project-idea,
--    idea-stage, portfolio-idea or third-party-project, as the Projects starter's inbox reads it). work_idea(id) says so.
--    Grill it on an idea keeps its launch in 114's work_grills, whose ticket names any memory: the idea's id;
--    idea_grill_refusal says why one would be refused.
-- 2. grill_verdicts: each verdict the grill gave on an idea (go, test_first, park or drop) and what the person decided
--    (one of the same four; another than the grill's is an overrule), kept beside one decision of the ledger (060: its
--    review date is the look-back), with the reason, the "bring it back if" line (required when the person parks or drops
--    it), the test (a dated task, for test first), the project and its first goal (for go), and the newer verdict that
--    settled it. A checked table, written only by grill_verdict_keep, a definer that checks its caller. The idea itself is
--    never changed or deleted: a parked or dropped idea stays in the inbox as it was.
-- 3. grill_verdict_refusal: why a verdict would be refused before anything is written (the engine asks it first, then
--    writes the decision and the task, then keeps the verdict).
-- 4. A bug a person reports: a work item created as a bug, in Backlog or Ready, in a project a T3 dispatches, through the
--    app's login or a login marked as speaking for its person (132), by a Family admin when per-person scopes are on, is
--    approved by that report: work_approvals takes the source `reported` (its check rebuilt from the names it takes now,
--    as 134 did), written by work_owner_report, a trigger on the work_set event that made it. One tagged owner-decision,
--    held for review, private, or filed any other way (an AI client's unmarked login, an agent's filing) is left as today.
--
-- It follows migration 135 (the fresh checker) and changes no existing row: nothing is approved for a bug filed before it,
-- and no notice is written and no ticket moves when it runs.

DO $$ BEGIN
 IF to_regclass('work_goal_looks') IS NULL OR to_regprocedure('work_goal_look_clear(uuid)') IS NULL THEN
   RAISE EXCEPTION 'Migration 136 follows 135 (the fresh checker): upgrade to it first'; END IF;
 IF to_regclass('grill_verdicts') IS NOT NULL OR to_regprocedure('work_idea(uuid)') IS NOT NULL
   OR pg_get_constraintdef((SELECT oid FROM pg_constraint WHERE conrelid='work_approvals'::regclass AND conname='work_approvals_source_check')) ~ '''reported''' THEN
   RAISE EXCEPTION 'Migration 136 has run already, or in part: tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. An idea.
CREATE FUNCTION work_idea_of(p_slug text,p_tags text[]) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
 SELECT coalesce(p_slug='project-ideas',false) OR coalesce(p_tags && ARRAY['project-idea','idea-stage','portfolio-idea','third-party-project'],false)
$$;

CREATE FUNCTION work_idea(p_memory uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce((SELECT work_idea_of(p.slug,m.tags) FROM memories m LEFT JOIN memory_projects p ON p.id=m.project_id
   WHERE m.id=p_memory AND NOT EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id)),false)
$$;

-- 2. The verdicts.
CREATE TABLE grill_verdicts(
 -- The ledger's decision that keeps it: its review date is the look-back, its outcome the person's answer.
 decision uuid PRIMARY KEY REFERENCES memories ON DELETE CASCADE,
 idea uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 verdict text NOT NULL CHECK(verdict IN ('go','test_first','park','drop')),
 decided text NOT NULL CHECK(decided IN ('go','test_first','park','drop')),
 reason text NOT NULL CHECK(char_length(btrim(reason)) BETWEEN 1 AND 600 AND reason !~ '[[:cntrl:]]'),
 bring_back_if text CHECK(bring_back_if IS NULL OR char_length(btrim(bring_back_if)) BETWEEN 1 AND 300 AND bring_back_if !~ '[[:cntrl:]]'),
 -- test first: the task on the person's list, dated; go: the project made and its first goal.
 test uuid REFERENCES memories ON DELETE SET NULL,
 project_id uuid REFERENCES memory_projects ON DELETE SET NULL,
 goal uuid REFERENCES memories ON DELETE SET NULL,
 -- A newer verdict on the same idea: this one's look-back is over.
 settled_by uuid REFERENCES grill_verdicts ON DELETE SET NULL,
 given_by uuid REFERENCES principals ON DELETE SET NULL,
 given_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 CHECK(decision<>idea AND settled_by IS DISTINCT FROM decision),
 CHECK(decided NOT IN ('park','drop') OR bring_back_if IS NOT NULL)
);
CREATE INDEX grill_verdicts_idea ON grill_verdicts(idea,given_at DESC);
CREATE INDEX grill_verdicts_open ON grill_verdicts(idea) WHERE settled_by IS NULL;
REVOKE ALL ON grill_verdicts FROM PUBLIC;

DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['grill_verdicts']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- 3. Why a verdict would be refused, before anything is written: null when it may be kept. The idea is one this login
-- reads; a go names a project this login reads, with a charter in its box or one suggested for it, and its first goal in
-- that project; a park or a drop says what would bring it back; and an idea that went ahead is grilled as its project.
CREATE FUNCTION grill_verdict_refusal(p_principal uuid,p_idea uuid,p_verdict text,p_decided text,p_bring_back text,p_project uuid,p_goal uuid)
RETURNS text LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE m memories; p memory_projects; g memories; went text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN RETURN 'Keeping a grill''s verdict is not available to this login'; END IF;
 IF p_verdict IS NULL OR p_verdict NOT IN ('go','test_first','park','drop') OR p_decided IS NULL OR p_decided NOT IN ('go','test_first','park','drop') THEN
   RETURN 'verdict and decided are each go, test_first, park or drop'; END IF;
 SELECT * INTO m FROM memories WHERE id=p_idea;
 IF m.id IS NULL OR NOT reads_subject(p_principal,m.subject_id) OR EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) THEN
   RETURN 'That idea isn''t here: name a memory in the ideas inbox by its id'; END IF;
 IF NOT work_idea(m.id) THEN
   RETURN 'That memory is not in the ideas inbox (the project project-ideas, or tagged project-idea): a verdict is kept for an idea'; END IF;
 SELECT p2.slug INTO went FROM grill_verdicts v JOIN memory_projects p2 ON p2.id=v.project_id
 WHERE v.idea=m.id AND v.decided='go' AND v.settled_by IS NULL ORDER BY v.given_at DESC LIMIT 1;
 IF went IS NOT NULL THEN
   RETURN 'This idea went ahead as the project '||went||': grill the project from its capsule instead'; END IF;
 IF p_decided IN ('park','drop') AND (p_bring_back IS NULL OR btrim(p_bring_back)='') THEN
   RETURN 'A parked or dropped idea keeps a "bring it back if" line: say what would bring it back'; END IF;
 IF p_decided='go' THEN
   SELECT * INTO p FROM memory_projects WHERE id=p_project;
   IF p.id IS NULL OR NOT reads_subject(p_principal,p.subject_id) THEN
     RETURN 'A go names the project it made: its slug, from list_projects'; END IF;
   IF NOT EXISTS(SELECT 1 FROM memories c WHERE c.project_id=p.id AND c.capsule='project' AND c.capsule_slot='charter'
       AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=c.id))
     AND NOT EXISTS(SELECT 1 FROM charter_suggestions s WHERE s.project_id=p.id) THEN
     RETURN 'A go saves the project''s charter first (or suggests it, through a login not marked): then keep the verdict'; END IF;
   SELECT * INTO g FROM memories WHERE id=p_goal;
   IF g.id IS NULL OR g.project_id IS DISTINCT FROM p.id OR NOT work_goal_item(g.id) THEN
     RETURN 'A go names its first goal: a milestone in that project with two to five done-lines'; END IF;
 ELSIF p_project IS NOT NULL OR p_goal IS NOT NULL THEN
   RETURN 'Only a go names a project and a goal'; END IF;
 RETURN NULL;
END $$;

-- Keep a verdict: the decision the engine just wrote for it (a ledger decision this login made, of no other verdict), the
-- test task for test first (a dated task this login made), and the rest as grill_verdict_refusal checks it. An earlier
-- verdict on the idea still open is settled by this one. The same decision again with the same verdict answers it again
-- (replayed), so a retry under the same idempotency key ends where the first try did.
CREATE FUNCTION grill_verdict_keep(p_principal uuid,p_decision uuid,p_idea uuid,p_verdict text,p_decided text,p_reason text,p_bring_back text,
  p_test uuid,p_project uuid,p_goal uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE why text; v grill_verdicts; settled uuid[];
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Keeping a grill''s verdict is not available to this login' USING ERRCODE='42501'; END IF;
 SELECT * INTO v FROM grill_verdicts WHERE decision=p_decision;
 IF v.decision IS NOT NULL THEN
   IF v.idea=p_idea AND v.verdict=p_verdict AND v.decided=p_decided AND v.given_by IS NOT DISTINCT FROM p_principal THEN
     RETURN jsonb_build_object('decision',v.decision,'idea',v.idea,'verdict',v.verdict,'decided',v.decided,'settled','[]'::jsonb,'replayed',true); END IF;
   RAISE EXCEPTION 'That decision keeps another verdict already' USING ERRCODE='22023';
 END IF;
 PERFORM 1 FROM memories WHERE id=p_idea FOR UPDATE;
 why:=grill_verdict_refusal(p_principal,p_idea,p_verdict,p_decided,p_bring_back,p_project,p_goal);
 IF why IS NOT NULL THEN RAISE EXCEPTION '%',why USING ERRCODE='22023'; END IF;
 IF p_reason IS NULL OR char_length(btrim(p_reason)) NOT BETWEEN 1 AND 600 OR p_reason ~ '[[:cntrl:]]' THEN
   RAISE EXCEPTION 'reason is one line of 1-600 characters' USING ERRCODE='22023'; END IF;
 IF p_bring_back IS NOT NULL AND (char_length(btrim(p_bring_back)) NOT BETWEEN 1 AND 300 OR p_bring_back ~ '[[:cntrl:]]') THEN
   RAISE EXCEPTION 'bring_back_if is one line of 1-300 characters' USING ERRCODE='22023'; END IF;
 IF NOT EXISTS(SELECT 1 FROM memory_decisions d JOIN memory_events e ON e.memory_id=d.memory_id AND e.event='created' AND e.principal_id=p_principal
     WHERE d.memory_id=p_decision) THEN
   RAISE EXCEPTION 'A verdict is kept beside a decision this login has just written' USING ERRCODE='22023'; END IF;
 IF (p_decided='test_first')<>(p_test IS NOT NULL) THEN
   RAISE EXCEPTION 'Test first, and only test first, hands over one dated task' USING ERRCODE='22023'; END IF;
 IF p_test IS NOT NULL AND NOT EXISTS(SELECT 1 FROM memories t JOIN memory_events e ON e.memory_id=t.id AND e.event='created' AND e.principal_id=p_principal
     WHERE t.id=p_test AND 'task'=ANY(t.tags) AND t.due_at IS NOT NULL) THEN
   RAISE EXCEPTION 'The test is a dated task this login has just written' USING ERRCODE='22023'; END IF;
 INSERT INTO grill_verdicts(decision,idea,verdict,decided,reason,bring_back_if,test,project_id,goal,given_by)
 VALUES(p_decision,p_idea,p_verdict,p_decided,btrim(p_reason),nullif(btrim(p_bring_back),''),p_test,
   CASE WHEN p_decided='go' THEN p_project END,CASE WHEN p_decided='go' THEN p_goal END,p_principal);
 WITH s AS (UPDATE grill_verdicts x SET settled_by=p_decision WHERE x.idea=p_idea AND x.settled_by IS NULL AND x.decision<>p_decision RETURNING x.decision)
 SELECT coalesce(array_agg(decision ORDER BY decision),'{}') INTO settled FROM s;
 RETURN jsonb_build_object('decision',p_decision,'idea',p_idea,'verdict',p_verdict,'decided',p_decided,'settled',to_jsonb(settled),'replayed',false);
END $$;

-- An idea's verdicts as Projects reads them: the newest first, each with its ledger state now (outcome, how often unknown
-- asked again, the review date) and whether its look-back is due: its date has come, no outcome but unknown is recorded,
-- nothing newer settled it, and the ledger still asks (a decision whose window is open, not held or in the trash).
CREATE FUNCTION grill_verdicts_of(p_ideas uuid[]) RETURNS TABLE(idea uuid,decision uuid,revision integer,verdict text,decided text,reason text,
  bring_back_if text,test uuid,test_due timestamptz,project text,goal uuid,settled boolean,outcome text,review_at timestamptz,due boolean,given_at timestamptz)
LANGUAGE sql STABLE AS $$
 SELECT v.idea,v.decision,m.revision,v.verdict,v.decided,v.reason,v.bring_back_if,v.test,t.due_at,p.slug,v.goal,v.settled_by IS NOT NULL,
   s.outcome,s.review_at,
   v.settled_by IS NULL AND s.review_at IS NOT NULL AND s.review_at<=now() AND (s.outcome IS NULL OR s.outcome='unknown')
     AND memory_decision_listed(m.id,'all'),
   v.given_at
 FROM grill_verdicts v JOIN memories m ON m.id=v.decision CROSS JOIN LATERAL memory_decision_at(m.id,m.revision) s
 LEFT JOIN memories t ON t.id=v.test LEFT JOIN memory_projects p ON p.id=v.project_id
 WHERE v.idea=ANY(p_ideas) ORDER BY v.idea,v.given_at DESC
$$;

-- Why Grill it on an idea would be refused now, or null: it is an idea of the inbox, not in the trash, not held for review,
-- and did not go ahead (an idea that went ahead is grilled as its project). AgentTeam reads it for the idea's card and again
-- once the idea's row is locked (work_grill_hold), before the launch is recorded.
CREATE FUNCTION idea_grill_refusal(p_idea uuid) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE
   WHEN m.id IS NULL OR EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) THEN 'That idea isn''t here.'
   WHEN NOT work_idea(m.id) THEN 'That memory is not in the ideas inbox (the project project-ideas, or tagged project-idea).'
   WHEN m.hold IS NOT NULL THEN 'This idea is held for review: approve it in Memories first.'
   WHEN went.slug IS NOT NULL THEN 'This idea went ahead as the project '||went.slug||': grill that project instead.'
 END
 FROM (SELECT p_idea AS id) one LEFT JOIN memories m ON m.id=one.id
 LEFT JOIN LATERAL (SELECT p.slug FROM grill_verdicts v JOIN memory_projects p ON p.id=v.project_id
   WHERE v.idea=m.id AND v.decided='go' AND v.settled_by IS NULL ORDER BY v.given_at DESC LIMIT 1) went ON true
$$;

-- 4. A bug a person reports. The source check: every name it takes now, in its order, and reported.
DO $$ DECLARE names text[]; BEGIN
 names:=ARRAY(SELECT x.m[1] FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='work_approvals'::regclass AND conname='work_approvals_source_check')),'''([a-z_]+)''','g') WITH ORDINALITY x(m,o) ORDER BY x.o);
 IF NOT names @> ARRAY['board','standing','owner','filed','goal'] THEN
   RAISE EXCEPTION 'The approvals'' source check is not one this migration knows (%): tell the maintainers',array_to_string(names,','); END IF;
 EXECUTE format('ALTER TABLE work_approvals DROP CONSTRAINT work_approvals_source_check, ADD CONSTRAINT work_approvals_source_check CHECK(source IN (%s))',
   (SELECT string_agg(quote_literal(n),',' ORDER BY o) FROM unnest(names||'reported'::text) WITH ORDINALITY u(n,o)));
END $$;

-- Whether a write speaks for its person: the app's login, or an AI client's login marked as speaking for its person; with
-- per-person scopes on, only for a Family admin (as 132's dispatch_set_rules asks of a marked login).
CREATE FUNCTION work_reported_by(p_principal uuid,p_channel text,p_client text) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT (p_channel='app' AND principal_has_role(p_principal,ARRAY['app']) OR p_channel='mcp' AND principal_marked(p_principal,p_client))
   AND (NOT scopes_on() OR EXISTS(SELECT 1 FROM principals c JOIN memberships s ON s.person_id=c.person_id AND s.role='admin' WHERE c.id=p_principal))
$$;

-- The report is the approval: a work item made as a bug in one call (its work_set event at its first revision), in Backlog
-- or Ready, shared, not held, not tagged owner-decision, in a project a T3 dispatches, with no approval in force, through a
-- login that speaks for its person. One in Backlog moves to Ready as the engine, remembered so a withdrawal puts it back
-- (as 134's goal pieces). Dispatch then hands it to the project's lead as any approved ticket; whether its fix ships
-- without asking is the project's ship rule.
CREATE FUNCTION work_owner_report() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE m memories; w memory_work; rev integer;
BEGIN
 IF NEW.revision IS DISTINCT FROM 1 OR NEW.memory_id IS NULL THEN RETURN NULL; END IF;
 SELECT * INTO m FROM memories WHERE id=NEW.memory_id;
 SELECT * INTO w FROM memory_work WHERE memory_id=NEW.memory_id;
 IF w.memory_id IS NULL OR w.work_type<>'bug' OR w.state NOT IN ('backlog','ready') OR m.scope<>'shared' OR m.hold IS NOT NULL
   OR m.project_id IS NULL OR coalesce('owner-decision'=ANY(m.tags),false) OR coalesce('agent-filed'=ANY(m.tags),false) THEN RETURN NULL; END IF;
 IF NOT work_reported_by(NEW.principal_id,NEW.channel,NEW.client) OR dispatch_connection_of(m.project_id) IS NULL
   OR EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=m.id AND a.withdrawn_at IS NULL) THEN RETURN NULL; END IF;
 rev:=m.revision;
 IF w.state='backlog' THEN rev:=work_move(NULL,m.id,'ready','reported',NULL,NULL,'system','dispatch'); END IF;
 INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,restore,given_by,given_at)
 VALUES(m.id,m.project_id,gen_random_uuid(),'reported',rev,
   CASE WHEN w.state='backlog' THEN jsonb_build_object('state','backlog','assignee',NULL,'revision',rev) END,NEW.principal_id,clock_timestamp());
 RETURN NULL;
END $$;
CREATE TRIGGER work_owner_report AFTER INSERT ON memory_events FOR EACH ROW
 WHEN (NEW.event='work_set') EXECUTE FUNCTION work_owner_report();

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_idea_of(text,text[])'::regprocedure,'work_idea(uuid)'::regprocedure,
  'grill_verdict_refusal(uuid,uuid,text,text,text,uuid,uuid)'::regprocedure,
  'grill_verdict_keep(uuid,uuid,uuid,text,text,text,text,uuid,uuid,uuid)'::regprocedure,'grill_verdicts_of(uuid[])'::regprocedure,
  'idea_grill_refusal(uuid)'::regprocedure,
  'work_reported_by(uuid,text,text)'::regprocedure,'work_owner_report()'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the ideas in the inbox, the open bugs in projects a T3 dispatches
-- (none is approved by this migration), and the logins marked as speaking for their person.
DO $$ DECLARE ideas bigint; bugs bigint; marked bigint; BEGIN
 SELECT count(*) INTO ideas FROM memories m LEFT JOIN memory_projects p ON p.id=m.project_id
 WHERE work_idea_of(p.slug,m.tags) AND NOT EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id)
   AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id);
 SELECT count(*) INTO bugs FROM memories m JOIN memory_work w ON w.memory_id=m.id
 WHERE w.work_type='bug' AND w.state IN ('backlog','ready') AND m.project_id IS NOT NULL AND dispatch_connection_of(m.project_id) IS NOT NULL;
 SELECT count(*) INTO marked FROM principals WHERE marked_at IS NOT NULL;
 RAISE NOTICE 'ideas inbox: % idea(s), no verdict kept yet; % open bug(s) in dispatched projects, left as they are; % login(s) marked, whose bug reports approve themselves from now on',
   ideas,bugs,marked;
END $$;
