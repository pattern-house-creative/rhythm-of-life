-- A lead recovers a claim no live thread can use (docs/dev/dispatch.md, Recovering a claim). Provisional number: it
-- follows 137. A dispatched claim is renewed while a dispatch thread of its lane runs (106's dispatch_renew), and a lane
-- holds its lead's own thread. So a claim taken by an earlier session of that thread (one that ran on another provider,
-- through another Rhythm login, and no longer holds the claim's id) never lapses while the lead works on: nobody can
-- report under it, and 131's assignment, which needs a ticket with no live claim, cannot be made. Three objects:
--
-- 1. dispatch_thread_live(connection, thread): whether a thread of a T3 may still be working: Rhythm has never seen it,
--    or saw it last more than five minutes ago, or it runs, asks a person, or waits for a model move. A thread T3 shows
--    gone or archived, or saw lately stopped, does not. Nothing is ended on a guess.
-- 2. dispatch_claim_recovery(ticket): the live dispatched claim under a ticket's approval in force (handed to an open lead
--    with a thread, the ticket Active or in Review, listed and not held), and whether its lead may end it: how is lead
--    (the thread found holding it, dispatch_claim_threads, is the lead's own), stopped (another thread holds it and no
--    longer works), unseen (no thread was found holding it although Rhythm looked, and no thread of the ticket's lane nor
--    any child of the lead, other than the lead itself, may still be working), looking (Rhythm has not looked for its
--    thread yet) or live (another thread that may still be working holds it, or may). Null when there is no such claim.
-- 3. dispatch_recover_claim(principal, project, connection, lead, actor, ticket, grant, reason): dispatch_handoff op
--    recover, only for the dispatch principal (the engine, once T3 showed the call in the lead's own active run), only by
--    the ticket's accountable lead (the approval's lead, running, whose thread is the verified caller), under the grant in
--    force, with a reason, for a claim whose how is lead, stopped or unseen. The claim ends; its worker's name is taken off
--    the ticket (a change of the memory), so the lead or a worker it chooses claims it under a new claim of its own, and
--    the ticket stays Active (or in Review) in its lane under the same approval: no claim id is handed over, no person is
--    acted for and the grant is neither withdrawn nor given again. History records the end (work_released, cause
--    recovered, with the lead, its reason and when the claim was taken) and the change (work_changed, action recover);
--    the engine records the decision in dispatch's log (event recover: who, when, why and the claim it ended, never its id).
--
-- dispatch_log's event check takes recover (rebuilt from the names it takes now, as 131 did). It changes no existing row and
-- replaces no function: every claim stays as it is until its lead recovers it. Nothing needs dispatch paused.

