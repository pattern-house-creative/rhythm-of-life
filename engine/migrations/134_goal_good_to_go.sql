-- Good to go on a goal (docs/dev/dispatch.md, Goals; docs/dev/work-layer.md, Approvals). Provisional number: it follows 133.
-- A goal is a milestone (106's work_milestone) whose words hold a Done-lines section of two to five lines: no new kind of
-- record. One Good to go on a goal covers its pieces: the ones listed (the goal depends_on them) and the ones its lead
-- writes inside it, each naming the done-line it serves. Each piece gets an approval of its own, of a new source `goal`
-- that names the goal, and is then claimed, laned, reported, verified and shipped like any ticket. A piece tagged
-- owner-decision (an ask-me piece) stays out of the goal's approval and waits for the owner. A goal filing that names no
-- done-line is not started: it waits under Filed by agents, held to today's filing rules. When the goal's own approval is
-- withdrawn (an Undo, a withdrawal, dispatch end, a person's status change) or the goal is finished, the approvals of its
-- pieces not yet started are withdrawn too; started ones finish. A ticket in no goal is approved and worked as before.
--
-- 1. work_approvals takes the source `goal` and the column goal (the goal a piece's approval came from, set exactly when the
--    source is goal), and a withdrawal of the way `goal` (its goal stopped). Each check is rebuilt from the names it takes
--    now with the new one added, as 117 did, so no other migration's names are lost.
-- 2. work_agent_filings takes goal (the goal a lead filed it under) and serves (the done-line it names, its words as the
--    goal held them then; null when it named none, or none that the goal has).
-- 3. work_done_lines(words): the list items under a Done-lines heading. work_goal(type, tags, words): a milestone with two to
--    five of them. work_goal_item(id): the same, read from the memory.
-- 4. charter_hard_rules_of(words): the Hard rules section of a charter, word for word; charter_hard_rules(project): that of
--    the one canonical charter its capsule serves (shared, not held, not trashed, current), or null. Read by the engine for
--    the lead's brief and wakes, and for claim_work's and verify_grant's answers to a worker.
-- 5. work_goal_cover(goal): each listed piece open in Backlog or Ready, shared, unheld, unassigned, unclaimed, in the goal's
--    project, no milestone, not tagged owner-decision, with no approval in force, is approved (source goal; one in Backlog
--    moved to Ready as the engine, remembered so a withdrawal puts it back). work_goal_stop(goal, by): each piece approval of
--    the goal not started (Backlog or Ready, unclaimed, in no lane) is withdrawn (how goal) and, unchanged since, put back
--    in Backlog. Both run from triggers: work_goal_approval on work_approvals (a goal's approval coming into force covers,
--    its last one withdrawn stops) and work_goal_finished on memory_work (a goal Done or Cancelled stops). Neither is a
--    definer: both tables are written only by checked definer functions, so they run as those do.
-- 6. work_board_choice, dispatch_ineligible and dispatch_claim_guard, patched in place (their bodies as they are, one clause
--    at a time changed, each anchor checked to occur once): the board takes Good to go on a goal and does not ask its pieces
--    to be approved first (the goal covers them); a goal with an approval in force may be handed to a lead although it
--    waits on its own open pieces (once handed, 121's dispatch_mark_waiting marks it, and dispatch_follow tells its lead
--    when the last piece is finished); and its lead may claim it then, to send its closing report (a milestone stops at
--    Review for the owner). A milestone with no done-lines is refused as before. A goal is never auto-approved:
--    dispatch_ineligible keeps it blocked and a milestone until an approval is in force.
-- 7. work_agent_file gains goal and line (the done-line's number, 1 to 5): dropped and made again with both, defaulting to
--    null, so every earlier caller's arguments mean what they did. Under a goal it is the goal's own lead that files; a
--    piece naming one of the goal's done-lines is linked to it (the goal depends_on the piece), counts toward no limit, and
--    is approved at once (source goal) unless tagged owner-decision or held; one naming none is filed as today, held to the
--    limit and never approved on its own.
-- 8. work_agent_filed_waiting: a piece naming a done-line never counts toward its project's limit of 3.
--
-- It follows migration 133 (a reader suggests) and changes no existing row: every approval and filing keeps its values,
-- with goal and serves null. Nothing needs dispatch paused: no notice is written and no ticket moves when it runs.

DO $$ BEGIN
 IF to_regprocedure('suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text)') IS NULL
   OR regexp_count(pg_get_functiondef('suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text)'::regprocedure),'m:=memory_for_change\(')<>0 THEN
   RAISE EXCEPTION 'Migration 134 follows 133 (a reader suggests): upgrade to it first'; END IF;
 IF to_regprocedure('work_done_lines(text)') IS NOT NULL OR to_regprocedure('charter_hard_rules(uuid)') IS NOT NULL
   OR EXISTS(SELECT 1 FROM pg_attribute WHERE attrelid='work_approvals'::regclass AND attname='goal' AND NOT attisdropped)
   OR EXISTS(SELECT 1 FROM pg_attribute WHERE attrelid='work_agent_filings'::regclass AND attname='serves' AND NOT attisdropped) THEN
   RAISE EXCEPTION 'Migration 134 has run already, or in part: tell the maintainers'; END IF;
 IF to_regprocedure('work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb)') IS NULL THEN
   RAISE EXCEPTION 'work_agent_file is not 117''s: tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The approvals' source and withdrawal checks: every name each takes now, in its order, and goal.
DO $$ DECLARE c text; col text; known text[]; names text[]; BEGIN
 FOR c,col,known IN VALUES ('work_approvals_source_check','source',ARRAY['board','standing','owner','filed']),
   ('work_approvals_withdrawn_how_check','withdrawn_how',ARRAY['board','undo','rule','owner']) LOOP
   names:=ARRAY(SELECT x.m[1] FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
     WHERE conrelid='work_approvals'::regclass AND conname=c)),'''([a-z_]+)''','g') WITH ORDINALITY x(m,o) ORDER BY x.o);
   IF 'goal'=ANY(names) OR NOT names @> known THEN
     RAISE EXCEPTION 'The approvals'' check % is not one this migration knows (%): tell the maintainers',c,array_to_string(names,','); END IF;
   EXECUTE format('ALTER TABLE work_approvals DROP CONSTRAINT %I, ADD CONSTRAINT %I CHECK(%I IN (%s))',c,c,col,
     (SELECT string_agg(quote_literal(n),',' ORDER BY o) FROM unnest(names||'goal'::text) WITH ORDINALITY u(n,o)));
 END LOOP;
