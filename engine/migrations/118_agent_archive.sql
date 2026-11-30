-- Archive and Start fresh on Agent Team (docs/dev/agent-team.md, The agent's controls; docs/dev/agent-sessions.md,
-- Controls): a person archives a lead's or a worker's session in T3 from its card, and starts the orchestrator or a lead
-- fresh between turns. T3 keeps the thread (it has no delete: t3_thread_organize archives and unarchives). What a session
-- holds ends in the same step its archive is recorded, so dispatch never relaunches a lead or hands a ticket on because a
-- thread went away. Two changes:
--
-- 1. agent_actions takes three more verbs: archive and unarchive (t3_thread_organize) and fresh (t3_thread_send with
--    freshContext). The check is rebuilt from the names it takes now, those three added.
-- 2. agent_archive_end(principal, connection, thread, tickets, labels, reason): only the app's login (a person at the page;
--    an AI client's harness login is refused). Under the T3's dispatch lock, as rhythm dispatch end takes it:
--    - each open lead of that thread: refused while another open lead reports to it (archive those first), while a
--      ticket it leads in Ready, Active or Review waits for a person's check under Needs you (answer it first), or while
--      an unfinished ticket it leads is one this login may not change (112's work_owner_state_refusal, in its own words).
--      Else each approval in force handed to it on an unfinished ticket ends as a person's status change ends one
--      (work_owner_state_end, migration 112: the approval withdrawn as the owner's, its untold notices closed, dispatch's
--      log recording ended, any live claim on the ticket ended), then the ticket is set to Ready as the status menu's
--      Ready sets it (its agent assignee cleared once nothing holds it, out of its open lane, a lane left empty
--      finished), so Good to go takes it again. Then the lead is closed with why, and dispatch's log records it ended; a
--      lead that led nothing unfinished is closed as dispatch's close rule closes one, with no log row. A closed lead is
--      handed nothing more, its notices reach nobody, and its gaps are none: nothing is withdrawn twice, re-handed or
--      raised to the orchestrator for it.
--    - each other ticket named with the label of its live claim (a claim the session holds: a worker's dispatched claim,
--      a claim labelled with its title): that claim ended (work_released, cause archived) and an Active ticket back in
--      Ready (as rhythm dispatch end moves one); its approval stays with its lead, which dispatch tells (interrupted). A
--      claim with another label now is left alone.
--    - its usage-limit move, waiting or sent, superseded: an archived thread is neither moved nor continued, so its lead
--      is not told of it again.
--    It answers what it ended. No definer is needed by the engine for anything else: the engine records the action in the
--    same transaction, and calls it for every archive.
--
-- It follows migration 117. Nothing needs dispatch paused: it adds one function and widens one check, and changes no row.
-- Each refusal leaves the database as it was.

DO $$ BEGIN
 IF to_regclass('work_agent_filings') IS NULL OR to_regclass('dispatch_claim_threads') IS NULL THEN
   RAISE EXCEPTION 'Migration 118 follows 117 (agents filing the work they find): upgrade to it first'; END IF;
 IF to_regprocedure('work_owner_state_end(uuid,uuid,boolean,text,text)') IS NULL THEN
   RAISE EXCEPTION 'Migration 118 needs the status menu''s end of work (112): this database has none'; END IF;
 IF to_regprocedure('agent_archive_end(uuid,uuid,text,uuid[],text[],text)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 118 has run in part: tell the maintainers'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='agent_actions'::regclass AND conname='agent_actions_verb_check') THEN
   RAISE EXCEPTION 'Agent actions have no verb check (agent_actions_verb_check): tell the maintainers'; END IF;
 IF pg_get_constraintdef((SELECT oid FROM pg_constraint WHERE conrelid='agent_actions'::regclass AND conname='agent_actions_verb_check')) ~ '''archive''' THEN
   RAISE EXCEPTION 'Agent actions take archive already: migration 118 has run in part, tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The verb check: every verb it takes now, in its order, then archive, unarchive and fresh.
DO $$ DECLARE names text[]; BEGIN
 names:=ARRAY(SELECT x.m[1] FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='agent_actions'::regclass AND conname='agent_actions_verb_check')),'''([a-z_]+)''','g') WITH ORDINALITY x(m,o) ORDER BY x.o);
 IF NOT names @> ARRAY['steer','interrupt','launch','model','answer'] THEN
   RAISE EXCEPTION 'The agent actions'' verb check is not one this migration knows (%): tell the maintainers',array_to_string(names,', '); END IF;
 EXECUTE format('ALTER TABLE agent_actions DROP CONSTRAINT agent_actions_verb_check, ADD CONSTRAINT agent_actions_verb_check CHECK(verb IN (%s))',
   (SELECT string_agg(quote_literal(n),',' ORDER BY o) FROM unnest(names||ARRAY['archive','unarchive','fresh']) WITH ORDINALITY u(n,o)));