DO $$ BEGIN
 IF to_regclass('goal_learnings') IS NULL OR to_regprocedure('goal_learn(uuid,uuid,text,text,text)') IS NULL
   OR to_regclass('dispatch_work_bindings') IS NULL OR to_regclass('dispatch_claim_threads') IS NULL THEN
   RAISE EXCEPTION 'Migration 138 follows 137 (the Learn question): upgrade to it first'; END IF;
 IF to_regprocedure('dispatch_thread_live(uuid,text)') IS NOT NULL OR to_regprocedure('dispatch_claim_recovery(uuid)') IS NOT NULL
   OR to_regprocedure('dispatch_recover_claim(uuid,uuid,uuid,uuid,text,uuid,uuid,text)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 138 has run already, or in part: tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. Whether a thread may still be working.
CREATE FUNCTION dispatch_thread_live(p_connection uuid,p_thread text) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT NOT EXISTS(SELECT 1 FROM agent_threads t WHERE t.connection_id=p_connection AND t.thread_id=p_thread)
  OR EXISTS(SELECT 1 FROM agent_threads t WHERE t.connection_id=p_connection AND t.thread_id=p_thread AND t.gone_at IS NULL AND NOT t.archived
    AND (t.observed_at<=now()-interval '5 minutes' OR t.status IN ('preparing','queued','starting','running','waiting')
      OR t.active_run_id IS NOT NULL OR t.asks_owner_since IS NOT NULL))
  OR EXISTS(SELECT 1 FROM model_moves r WHERE r.connection_id=p_connection AND r.thread=p_thread AND r.state IN ('waiting','sent'))
$$;

-- 2. The claim its lead may end, and how.
CREATE FUNCTION dispatch_claim_recovery(p_ticket uuid) RETURNS jsonb LANGUAGE plpgsql STABLE AS $$
DECLARE a work_approvals; l dispatch_leads; m memories; w memory_work; c memory_work_claims; holder text; looked boolean; lane work_lanes; how text;
BEGIN
 SELECT * INTO a FROM work_approvals WHERE ticket=p_ticket AND withdrawn_at IS NULL;
 IF a.id IS NULL OR work_current_grant(p_ticket) IS DISTINCT FROM a.grant_id THEN RETURN NULL; END IF;
 SELECT * INTO l FROM dispatch_leads WHERE id=a.lead AND state<>'closed' AND thread IS NOT NULL;
 SELECT * INTO m FROM memories WHERE id=p_ticket;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket;
 IF l.id IS NULL OR m.hold IS NOT NULL OR NOT memory_work_listed(p_ticket) OR w.state NOT IN ('active','review') THEN RETURN NULL; END IF;
 SELECT * INTO c FROM memory_work_claims WHERE memory_id=p_ticket AND expires_at>now() AND label LIKE 'T3 dispatch/'||a.grant_id::text||'/%';
 IF c.memory_id IS NULL THEN RETURN NULL; END IF;
 SELECT h.thread,true INTO holder,looked FROM dispatch_claim_threads h WHERE h.claim_id=c.claim_id AND h.connection_id=l.connection_id
   AND (h.thread IS NOT NULL OR h.tries>=1);
 lane:=work_lane_of(p_ticket);
 how:=CASE
   WHEN holder=l.thread THEN 'lead'
   WHEN holder IS NOT NULL THEN CASE WHEN dispatch_thread_live(l.connection_id,holder) THEN 'live' ELSE 'stopped' END
   WHEN looked IS NOT TRUE THEN 'looking'
   WHEN EXISTS(SELECT 1 FROM (SELECT unnest(coalesce(lane.threads,'{}'::text[])) AS k
       UNION SELECT t.thread_id FROM agent_threads t WHERE t.connection_id=l.connection_id AND t.parent_thread_id=l.thread) x
     WHERE x.k<>l.thread AND dispatch_thread_live(l.connection_id,x.k)) THEN 'live'
   ELSE 'unseen' END;
 RETURN jsonb_build_object('lead',l.id,'thread',l.thread,'holder',holder,'how',how,'label',c.label,
   'claimedAt',to_char(c.claimed_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'));
END $$;

-- 3. The lead ends it in its own name.
CREATE FUNCTION dispatch_recover_claim(p_principal uuid,p_project uuid,p_connection uuid,p_lead uuid,p_actor text,p_ticket uuid,p_grant uuid,
 p_reason text) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE a work_approvals; l dispatch_leads; m memories; w memory_work; c memory_work_claims; r jsonb; why text; worker text; before jsonb;
 renamed boolean:=false;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system'])
   OR NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND name='dispatch') THEN
   RAISE EXCEPTION 'A verified dispatch decision is required' USING ERRCODE='42501'; END IF;
 why:=left(nullif(btrim(regexp_replace(coalesce(p_reason,''),'[[:cntrl:]]',' ','g')),''),300);
 IF why IS NULL THEN RAISE EXCEPTION 'Say why the claim ends (reason)' USING ERRCODE='22023'; END IF;
 PERFORM dispatch_lock_tickets(ARRAY[p_ticket]);
 SELECT * INTO a FROM work_approvals WHERE ticket=p_ticket AND withdrawn_at IS NULL FOR UPDATE;
 SELECT * INTO l FROM dispatch_leads WHERE id=a.lead;
 IF a.id IS NULL OR a.grant_id IS DISTINCT FROM p_grant OR work_current_grant(p_ticket) IS DISTINCT FROM p_grant
   OR a.project_id IS DISTINCT FROM p_project OR a.lead IS DISTINCT FROM p_lead OR l.thread IS DISTINCT FROM p_actor
   OR l.connection_id IS DISTINCT FROM p_connection OR l.state<>'running' THEN
   RAISE EXCEPTION 'Recover only a claim on a ticket handed to you, under the grant in force: check verify_grant' USING ERRCODE='22023'; END IF;
 SELECT * INTO m FROM memories WHERE id=p_ticket FOR UPDATE;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 SELECT * INTO c FROM memory_work_claims WHERE memory_id=p_ticket AND expires_at>now() FOR UPDATE;
 r:=dispatch_claim_recovery(p_ticket);
 IF r IS NULL THEN
   RAISE EXCEPTION 'No live claim under this grant holds an Active or Review ticket of yours: there is nothing to recover; claim it yourself'
     USING ERRCODE='22023'; END IF;
 IF r->>'how'='looking' THEN
   RAISE EXCEPTION 'Rhythm has not looked yet for the thread that holds this claim: try again after its next pass, in a minute' USING ERRCODE='22023'; END IF;
 IF r->>'how'='live' THEN
   RAISE EXCEPTION '%', CASE WHEN r->>'holder' IS NOT NULL
     THEN format('Thread %s holds this claim and may still be working: it is not taken over. Ask it to report or release, or recover once it has stopped; a person can release the claim from the app',r->>'holder')
     ELSE 'Rhythm has not found the thread that holds this claim, and a thread of its lane or a worker you started may still be working: it is not taken over. Recover once they have stopped; a person can release the claim from the app' END
     USING ERRCODE='22023',HINT='claimed'; END IF;
 DELETE FROM memory_work_claims WHERE memory_id=p_ticket AND claim_id=c.claim_id;
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,job,detail)
 VALUES(m.id,m.subject_id,m.revision,'work_released',NULL,'system','dispatch','dispatch',jsonb_build_object('label',c.label,'cause','recovered',
   'lead',p_lead,'thread',p_actor,'how',r->>'how','claimedAt',r->>'claimedAt','reason',why));
 -- The ended claim's worker (the claim guard made it the assignee) no longer works the ticket: its name comes off, so the
 -- next claim, under any worker's name, is no takeover of Active work. A person assigned stays.
 worker:=(regexp_match(c.label,'^T3 dispatch/[^/]+/([^/]+) - [a-z][a-z0-9-]{0,39}$'))[1];
 IF w.assignee_person IS NULL AND w.assignee_label IS NOT NULL AND w.assignee_label=worker THEN
   before:=memory_work_json(w.work_type,w.state,w.priority);
   PERFORM memory_retire(m);
   UPDATE memories SET revision=revision+1,updated_at=greatest(now(),updated_at) WHERE id=m.id RETURNING * INTO m;
   UPDATE memory_work SET assignee_label=NULL WHERE memory_id=m.id RETURNING * INTO w;
   INSERT INTO memory_work_states(memory_id,revision,work_type,state,priority,assignee_person,assignee_label)
   VALUES(m.id,m.revision,w.work_type,w.state,w.priority,w.assignee_person,w.assignee_label);
   INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,job,detail)
   VALUES(m.id,m.subject_id,m.revision,'work_changed',NULL,'system','dispatch','dispatch',
     jsonb_build_object('action','recover','cause','recovered','from',before||jsonb_build_object('assignee',memory_work_assignee_json(NULL,worker)),
       'to',before,'fields',jsonb_build_array('assignee')));
   renamed:=true;
 END IF;
 RETURN jsonb_build_object('tickets',jsonb_build_array(p_ticket),'ended',jsonb_build_object('label',c.label,'claimedAt',r->>'claimedAt',
   'holder',r->'holder','how',r->>'how'),'unassigned',renamed,'state',w.state,'revision',m.revision);