END $$;

ALTER TABLE work_approvals ADD COLUMN goal uuid REFERENCES memories ON DELETE CASCADE,
 ADD CONSTRAINT work_approvals_goal CHECK((source='goal')=(goal IS NOT NULL) AND goal IS DISTINCT FROM ticket);
CREATE INDEX work_approvals_goal_pieces ON work_approvals(goal) WHERE goal IS NOT NULL;

-- 2. The goal a lead filed a ticket under, and the done-line it names.
ALTER TABLE work_agent_filings ADD COLUMN goal uuid REFERENCES memories ON DELETE SET NULL,
 ADD COLUMN serves text CHECK(serves IS NULL OR char_length(serves) BETWEEN 1 AND 1000),
 ADD CONSTRAINT work_agent_filings_serves CHECK(serves IS NULL OR goal IS NOT NULL);

-- 3. A goal's done-lines: the list items (-, *, + or a number) under a line that says only "Done-lines" (or "Done lines",
-- "Done-line"), as a heading (#), bold, a list item or with a colon. Blank lines between items are skipped; an indented line
-- after an item continues it; the first other line ends the list.
CREATE FUNCTION work_done_lines(p_words text) RETURNS text[] LANGUAGE plpgsql IMMUTABLE AS $$
DECLARE lines text[]; line text; inside boolean:=false; found text[]:='{}'; item text[];
BEGIN
 lines:=regexp_split_to_array(replace(coalesce(p_words,''),E'\r',''),E'\n');
 FOR i IN 1..coalesce(array_length(lines,1),0) LOOP
   line:=lines[i];
   IF NOT inside THEN
     inside:=line ~* '^\s*(#{1,6}\s*)?([-*+]\s+)?(\*\*|__)?\s*done[- ]lines?\s*:?\s*(\*\*|__)?\s*:?\s*$';
     CONTINUE;
   END IF;
   CONTINUE WHEN line ~ '^\s*$';
   item:=regexp_match(line,'^\s*(?:[-*+]|[0-9]{1,2}[.)])\s+(.*\S)\s*$');
   IF item IS NOT NULL THEN found:=found||item[1]; CONTINUE; END IF;
   IF cardinality(found)>0 AND line ~ '^\s+\S' THEN found[cardinality(found)]:=found[cardinality(found)]||' '||btrim(line); CONTINUE; END IF;
   EXIT;
 END LOOP;
 RETURN found;
END $$;

CREATE FUNCTION work_goal(p_kind text,p_tags text[],p_words text) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
 SELECT work_milestone(p_kind,p_tags,p_words) AND cardinality(work_done_lines(p_words)) BETWEEN 2 AND 5
$$;

CREATE FUNCTION work_goal_item(p_item uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce((SELECT work_goal(w.work_type,m.tags,m.content) FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=p_item),false)
$$;

-- 4. A charter's Hard rules, word for word: the lines after its Hard rules heading (# heading, bold, or "Hard rules:" with
-- the rest of that line as its first line), up to the next of the six section headings or any other # heading, with
-- the blank lines at either end left out. Null when it has none.
CREATE FUNCTION charter_hard_rules_of(p_words text) RETURNS text LANGUAGE plpgsql IMMUTABLE AS $$
DECLARE lines text[]; line text; inside boolean:=false; kept text[]:='{}'; h text[];
 names constant text:='(vision|goals?|non-goals?|hard rules?|tie-breakers?|ask me when)';
BEGIN
 lines:=regexp_split_to_array(replace(coalesce(p_words,''),E'\r',''),E'\n');
 FOR i IN 1..coalesce(array_length(lines,1),0) LOOP
   line:=lines[i];
   h:=coalesce(regexp_match(line,'^\s*#{1,6}\s*(?:\*\*|__)?\s*'||names||'\s*(?:\*\*|__)?\s*:?\s*(?:\*\*|__)?\s*()$','i'),
     regexp_match(line,'^\s*(?:[-*+]\s+)?(?:\*\*|__)\s*'||names||'\s*:?\s*(?:\*\*|__)\s*:?\s*(.*)$','i'),
     regexp_match(line,'^\s*(?:[-*+]\s+)?'||names||'\s*:\s*(.*)$','i'));
   IF h IS NOT NULL THEN
     EXIT WHEN inside;
     IF lower(h[1]) IN ('hard rules','hard rule') THEN
       inside:=true;
       IF btrim(h[2])<>'' THEN kept:=kept||rtrim(h[2]); END IF;
     END IF;
     CONTINUE;
   END IF;
   CONTINUE WHEN NOT inside;
   EXIT WHEN line ~ '^\s*#{1,6}\s';
   kept:=kept||rtrim(line);
 END LOOP;
 RETURN nullif(btrim(array_to_string(kept,E'\n'),E'\n'),'');
END $$;

-- The Hard rules of a project's charter as its capsule serves it: the one canonical, shared, current memory in its charter
-- slot that is not held for review and not in the trash (none, or two, and the capsule serves none).
CREATE FUNCTION charter_hard_rules(p_project uuid) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN count(*)=1 THEN charter_hard_rules_of(min(m.content)) END
 FROM memories m JOIN memory_projects p ON p.id=m.project_id AND p.subject_id=m.subject_id
 JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.relationship_snapshot IS NULL AND r.external_id=m.id::text
 WHERE m.project_id=p_project AND m.capsule='project' AND m.capsule_slot='charter' AND m.status='canonical' AND m.scope='shared'
   AND m.hold IS NULL AND (m.valid_until IS NULL OR m.valid_until>now()) AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
$$;

-- 5. The goal's listed pieces approved with it, each of its own (source goal).
CREATE FUNCTION work_goal_cover(p_goal uuid) RETURNS integer LANGUAGE plpgsql AS $$
DECLARE g memories; a work_approvals; r record; n integer:=0; rev integer;
BEGIN
 SELECT * INTO g FROM memories WHERE id=p_goal;
 IF NOT work_goal_item(p_goal) THEN RETURN 0; END IF;
 SELECT * INTO a FROM work_approvals WHERE ticket=p_goal AND withdrawn_at IS NULL AND project_id=g.project_id;
 IF a.id IS NULL OR a.source='goal' THEN RETURN 0; END IF;
 FOR r IN SELECT m.id,m.revision,w.state FROM memory_work_depends(p_goal) d JOIN memories m ON m.id=d.id JOIN memory_work w ON w.memory_id=m.id
   WHERE w.state IN ('backlog','ready') AND m.project_id=g.project_id AND m.subject_id=g.subject_id AND m.scope='shared' AND m.hold IS NULL
     AND NOT coalesce('owner-decision'=ANY(m.tags),false) AND NOT work_milestone(w.work_type,m.tags,m.content)
     AND w.assignee_person IS NULL AND w.assignee_label IS NULL
     AND NOT EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=m.id AND c.expires_at>now())
     AND NOT EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=m.id AND x.withdrawn_at IS NULL)
   ORDER BY m.id
 LOOP
   PERFORM 1 FROM memories WHERE id=r.id FOR UPDATE;
   rev:=r.revision;
   IF r.state='backlog' THEN rev:=work_move(NULL,r.id,'ready','goal',NULL,NULL,'system','dispatch'); END IF;
   INSERT INTO work_approvals(ticket,project_id,grant_id,source,goal,item_revision,restore,given_by,given_at)
   VALUES(r.id,g.project_id,gen_random_uuid(),'goal',p_goal,rev,
     CASE WHEN r.state='backlog' THEN jsonb_build_object('state','backlog','assignee',NULL,'revision',rev) END,a.given_by,clock_timestamp());
   n:=n+1;
 END LOOP;
 RETURN n;
