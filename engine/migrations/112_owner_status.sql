-- A person's own change of a ticket on Projects (docs/dev/agent-team.md, Projects; docs/dev/work-layer.md, Status by
-- evidence): its status set by hand (Backlog, Ready, Active, Review, Done, Cancelled; Not needed is Cancelled with its
-- line), or the ticket moved to the trash. A person's change always goes through, on any ticket the reader may change,
-- work dispatch holds included: before it the card says what it ends, and the change ends that work in the same
-- transaction. No table changes; seven functions, and one replaced:
--
-- 1. work_owner_state_checks(ticket): the checks a person's change closes: every check on the ticket still unanswered and
--    not superseded (a ship check, a lead's check, the person's check of outside work), a carried one only while it is
--    its ticket's current outcome.
-- 2. work_owner_state_cover(check, ticket): the ticket a check is raised on again when a change of this ticket closes it,
--    or null: a lane's ship check covers the lane's other tickets verified in Review, and the person's check of outside
--    work the other tickets of its closing report still in Review; the first of them by id. Any other check covers its
--    own ticket only.
-- 3. work_owner_state_ends(ticket): what a change would end now, for the card: {ends, warning, pieces}. ends names each:
--    lead (its approval in force was handed to a lead that is open), dispatch (handed to a lead before, none open now),
--    approval (in force and never handed: Done, Cancelled and Delete withdraw it, any other change leaves it), claim (a
--    live claim that is not its lead's own dispatched one) and check (a check under Needs you on it). warning says the
--    first four but approval in Rhythm's words; pieces says how many pieces of a ticket that stops at Review are still
--    open. Never a ticket's words, never a claim's id.
-- 4. work_owner_state_refusal(principal, ticket): why this reader may not change the ticket from a page, or null. The
--    projects feed's cards carry it (work.status), and the two writes refuse in the same words.
-- 5. work_owner_state_end(principal, ticket, final, reason, client): ends that work as rhythm dispatch end <ticket> ends a
--    dispatched ticket: an approval in force that was ever handed to a lead (with final, one never handed too) withdrawn
--    as the owner's, so 106's trigger tells its lead once, its untold notices closed and dispatch's log recording ended
--    with the reason; any live claim ended (work_released, cause person); the open checks closed by one receipt of the
--    engine's that supersedes them, and a closed check that covers other tickets raised again, the same check, on one of
--    them, so nothing is left waiting without a check. No definer: the two writes below call it.
-- 6. work_owner_state(principal, ticket, revision, state, summary): only the app's login (a person at the page; the AI
--    clients' harness login has no page write), at the revision the page read, else refused in the words above; a state
--    the ticket has already answers unchanged and ends nothing. Else the work ends, then update_memory_work sets the state
--    as the app channel (history: work_changed, client "Projects status"), with the summary for Done or Cancelled. Going
--    back to Backlog or Ready, the ticket is nobody's: an agent's assignee goes once no live claim and no approval in force
--    remain, and the ticket leaves its open lane (a lane left with no ticket open finishes), so Good to go, dispatch and a
--    new claim on a branch of its own take it again.
-- 7. work_owner_state_delete(principal, ticket, revision): the same refusals and the same end, then the ticket cancelled
--    as Cancelled cancels one (summary "Deleted from Projects"; one already Done or Cancelled keeps its state), so a lane,
--    a check or a lead reading it sees a cancelled ticket, then forget_memory puts it in the trash with its links (the
--    app's forget: Memories brings it back, Cancelled, for 14 days).
-- 8. work_open_ship_check, replaced (migration 102's body, line for line, and one line more): a ship check a receipt
--    superseded is no longer its lane's open check, as for every other reading of a check, so the next verification in
--    the lane raises a new one.
--
-- It follows migration 111 (the owner's Close), which stays as it is. Nothing needs dispatch paused: a pass beside a change
-- waits on the ticket's lock, and the change tells a lead through dispatch's own notices.

DO $$ BEGIN
 IF to_regprocedure('work_owner_close(uuid,uuid,integer,text)') IS NULL THEN
   RAISE EXCEPTION 'Migration 112 follows 111 (the owner''s Close): upgrade to it first'; END IF;
 IF to_regprocedure('work_owner_state_checks(uuid)') IS NOT NULL OR to_regprocedure('work_owner_state_ends(uuid)') IS NOT NULL
   OR to_regprocedure('work_owner_state_refusal(uuid,uuid)') IS NOT NULL OR to_regprocedure('work_owner_state_cover(uuid,uuid)') IS NOT NULL
   OR to_regprocedure('work_owner_state_end(uuid,uuid,boolean,text,text)') IS NOT NULL
   OR to_regprocedure('work_owner_state(uuid,uuid,integer,text,text)') IS NOT NULL
   OR to_regprocedure('work_owner_state_delete(uuid,uuid,integer)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 112 has run in part: tell the maintainers'; END IF;
END $$;

-- For the NOTICE below: the ship checks a receipt superseded that are still their lane's open check before the
-- replacement (afterwards none is), kept for this transaction only.
DO $$ BEGIN
 PERFORM set_config('rhythm.owner_status_superseded',(SELECT count(*) FROM work_receipts r WHERE r.kind='check' AND r.source='engine'
   AND r.lead_thread IS NULL AND r.answer IS NULL AND (work_open_ship_check(r.lane,r.ticket)).id=r.id
   AND EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=r.ticket AND s.detail->'supersedes' ? r.id::text))::text,true);
END $$;

CREATE FUNCTION work_owner_state_checks(p_ticket uuid) RETURNS SETOF work_receipts LANGUAGE sql STABLE AS $$
 SELECT r.* FROM work_receipts r WHERE r.ticket=p_ticket AND r.kind='check' AND r.answer IS NULL
   AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=r.ticket AND s.detail->'supersedes' ? r.id::text)
   AND (r.source<>'carried' OR EXISTS(SELECT 1 FROM work_current_outcomes o WHERE o.item=r.ticket AND o.outcome=r.id))
$$;

-- The ticket a closed check is raised on again, or null. A lane's ship check covers what its Mark completed moves
-- (work_answer_check, migration 110): the lane's tickets in Review verified in the lane since their newest closing report,
-- none that stops at Review. The person's check of outside work covers its closing report's tickets still in Review and
-- not closed again since. Never the ticket the change is of.
CREATE FUNCTION work_owner_state_cover(p_check uuid,p_ticket uuid) RETURNS uuid LANGUAGE plpgsql STABLE AS $$
DECLARE q work_receipts; t uuid;
BEGIN
 SELECT * INTO q FROM work_receipts WHERE id=p_check;
 IF q.kind='check' AND q.source='engine' AND q.lead_thread IS NULL AND q.lane IS NOT NULL THEN
   SELECT u.id INTO t FROM work_lanes ln CROSS JOIN unnest(ln.tickets) AS u(id)
   WHERE ln.id=q.lane AND u.id<>p_ticket AND memory_work_listed(u.id)
     AND EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=u.id AND w.state='review') AND NOT coalesce(work_stops_at_review(u.id),false)
     AND EXISTS(SELECT 1 FROM work_receipts v WHERE v.ticket=u.id AND v.outcome_kind='verified' AND v.lane=q.lane
       AND NOT EXISTS(SELECT 1 FROM work_receipts later WHERE later.ticket=u.id AND later.kind='closing' AND later.sequence>v.sequence))
   ORDER BY u.id LIMIT 1;
 ELSIF q.kind='check' AND q.source='outside' THEN
   SELECT y.ticket INTO t FROM work_receipts y
   WHERE y.report=(q.detail->'outside'->>'closing')::uuid AND y.kind='closing' AND y.ticket<>p_ticket AND memory_work_listed(y.ticket)
     AND EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=y.ticket AND w.state='review')
     AND NOT EXISTS(SELECT 1 FROM work_receipts later WHERE later.ticket=y.ticket AND later.kind='closing' AND later.sequence>y.sequence)
   ORDER BY y.ticket LIMIT 1;
 END IF;
 RETURN t;
END $$;

CREATE FUNCTION work_owner_state_ends(p_ticket uuid) RETURNS jsonb LANGUAGE plpgsql STABLE AS $$
DECLARE m memories; w memory_work; a work_approvals; c memory_work_claims; ends text[]:='{}'; words text[]:='{}';
 checks integer; shared integer; total integer; finished integer; pieces text;
BEGIN
 SELECT * INTO m FROM memories WHERE id=p_ticket;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket;
 IF w.memory_id IS NULL THEN RETURN NULL; END IF;
 -- The approval in force, as work_current_grant reads it: not withdrawn, given in the ticket's own project.
 SELECT x.* INTO a FROM work_approvals x WHERE x.ticket=p_ticket AND x.project_id=m.project_id AND x.withdrawn_at IS NULL;
 IF a.id IS NOT NULL AND a.handed_at IS NOT NULL THEN
   IF EXISTS(SELECT 1 FROM dispatch_leads l WHERE l.id=a.lead AND l.state<>'closed') THEN
     ends:=ends||'lead'::text;
     -- The lead hears of it at a wake, and wakes run only while dispatch is on there.
     words:=words||CASE WHEN EXISTS(SELECT 1 FROM dispatch_leads l JOIN dispatch_settings k ON k.connection_id=l.connection_id
         WHERE l.id=a.lead AND k.mode='on')
       THEN 'A lead is working on this ticket: changing it ends that work and tells the lead.'
       ELSE 'A lead is working on this ticket: changing it ends that work, and the lead is told when dispatch resumes.' END;
   ELSE
     ends:=ends||'dispatch'::text;
     words:=words||'Dispatch handed this ticket to a lead before: changing it ends its dispatch.'::text;
   END IF;
 ELSIF a.id IS NOT NULL THEN
   ends:=ends||'approval'::text;
 END IF;
 -- A live claim: the lead's own dispatched one is the work said above; any other is a session's.
 c:=memory_work_claim(p_ticket);
 IF c.memory_id IS NOT NULL AND NOT (c.label LIKE 'T3 dispatch/%' AND a.handed_at IS NOT NULL) THEN
   ends:=ends||'claim'::text;
   words:=words||format('A session is working on this ticket (%s): changing it ends its claim.',c.label);
 END IF;
 -- The checks Needs you shows on it (on a ticket in Ready, Active or Review); one a person closed the ticket over is
 -- closed by the change too, and not said.
 IF w.state IN ('ready','active','review') THEN
   SELECT count(*),count(*) FILTER (WHERE work_owner_state_cover(r.id,p_ticket) IS NOT NULL) INTO checks,shared
   FROM work_owner_state_checks(p_ticket) r;
   IF checks>0 THEN
     ends:=ends||'check'::text;
     words:=words||CASE WHEN checks=1 AND shared=0 THEN 'It waits for your check under Needs you: changing it closes that check.'
       WHEN checks=1 THEN 'It waits for your check under Needs you with other tickets: changing it closes that check here, and they keep it.'
       WHEN shared=0 THEN format('%s checks under Needs you wait on it: changing it closes them.',checks)
       ELSE format('%s checks under Needs you wait on it: changing it closes them here, and the other tickets they cover keep theirs.',checks) END;
   END IF;
 END IF;
 IF work_stops_at_review(p_ticket) THEN
   SELECT count(*),count(*) FILTER (WHERE d.state IN ('done','cancelled')) INTO total,finished FROM memory_work_depends(p_ticket) d;
   IF finished<total THEN
     pieces:=CASE WHEN total=1 THEN 'Its one piece is still open.'
       ELSE format('%s of its %s pieces %s still open.',total-finished,total,CASE WHEN total-finished=1 THEN 'is' ELSE 'are' END) END;
   END IF;
 END IF;
 RETURN jsonb_build_object('ends',to_jsonb(ends),'warning',nullif(array_to_string(words,' '),''),'pieces',pieces);
END $$;

CREATE FUNCTION work_owner_state_refusal(p_principal uuid,p_ticket uuid) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE m memories;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RETURN 'A person changes a ticket''s status from the app.'; END IF;
 SELECT * INTO m FROM memories WHERE id=p_ticket;
 IF m.id IS NULL OR NOT EXISTS(SELECT 1 FROM memory_work WHERE memory_id=m.id) THEN RETURN 'This memory is no work item.'; END IF;
 IF EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) THEN RETURN 'This ticket is in the trash: restore it in Memories first.'; END IF;
 IF m.hold IS NOT NULL THEN RETURN 'This ticket is held for review: it changes here once a person releases it.'; END IF;
 IF m.status='deprecated' THEN RETURN 'This ticket is marked wrong: set another status in Memories first if it is right after all.'; END IF;
 IF m.valid_until<=now() THEN RETURN 'This ticket has ended: it is history, not work to change.'; END IF;
 IF NOT memory_may_change(p_principal,m.subject_id,m.author_id,scopes_on()) THEN
   RETURN 'Only this ticket''s author or a Family admin changes it.'; END IF;
 RETURN NULL;