END $$;

-- dispatch_log keeps the decision under event recover.
DO $$ DECLARE rule text; fn regprocedure;
BEGIN
 SELECT pg_get_expr(conbin,conrelid) INTO STRICT rule FROM pg_constraint
 WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check';
 ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check;
 EXECUTE 'ALTER TABLE dispatch_log ADD CONSTRAINT dispatch_log_event_check CHECK (event=''recover'' OR '||rule||')';
 FOREACH fn IN ARRAY ARRAY['dispatch_thread_live(uuid,text)'::regprocedure,'dispatch_claim_recovery(uuid)'::regprocedure,
   'dispatch_recover_claim(uuid,uuid,uuid,uuid,text,uuid,uuid,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found: the live dispatched claims, and those whose lead could end each way now. None is ended.
DO $$ DECLARE claims bigint; own bigint; stopped bigint; unseen bigint; BEGIN
 SELECT count(*),count(*) FILTER (WHERE r->>'how'='lead'),count(*) FILTER (WHERE r->>'how'='stopped'),count(*) FILTER (WHERE r->>'how'='unseen')
 INTO claims,own,stopped,unseen
 FROM (SELECT dispatch_claim_recovery(c.memory_id) AS r FROM memory_work_claims c WHERE c.expires_at>now() AND c.label LIKE 'T3 dispatch/%') x;
 RAISE NOTICE 'claim recovery: % live dispatched claim(s); % taken by their lead''s own thread, % by a thread that has stopped and % by a thread not found while nothing else of its lane works, which their leads may now end (dispatch_handoff op recover); none is ended now.',
   claims,own,stopped,unseen;
END $$;