END $$;

-- The goal stopped: each of its pieces' approvals not started is withdrawn, and a piece unchanged since its approval moved
-- it from Backlog goes back there. Its lead hears of each it was told of (106's dispatch_approval_withdrawn).
CREATE FUNCTION work_goal_stop(p_goal uuid,p_by uuid) RETURNS integer LANGUAGE plpgsql AS $$
DECLARE r record; n integer:=0;
BEGIN
 FOR r IN SELECT a.id,a.ticket,a.restore,m.revision FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket JOIN memories m ON m.id=a.ticket
   WHERE a.goal=p_goal AND a.source='goal' AND a.withdrawn_at IS NULL AND w.state IN ('backlog','ready')
     AND NOT EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=a.ticket AND c.expires_at>now())
     AND (work_lane_of(a.ticket)).id IS NULL
   ORDER BY a.ticket FOR UPDATE OF a
 LOOP
   UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=p_by,withdrawn_how='goal' WHERE id=r.id;
   IF r.restore IS NOT NULL AND r.restore->>'state'='backlog' AND r.revision=(r.restore->>'revision')::int THEN
     PERFORM work_move(NULL,r.ticket,'backlog','goal_stopped',NULL,NULL,'system','dispatch');
   END IF;
   n:=n+1;
 END LOOP;
 RETURN n;