END $$;

CREATE FUNCTION work_owner_state_end(p_principal uuid,p_ticket uuid,p_final boolean,p_reason text,p_client text) RETURNS jsonb
LANGUAGE plpgsql AS $$
DECLARE m memories; a work_approvals; l dispatch_leads; checks uuid[]; withdrawn boolean:=false; handed boolean:=false;
 told boolean:=false; claim memory_work_claims; ended boolean; q work_receipts; t uuid; raised integer:=0; resumes boolean:=false;
BEGIN
 SELECT * INTO m FROM memories WHERE id=p_ticket;
 -- The checks first: a carried check is open only while its approval's lead follows the ticket.
 SELECT coalesce(array_agg(r.id ORDER BY r.sequence),'{}') INTO checks FROM work_owner_state_checks(p_ticket) r;
 claim:=memory_work_claim(p_ticket);
 SELECT x.* INTO a FROM work_approvals x WHERE x.ticket=p_ticket AND x.project_id=m.project_id AND x.withdrawn_at IS NULL FOR UPDATE;
 IF a.id IS NOT NULL AND (a.handed_at IS NOT NULL OR p_final) THEN
   SELECT * INTO l FROM dispatch_leads WHERE id=a.lead;
   handed:=a.handed_at IS NOT NULL;
   -- As dispatch_end_ticket (migration 106): its untold notices closed, then the approval withdrawn, which tells its lead
   -- (dispatch_approval_withdrawn, once a withdrawal), then ended in dispatch's log.
   UPDATE dispatch_log SET closed_at=now(),closed_by=p_principal WHERE kind='notice' AND ticket=p_ticket AND told_at IS NULL AND closed_at IS NULL;
   UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=p_principal,withdrawn_how='owner' WHERE id=a.id;
   INSERT INTO dispatch_log(principal_id,event,connection_id,ticket,lead,reason,detail)
   VALUES(p_principal,'ended',coalesce(l.connection_id,dispatch_connection_of(a.project_id)),p_ticket,a.lead,left(p_reason,300),
     jsonb_build_object('ticket',p_ticket,'approval',a.id));
   withdrawn:=true;
   told:=EXISTS(SELECT 1 FROM dispatch_log n WHERE n.kind='notice' AND n.key='withdrawn:'||a.id::text AND n.closed_at IS NULL);
   resumes:=NOT EXISTS(SELECT 1 FROM dispatch_settings k WHERE k.connection_id=l.connection_id AND k.mode='on');
 END IF;
 ended:=work_end_claim(p_principal,p_ticket,'person','app',p_client);
 IF cardinality(checks)>0 THEN
   INSERT INTO work_receipts(report,ticket,kind,outcome,detail,revision,principal_id,channel,client,source)
   VALUES(gen_random_uuid(),p_ticket,'receipt','A person changed this ticket by hand on Projects: the checks open on it are closed.',
     jsonb_build_object('supersedes',to_jsonb(checks::text[])),m.revision,p_principal,'app',p_client,'engine');
   -- A closed check that covers other tickets is raised again, the same check, on one of them (work_owner_state_cover), so
   -- they stay under Needs you and its Mark completed moves them as the first would have.
   FOR q IN SELECT r.* FROM work_receipts r WHERE r.id=ANY(checks) ORDER BY r.sequence LOOP
     t:=work_owner_state_cover(q.id,p_ticket);
     CONTINUE WHEN t IS NULL;
     INSERT INTO work_receipts(report,ticket,lane,kind,outcome,detail,for_person,revision,grant_id,lead_connection,lead_thread,
       claim_label,claimed_at,principal_id,channel,client,source)
     SELECT gen_random_uuid(),t,q.lane,'check',q.outcome,q.detail-'supersedes',q.for_person,x.revision,
       CASE WHEN q.source='engine' THEN work_current_grant(t) ELSE q.grant_id END,q.lead_connection,q.lead_thread,q.claim_label,
       q.claimed_at,p_principal,'app',p_client,q.source
     FROM memories x WHERE x.id=t;
     raised:=raised+1;
   END LOOP;
 END IF;
 RETURN jsonb_build_object('approvalWithdrawn',withdrawn,'handed',handed,'leadTold',told,'claimEnded',ended,
   'claim',CASE WHEN ended THEN claim.label END,'checksClosed',cardinality(checks),'checksRaised',raised,'whenResumed',told AND resumes);