END $$;

-- 2. What a session's archive ends, in one step with its record.
CREATE FUNCTION agent_archive_end(p_principal uuid,p_connection uuid,p_thread text,p_tickets uuid[],p_labels text[],p_reason text)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE l dispatch_leads; t uuid; i integer; m memories; w memory_work; c memory_work_claims; e jsonb; change jsonb; lane uuid;
 v_why text; leads integer:=0; withdrawn integer:=0; claims integer:=0; ready integer:=0; moves integer:=0; reporters integer; checks integer;
 refusal text; led integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'A person archives a session from the app' USING ERRCODE='42501'; END IF;
 v_why:=left(nullif(btrim(regexp_replace(coalesce(p_reason,''),'[[:cntrl:]]',' ','g')),''),300);
 IF v_why IS NULL OR p_thread IS NULL OR cardinality(coalesce(p_tickets,'{}'))<>cardinality(coalesce(p_labels,'{}')) THEN
   RAISE EXCEPTION 'Name the session, the claims it holds and why' USING ERRCODE='22023'; END IF;
 -- As rhythm dispatch end: one T3's dispatch at a time, so a pass beside it sees the work ended or not ended, never half.
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||p_connection::text,0));
 FOR l IN SELECT * FROM dispatch_leads WHERE connection_id=p_connection AND thread=p_thread AND state<>'closed' ORDER BY created_at FOR UPDATE LOOP
   SELECT count(*) INTO reporters FROM dispatch_leads r WHERE r.reports_to=l.id AND r.state<>'closed' AND r.id<>l.id;
   IF reporters>0 THEN
     RAISE EXCEPTION '% answer% to this project lead: archive % first',
       CASE WHEN reporters=1 THEN 'Another lead' ELSE reporters||' leads' END,CASE WHEN reporters=1 THEN 's' ELSE '' END,
       CASE WHEN reporters=1 THEN 'it' ELSE 'them' END USING ERRCODE='22023'; END IF;
   -- The checks Needs you shows (on a ticket in Ready, Active or Review, as 112 counts them).
   SELECT count(*) INTO checks FROM work_approvals a JOIN memory_work x ON x.memory_id=a.ticket CROSS JOIN LATERAL work_owner_state_checks(a.ticket) r
     WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND x.state IN ('ready','active','review');
   IF checks>0 THEN
     RAISE EXCEPTION 'A ticket it leads waits for your check under Needs you: answer it there, then archive it' USING ERRCODE='22023'; END IF;
   -- Every unfinished ticket it leads is one this login may change, as the status menu asks (112's refusal), or nothing ends.
   SELECT work_owner_state_refusal(p_principal,a.ticket) INTO refusal FROM work_approvals a JOIN memory_work x ON x.memory_id=a.ticket
     WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND x.state NOT IN ('done','cancelled') AND work_owner_state_refusal(p_principal,a.ticket) IS NOT NULL
     ORDER BY a.ticket LIMIT 1;
   IF refusal IS NOT NULL THEN
     RAISE EXCEPTION 'It leads a ticket that can''t be changed from the app: %',rtrim(refusal,'.') USING ERRCODE='22023'; END IF;
   led:=0;
   FOR t IN SELECT a.ticket FROM work_approvals a JOIN memory_work x ON x.memory_id=a.ticket
     WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND x.state NOT IN ('done','cancelled') ORDER BY a.ticket LOOP
     -- Locked as update_memory_work locks them, so nothing moves the ticket between its end and its Ready.
     m:=memory_for_change(p_principal,t,NULL,lock_memory_scopes());
     SELECT * INTO w FROM memory_work WHERE memory_id=t FOR UPDATE;
     e:=work_owner_state_end(p_principal,t,false,v_why,'Agent Team archive');
     IF (e->>'approvalWithdrawn')::boolean THEN withdrawn:=withdrawn+1; END IF;
     IF (e->>'claimEnded')::boolean THEN claims:=claims+1; END IF;
     led:=led+1;
     -- The status menu's Ready (migration 112): nobody's once nothing holds it, out of its open lane.
     change:=CASE WHEN w.state IN ('active','review') THEN jsonb_build_object('state','ready') ELSE '{}'::jsonb END;
     IF w.assignee_label IS NOT NULL AND w.assignee_person IS NULL AND work_current_grant(t) IS NULL AND (memory_work_claim(t)).memory_id IS NULL THEN
       change:=change||jsonb_build_object('assignee',NULL); END IF;
     IF change<>'{}'::jsonb THEN
       PERFORM update_memory_work(p_principal,t,change,(SELECT revision FROM memories WHERE id=t),'app','Agent Team archive');
       IF change ? 'state' THEN ready:=ready+1; END IF;
     END IF;
     lane:=NULL;
     UPDATE work_lanes x SET tickets=array_remove(x.tickets,t) WHERE x.state='open' AND x.tickets @> ARRAY[t] RETURNING x.id INTO lane;
     IF lane IS NOT NULL THEN
       UPDATE work_lanes x SET state='finished',closed_at=clock_timestamp() WHERE x.id=lane AND x.state='open'
         AND NOT EXISTS(SELECT 1 FROM unnest(x.tickets) y JOIN memory_work o ON o.memory_id=y WHERE o.state NOT IN ('done','cancelled'));
     END IF;
   END LOOP;
   -- Closed as rhythm dispatch end closes one: handed nothing more, and its untold notices reach nobody. One that led
   -- nothing unfinished is closed as dispatch's own close rule closes it, with no log row.
   UPDATE dispatch_leads SET state='closed',closed_at=now(),reason=v_why,waiting=NULL,waiting_until=NULL WHERE id=l.id;
   UPDATE dispatch_log SET closed_at=now(),closed_by=p_principal WHERE kind='notice' AND lead=l.id AND told_at IS NULL AND closed_at IS NULL
     AND NOT (to_role='orchestrator' AND key LIKE 'escalation:%');
   IF led>0 THEN
     INSERT INTO dispatch_log(principal_id,event,mode,connection_id,lead,reason,detail)
     VALUES(p_principal,'ended',(SELECT mode FROM dispatch_settings WHERE connection_id=l.connection_id),l.connection_id,l.id,v_why,
       jsonb_build_object('lead',l.id,'archived',p_thread,'withdrawn',withdrawn));
   END IF;
   leads:=leads+1;
 END LOOP;
 -- The claims the session holds on other tickets: ended, and Active work back in Ready, as rhythm dispatch end moves it.
 FOR i IN 1..coalesce(cardinality(p_tickets),0) LOOP
   t:=p_tickets[i];
   PERFORM 1 FROM memories WHERE id=t FOR UPDATE;
   SELECT * INTO c FROM memory_work_claims x WHERE x.memory_id=t AND x.expires_at>now() FOR UPDATE;
   CONTINUE WHEN c.memory_id IS NULL OR c.label IS DISTINCT FROM p_labels[i];
   IF work_end_claim(p_principal,t,'archived','app','Agent Team archive') THEN claims:=claims+1; END IF;
   IF EXISTS(SELECT 1 FROM memory_work WHERE memory_id=t AND state='active') THEN
     PERFORM work_move(p_principal,t,'ready','archived',NULL,NULL,'app','Agent Team archive'); ready:=ready+1; END IF;
 END LOOP;
 -- Its usage-limit move ends with it: nothing continues or moves an archived thread, and its lead hears of it no more.
 UPDATE model_moves SET state='superseded',reason=v_why,updated_at=now()
 WHERE connection_id=p_connection AND thread=p_thread AND state IN ('waiting','sent');
 GET DIAGNOSTICS moves=ROW_COUNT;
 RETURN jsonb_build_object('leads',leads,'withdrawn',withdrawn,'claims',claims,'ready',ready,'moves',moves);
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION agent_archive_end(uuid,uuid,text,uuid[],text[],text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 REVOKE ALL ON FUNCTION agent_archive_end(uuid,uuid,text,uuid[],text[],text) FROM PUBLIC;
END $$;

-- What it found, so a rehearsal can be checked by eye: the sessions Rhythm observes, how many open leads and live claims
-- an archive would end now, and the verbs agent actions take. It changes no row.
DO $$ DECLARE sessions bigint; leads bigint; claims bigint; verbs integer; BEGIN
 SELECT count(*) INTO sessions FROM agent_threads WHERE gone_at IS NULL AND NOT archived;
 SELECT count(*) INTO leads FROM dispatch_leads WHERE state<>'closed' AND thread IS NOT NULL;
 SELECT count(*) INTO claims FROM memory_work_claims WHERE expires_at>now();
 SELECT count(*) INTO verbs FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='agent_actions'::regclass AND conname='agent_actions_verb_check')),'''([a-z_]+)''','g');
 RAISE NOTICE 'agent archive: % session(s) observed; an archive would end % open lead(s) with a thread and at most % live claim(s); agent actions take % verbs, archive, unarchive and fresh among them',
   sessions,leads,claims,verbs;
END $$;