END $$;

CREATE FUNCTION work_goal_approval() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='UPDATE' AND OLD.withdrawn_at IS NOT DISTINCT FROM NEW.withdrawn_at THEN RETURN NULL; END IF;
 IF NEW.withdrawn_at IS NULL THEN PERFORM work_goal_cover(NEW.ticket);
 ELSIF NOT EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=NEW.ticket AND x.withdrawn_at IS NULL) THEN
   PERFORM work_goal_stop(NEW.ticket,NEW.withdrawn_by);
 END IF;
 RETURN NULL;
END $$;
CREATE TRIGGER work_goal_approval AFTER INSERT OR UPDATE OF withdrawn_at ON work_approvals FOR EACH ROW
 WHEN (NEW.source<>'goal') EXECUTE FUNCTION work_goal_approval();

CREATE FUNCTION work_goal_finished() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 PERFORM work_goal_stop(NEW.memory_id,NULL);
 RETURN NULL;
END $$;
CREATE TRIGGER work_goal_finished AFTER UPDATE OF state ON memory_work FOR EACH ROW
 WHEN (NEW.state IN ('done','cancelled') AND OLD.state NOT IN ('done','cancelled')) EXECUTE FUNCTION work_goal_finished();

-- 6. Three bodies patched in place, each anchor checked to occur once.
DO $$ DECLARE fn regprocedure; def text; anchor text; patch text; BEGIN
 FOR fn,anchor,patch IN VALUES
   ('dispatch_ineligible(uuid)'::regprocedure,
    $a$   WHEN EXISTS(SELECT 1 FROM memory_work_waiting(m.id)) THEN 'blocked'$a$,
    $a$   WHEN EXISTS(SELECT 1 FROM memory_work_waiting(m.id)) AND NOT (work_goal(w.work_type,m.tags,m.content) AND work_current_grant(m.id) IS NOT NULL) THEN 'blocked'$a$),
   ('dispatch_ineligible(uuid)'::regprocedure,
    $a$   WHEN work_milestone(w.work_type,m.tags,m.content) THEN 'milestone'$a$,
    $a$   WHEN work_milestone(w.work_type,m.tags,m.content) AND NOT (work_goal(w.work_type,m.tags,m.content) AND work_current_grant(m.id) IS NOT NULL) THEN 'milestone'$a$),
   ('dispatch_claim_guard()'::regprocedure,
    $a$IF EXISTS(SELECT 1 FROM memory_work_waiting(NEW.memory_id)) OR work_milestone(w.work_type,m.tags,m.content) THEN$a$,
    $a$IF EXISTS(SELECT 1 FROM memory_work_waiting(NEW.memory_id)) OR work_milestone(w.work_type,m.tags,m.content) AND NOT work_goal(w.work_type,m.tags,m.content) THEN$a$),
   ('work_board_choice()'::regprocedure,
    $a$NOT memory_work_listed(item) OR work_milestone(w.work_type,m.tags,m.content) THEN$a$,
    $a$NOT memory_work_listed(item) OR work_milestone(w.work_type,m.tags,m.content) AND NOT work_goal(w.work_type,m.tags,m.content) THEN$a$),
   ('work_board_choice()'::regprocedure,
    $a$CROSS JOIN LATERAL memory_work_waiting(substr(t,2)::uuid) dep WHERE left(t,1)='+'$a$,
    $a$CROSS JOIN LATERAL memory_work_waiting(substr(t,2)::uuid) dep WHERE left(t,1)='+' AND NOT work_goal_item(substr(t,2)::uuid)$a$)
 LOOP
   def:=pg_get_functiondef(fn);
   IF (length(def)-length(replace(def,anchor,'')))/length(anchor)<>1 THEN
     RAISE EXCEPTION 'Migration 134 found % no longer as it knows it: tell the maintainers',fn; END IF;
   EXECUTE replace(def,anchor,patch);
 END LOOP;