END $$;

CREATE FUNCTION work_owner_state(p_principal uuid,p_ticket uuid,p_expected integer,p_state text,p_summary text) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; w memory_work; why text; ended jsonb; change jsonb; reply jsonb; final boolean; lane uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'A person changes a ticket''s status from the app' USING ERRCODE='42501'; END IF;
 -- Locked as update_memory_work locks them (the scopes setting, the memory, its work row), so nothing moves the ticket
 -- between the read of what it ends and the change.
 m:=memory_for_change(p_principal,p_ticket,NULL,lock_memory_scopes());
 SELECT * INTO w FROM memory_work WHERE memory_id=m.id FOR UPDATE;
 IF w.memory_id IS NULL THEN RAISE EXCEPTION 'This memory is no work item' USING ERRCODE='22023'; END IF;
 IF p_expected IS NULL OR p_expected<>m.revision THEN
   RAISE EXCEPTION 'The ticket changed since this page read it (revision % now). Reload, then change it again',m.revision USING ERRCODE='40001'; END IF;
 why:=work_owner_state_refusal(p_principal,m.id);
 IF why IS NOT NULL THEN RAISE EXCEPTION '%',why USING ERRCODE='22023'; END IF;
 IF p_state IS NULL OR p_state NOT IN ('backlog','ready','active','review','done','cancelled') THEN
   RAISE EXCEPTION 'state is backlog, ready, active, review, done or cancelled' USING ERRCODE='22023'; END IF;
 IF p_state=w.state THEN
   RETURN jsonb_build_object('id',m.id,'revision',m.revision,'state',w.state,'unchanged',true);
 END IF;
 final:=p_state IN ('done','cancelled');
 -- The summary is checked before anything ends: one line for Done or Cancelled, none for any other state.
 IF final THEN PERFORM memory_work_summary(p_summary);
 ELSIF p_summary IS NOT NULL THEN
   RAISE EXCEPTION 'A summary goes with Done or Cancelled: nothing was changed' USING ERRCODE='22023'; END IF;
 ended:=work_owner_state_end(p_principal,m.id,final,format('Set to %s on Projects.',initcap(p_state)),'Projects status');
 change:=jsonb_build_object('state',p_state);
 IF final THEN change:=change||jsonb_build_object('summary',p_summary); END IF;
 -- Back to Backlog or Ready, the ticket is nobody's: an agent's assignee goes once no live claim and no approval in force
 -- remain (whatever this change ended), so Good to go and dispatch take it again.
 IF p_state IN ('backlog','ready') AND w.assignee_label IS NOT NULL AND w.assignee_person IS NULL
   AND work_current_grant(m.id) IS NULL AND (memory_work_claim(m.id)).memory_id IS NULL THEN
   change:=change||jsonb_build_object('assignee',NULL);
 END IF;
 reply:=update_memory_work(p_principal,m.id,change,m.revision,'app','Projects status');
 -- And out of its open lane, so a new claim may open a lane of its own and it moves by update_work again; a lane left with
 -- no ticket still open finishes, as one whose every ticket is finished does.
 IF p_state IN ('backlog','ready') THEN
   UPDATE work_lanes l SET tickets=array_remove(l.tickets,m.id) WHERE l.state='open' AND l.tickets @> ARRAY[m.id] RETURNING l.id INTO lane;
   IF lane IS NOT NULL THEN
     UPDATE work_lanes l SET state='finished',closed_at=clock_timestamp() WHERE l.id=lane AND l.state='open'
       AND NOT EXISTS(SELECT 1 FROM unnest(l.tickets) x JOIN memory_work o ON o.memory_id=x WHERE o.state NOT IN ('done','cancelled'));
   END IF;
 END IF;
 RETURN reply||jsonb_build_object('ended',ended,'leftLane',lane IS NOT NULL);
