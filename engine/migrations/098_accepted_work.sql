-- An executor, a grant and the lead responsible for the outcome are different records.
-- Existing accepted native assignments already identify that lead, including a returned
-- assignment. An operator can register a previously accepted manual ticket individually.
ALTER TABLE pickup_control ADD COLUMN accountability boolean NOT NULL DEFAULT true;
CREATE TABLE pickup_manual_owners(
 item uuid PRIMARY KEY REFERENCES memory_work ON DELETE CASCADE,
 project uuid NOT NULL REFERENCES memory_projects ON DELETE CASCADE,
 connection_id uuid NOT NULL,
 thread text NOT NULL, reference text NOT NULL, registered_by uuid NOT NULL REFERENCES principals,
 registered_at timestamptz NOT NULL DEFAULT now()
);
CREATE VIEW pickup_work_owners AS
 SELECT DISTINCT ON (m.id) m.id AS item,p.slug AS project,o.connection_id,o.thread,o.assignment,o.grant_id
 FROM (
   SELECT a.item,a.project,a.connection_id,l.thread,a.id AS assignment,a.grant_id,1 AS rank,a.created_at
   FROM pickup_assignments a JOIN pickup_leads l ON l.id=a.lead_id
   WHERE l.thread IS NOT NULL AND (a.state<>'ended' OR a.outcome='returned')
    AND (a.state='bound' OR a.execution IS NOT NULL OR a.worker_thread IS NOT NULL)
    AND pickup_current_grant(a.item)=a.grant_id
   UNION ALL
   SELECT o.item,p.slug,o.connection_id,o.thread,a.id,a.grant_id,2,o.registered_at FROM pickup_manual_owners o
    JOIN memory_projects p ON p.id=o.project LEFT JOIN pickup_assignments a ON a.item=o.item AND a.state<>'ended'
   WHERE a.id IS NULL OR a.grant_id=pickup_current_grant(a.item) AND NOT EXISTS(SELECT 1 FROM pickup_leads l WHERE l.id=a.lead_id AND l.thread IS NOT NULL)
 ) o JOIN memories m ON m.id=o.item JOIN memory_projects p ON p.id=m.project_id AND p.slug=o.project
 JOIN pickup_control k ON k.connection_id=o.connection_id AND k.owner='native' AND k.accountability
 WHERE m.scope='shared' AND m.hold IS NULL AND NOT p.held AND p.status='active' AND memory_work_listed(m.id)
 ORDER BY m.id,o.rank,o.created_at DESC;

CREATE VIEW pickup_owner_gaps AS
 SELECT a.item,a.id AS assignment,a.grant_id,a.connection_id,k.supervisors[1] AS supervisor
 FROM pickup_assignments a JOIN memory_work w ON w.memory_id=a.item JOIN memories m ON m.id=a.item
 JOIN memory_projects p ON p.id=m.project_id AND p.slug=a.project
 JOIN pickup_control k ON k.connection_id=a.connection_id AND k.accountability AND k.owner='native'
 WHERE (a.state='bound' AND w.state IN ('backlog','active','ready','review')
     OR a.state='ended' AND a.outcome='returned' AND w.state IN ('active','ready','review'))
   AND a.grant_id=pickup_current_grant(a.item) AND m.scope='shared' AND m.hold IS NULL AND NOT p.held AND memory_work_listed(a.item)
   AND NOT EXISTS(SELECT 1 FROM pickup_work_owners o WHERE o.item=a.item);