END $$;

-- 7. A filing under a goal.
DROP FUNCTION work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb);
CREATE FUNCTION work_agent_file(p_principal uuid,p_ticket uuid,p_decision uuid,p_connection uuid,p_by text,p_lead uuid,p_thread text,p_differs jsonb,
 p_goal uuid DEFAULT NULL,p_line integer DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; w memory_work; f work_agent_filings; a work_approvals; open_ones uuid[]; v_auto boolean; v_grant uuid; rev integer;
 g memories; gw memory_work; ga work_approvals; lines text[]; v_serves text; v_piece boolean:=false; v_approve boolean:=false;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Filing for an agent is not available to this login' USING ERRCODE='42501'; END IF;
 IF p_decision IS NULL OR p_by IS NULL OR p_by NOT IN ('orchestrator','lead') OR (p_by='lead')<>(p_lead IS NOT NULL)
    OR coalesce(length(p_thread),0) NOT BETWEEN 1 AND 400 OR p_differs IS NULL OR jsonb_typeof(p_differs)<>'array' THEN
   RAISE EXCEPTION 'A filing names its decision, who filed it (the orchestrator, or a lead and which) and its thread' USING ERRCODE='22023'; END IF;
 -- A retry of the same decision: the same filing, answered again.
 SELECT * INTO f FROM work_agent_filings WHERE decision=p_decision;
 IF f.ticket IS NOT NULL THEN
   IF f.ticket<>p_ticket THEN RAISE EXCEPTION 'This decision filed another ticket' USING ERRCODE='22023'; END IF;
   SELECT * INTO a FROM work_approvals x WHERE x.ticket=f.ticket AND x.source IN ('filed','goal') ORDER BY x.given_at DESC LIMIT 1;
   SELECT * INTO w FROM memory_work WHERE memory_id=f.ticket;
   RETURN jsonb_build_object('ticket',f.ticket,'revision',(SELECT revision FROM memories WHERE id=f.ticket),'state',w.state,
     'approved',f.approved,'grant',a.grant_id,'source',a.source,'filedBy',f.filed_by,'goal',f.goal,'doneLine',f.serves IS NOT NULL,'replayed',true);
 END IF;
 SELECT * INTO m FROM memories WHERE id=p_ticket FOR UPDATE;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 IF w.memory_id IS NULL OR m.project_id IS NULL OR w.state<>'backlog'
    OR EXISTS(SELECT 1 FROM work_agent_filings x WHERE x.ticket=p_ticket) OR EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=p_ticket) THEN
   RAISE EXCEPTION 'Only a new ticket in Backlog is filed for an agent' USING ERRCODE='22023'; END IF;
 -- Only the ticket the engine saved for this decision: tagged agent-filed, source dispatch, under its idempotency key.
 IF NOT coalesce('agent-filed'=ANY(m.tags),false) OR m.source<>'dispatch' OR NOT EXISTS(SELECT 1 FROM memory_requests r
     WHERE r.memory_id=m.id AND r.idempotency_key='dispatch-file:'||replace(p_decision::text,'-','')) THEN
   RAISE EXCEPTION 'Only the ticket saved for this filing is filed for an agent' USING ERRCODE='22023'; END IF;
 -- Under a goal: only the lead its Good to go is handed to, while that approval is in force and the goal is Ready or Active.
 IF p_goal IS NOT NULL THEN
   SELECT * INTO g FROM memories WHERE id=p_goal FOR UPDATE;
   SELECT * INTO gw FROM memory_work WHERE memory_id=p_goal;
   IF gw.memory_id IS NULL OR g.project_id IS DISTINCT FROM m.project_id OR g.subject_id<>m.subject_id OR g.hold IS NOT NULL
      OR NOT work_goal(gw.work_type,g.tags,g.content) THEN
     RAISE EXCEPTION 'That is no goal of this project (a milestone with two to five done-lines): nothing was filed' USING ERRCODE='22023'; END IF;
   SELECT * INTO ga FROM work_approvals WHERE ticket=p_goal AND withdrawn_at IS NULL AND project_id=g.project_id;
   IF ga.id IS NULL OR gw.state NOT IN ('ready','active') THEN
     RAISE EXCEPTION 'That goal has no Good to go in force now (it was stopped, or it is in Review or finished): nothing was filed' USING ERRCODE='22023'; END IF;
   IF p_by<>'lead' OR ga.lead IS DISTINCT FROM p_lead THEN
     RAISE EXCEPTION 'Only the lead that goal is handed to writes its pieces: nothing was filed' USING ERRCODE='22023'; END IF;
   lines:=work_done_lines(g.content);
   IF p_line BETWEEN 1 AND cardinality(lines) THEN v_serves:=left(lines[p_line],1000); END IF;
   v_piece:=v_serves IS NOT NULL;
 END IF;
 -- One filing of a project at a time, so two never pass the limit together.
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-agent-filed:'||m.project_id::text,0));
 IF w.work_type<>'bug' AND NOT v_piece THEN
   open_ones:=ARRAY(SELECT x.ticket FROM work_agent_filed_waiting(m.project_id) x);
   IF cardinality(open_ones)>=3 THEN
     RAISE EXCEPTION 'This project has % agent-filed tickets waiting for a person''s review: nothing was filed',cardinality(open_ones)
       USING ERRCODE='22023',HINT=array_to_string(open_ones,',');
   END IF;
 END IF;
 -- A bug approved on its own where the project ships on its own: outside a goal only. A piece naming a done-line is
 -- approved by its goal's Good to go, unless it asks the owner (owner-decision) or its words are held.
 v_auto:=p_goal IS NULL AND w.work_type='bug' AND m.scope='shared' AND m.hold IS NULL AND NOT coalesce('owner-decision'=ANY(m.tags),false)
   AND coalesce(dispatch_rule(m.project_id,'ship')='true'::jsonb,false);
 v_approve:=v_piece AND m.scope='shared' AND m.hold IS NULL AND NOT coalesce('owner-decision'=ANY(m.tags),false);
 INSERT INTO work_agent_filings(ticket,project_id,connection_id,decision,filed_by,lead,thread,work_type,differs,approved,goal,serves)
 VALUES(m.id,m.project_id,p_connection,p_decision,p_by,p_lead,p_thread,w.work_type,p_differs,v_auto OR v_approve,p_goal,v_serves);
 rev:=m.revision;
 IF v_piece THEN
   -- The piece belongs to its goal: the goal depends on it, so the goal closes only once it is finished.
   PERFORM pg_advisory_xact_lock(hashtextextended('memory-depends:'||m.subject_id,0));
   INSERT INTO made_links(link_id,source_id,target_id,type,verification,evidence,lifecycle,made_by,source_revision,checked_at)
   VALUES(gen_random_uuid(),g.id,m.id,'depends_on','inferred','','active',p_principal,'memory:'||g.revision,now())
   ON CONFLICT(source_id,target_id,type) DO NOTHING;
 END IF;
 IF v_auto OR v_approve THEN
   rev:=work_move(NULL,m.id,'ready',CASE WHEN v_auto THEN 'filed' ELSE 'goal' END,NULL,NULL,'system','dispatch');
   v_grant:=gen_random_uuid();
   INSERT INTO work_approvals(ticket,project_id,grant_id,source,goal,item_revision,restore,given_by,given_at)
   VALUES(m.id,m.project_id,v_grant,CASE WHEN v_auto THEN 'filed' ELSE 'goal' END,CASE WHEN v_approve THEN p_goal END,rev,
     jsonb_build_object('state','backlog','assignee',NULL,'revision',rev),CASE WHEN v_approve THEN ga.given_by END,clock_timestamp());
 END IF;
 RETURN jsonb_build_object('ticket',m.id,'revision',rev,'state',CASE WHEN v_auto OR v_approve THEN 'ready' ELSE w.state END,'approved',v_auto OR v_approve,
   'grant',v_grant,'source',CASE WHEN v_auto THEN 'filed' WHEN v_approve THEN 'goal' END,'filedBy',p_by,'goal',p_goal,'doneLine',v_piece,'replayed',false);
