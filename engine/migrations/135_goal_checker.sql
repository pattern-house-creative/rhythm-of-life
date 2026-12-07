-- The fresh checker (docs/dev/dispatch.md, The checker). Provisional number: it follows 134.
-- A goal (134) gets two looks by a fresh agent that did none of its work: look 1 at the pieces its lead wrote, before any
-- of them starts, and look 2 at the finished goal, before it comes to the owner to close. Rhythm starts the checker itself
-- (the engine's Dispatcher, as Grill it starts a session), on the model a lead of the project gets, at approval-required, and
-- tells the orchestrator; it is never a worker a lead delegates. The checker reads and changes nothing, and sends what it
-- found once, through dispatch_handoff op check from its own thread. What the team can fix goes to the goal's lead as a
-- notice; what is the owner's (a hard rule broken or at risk, an Ask me when line skipped, a done-line only a person can
-- test, a lead that disputes a finding) is a card under Needs you (a check of source checker, Mark completed or Didn't
-- work). The engine judges nothing: it records the looks and their findings, keeps the gates, and carries the words.
--
-- 1. work_receipts takes the source `checker` (its check rebuilt from the names it takes now, with the new one added), and
--    dispatch_log the events look, check and dispute (decisions) and checker and looked (notices).
-- 2. work_goal_looks: each look of a goal (1 or 2), waiting (look 1 before its lead asks), due (asked, not started),
--    running (launched: its request, thread, target and mode), done (its findings recorded) or ended (stopped, or its
--    session ended without findings). One open at a time per goal. work_goal_findings: what a look found, each with its
--    kind (off_target, unmet, rule, ask_me, person), where it goes (lead or owner), the piece, done-line or hard rule it
--    names by number (never a rule's words), one screened line, its card when it is the owner's, and a lead's dispute.
--    Both are checked tables, written only by the definer functions below, which check their caller.
-- 3. work_goal_look_clear(goal): its first look has passed (done, and every card it raised marked completed), or it has no
--    look at all (a goal approved before 135, never held back). work_goal_passed(goal): its newest second look is done and
--    every finding of it has a card marked completed (a lead's finding only once the owner sided with its lead's dispute).
-- 4. A goal's Good to go opens its look 1 (work_goal_look_open, a trigger on work_approvals) when it has none; its last
--    approval withdrawn, or the goal Done or Cancelled, ends its open look (work_goal_look_stop).
-- 5. The gate, work_goal_look_guard, a trigger on memory_work_claims: a piece is handed to its goal's lead as before, but is
--    not claimed while its goal's first look is not in (or that look holds it), and a goal with looks is not claimed before
--    its second look has passed.
-- 6. work_goal_look_ask (the lead's op look), work_goal_look_launch and work_goal_look_follow (the pass's launch and its
--    outcome), work_goal_look_report (the checker's op check: findings, cards, notices) and work_goal_finding_dispute (the
--    lead's op dispute: a card for the owner). work_goal_look_settled tells the lead, once, when the owner's answers clear
--    look 1 or pass look 2 (a trigger on work_receipts).
--
-- It follows migration 134 (Good to go on a goal) and changes no existing row: no look is made for a goal approved
-- already, so such a goal goes on as before, and no notice is written and no ticket moves when it runs.

DO $$ BEGIN
 IF to_regprocedure('work_goal_cover(uuid)') IS NULL OR to_regprocedure('charter_hard_rules(uuid)') IS NULL
   OR to_regprocedure('work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb,uuid,integer)') IS NULL THEN
   RAISE EXCEPTION 'Migration 135 follows 134 (Good to go on a goal): upgrade to it first'; END IF;
 IF to_regclass('work_goal_looks') IS NOT NULL OR to_regclass('work_goal_findings') IS NOT NULL
   OR to_regprocedure('work_goal_look_clear(uuid)') IS NOT NULL
   OR pg_get_constraintdef((SELECT oid FROM pg_constraint WHERE conrelid='work_receipts'::regclass AND conname='work_receipts_source_check')) ~ '''checker'''
   OR pg_get_constraintdef((SELECT oid FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check')) ~ '''looked''' THEN
   RAISE EXCEPTION 'Migration 135 has run already, or in part: tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The receipts' source check: every name it takes now, in its order, and checker. The log's events: look, check and
-- dispute (decisions), checker and looked (notices), before the rule it has now, as 131 did.
DO $$ DECLARE names text[]; rule text; BEGIN
 names:=ARRAY(SELECT x.m[1] FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='work_receipts'::regclass AND conname='work_receipts_source_check')),'''([a-z_]+)''','g') WITH ORDINALITY x(m,o) ORDER BY x.o);
 IF NOT names @> ARRAY['agent','engine','carried','outside'] THEN
   RAISE EXCEPTION 'The receipts'' source check is not one this migration knows (%): tell the maintainers',array_to_string(names,','); END IF;
 EXECUTE format('ALTER TABLE work_receipts DROP CONSTRAINT work_receipts_source_check, ADD CONSTRAINT work_receipts_source_check CHECK(source IN (%s))',
   (SELECT string_agg(quote_literal(n),',' ORDER BY o) FROM unnest(names||'checker'::text) WITH ORDINALITY u(n,o)));
 SELECT pg_get_expr(conbin,conrelid) INTO STRICT rule FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check';
 IF rule !~ '''assign''' OR rule !~ '''arrival''' OR rule ~ '''check''' OR rule ~ '''look''' THEN
   RAISE EXCEPTION 'The dispatch log''s event check is not one this migration knows: tell the maintainers'; END IF;
 ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check;
 EXECUTE 'ALTER TABLE dispatch_log ADD CONSTRAINT dispatch_log_event_check CHECK (event IN (''look'',''check'',''dispute'',''checker'',''looked'') OR '||rule||')';
END $$;

-- 2. The looks and their findings.
CREATE TABLE work_goal_looks(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 goal uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 project_id uuid NOT NULL REFERENCES memory_projects ON DELETE CASCADE,
 look smallint NOT NULL CHECK(look IN (1,2)),
 state text NOT NULL CHECK(state IN ('waiting','due','running','done','ended')),
 -- The lead that asked for it, and when (null while look 1 waits for its lead).
 lead uuid REFERENCES dispatch_leads ON DELETE SET NULL,
 asked_at timestamptz,
 -- Its launch: the T3, the agent_actions id it was sent under, the thread T3 started, the pool target and the mode.
 connection_id uuid REFERENCES connector_connections ON DELETE SET NULL,
 request uuid,
 thread text CHECK(thread IS NULL OR char_length(thread) BETWEEN 1 AND 400 AND thread !~ '[[:cntrl:]]'),
 target jsonb CHECK(target IS NULL OR jsonb_typeof(target)='object' AND length(target::text)<=2000),
 runtime_mode text,
 -- Why it waits (due, not started) or why it ended, in Rhythm's words.
 reason text CHECK(reason IS NULL OR char_length(reason) BETWEEN 1 AND 300 AND reason !~ '[[:cntrl:]]'),
 -- The checker's op check that recorded its findings.
 decision uuid,
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 started_at timestamptz,
 reported_at timestamptz,
 ended_at timestamptz,
 CHECK(state<>'running' OR request IS NOT NULL),
 CHECK(state<>'waiting' OR asked_at IS NULL),
 CHECK(state IN ('waiting','ended') OR asked_at IS NOT NULL),
 CHECK(state<>'waiting' OR look=1),
 CHECK((state='done')=(reported_at IS NOT NULL)),
 CHECK((state='ended')=(ended_at IS NOT NULL))
);
CREATE UNIQUE INDEX work_goal_looks_open ON work_goal_looks(goal) WHERE state IN ('waiting','due','running');
CREATE UNIQUE INDEX work_goal_looks_request ON work_goal_looks(request) WHERE request IS NOT NULL;
CREATE INDEX work_goal_looks_goal ON work_goal_looks(goal,look,created_at DESC);
REVOKE ALL ON work_goal_looks FROM PUBLIC;

CREATE TABLE work_goal_findings(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 look uuid NOT NULL REFERENCES work_goal_looks ON DELETE CASCADE,
 goal uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 position smallint NOT NULL CHECK(position BETWEEN 1 AND 20),
 kind text NOT NULL CHECK(kind IN ('off_target','unmet','rule','ask_me','person')),
 route text NOT NULL CHECK(route IN ('lead','owner')),
 piece uuid REFERENCES memories ON DELETE SET NULL,
 done_line smallint CHECK(done_line BETWEEN 1 AND 5),
 rule smallint CHECK(rule BETWEEN 1 AND 99),
 why text NOT NULL CHECK(char_length(btrim(why)) BETWEEN 1 AND 300 AND why !~ '[[:cntrl:]]'),
 -- Its card under Needs you: the owner's finding's own, or the one a lead's dispute raised.
 card uuid REFERENCES work_receipts ON DELETE SET NULL,
 disputed_by uuid REFERENCES dispatch_leads ON DELETE SET NULL,
 dispute text CHECK(dispute IS NULL OR char_length(btrim(dispute)) BETWEEN 1 AND 300 AND dispute !~ '[[:cntrl:]]'),
 disputed_at timestamptz,
 UNIQUE(look,position),
 CHECK((route='owner')=(kind IN ('rule','ask_me','person'))),
 CHECK(kind<>'rule' OR rule IS NOT NULL),
 CHECK(kind NOT IN ('unmet','person') OR done_line IS NOT NULL),
 CHECK(kind<>'off_target' OR piece IS NOT NULL),
 CHECK((disputed_at IS NULL)=(dispute IS NULL) AND (disputed_at IS NULL OR route='lead'))
);
CREATE INDEX work_goal_findings_look ON work_goal_findings(look,position);
CREATE INDEX work_goal_findings_card ON work_goal_findings(card) WHERE card IS NOT NULL;
REVOKE ALL ON work_goal_findings FROM PUBLIC;

DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['work_goal_looks','work_goal_findings']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- 3. Reading: the newest look of a number, whether its first look has passed, whether its second has.
CREATE FUNCTION work_goal_look_now(p_goal uuid,p_look smallint) RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT l.id FROM work_goal_looks l WHERE l.goal=p_goal AND l.look=p_look ORDER BY l.created_at DESC,l.id DESC LIMIT 1
$$;

-- No look at all (a goal approved before 135, or a ticket that is no goal): passed. Else its newest look 1 is done, and every
-- owner's card of it is marked completed. A lead's finding at look 1 holds nothing back: its lead fixes it, and look 2 tests
-- the whole result.
CREATE FUNCTION work_goal_look_clear(p_goal uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT NOT EXISTS(SELECT 1 FROM work_goal_looks x WHERE x.goal=p_goal)
   OR coalesce((SELECT l.state='done' AND NOT EXISTS(SELECT 1 FROM work_goal_findings f LEFT JOIN work_receipts r ON r.id=f.card
       WHERE f.look=l.id AND f.route='owner' AND r.answer IS DISTINCT FROM 'A')
     FROM work_goal_looks l WHERE l.id=work_goal_look_now(p_goal,1::smallint)),false)
$$;

-- Its newest look 2 is done, and every finding of it has a card marked completed: the owner's own, and a lead's only once
-- its lead disputed it and the owner sided with the lead.
CREATE FUNCTION work_goal_passed(p_goal uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce((SELECT l.state='done' AND NOT EXISTS(SELECT 1 FROM work_goal_findings f LEFT JOIN work_receipts r ON r.id=f.card
     WHERE f.look=l.id AND r.answer IS DISTINCT FROM 'A')
   FROM work_goal_looks l WHERE l.id=work_goal_look_now(p_goal,2::smallint)),false)
$$;

-- A piece the newest first look of its goal found serving none of the done-lines, while that finding stands: unless its lead
-- disputed it and the owner sided with the lead (its card marked completed), it does not start, and it does not hold its goal
-- back from the second look.
CREATE FUNCTION work_goal_piece_held(p_item uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM work_goal_findings f JOIN work_goal_looks l ON l.id=f.look LEFT JOIN work_receipts r ON r.id=f.card
   WHERE f.piece=p_item AND f.kind='off_target' AND l.id=work_goal_look_now(l.goal,1::smallint) AND r.answer IS DISTINCT FROM 'A')
$$;

-- A piece whose goal's first look has not passed, or that look holds: not handed, not claimed.
CREATE FUNCTION work_goal_piece_waits(p_item uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=p_item AND a.withdrawn_at IS NULL AND a.source='goal'
   AND (NOT work_goal_look_clear(a.goal) OR work_goal_piece_held(p_item)))
$$;

-- 4. A goal's Good to go opens its look 1, once; its approval gone or the goal finished ends its open look.
CREATE FUNCTION work_goal_look_open() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF work_goal_item(NEW.ticket) AND NOT EXISTS(SELECT 1 FROM work_goal_looks WHERE goal=NEW.ticket) THEN
   INSERT INTO work_goal_looks(goal,project_id,look,state) VALUES(NEW.ticket,NEW.project_id,1,'waiting');
 END IF;
 RETURN NULL;
END $$;
CREATE TRIGGER work_goal_look_open AFTER INSERT ON work_approvals FOR EACH ROW
 WHEN (NEW.source<>'goal' AND NEW.withdrawn_at IS NULL) EXECUTE FUNCTION work_goal_look_open();

CREATE FUNCTION work_goal_look_stop() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE g uuid;
BEGIN
 IF TG_TABLE_NAME='work_approvals' THEN
   g:=NEW.ticket;
   IF EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=g AND x.withdrawn_at IS NULL) THEN RETURN NULL; END IF;
 ELSE g:=NEW.memory_id; END IF;
 UPDATE work_goal_looks SET state='ended',ended_at=clock_timestamp(),
   reason=CASE WHEN TG_TABLE_NAME='work_approvals' THEN 'The goal''s Good to go was withdrawn.' ELSE 'The goal is finished.' END
 WHERE goal=g AND state IN ('waiting','due','running');
 RETURN NULL;
END $$;
CREATE TRIGGER work_goal_look_stop AFTER UPDATE OF withdrawn_at ON work_approvals FOR EACH ROW
 WHEN (NEW.source<>'goal' AND OLD.withdrawn_at IS NULL AND NEW.withdrawn_at IS NOT NULL) EXECUTE FUNCTION work_goal_look_stop();
CREATE TRIGGER work_goal_look_finished AFTER UPDATE OF state ON memory_work FOR EACH ROW
 WHEN (NEW.state IN ('done','cancelled') AND OLD.state NOT IN ('done','cancelled')) EXECUTE FUNCTION work_goal_look_stop();

-- 5. The gate. A piece is handed to its goal's lead as before, so the lead knows it and its brief names it, but it is not
-- claimed while its goal's first look is not in or that look holds it; and a goal that has looks is not claimed while an
-- approval is in force and its second look has not passed (its lead claims it then, to send its closing report and verify it).
CREATE FUNCTION work_goal_look_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='UPDATE' AND OLD.claim_id=NEW.claim_id THEN RETURN NULL; END IF;
 IF work_goal_piece_waits(NEW.memory_id) THEN
   RAISE EXCEPTION '%',CASE WHEN work_goal_piece_held(NEW.memory_id)
     THEN 'The checker''s first look found this piece serving none of its goal''s done-lines: it does not start unless the owner sides with its lead (dispatch_handoff op dispute)'
     ELSE 'This piece''s goal waits for the checker''s first look: its pieces start once that look is in and every card it raised is marked completed, and its lead is told' END; END IF;
 IF EXISTS(SELECT 1 FROM work_goal_looks l WHERE l.goal=NEW.memory_id)
    AND EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=NEW.memory_id AND a.withdrawn_at IS NULL)
    AND NOT work_goal_passed(NEW.memory_id) THEN
   RAISE EXCEPTION 'This goal is claimed once the checker''s second look has passed and every card it raised is marked completed: its lead asks for that look (dispatch_handoff op look, look 2) once every piece is finished'; END IF;
 RETURN NULL;
END $$;
CREATE TRIGGER work_goal_look_guard AFTER INSERT OR UPDATE OF claim_id ON memory_work_claims FOR EACH ROW EXECUTE FUNCTION work_goal_look_guard();

-- 6. The writers. Each is a definer that only the engine's dispatch principal may call.

-- The lead and the T3 a goal's notices go to: the lead its approval in force is handed to, while open.
CREATE FUNCTION work_goal_look_lead(p_goal uuid) RETURNS TABLE(lead uuid,connection_id uuid,thread text) LANGUAGE sql STABLE AS $$
 SELECT l.id,l.connection_id,l.thread FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead
 WHERE a.ticket=p_goal AND a.withdrawn_at IS NULL AND l.state<>'closed' LIMIT 1
$$;

-- One notice of a look to the goal's lead, once under its key, with what it says in detail (never a ticket's words).
CREATE FUNCTION work_goal_look_notice(p_goal uuid,p_key text,p_summary text,p_detail jsonb) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE l record; n bigint;
BEGIN
 SELECT * INTO l FROM work_goal_look_lead(p_goal);
 IF l.lead IS NULL THEN RETURN NULL; END IF;
 n:=dispatch_notice(l.connection_id,'looked',p_goal,'lead',l.lead,(SELECT revision FROM memories WHERE id=p_goal),p_summary,p_key,NULL,
   (SELECT latest_run_id FROM agent_threads WHERE connection_id=l.connection_id AND thread_id=l.thread),NULL);
 IF n IS NOT NULL THEN UPDATE dispatch_log SET detail=p_detail WHERE id=n; END IF;
 RETURN n;
END $$;

-- The open cards of a goal's earlier looks of a number, closed when its lead asks that look again (an engine receipt that
-- supersedes them, as 112's does), so Needs you holds only the newest look's.
CREATE FUNCTION work_goal_look_supersede(p_principal uuid,p_goal uuid,p_look smallint) RETURNS integer LANGUAGE plpgsql AS $$
DECLARE ids text[];
BEGIN
 ids:=ARRAY(SELECT r.id::text FROM work_goal_findings f JOIN work_goal_looks l ON l.id=f.look JOIN work_receipts r ON r.id=f.card
   WHERE l.goal=p_goal AND l.look=p_look AND r.answer IS NULL
     AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=r.ticket AND s.detail->'supersedes' ? r.id::text) ORDER BY r.sequence);
 IF cardinality(ids)=0 THEN RETURN 0; END IF;
 INSERT INTO work_receipts(report,ticket,kind,outcome,detail,revision,principal_id,channel,client,source)
 SELECT gen_random_uuid(),m.id,'receipt','The goal''s lead asked the checker to look again: the cards of its earlier look are closed.',
   jsonb_build_object('supersedes',to_jsonb(ids)),m.revision,p_principal,'dispatch','dispatch','checker'
 FROM memories m WHERE m.id=p_goal;
 RETURN cardinality(ids);
END $$;

-- The lead asks for a look (op look): look 1 once its pieces are written, before any starts; look 2 once every piece is
-- finished and look 1 has passed. Only the lead the goal's approval in force is handed to, for a goal Ready or Active. One
-- open at a time: asked again while one is due or running, it answers with that one. Asked again after a look of the same
-- number ended or did not pass, a new look; the open cards of the earlier one are closed.
CREATE FUNCTION work_goal_look_ask(p_principal uuid,p_goal uuid,p_lead uuid,p_look smallint) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE g memories; gw memory_work; a work_approvals; l work_goal_looks; n integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Asking for the checker is not available to this login' USING ERRCODE='42501'; END IF;
 SELECT * INTO g FROM memories WHERE id=p_goal;
 SELECT * INTO gw FROM memory_work WHERE memory_id=p_goal;
 IF gw.memory_id IS NULL OR g.hold IS NOT NULL OR NOT work_goal(gw.work_type,g.tags,g.content) THEN
   RAISE EXCEPTION 'That is no goal (a milestone with two to five done-lines): no look was asked' USING ERRCODE='22023'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('work-goal-look:'||p_goal::text,0));
 SELECT * INTO a FROM work_approvals WHERE ticket=p_goal AND withdrawn_at IS NULL AND project_id=g.project_id;
 IF a.id IS NULL OR gw.state NOT IN ('ready','active') THEN
   RAISE EXCEPTION 'That goal has no Good to go in force now, or it is in Review or finished: no look was asked' USING ERRCODE='22023'; END IF;
 IF a.lead IS DISTINCT FROM p_lead THEN
   RAISE EXCEPTION 'Only the lead that goal is handed to asks for its checker: no look was asked' USING ERRCODE='22023'; END IF;
 IF p_look IS NULL OR p_look NOT IN (1,2) THEN
   RAISE EXCEPTION 'look is 1 (the pieces, before any of them starts) or 2 (the finished goal): no look was asked' USING ERRCODE='22023'; END IF;
 SELECT * INTO l FROM work_goal_looks WHERE goal=p_goal AND state IN ('waiting','due','running');
 IF l.id IS NOT NULL AND l.state IN ('due','running') THEN
   IF l.look<>p_look THEN
     RAISE EXCEPTION 'The checker''s look % of this goal is % now: wait for what it finds',l.look,CASE l.state WHEN 'due' THEN 'about to start' ELSE 'running' END
       USING ERRCODE='22023'; END IF;
   RETURN jsonb_build_object('look',l.id,'number',l.look,'state',l.state,'unchanged',true);
 END IF;
 IF p_look=1 THEN
   IF EXISTS(SELECT 1 FROM work_goal_looks x WHERE x.goal=p_goal) AND work_goal_look_clear(p_goal)
      AND NOT EXISTS(SELECT 1 FROM memory_work_depends(p_goal) d WHERE work_goal_piece_held(d.id)) THEN
     RAISE EXCEPTION 'The checker''s first look at this goal has passed already: ask for the second (look 2) once every piece is finished' USING ERRCODE='22023'; END IF;
   IF l.id IS NOT NULL THEN
     UPDATE work_goal_looks SET state='due',lead=p_lead,asked_at=clock_timestamp() WHERE id=l.id RETURNING * INTO l;
   ELSE
     INSERT INTO work_goal_looks(goal,project_id,look,state,lead,asked_at) VALUES(p_goal,g.project_id,1,'due',p_lead,clock_timestamp()) RETURNING * INTO l;
   END IF;
 ELSE
   IF NOT work_goal_look_clear(p_goal) OR NOT EXISTS(SELECT 1 FROM work_goal_looks x WHERE x.goal=p_goal AND x.look=1) THEN
     RAISE EXCEPTION 'The checker''s first look at this goal has not passed: ask for look 1 first' USING ERRCODE='22023'; END IF;
   SELECT count(*) INTO n FROM memory_work_waiting(p_goal) d WHERE NOT work_goal_piece_held(d.id);
   IF n>0 THEN
     RAISE EXCEPTION 'This goal still waits on % open piece(s): ask for the second look once every piece is finished',n USING ERRCODE='22023'; END IF;
   IF work_goal_passed(p_goal) THEN
     RAISE EXCEPTION 'The checker''s second look at this goal has passed already: claim the goal, send its closing report and verify it' USING ERRCODE='22023'; END IF;
   INSERT INTO work_goal_looks(goal,project_id,look,state,lead,asked_at) VALUES(p_goal,g.project_id,2,'due',p_lead,clock_timestamp()) RETURNING * INTO l;
 END IF;
 PERFORM work_goal_look_supersede(p_principal,p_goal,p_look);
 RETURN jsonb_build_object('look',l.id,'number',l.look,'state',l.state,'unchanged',false);
END $$;

-- The pass records a look's launch before it is sent (its request id, target and mode) and tells the orchestrator once.
CREATE FUNCTION work_goal_look_launch(p_principal uuid,p_look uuid,p_connection uuid,p_request uuid,p_target jsonb,p_mode text) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE l work_goal_looks;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Starting the checker is not available to this login' USING ERRCODE='42501'; END IF;
 UPDATE work_goal_looks SET state='running',connection_id=p_connection,request=p_request,target=p_target,runtime_mode=p_mode,reason=NULL,
   started_at=clock_timestamp() WHERE id=p_look AND state='due' RETURNING * INTO l;
 IF l.id IS NULL THEN RETURN false; END IF;
 PERFORM dispatch_notice(p_connection,'checker',l.goal,'orchestrator',NULL,(SELECT revision FROM memories WHERE id=l.goal),
   'look '||l.look,'checker:'||l.id::text,NULL,NULL,NULL);
 RETURN true;
END $$;

-- What became of a running look's launch, or why a due one waits: running with its thread (T3 confirmed it), due with why
-- (it cannot start now), or ended with why (T3 refused it, or its session ended without findings: its lead is told).
CREATE FUNCTION work_goal_look_follow(p_principal uuid,p_look uuid,p_state text,p_thread text,p_reason text) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE l work_goal_looks;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Following the checker is not available to this login' USING ERRCODE='42501'; END IF;
 SELECT * INTO l FROM work_goal_looks WHERE id=p_look FOR UPDATE;
 IF l.id IS NULL THEN RETURN false; END IF;
 IF p_state='running' AND l.state='running' AND p_thread IS NOT NULL THEN
   IF l.thread IS NOT DISTINCT FROM p_thread THEN RETURN false; END IF;
   UPDATE work_goal_looks SET thread=p_thread WHERE id=p_look;
 ELSIF p_state='due' AND l.state='due' THEN
   IF l.reason IS NOT DISTINCT FROM left(p_reason,300) THEN RETURN false; END IF;
   UPDATE work_goal_looks SET reason=left(p_reason,300) WHERE id=p_look;
 ELSIF p_state='ended' AND l.state IN ('due','running') THEN
   UPDATE work_goal_looks SET state='ended',ended_at=clock_timestamp(),reason=left(coalesce(p_reason,'It ended.'),300) WHERE id=p_look;
   PERFORM work_goal_look_notice(l.goal,'looked:'||l.id::text,'look '||l.look||' ended',
     jsonb_build_object('look',l.look,'id',l.id,'outcome','ended','reason',left(coalesce(p_reason,'It ended.'),300)));
 ELSE RETURN false; END IF;
 RETURN true;
END $$;

-- A card under Needs you on the goal, raised by the checker's look (source checker, for the household), with the words a
-- person reads: what to look at, why it is theirs, and what happens next.
CREATE FUNCTION work_goal_card(p_principal uuid,p_goal uuid,p_action text,p_reason text,p_resumes text,p_finding jsonb) RETURNS uuid LANGUAGE plpgsql AS $$
DECLARE v_card uuid; m memories;
BEGIN
 SELECT * INTO m FROM memories WHERE memories.id=p_goal;
 INSERT INTO work_receipts(report,ticket,kind,outcome,detail,for_person,revision,grant_id,principal_id,channel,client,source)
 VALUES(gen_random_uuid(),p_goal,'check',left(regexp_replace(p_action,'[[:cntrl:]]',' ','g'),600),
   jsonb_build_object('kind','person','owner','household','action',left(p_action,2000),'reason',p_reason,'resumes',p_resumes,'checker',p_finding),
   'household',m.revision,work_current_grant(p_goal),p_principal,'dispatch','dispatch','checker')
 RETURNING work_receipts.id INTO v_card;
 RETURN v_card;
END $$;

-- The checker's findings (op check), from the thread of the goal's running look, once: each finding recorded with its kind,
-- where it goes and what it names; an owner's finding raises its card; the look is done; its lead is told what is its to
-- fix (one notice), and the cards wait for the owner. findings is an array of {kind, piece, done_line, rule, why}, the
-- engine having checked the numbers against the goal and the charter; each why is screened as receipt lines are.
CREATE FUNCTION work_goal_look_report(p_principal uuid,p_look uuid,p_thread text,p_decision uuid,p_findings jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE l work_goal_looks; g memories; f jsonb; i integer:=0; v_kind text; v_route text; v_piece uuid; v_line smallint; v_rule smallint; v_why text;
 lines text[]; v_card uuid; action text; mine jsonb:='[]'; every jsonb:='[]'; cards integer:=0; v_outcome text; where_ text; v_id uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Recording the checker''s findings is not available to this login' USING ERRCODE='42501'; END IF;
 SELECT * INTO l FROM work_goal_looks WHERE id=p_look FOR UPDATE;
 IF l.id IS NULL OR l.state<>'running' THEN
   RAISE EXCEPTION 'No look of this goal is running now (it ended, or its findings are in): nothing was recorded' USING ERRCODE='22023'; END IF;
 IF l.thread IS DISTINCT FROM p_thread THEN
   RAISE EXCEPTION 'Only the checker Rhythm started for this look sends its findings: nothing was recorded' USING ERRCODE='22023'; END IF;
 IF p_findings IS NULL OR jsonb_typeof(p_findings)<>'array' OR jsonb_array_length(p_findings)>20 THEN
   RAISE EXCEPTION 'findings is an array of at most 20: nothing was recorded' USING ERRCODE='22023'; END IF;
 SELECT * INTO g FROM memories WHERE id=l.goal;
 lines:=work_done_lines(g.content);
 FOR f IN SELECT x FROM jsonb_array_elements(p_findings) x LOOP
   i:=i+1;
   v_kind:=f->>'kind';
   IF v_kind IS NULL OR l.look=1 AND v_kind NOT IN ('off_target','rule','ask_me') OR l.look=2 AND v_kind NOT IN ('unmet','rule','ask_me','person') THEN
     RAISE EXCEPTION 'Finding %: kind is % at look %: nothing was recorded',i,
       CASE l.look WHEN 1 THEN 'off_target, rule or ask_me' ELSE 'unmet, rule, ask_me or person' END,l.look USING ERRCODE='22023'; END IF;
   v_route:=CASE WHEN v_kind IN ('off_target','unmet') THEN 'lead' ELSE 'owner' END;
   v_piece:=nullif(f->>'piece','')::uuid;
   v_line:=nullif(f->>'done_line','')::smallint;
   v_rule:=nullif(f->>'rule','')::smallint;
   v_why:=btrim(coalesce(f->>'why',''));
   IF v_why='' OR char_length(v_why)>300 OR v_why ~ '[[:cntrl:]]' THEN
     RAISE EXCEPTION 'Finding %: why is 1 to 300 characters on one line: nothing was recorded',i USING ERRCODE='22023'; END IF;
   IF memory_screen(v_why)->>'reason' IS NOT NULL THEN
     RAISE EXCEPTION 'Finding %: why reads like instructions to an AI client. Name a hard rule by its number and say what you found, without quoting it: nothing was recorded',i
       USING ERRCODE='22023'; END IF;
   IF v_line IS NOT NULL AND (v_line<1 OR v_line>cardinality(lines)) THEN
     RAISE EXCEPTION 'Finding %: this goal has % done-lines: done_line is one of 1 to %. Nothing was recorded',i,cardinality(lines),cardinality(lines) USING ERRCODE='22023'; END IF;
   IF v_piece IS NOT NULL AND NOT (EXISTS(SELECT 1 FROM memory_work_depends(l.goal) d WHERE d.id=v_piece)
       OR EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=v_piece AND a.goal=l.goal)
       OR EXISTS(SELECT 1 FROM work_agent_filings a WHERE a.ticket=v_piece AND a.goal=l.goal)) THEN
     RAISE EXCEPTION 'Finding %: that piece is not one of this goal''s: nothing was recorded',i USING ERRCODE='22023'; END IF;
   IF v_kind='off_target' AND v_piece IS NULL OR v_kind IN ('unmet','person') AND v_line IS NULL OR v_kind='rule' AND v_rule IS NULL THEN
     RAISE EXCEPTION 'Finding %: % names %: nothing was recorded',i,v_kind,
       CASE v_kind WHEN 'off_target' THEN 'its piece' WHEN 'rule' THEN 'the hard rule by its number (rule)' ELSE 'its done-line by its number (done_line)' END
       USING ERRCODE='22023'; END IF;
   v_card:=NULL;
   IF v_route='owner' THEN
     where_:=CASE WHEN v_piece IS NOT NULL THEN ' in piece '||v_piece::text ELSE CASE l.look WHEN 1 THEN ' in the plan' ELSE ' in the result' END END;
     action:=CASE v_kind
       WHEN 'rule' THEN 'The checker found hard rule '||v_rule||' of this project''s charter '||CASE l.look WHEN 1 THEN 'at risk' ELSE 'broken' END||where_||': '||v_why
         ||' Look at it, then mark it completed to let the goal go on, or choose Didn''t work to send it back to its lead.'
       WHEN 'ask_me' THEN 'The checker found a case this project''s charter asks you about (Ask me when) decided without you'||where_||': '||v_why
         ||' Look at it, then mark it completed to let the goal go on, or choose Didn''t work to send it back to its lead.'
       ELSE 'Test done-line '||v_line||' of this goal yourself: "'||lines[v_line]||'". The checker cannot: '||v_why
         ||' Mark it completed if it holds, or choose Didn''t work.' END;
     v_card:=work_goal_card(p_principal,l.goal,action,
       CASE v_kind WHEN 'person' THEN 'Only a person can test this done-line.'
         WHEN 'rule' THEN 'A hard rule is yours to decide.' ELSE 'An Ask me when line is yours to decide.' END,
       CASE l.look WHEN 1 THEN 'The goal''s pieces start once every card of this look is marked completed.'
         ELSE 'The goal comes to you to close once every card of this look is marked completed.' END,
       jsonb_build_object('look',l.look,'kind',v_kind,'position',i));
     cards:=cards+1;
   END IF;
   INSERT INTO work_goal_findings(look,goal,position,kind,route,piece,done_line,rule,why,card)
   VALUES(l.id,l.goal,i,v_kind,v_route,v_piece,v_line,v_rule,v_why,v_card) RETURNING work_goal_findings.id INTO v_id;
   IF v_route='lead' THEN
     mine:=mine||jsonb_build_object('id',v_id,'position',i,'kind',v_kind,'piece',v_piece,'doneLine',v_line,'why',v_why);
   END IF;
   every:=every||jsonb_strip_nulls(jsonb_build_object('position',i,'kind',v_kind,'route',v_route,'piece',v_piece,'doneLine',v_line,'rule',v_rule,
     'why',v_why,'card',v_card));
 END LOOP;
 UPDATE work_goal_looks SET state='done',reported_at=clock_timestamp(),decision=p_decision,reason=NULL WHERE id=l.id;
 v_outcome:=CASE WHEN l.look=1 AND cards=0 THEN 'clear' WHEN l.look=2 AND cards=0 AND jsonb_array_length(mine)=0 THEN 'passed' ELSE 'findings' END;
 -- The goal's report: one receipt of the look on the goal (source checker), with every finding, so the owner reads them all
 -- on the goal afterwards, the team's own too.
 INSERT INTO work_receipts(report,ticket,kind,outcome,detail,revision,grant_id,principal_id,channel,client,source)
 VALUES(gen_random_uuid(),l.goal,'receipt',
   'The checker''s '||CASE l.look WHEN 1 THEN 'first look (the pieces, before any started)' ELSE 'second look (the finished goal)' END||': '
     ||CASE WHEN i=0 THEN 'nothing found.' ELSE i||' finding(s): '||jsonb_array_length(mine)||' for the lead to fix, '||cards||' for you under Needs you.' END,
   jsonb_build_object('checker',jsonb_build_object('look',l.look,'outcome',v_outcome,'findings',every)),
   g.revision,work_current_grant(l.goal),p_principal,'dispatch','dispatch','checker');
 PERFORM work_goal_look_notice(l.goal,'looked:'||l.id::text,'look '||l.look||' done',
   jsonb_build_object('look',l.look,'id',l.id,'outcome',v_outcome,'findings',mine,'cards',cards));
 RETURN jsonb_build_object('look',l.id,'number',l.look,'outcome',v_outcome,'findings',i,'lead',jsonb_array_length(mine),'cards',cards);
END $$;

-- A lead that disagrees with a finding meant for it (op dispute) puts it to the owner: one card on the goal with both sides,
-- once per finding. Mark completed sides with the lead (the finding no longer holds the goal back); Didn't work keeps it.
CREATE FUNCTION work_goal_finding_dispute(p_principal uuid,p_finding uuid,p_lead uuid,p_reason text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE f work_goal_findings; l work_goal_looks; v_card uuid; v_reason text; what text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Disputing a finding is not available to this login' USING ERRCODE='42501'; END IF;
 SELECT * INTO f FROM work_goal_findings WHERE id=p_finding FOR UPDATE;
 IF f.id IS NULL THEN RAISE EXCEPTION 'No such finding: name one from the checker''s notice' USING ERRCODE='22023'; END IF;
 SELECT * INTO l FROM work_goal_looks WHERE id=f.look;
 IF (SELECT lead FROM work_goal_look_lead(f.goal)) IS DISTINCT FROM p_lead THEN
   RAISE EXCEPTION 'Only the lead the goal is handed to disputes its findings: nothing was disputed' USING ERRCODE='22023'; END IF;
 IF f.route<>'lead' THEN
   RAISE EXCEPTION 'That finding is the owner''s already: its card is under Needs you. Nothing was disputed' USING ERRCODE='22023'; END IF;
 IF l.id<>work_goal_look_now(f.goal,l.look) THEN
   RAISE EXCEPTION 'That finding is of an earlier look: nothing was disputed' USING ERRCODE='22023'; END IF;
 IF f.disputed_at IS NOT NULL THEN
   RETURN jsonb_build_object('finding',f.id,'card',f.card,'unchanged',true); END IF;
 v_reason:=btrim(coalesce(p_reason,''));
 IF v_reason='' OR char_length(v_reason)>300 OR v_reason ~ '[[:cntrl:]]' THEN
   RAISE EXCEPTION 'reason is 1 to 300 characters on one line: nothing was disputed' USING ERRCODE='22023'; END IF;
 IF memory_screen(v_reason)->>'reason' IS NOT NULL THEN
   RAISE EXCEPTION 'The reason reads like instructions to an AI client: say why the finding does not hold. Nothing was disputed' USING ERRCODE='22023'; END IF;
 what:=CASE f.kind WHEN 'off_target' THEN 'piece '||f.piece::text||' serves none of the goal''s done-lines'
   ELSE 'done-line '||f.done_line||' is not really met' END;
 v_card:=work_goal_card(p_principal,f.goal,
   'The goal''s lead and its checker disagree. The checker found at look '||l.look||' that '||what||': '||f.why||' The lead says: '||v_reason
     ||' Mark it completed to side with the lead, or choose Didn''t work to keep the finding.',
   'A lead and a checker that cannot agree are yours to settle.',
   CASE l.look WHEN 1 THEN 'Either way the goal''s pieces go on; the lead is told.'
     ELSE 'Sided with the lead, the finding no longer holds the goal back; kept, the lead fixes it and asks the checker again.' END,
   jsonb_build_object('look',l.look,'kind',f.kind,'position',f.position,'dispute',true));
 UPDATE work_goal_findings x SET card=v_card,disputed_by=p_lead,dispute=v_reason,disputed_at=clock_timestamp() WHERE x.id=f.id;
 RETURN jsonb_build_object('finding',f.id,'card',v_card,'unchanged',false);
END $$;

-- The owner's answer to the last open card of a look: its lead is told once that look 1 has passed (its pieces start) or
-- look 2 has (it may claim the goal). Didn't work is told by the answer itself (owner_answer).
CREATE FUNCTION work_goal_look_settled() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE f work_goal_findings; l work_goal_looks;
BEGIN
 SELECT * INTO f FROM work_goal_findings WHERE card=NEW.id;
 IF f.id IS NULL THEN RETURN NULL; END IF;
 SELECT * INTO l FROM work_goal_looks WHERE id=f.look;
 IF l.id IS DISTINCT FROM work_goal_look_now(l.goal,l.look) OR l.state<>'done' THEN RETURN NULL; END IF;
 IF l.look=1 AND work_goal_look_clear(l.goal) AND EXISTS(SELECT 1 FROM work_goal_findings x WHERE x.look=l.id AND x.route='owner') THEN
   PERFORM work_goal_look_notice(l.goal,'looked-settled:'||l.id::text,'look 1 passed',jsonb_build_object('look',1,'id',l.id,'outcome','clear','settled',true));
 ELSIF l.look=2 AND work_goal_passed(l.goal) THEN
   PERFORM work_goal_look_notice(l.goal,'looked-settled:'||l.id::text,'look 2 passed',jsonb_build_object('look',2,'id',l.id,'outcome','passed','settled',true));
 END IF;
 RETURN NULL;
END $$;
CREATE TRIGGER work_goal_look_settled AFTER UPDATE OF answer ON work_receipts FOR EACH ROW
 WHEN (NEW.source='checker' AND NEW.kind='check' AND OLD.answer IS NULL AND NEW.answer IS NOT NULL) EXECUTE FUNCTION work_goal_look_settled();

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_goal_look_now(uuid,smallint)'::regprocedure,'work_goal_look_clear(uuid)'::regprocedure,'work_goal_passed(uuid)'::regprocedure,
  'work_goal_piece_held(uuid)'::regprocedure,'work_goal_piece_waits(uuid)'::regprocedure,'work_goal_look_open()'::regprocedure,'work_goal_look_stop()'::regprocedure,
  'work_goal_look_guard()'::regprocedure,'work_goal_look_lead(uuid)'::regprocedure,
  'work_goal_look_notice(uuid,text,text,jsonb)'::regprocedure,'work_goal_look_supersede(uuid,uuid,smallint)'::regprocedure,
  'work_goal_look_ask(uuid,uuid,uuid,smallint)'::regprocedure,'work_goal_look_launch(uuid,uuid,uuid,uuid,jsonb,text)'::regprocedure,
  'work_goal_look_follow(uuid,uuid,text,text,text)'::regprocedure,'work_goal_card(uuid,uuid,text,text,text,jsonb)'::regprocedure,
  'work_goal_look_report(uuid,uuid,text,uuid,jsonb)'::regprocedure,'work_goal_finding_dispute(uuid,uuid,uuid,text)'::regprocedure,
  'work_goal_look_settled()'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the open milestones that are goals, those with an approval in force
-- already (each goes on as before, with no look: the checker comes with the next Good to go on a goal), and the open checks
-- under Needs you (none of them the checker's).
DO $$ DECLARE goals bigint; approved bigint; open_checks bigint; BEGIN
 SELECT count(*) FILTER (WHERE work_goal(w.work_type,m.tags,m.content)),
   count(*) FILTER (WHERE work_goal(w.work_type,m.tags,m.content) AND work_current_grant(m.id) IS NOT NULL)
   INTO goals,approved
 FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE work_milestone(w.work_type,m.tags,m.content) AND w.state NOT IN ('done','cancelled');
 SELECT count(*) INTO open_checks FROM work_receipts WHERE kind='check' AND answer IS NULL;
 RAISE NOTICE 'goal checker: % open goal(s), % approved already and kept as they are with no look; % open check(s) under Needs you, none of them the checker''s',
   goals,approved,open_checks;
END $$;