CREATE TABLE pickup_work_outcomes(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), item uuid NOT NULL REFERENCES memory_work ON DELETE CASCADE,
 connection_id uuid NOT NULL, thread text NOT NULL, assignment uuid,
 revision integer NOT NULL, detail jsonb NOT NULL, actor uuid NOT NULL REFERENCES principals, written_at timestamptz NOT NULL DEFAULT now(),
 answer text, answered_by uuid REFERENCES principals, answered_at timestamptz,
 sequence bigint GENERATED ALWAYS AS IDENTITY, episode uuid NOT NULL, CHECK ((answer IS NULL)=(answered_by IS NULL) AND (answer IS NULL)=(answered_at IS NULL))
);
CREATE INDEX pickup_work_outcomes_current ON pickup_work_outcomes(item,sequence DESC);
CREATE VIEW pickup_current_outcomes AS
 SELECT o.*,d.id AS outcome,d.revision,d.detail,d.answer,d.answered_at,d.written_at,d.episode,
   coalesce(d.detail->>'kind'='verified' AND w.state='review' AND d.revision+1=m.revision
     AND (pickup_milestone(w.work_type,m.tags,m.content) OR w.work_type='feature' AND EXISTS(SELECT 1 FROM memory_work_depends(o.item)))
     AND NOT EXISTS(SELECT 1 FROM memory_work_waiting(o.item)),false) AS awaiting_closure
 FROM pickup_work_owners o JOIN memories m ON m.id=o.item JOIN memory_work w ON w.memory_id=o.item LEFT JOIN LATERAL (
   SELECT x.* FROM pickup_work_outcomes x WHERE x.item=o.item AND x.thread=o.thread AND x.connection_id=o.connection_id
     AND x.assignment IS NOT DISTINCT FROM o.assignment ORDER BY x.sequence DESC LIMIT 1
 ) d ON true;

-- Targeted notifications can belong to tracking-only work. No grant is minted for one.
ALTER TABLE pickup_receipts ADD COLUMN target_connection uuid REFERENCES connector_connections ON DELETE CASCADE,
 ADD COLUMN target_thread text, ADD COLUMN source_run text, ADD COLUMN outcome_id uuid,
 ALTER COLUMN grant_id DROP NOT NULL,
 ADD CHECK(grant_id IS NOT NULL OR (target_connection IS NOT NULL AND target_thread IS NOT NULL));
ALTER TABLE pickup_receipts DROP CONSTRAINT pickup_receipts_kind_check;
ALTER TABLE pickup_receipts ADD CHECK(kind IN
 ('verified','rework','decision','help','interrupted','review','withdrawn','followup','mode_capped','resume','limited','answered',
  'arrival','blocked','unblocked','missing_outcome','team_check','owner_answer','lead_escalation','missing_lead'));

-- The operator supplies the specific ticket, observed lead and approval reference.
-- An arbitrary claim label or ticket text never chooses a recipient or gives it approval.
CREATE FUNCTION pickup_register_owner(p_principal uuid, ticket uuid, expected integer, g integer, lead_thread text, ref text)
RETURNS void LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k pickup_control; m memories; w memory_work; p memory_projects; existing pickup_work_owners;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) OR NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled AND role='system' AND name='pickup-operator') THEN
   RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-projects-pickup',0));
 k:=pickup_fenced(g,false);
 IF EXISTS(SELECT 1 FROM pickup_legacy_writers() WHERE enabled) THEN
   RAISE EXCEPTION 'A legacy pickup writer is enabled' USING ERRCODE='22023'; END IF;
 SELECT * INTO m FROM memories WHERE id=ticket FOR UPDATE;
 SELECT * INTO w FROM memory_work WHERE memory_id=ticket FOR UPDATE;
 SELECT * INTO p FROM memory_projects WHERE id=m.project_id;
 IF NOT k.accountability OR k.mode='off' OR m.id IS NULL OR m.revision IS DISTINCT FROM expected OR m.scope<>'shared' OR m.hold IS NOT NULL
  OR NOT memory_work_listed(ticket) OR p.id IS NULL OR p.held OR p.status<>'active'
  OR NOT (w.state IN ('review','active') OR w.state='ready' AND EXISTS(
    SELECT 1 FROM memory_work_states s WHERE s.memory_id=ticket AND s.state IN ('active','review'))) THEN
   RAISE EXCEPTION 'Re-read the open, already accepted project ticket and its revision' USING ERRCODE='22023'; END IF;
 IF ref IS NULL OR length(btrim(ref)) NOT BETWEEN 1 AND 500 OR ref ~ '[[:cntrl:]]' OR NOT EXISTS(
   SELECT 1 FROM agent_threads t WHERE t.connection_id=k.connection_id AND t.thread_id=lead_thread AND t.collection=p.slug
    AND NOT t.archived AND NOT t.settled AND t.gone_at IS NULL AND t.observed_at>now()-interval '5 minutes') THEN
   RAISE EXCEPTION 'Name the observed project lead and the authorization reference' USING ERRCODE='22023'; END IF;
 SELECT * INTO existing FROM pickup_work_owners WHERE item=ticket;
 IF FOUND AND existing.thread=lead_thread THEN RETURN; END IF;
 IF existing.item IS NOT NULL OR EXISTS(SELECT 1 FROM pickup_assignments a WHERE a.item=ticket AND a.state<>'ended'
    AND NOT EXISTS(SELECT 1 FROM pickup_owner_gaps gap WHERE gap.assignment=a.id)) THEN
   RAISE EXCEPTION 'The existing assignment or accountable lead owns this ticket' USING ERRCODE='22023'; END IF;
 INSERT INTO pickup_manual_owners VALUES(ticket,p.id,k.connection_id,lead_thread,ref,p_principal,now());