END $$;

-- 8. A piece naming a done-line never counts toward its project's limit.
CREATE OR REPLACE FUNCTION work_agent_filed_waiting(p_project uuid) RETURNS TABLE(ticket uuid,filed_at timestamptz) LANGUAGE sql STABLE AS $$
 SELECT f.ticket,f.filed_at FROM work_agent_filings f
 JOIN memories m ON m.id=f.ticket AND m.project_id=p_project
 JOIN memory_work w ON w.memory_id=f.ticket
 JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.relationship_snapshot IS NULL AND r.status='current'
 WHERE (f.work_type<>'bug' OR w.work_type<>'bug') AND w.state NOT IN ('done','cancelled') AND m.status<>'deprecated'
   AND f.serves IS NULL AND NOT work_agent_filed_reviewed(f.ticket)
 ORDER BY f.filed_at,f.ticket
$$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_done_lines(text)'::regprocedure,'work_goal(text,text[],text)'::regprocedure,'work_goal_item(uuid)'::regprocedure,
  'charter_hard_rules_of(text)'::regprocedure,'charter_hard_rules(uuid)'::regprocedure,'work_goal_cover(uuid)'::regprocedure,
  'work_goal_stop(uuid,uuid)'::regprocedure,'work_goal_approval()'::regprocedure,'work_goal_finished()'::regprocedure,
  'work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb,uuid,integer)'::regprocedure,'work_agent_filed_waiting(uuid)'::regprocedure,
  'dispatch_ineligible(uuid)'::regprocedure,'dispatch_claim_guard()'::regprocedure,'work_board_choice()'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the open milestones that are goals now (two to five done-lines) and