END $$;

CREATE FUNCTION work_owner_state_delete(p_principal uuid,p_ticket uuid,p_expected integer) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; w memory_work; why text; ended jsonb; reply jsonb; cancelled boolean;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'A person changes a ticket''s status from the app' USING ERRCODE='42501'; END IF;
 m:=memory_for_change(p_principal,p_ticket,NULL,lock_memory_scopes());
 SELECT * INTO w FROM memory_work WHERE memory_id=m.id FOR UPDATE;
 IF w.memory_id IS NULL THEN RAISE EXCEPTION 'This memory is no work item' USING ERRCODE='22023'; END IF;
 IF p_expected IS NULL OR p_expected<>m.revision THEN
   RAISE EXCEPTION 'The ticket changed since this page read it (revision % now). Reload, then delete it again',m.revision USING ERRCODE='40001'; END IF;
 why:=work_owner_state_refusal(p_principal,m.id);
 IF why IS NOT NULL THEN RAISE EXCEPTION '%',why USING ERRCODE='22023'; END IF;
 ended:=work_owner_state_end(p_principal,m.id,true,'Deleted on Projects.','Projects status');
 -- Cancelled first, as Cancelled cancels one, so a lane, a check or a lead reading the ticket sees a cancelled ticket (a
 -- lane whose every ticket is finished closes); one already Done or Cancelled keeps its state. Then into the trash.
 cancelled:=w.state NOT IN ('done','cancelled');
 IF cancelled THEN
   PERFORM update_memory_work(p_principal,m.id,jsonb_build_object('state','cancelled','summary','Deleted from Projects'),m.revision,
     'app','Projects status');
 END IF;
 reply:=forget_memory(p_principal,m.id,(SELECT revision FROM memories WHERE id=m.id),'app','Projects status',NULL);
 RETURN reply||jsonb_build_object('ended',ended,'cancelled',cancelled,'trashDays',memory_trash_days());