END $$;

-- This helper locks the same memory as update_memory_work, append and human answers.
-- The runtime also checks field shapes and decision keys before it calls the function.
CREATE FUNCTION pickup_record_outcome(p_principal uuid,ticket uuid,expected integer,claim uuid,d jsonb,operator_write boolean)
RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; w memory_work; c memory_work_claims; o pickup_current_outcomes; n uuid; k text:=d->>'kind'; f text; fields text[]; check_name text;
BEGIN
 IF operator_write THEN
   IF NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled AND role='system' AND name='pickup-operator') THEN
     RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
   SELECT * INTO m FROM memories WHERE id=ticket FOR UPDATE;
 ELSE
   IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN RAISE EXCEPTION 'Work access required' USING ERRCODE='42501'; END IF;
   m:=memory_for_change(p_principal,ticket,expected,lock_memory_scopes());
 END IF;
 SELECT * INTO w FROM memory_work WHERE memory_id=ticket FOR UPDATE;
 SELECT * INTO o FROM pickup_current_outcomes WHERE item=ticket;
 IF expected IS NULL OR m.revision<>expected OR o.item IS NULL OR w.state IN ('done','cancelled','backlog') THEN
   RAISE EXCEPTION 'Re-read the open accepted ticket, its owner and its revision' USING ERRCODE='22023'; END IF;
 c:=memory_work_claim(ticket);
 IF (NOT operator_write AND (claim IS NULL OR c.claim_id IS DISTINCT FROM claim)) OR (operator_write AND c.claim_id IS NOT NULL) THEN
   RAISE EXCEPTION 'Only the live claim holder records outcomes. Reconciliation requires an unclaimed ticket' USING ERRCODE='22023',HINT='claimed'; END IF;
 IF operator_write AND k NOT IN ('person','team') THEN RAISE EXCEPTION 'Reconciliation records outstanding work only' USING ERRCODE='22023'; END IF;
 fields:=CASE k WHEN 'verified' THEN ARRAY['criterion','evidence'] WHEN 'team' THEN ARRAY['owner','action','trigger','checkAt']
   WHEN 'person' THEN ARRAY['owner','action','reason','resumes'] END;
 IF fields IS NULL OR jsonb_typeof(d)<>'object' OR length(d::text)>8000 THEN RAISE EXCEPTION 'Invalid work outcome' USING ERRCODE='22023'; END IF;
 FOREACH f IN ARRAY fields LOOP
   IF jsonb_typeof(d->f) IS DISTINCT FROM 'string' OR length(btrim(d->>f)) NOT BETWEEN 1 AND 800 OR d->>f ~ '[[:cntrl:]]' THEN
     RAISE EXCEPTION 'The outcome requires a single line for %',f USING ERRCODE='22023'; END IF;
 END LOOP;
 IF EXISTS(SELECT 1 FROM jsonb_object_keys(d) v WHERE v<>ALL(fields||ARRAY['kind','supersedes'])
    AND NOT(k='person' AND v IN ('options','commitment') OR k='verified' AND v='checks')) OR
    (d ? 'options' AND (jsonb_typeof(d->'options')<>'array' OR jsonb_array_length(d->'options') NOT BETWEEN 2 AND 4 OR EXISTS(
      SELECT 1 FROM jsonb_array_elements(d->'options') v WHERE jsonb_typeof(v)<>'string' OR length(btrim(v#>>'{}')) NOT BETWEEN 1 AND 160 OR v#>>'{}' ~ '[[:cntrl:]]'))) OR
    (d ? 'checks' AND jsonb_typeof(d->'checks')<>'object') OR (d ? 'supersedes' AND (jsonb_typeof(d->'supersedes')<>'array' OR EXISTS(
      SELECT 1 FROM jsonb_array_elements_text(d->'supersedes') v WHERE v !~ '^([0-9a-f]{8}|[0-9a-f-]{36})$'))) THEN
   RAISE EXCEPTION 'Invalid outcome fields, decision keys or choices' USING ERRCODE='22023'; END IF;
 IF d ? 'checks' AND EXISTS(SELECT 1 FROM jsonb_each(d->'checks') e WHERE length(btrim(e.key)) NOT BETWEEN 1 AND 160
    OR jsonb_typeof(e.value)<>'string' OR length(btrim(e.value#>>'{}')) NOT BETWEEN 1 AND 800 OR e.value#>>'{}' ~ '[[:cntrl:]]') THEN
   RAISE EXCEPTION 'Give a named destination and a single line of evidence for each check' USING ERRCODE='22023'; END IF;
 IF k='person' AND d->>'owner'<>'household' AND NOT EXISTS(SELECT 1 FROM subjects WHERE id=d->>'owner' AND kind='person' AND status='current') THEN
   RAISE EXCEPTION 'Name the person who can perform the action' USING ERRCODE='22023'; END IF;
 IF o.detail=d AND (operator_write OR o.answer IS NULL AND (k<>'verified' OR o.revision+1=m.revision)) THEN RETURN o.outcome; END IF;
 IF d ? 'commitment' AND NOT EXISTS(SELECT 1 FROM memories loop WHERE loop.id::text=d->>'commitment'
     AND loop.subject_id=m.subject_id AND loop.scope=m.scope AND memory_open_loop(loop.id)='out'
     AND (loop.author_id IS NULL OR loop.author_id=d->>'owner')) THEN
   RAISE EXCEPTION 'Name an existing open commitment of the same scope and owner' USING ERRCODE='22023'; END IF;
 IF operator_write AND o.outcome IS NOT NULL THEN RAISE EXCEPTION 'A current outcome already exists. Read it before changing it through the claim holder' USING ERRCODE='22023'; END IF;
 IF k='team' AND (d->>'checkAt' !~ '(Z|[+-][0-9]{2}:[0-9]{2})$' OR (d->>'checkAt')::timestamptz<=now()) THEN
   RAISE EXCEPTION 'Give a future check time with an offset for this trigger' USING ERRCODE='22023'; END IF;
 IF o.detail->>'kind'='person' AND o.answer IS NULL AND NOT coalesce(d->'supersedes' ? o.outcome::text,false) THEN
   RAISE EXCEPTION 'The personal action is outstanding. A replacement must explicitly supersede the obsolete ask' USING ERRCODE='22023'; END IF;
 IF k='verified' THEN
   IF position(d->>'criterion' in m.content)=0 OR EXISTS(SELECT 1 FROM memory_work_waiting(ticket)) OR
     (o.detail->>'kind'='person' AND o.answer IS NULL) THEN
     RAISE EXCEPTION 'Verify a criterion quoted from this ticket and resolve its outstanding dependencies and owner action' USING ERRCODE='22023'; END IF;
   FOR check_name IN SELECT DISTINCT btrim(v) FROM regexp_matches(m.content,'(?:^|\n)(?:\[Update [^]]+\]: )?Completion checks v1: *([^\r\n]+)','g') line
    CROSS JOIN LATERAL unnest(string_to_array(line[1],',')) v LOOP
     IF jsonb_typeof(d->'checks'->check_name) IS DISTINCT FROM 'string' OR length(btrim(d->'checks'->>check_name)) NOT BETWEEN 1 AND 800 THEN
       RAISE EXCEPTION 'Record destination evidence for the required check %',check_name USING ERRCODE='22023'; END IF;
   END LOOP;
 END IF;
 INSERT INTO pickup_work_outcomes(item,connection_id,thread,assignment,revision,detail,actor,episode)
 VALUES(ticket,o.connection_id,o.thread,o.assignment,expected,d,p_principal,
   CASE WHEN k='team' AND o.detail-'checkAt'=d-'checkAt' THEN o.episode ELSE gen_random_uuid() END) RETURNING id INTO n;
 RETURN n;
END $$;

-- Applies to the normal MCP, app and CLI state writer. Undo retains its historical semantics.
CREATE OR REPLACE FUNCTION update_memory_work(p_principal uuid,p_memory uuid,p_change jsonb,p_expected integer,p_channel text,p_client text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; channel text; m memories; w memory_work; c memory_work_claims; v_type text; v_state text; v_priority smallint;
 v_person text; v_label text; asg jsonb; v_summary text; before jsonb; after jsonb; fields text[]; ended boolean:=false;
 outcome jsonb:=p_change->'outcome'; recorded uuid; o pickup_current_outcomes; has_outcome boolean:=false;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501';
 END IF;
 scoped:=lock_memory_scopes();
 channel:=memory_channel(p_principal,p_channel,p_client);
 p_change:=p_change-'outcome';
 IF p_change IS NULL OR jsonb_typeof(p_change)<>'object'
   OR EXISTS(SELECT 1 FROM jsonb_object_keys(p_change) k WHERE k NOT IN ('type','state','priority','summary','assignee','claim'))
   OR NOT (p_change ? 'type' OR p_change ? 'state' OR p_change ? 'priority' OR p_change ? 'assignee')
   OR jsonb_typeof(coalesce(p_change->'type','""'::jsonb))<>'string' OR jsonb_typeof(coalesce(p_change->'state','""'::jsonb))<>'string'
   OR jsonb_typeof(coalesce(p_change->'priority','null'::jsonb)) NOT IN ('number','null')
   OR jsonb_typeof(coalesce(p_change->'assignee','null'::jsonb)) NOT IN ('string','null')
   OR jsonb_typeof(coalesce(p_change->'summary','null'::jsonb)) NOT IN ('string','null')
   OR jsonb_typeof(coalesce(p_change->'claim','null'::jsonb)) NOT IN ('string','null') THEN
   RAISE EXCEPTION 'A work change names a state, a type, a priority or an assignee, a summary when the state becomes done or cancelled, and the claim id when the item is claimed'
     USING ERRCODE='22023';
 END IF;
 m:=memory_for_change(p_principal,p_memory,p_expected,scoped);
 SELECT * INTO w FROM memory_work WHERE memory_id=m.id FOR UPDATE;
 IF NOT FOUND THEN
   RAISE EXCEPTION 'This memory is no work item: create_work with its id makes it one' USING ERRCODE='22023';
 END IF;
 IF m.hold IS NOT NULL THEN
   RAISE EXCEPTION 'A work item held for review changes only once a person releases it' USING ERRCODE='22023',HINT='held';
 END IF;
 IF m.status='deprecated' THEN
   RAISE EXCEPTION 'A memory marked wrong (deprecated) is on no work list: set another status first if it is right after all'
     USING ERRCODE='22023',HINT='retracted';
 END IF;
 IF m.valid_until<=now() THEN
   RAISE EXCEPTION 'This memory stopped being true at %: it is history, not work to do (clear valid_until, or undo, if it is true again)',
     to_char(m.valid_until AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') USING ERRCODE='22023';
 END IF;
 IF outcome IS NOT NULL THEN
   recorded:=pickup_record_outcome(p_principal,p_memory,p_expected,(p_change->>'claim')::uuid,outcome,false);
   SELECT revision=m.revision INTO has_outcome FROM pickup_work_outcomes WHERE id=recorded;
 END IF;
 IF p_change->>'state'='done' AND w.state<>'done' THEN
   IF EXISTS(SELECT 1 FROM pickup_owner_gaps WHERE item=m.id) THEN
     RAISE EXCEPTION 'Reconcile the missing accountable lead before verifying this accepted work' USING ERRCODE='22023'; END IF;
   SELECT * INTO o FROM pickup_current_outcomes WHERE item=m.id;
   IF FOUND THEN
     IF o.detail->>'kind' IS DISTINCT FROM 'verified' OR
       (NOT has_outcome AND o.revision+1<>m.revision) OR EXISTS(SELECT 1 FROM memory_work_waiting(m.id)) THEN
       RAISE EXCEPTION 'Accepted work needs current criterion and destination evidence in a verified outcome' USING ERRCODE='22023'; END IF;
     IF channel='mcp' AND (pickup_milestone(w.work_type,m.tags,m.content) OR w.work_type='feature' AND EXISTS(SELECT 1 FROM memory_work_depends(m.id))) THEN
       RAISE EXCEPTION 'The owner closes the verified milestone from Review' USING ERRCODE='22023'; END IF;
     recorded:=o.outcome;
   END IF;
 END IF;
 v_type:=coalesce(p_change->>'type',w.work_type);
 v_state:=coalesce(p_change->>'state',w.state);
 IF v_type NOT IN ('task','bug','feature','improvement') THEN
   RAISE EXCEPTION 'work_type is task, bug, feature or improvement' USING ERRCODE='22023';
 END IF;
 IF v_state NOT IN ('backlog','ready','active','review','done','cancelled') THEN
   RAISE EXCEPTION 'state is backlog, ready, active, review, done or cancelled' USING ERRCODE='22023';
 END IF;
 IF p_change ? 'priority' THEN
   IF p_change->>'priority' IS NOT NULL AND p_change->>'priority' !~ '^[1-4]$' THEN
     RAISE EXCEPTION 'priority is 1 (first) to 4 (last), or none' USING ERRCODE='22023';
   END IF;
   v_priority:=(p_change->>'priority')::smallint;
 ELSE
   v_priority:=w.priority;
 END IF;
 IF p_change ? 'assignee' THEN
   asg:=memory_work_assignee(p_change->>'assignee');
   v_person:=asg->>'person'; v_label:=asg->>'label';
 ELSE
   v_person:=w.assignee_person; v_label:=w.assignee_label;
 END IF;
 before:=memory_work_json(w.work_type,w.state,w.priority);
 after:=memory_work_json(v_type,v_state,v_priority);
 IF NOT has_outcome AND after=before AND v_person IS NOT DISTINCT FROM w.assignee_person AND v_label IS NOT DISTINCT FROM w.assignee_label THEN
   RETURN memory_reply(m,scoped)||jsonb_build_object('work',after,'before',before,
     'assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label),'changed','[]'::jsonb,'unchanged',true);
 END IF;
 -- A live claim holds the item's state: only its id moves it, through every channel.
 c:=memory_work_claim(m.id);
 IF v_state<>w.state AND c.memory_id IS NOT NULL AND c.claim_id::text IS DISTINCT FROM btrim(p_change->>'claim') THEN
   RAISE EXCEPTION 'This work item is claimed by % until %: only that claim moves its state. Change its type, priority or assignee, or ask its holder; a person can release the claim from the app',
     c.label,to_char(c.expires_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') USING ERRCODE='22023',HINT='claimed';
 END IF;
 IF v_state IN ('done','cancelled') AND v_state<>w.state THEN
   v_summary:=memory_work_summary(p_change->>'summary');
 ELSIF p_change->>'summary' IS NOT NULL THEN
   RAISE EXCEPTION 'A summary goes with a state that becomes done or cancelled: nothing was changed. Put other notes in the memory itself (append)'
     USING ERRCODE='22023';
 END IF;
 fields:=ARRAY(SELECT f FROM (VALUES ('work_outcome',has_outcome),('work_state',v_state<>w.state),('work_type',v_type<>w.work_type),
   ('work_priority',v_priority IS DISTINCT FROM w.priority),
   ('work_assignee',v_person IS DISTINCT FROM w.assignee_person OR v_label IS DISTINCT FROM w.assignee_label)) x(f,d) WHERE d);
 PERFORM memory_retire(m);
 UPDATE memories SET revision=revision+1,updated_at=greatest(now(),updated_at) WHERE id=m.id RETURNING * INTO m;
 UPDATE memory_work SET work_type=v_type,state=v_state,priority=v_priority,assignee_person=v_person,assignee_label=v_label WHERE memory_id=m.id;
 INSERT INTO memory_work_states(memory_id,revision,work_type,state,priority,assignee_person,assignee_label)
 VALUES(m.id,m.revision,v_type,v_state,v_priority,v_person,v_label);
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(m.id,m.subject_id,m.revision,'work_changed',p_principal,channel,p_client,
   jsonb_strip_nulls(jsonb_build_object('action','update','summary',v_summary,'outcome',recorded))
   ||jsonb_build_object('from',before||jsonb_strip_nulls(jsonb_build_object('assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label))),
     'to',after||jsonb_strip_nulls(jsonb_build_object('assignee',memory_work_assignee_json(v_person,v_label))),'fields',to_jsonb(fields)));
 -- Finished with its claim: the claim ends with the change.
 IF c.memory_id IS NOT NULL AND v_state IN ('done','cancelled') AND v_state<>w.state THEN
   DELETE FROM memory_work_claims WHERE memory_id=m.id;
   INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
   VALUES(m.id,m.subject_id,m.revision,'work_released',p_principal,channel,p_client,jsonb_build_object('label',c.label,'cause',v_state));
   ended:=true;
 END IF;
 RETURN memory_reply(m,scoped)||jsonb_build_object('work',after,'before',before,'summary',v_summary,
   'assignee',memory_work_assignee_json(v_person,v_label),'claimEnded',ended,'changed',to_jsonb(fields),'unchanged',false);
END $$;

CREATE FUNCTION pickup_answer_outcome(p_principal uuid,ticket uuid,request uuid,expected integer,choice text)
RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; o pickup_current_outcomes; label text; rev integer; idx integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'An authenticated person answers the request' USING ERRCODE='42501'; END IF;
 m:=memory_for_change(p_principal,ticket,NULL,lock_memory_scopes());
 SELECT * INTO o FROM pickup_current_outcomes WHERE item=ticket;
 IF o.outcome IS DISTINCT FROM request OR o.detail->>'kind' IS DISTINCT FROM 'person' OR NOT EXISTS(
    SELECT 1 FROM memory_work WHERE memory_id=ticket AND state IN ('ready','active','review')) THEN
   RAISE EXCEPTION 'This request is no longer current. Reload the ticket' USING ERRCODE='22023'; END IF;
 IF o.detail->>'owner'<>'household' AND o.detail->>'owner' IS DISTINCT FROM (SELECT person_id FROM principals WHERE id=p_principal) THEN
   RAISE EXCEPTION 'Sign in as the person named on this request' USING ERRCODE='42501'; END IF;
 IF choice NOT IN ('A','B','C','D') THEN RAISE EXCEPTION 'Choose one of the current options' USING ERRCODE='22023'; END IF;
 idx:=ascii(choice)-ascii('A');
 label:=CASE WHEN o.detail ? 'options' THEN o.detail->'options'->>idx WHEN choice='A' THEN 'Completed' END;
 IF label IS NULL THEN RAISE EXCEPTION 'Choose one of the current options' USING ERRCODE='22023'; END IF;
 IF o.answer IS NOT NULL THEN
   IF o.answer=choice AND EXISTS(SELECT 1 FROM pickup_work_outcomes WHERE id=request AND answered_by=p_principal) THEN RETURN m.revision; END IF;
   RAISE EXCEPTION 'This request already has an answer' USING ERRCODE='22023'; END IF;
 rev:=(append_memory(p_principal,ticket,'Work outcome answer: '||request||' | '||choice||': '||label,expected,'app','agent-team')->>'revision')::int;
 UPDATE pickup_work_outcomes SET answer=choice,answered_by=p_principal,answered_at=now() WHERE id=request;
 INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,summary,source,key,target_connection,target_thread,source_run,outcome_id)
 VALUES(o.assignment,ticket,o.grant_id,'owner_answer',rev,label,'person','owner-answer:'||request,o.connection_id,o.thread,
   (SELECT latest_run_id FROM agent_threads WHERE connection_id=o.connection_id AND thread_id=o.thread),request);
 RETURN rev;
END $$;
DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'pickup_register_owner(uuid,uuid,integer,integer,text,text)'::regprocedure,
  'pickup_record_outcome(uuid,uuid,integer,uuid,jsonb,boolean)'::regprocedure,
  'pickup_answer_outcome(uuid,uuid,uuid,integer,text)'::regprocedure,
  'update_memory_work(uuid,uuid,jsonb,integer,text,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- Direct table writes cannot impersonate a person or alter an outcome's author.
DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['pickup_manual_owners','pickup_work_outcomes']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