-- those that are not, how many goals have an approval in force already (each becomes a candidate for a lead: expect 0, as
-- no milestone could be approved before), the approvals in force by source, and the projects whose charter has a Hard
-- rules section.
DO $$ DECLARE goals bigint; plain bigint; approved bigint; sources text; ruled bigint; BEGIN
 SELECT count(*) FILTER (WHERE work_goal(w.work_type,m.tags,m.content)),count(*) FILTER (WHERE NOT work_goal(w.work_type,m.tags,m.content)),
   count(*) FILTER (WHERE work_goal(w.work_type,m.tags,m.content) AND work_current_grant(m.id) IS NOT NULL)
   INTO goals,plain,approved
 FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE work_milestone(w.work_type,m.tags,m.content) AND w.state NOT IN ('done','cancelled');
 SELECT coalesce(string_agg(x.source||' '||x.n,', ' ORDER BY x.source),'none') INTO sources
 FROM (SELECT source,count(*) AS n FROM work_approvals WHERE withdrawn_at IS NULL GROUP BY source) x;
 SELECT count(*) INTO ruled FROM memory_projects p WHERE charter_hard_rules(p.id) IS NOT NULL;
 RAISE NOTICE 'goals: % open milestone(s) are goals (two to five done-lines), % are not, % goal(s) approved already; approvals in force: %; % project(s) have a charter with hard rules',
   goals,plain,approved,sources,ruled;
END $$;