END $$;

-- Migration 102's body, line for line, with one line more: a ship check a receipt superseded is not open.
CREATE OR REPLACE FUNCTION work_open_ship_check(p_lane uuid,p_ticket uuid) RETURNS work_receipts LANGUAGE sql STABLE AS $$
 SELECT r.* FROM work_receipts r WHERE r.kind='check' AND r.source='engine' AND r.lead_thread IS NULL AND r.answer IS NULL
   AND (p_lane IS NOT NULL AND r.lane=p_lane OR p_lane IS NULL AND r.lane IS NULL AND r.ticket=p_ticket)
   AND EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=r.ticket AND w.state IN ('ready','active','review'))
   AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=r.ticket AND s.detail->'supersedes' ? r.id::text)
 ORDER BY r.sequence DESC LIMIT 1
$$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_owner_state_checks(uuid)'::regprocedure,
  'work_owner_state_cover(uuid,uuid)'::regprocedure,
  'work_owner_state_ends(uuid)'::regprocedure,
  'work_owner_state_refusal(uuid,uuid)'::regprocedure,
  'work_owner_state_end(uuid,uuid,boolean,text,text)'::regprocedure,
  'work_owner_state(uuid,uuid,integer,text,text)'::regprocedure,
  'work_owner_state_delete(uuid,uuid,integer)'::regprocedure,
  'work_open_ship_check(uuid,uuid)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the work items listed now, how many of them a person's change would
-- end work on (each kind of work counted on its own), and the ship checks a receipt had superseded that counted as open
-- before this release and no longer do. It changes no row.
DO $$ DECLARE listed bigint; working bigint; leads bigint; handed bigint; claims bigint; checks bigint; BEGIN
 SELECT count(*),count(*) FILTER (WHERE jsonb_array_length((e->'ends')-'approval')>0),
   count(*) FILTER (WHERE e->'ends' ? 'lead'),count(*) FILTER (WHERE e->'ends' ? 'dispatch'),
   count(*) FILTER (WHERE e->'ends' ? 'claim'),count(*) FILTER (WHERE e->'ends' ? 'check')
 INTO listed,working,leads,handed,claims,checks
 FROM memory_work w CROSS JOIN LATERAL work_owner_state_ends(w.memory_id) e WHERE memory_work_listed(w.memory_id);
 RAISE NOTICE 'owner status: % work item(s) listed; a person''s change would end work on % of them (% a lead''s, % handed to a lead before, % a session''s claim, % with a check under Needs you); % superseded ship check(s) no longer count as open',
   listed,working,leads,handed,claims,checks,current_setting('rhythm.owner_status_superseded');
END $$;
