-- A lead's explicit assignment of one approval. A new assignment has a new id, even for the same worker.
CREATE TABLE dispatch_work_bindings(
 id uuid PRIMARY KEY, approval uuid NOT NULL UNIQUE REFERENCES work_approvals ON DELETE CASCADE,
 lead uuid NOT NULL REFERENCES dispatch_leads ON DELETE CASCADE, t3_project text NOT NULL, worker text NOT NULL, target text NOT NULL);
REVOKE ALL ON dispatch_work_bindings FROM PUBLIC;

-- Approvals and memories are protected. Their checked writers already have the rights to invalidate a binding.
CREATE FUNCTION dispatch_clear_work_binding() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 DELETE FROM dispatch_work_bindings WHERE approval=OLD.id;
 RETURN NEW;
END $$;
CREATE TRIGGER dispatch_clear_work_binding BEFORE UPDATE ON work_approvals FOR EACH ROW
 WHEN ((NEW.withdrawn_at,NEW.lead,NEW.grant_id,NEW.project_id,NEW.ticket) IS DISTINCT FROM
       (OLD.withdrawn_at,OLD.lead,OLD.grant_id,OLD.project_id,OLD.ticket)) EXECUTE FUNCTION dispatch_clear_work_binding();

CREATE FUNCTION dispatch_clear_moved_work_binding() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 DELETE FROM dispatch_work_bindings b USING work_approvals a WHERE a.ticket=OLD.id AND a.id=b.approval;
 RETURN NEW;
END $$;
CREATE TRIGGER dispatch_clear_moved_work_binding AFTER UPDATE OF subject_id,scope,project_id ON memories FOR EACH ROW
 WHEN ((OLD.subject_id,OLD.scope,OLD.project_id) IS DISTINCT FROM (NEW.subject_id,NEW.scope,NEW.project_id))
 EXECUTE FUNCTION dispatch_clear_moved_work_binding();

-- Durable provenance separate from the display label. Only the checked writer inserts an action. A row
-- in its own transaction also authorizes the nested claim guard's assignee update and the lane join.
CREATE TABLE dispatch_work_actions(
 nonce uuid PRIMARY KEY, transaction_id xid8 NOT NULL, ticket uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 binding uuid NOT NULL, grant_id uuid NOT NULL, worker text NOT NULL, worker_run text NOT NULL,
 principal_id uuid NOT NULL REFERENCES principals, operation text NOT NULL, claim_id uuid, report uuid,
 revision_before integer NOT NULL, revision_after integer, request_hash bytea NOT NULL, answer jsonb,
 recorded_at timestamptz NOT NULL DEFAULT now());
CREATE INDEX dispatch_work_actions_transaction ON dispatch_work_actions(transaction_id,ticket);
CREATE INDEX dispatch_work_actions_claim ON dispatch_work_actions(claim_id);
CREATE INDEX dispatch_work_actions_report ON dispatch_work_actions(report);
CREATE INDEX dispatch_work_actions_ticket ON dispatch_work_actions(ticket,revision_after);
REVOKE ALL ON dispatch_work_actions FROM PUBLIC;
DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['dispatch_work_bindings','dispatch_work_actions']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- A worker changing work state through a shared harness has no personal right to undo those revisions later.
DO $$ DECLARE fn regprocedure:='memory_own_changes(uuid,uuid,text,integer,integer,boolean)'::regprocedure; def text;
BEGIN
 def:=pg_get_functiondef(fn);
 IF position('IF NOT p_scoped' in def)=0 THEN RAISE EXCEPTION 'Unexpected memory_own_changes definition'; END IF;
 EXECUTE replace(def,'IF NOT p_scoped','IF EXISTS(SELECT 1 FROM dispatch_work_actions h WHERE h.ticket=p_memory
   AND h.revision_after>h.revision_before AND h.revision_after>p_after AND h.revision_before<p_current)
   OR NOT p_scoped');
END $$;

CREATE FUNCTION dispatch_assign_work(p_principal uuid,binding uuid,project uuid,conn uuid,lead_id uuid,actor text,
 t uuid,g uuid,thread_project text,worker_thread text,target_name text) RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE bound uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system'])
   OR NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND name='dispatch') THEN
   RAISE EXCEPTION 'A verified dispatch decision is required' USING ERRCODE='42501'; END IF;
 PERFORM dispatch_lock_tickets(ARRAY[t]);
 INSERT INTO dispatch_work_bindings(id,approval,lead,t3_project,worker,target)
 SELECT binding,a.id,l.id,thread_project,worker_thread,target_name FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead
 JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN memory_work w ON w.memory_id=m.id
 WHERE a.ticket=t AND a.grant_id=g AND a.withdrawn_at IS NULL AND l.thread=actor AND l.id=lead_id
   AND l.connection_id=conn AND l.project_id=project AND a.project_id=project AND l.state='running'
   AND m.subject_id='household' AND m.scope='shared' AND m.hold IS NULL AND memory_work_listed(m.id)
   AND w.state IN ('ready','active','review') AND (memory_work_claim(a.ticket)).claim_id IS NULL
 FOR UPDATE OF a
 ON CONFLICT(approval) DO UPDATE SET id=excluded.id,lead=excluded.lead,t3_project=excluded.t3_project,worker=excluded.worker,target=excluded.target
 RETURNING id INTO bound;
 RETURN bound;
END $$;

-- Only the five work writers use this variant. The general memory writer, including editing words, is unchanged.
-- memory_for_change still checks the caller's real read scope, locks the resource and tests the expected revision.
CREATE FUNCTION dispatch_work_for_change(p uuid,t uuid,revision integer,scoped boolean) RETURNS memories LANGUAGE plpgsql AS $$
BEGIN
 IF EXISTS(SELECT 1 FROM dispatch_work_actions WHERE transaction_id=pg_current_xact_id_if_assigned()
   AND ticket=t AND principal_id=p AND answer IS NULL) THEN
   RETURN memory_for_change(p,t,revision,false);
 END IF;
 RETURN memory_for_change(p,t,revision,scoped);
END $$;
DO $$ DECLARE fn regprocedure; def text;
BEGIN
 FOREACH fn IN ARRAY ARRAY['claim_memory_work(uuid,uuid,uuid,text,integer,text,text)'::regprocedure,
   'release_memory_work(uuid,uuid,uuid,text,text)'::regprocedure,'work_lane_join(uuid,uuid,text,uuid)'::regprocedure,
   'update_memory_work(uuid,uuid,jsonb,integer,text,text)'::regprocedure,'work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure] LOOP
   def:=pg_get_functiondef(fn);
   IF regexp_count(def, 'm:=memory_for_change\(')<>1 THEN RAISE EXCEPTION 'Unexpected work writer %',fn; END IF;
   EXECUTE replace(def,'m:=memory_for_change(','m:=dispatch_work_for_change(');
 END LOOP;
END $$;

CREATE VIEW dispatch_bound_work AS
 SELECT b.id,b.approval,b.worker,b.target,a.ticket,a.grant_id,l.connection_id,l.thread AS lead,b.t3_project,
   l.project_id
 FROM dispatch_work_bindings b JOIN work_approvals a ON a.id=b.approval AND a.lead=b.lead AND a.withdrawn_at IS NULL
 JOIN dispatch_leads l ON l.id=b.lead AND l.state='running' AND l.project_id=a.project_id
 JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id AND m.scope='shared' AND m.subject_id='household';

-- Existing clients and older store entry points still call the original SQL signatures. A bound claim
-- (including its receipt replay after withdrawal) must go through proof even when the login can edit the ticket.
CREATE FUNCTION dispatch_require_work_proof(p uuid,tickets uuid[],claims uuid[],rep uuid,channel text)
RETURNS void LANGUAGE plpgsql AS $$
BEGIN
 IF channel IS DISTINCT FROM 'mcp' THEN RETURN; END IF;
 PERFORM 1 FROM dispatch_settings s JOIN dispatch_leads l ON l.connection_id=s.connection_id
   JOIN work_approvals a ON a.lead=l.id WHERE a.ticket=ANY(tickets) AND a.withdrawn_at IS NULL
   ORDER BY s.connection_id FOR SHARE OF s;
 PERFORM 1 FROM resources r JOIN work_approvals a ON a.ticket=r.id WHERE a.ticket=ANY(tickets)
   AND a.withdrawn_at IS NULL AND r.provider='memory' AND r.relationship_snapshot IS NULL ORDER BY r.id FOR UPDATE OF r;
 PERFORM dispatch_lock_tickets(tickets);
 IF EXISTS(SELECT 1 FROM unnest(tickets) t WHERE
    (EXISTS(SELECT 1 FROM dispatch_bound_work b WHERE b.ticket=t) OR EXISTS(SELECT 1 FROM dispatch_work_actions h
       WHERE h.ticket=t AND (h.claim_id=ANY(claims) OR h.report=rep)))
    AND NOT EXISTS(SELECT 1 FROM dispatch_work_actions h WHERE h.transaction_id=pg_current_xact_id_if_assigned()
       AND h.ticket=t AND h.principal_id=p AND h.answer IS NULL)) THEN
   IF EXISTS(SELECT 1 FROM memories m WHERE m.id=ANY(tickets) AND NOT reads_subject(p,m.subject_id)) THEN
     RAISE EXCEPTION 'Unknown memory' USING ERRCODE='P0002'; END IF;
   RAISE EXCEPTION 'This operation requires its current assignment and confirmation from the worker thread.' USING ERRCODE='42501';
 END IF;
END $$;

DO $$ DECLARE fn regprocedure; def text; guard text; anchor text;
BEGIN
 FOR fn,anchor,guard IN VALUES
   ('claim_memory_work(uuid,uuid,uuid,text,integer,text,text)'::regprocedure,
    'v_label:=CASE WHEN p_label', 'PERFORM dispatch_require_work_proof(p_principal,ARRAY[p_memory],ARRAY[p_claim],NULL,channel);'),
   ('release_memory_work(uuid,uuid,uuid,text,text)'::regprocedure,
    'm:=dispatch_work_for_change(', 'PERFORM dispatch_require_work_proof(p_principal,ARRAY[p_memory],ARRAY[p_claim],NULL,channel);'),
   ('work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure,
    'PERFORM pg_advisory_xact_lock(hashtextextended(''work-report:',
    'PERFORM dispatch_require_work_proof(p_principal,tickets,ARRAY(SELECT (e->>''claim'')::uuid FROM jsonb_array_elements(p_items) e),p_report,channel);')
 LOOP
   def:=pg_get_functiondef(fn);
   IF position(anchor in def)=0 THEN RAISE EXCEPTION 'Unexpected work writer %',fn; END IF;
   EXECUTE replace(def,anchor,guard||chr(10)||' '||anchor);
 END LOOP;
END $$;

-- This is one normal work operation. Only the engine's read-back of the bound thread produces attestation.
-- Hold the grant, assignment, visibility and model policy through the write. Never substitute the author's login.
CREATE FUNCTION dispatch_work_execute(p_principal uuid,t uuid,action jsonb,attestation jsonb,channel text,client text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
<<work_call>>
DECLARE b dispatch_bound_work; op text:=action->>'op'; cl uuid:=(action->>'claim')::uuid;
 rev integer:=(action->>'revision')::integer; label text:=action->>'label'; branch text:=action->>'branch';
 rep uuid:=(action->>'report')::uuid; items jsonb:=action->'items'; body jsonb:=action->'body';
 involved uuid[]:=ARRAY[t]; answer jsonb; m memories; pool jsonb; rules jsonb; pin text; run_target jsonb;
 nonce uuid; lane work_lanes; bound_claim uuid; prior dispatch_work_actions;
BEGIN
 IF op NOT IN ('claim_work','report_work','release_work') OR op IS NULL THEN RAISE EXCEPTION 'Unknown work operation'; END IF;
 IF NOT principal_has_role(p_principal,ARRAY['harness']) OR attestation IS NULL
   OR memory_channel(p_principal,channel,client) IS DISTINCT FROM 'mcp' THEN
   RAISE EXCEPTION 'A verified worker call is required' USING ERRCODE='42501'; END IF;
 IF op='report_work' THEN involved:=ARRAY(SELECT (i->>'ticket')::uuid FROM jsonb_array_elements(items) i); END IF;
 PERFORM 1 FROM dispatch_settings s JOIN dispatch_bound_work v ON v.connection_id=s.connection_id
   WHERE v.ticket=t FOR SHARE OF s;
 PERFORM lock_memory_scopes();
 PERFORM 1 FROM resources r WHERE r.id=t AND r.provider='memory' AND r.relationship_snapshot IS NULL FOR UPDATE;
 SELECT * INTO m FROM memories WHERE id=t FOR UPDATE;
 IF m.id IS NULL OR m.scope<>'shared' OR m.subject_id<>'household' OR NOT reads_subject(p_principal,m.subject_id)
   OR NOT EXISTS(SELECT 1 FROM resources r WHERE r.id=t AND r.subject_id=m.subject_id AND r.scope=m.scope AND r.status='current'
     AND r.relationship_snapshot IS NULL AND r.provider='memory' AND (r.authorized_until IS NULL OR r.authorized_until>now()))
   OR EXISTS(SELECT 1 FROM memory_trash WHERE memory_id=t) THEN RAISE EXCEPTION 'Unknown memory' USING ERRCODE='P0002'; END IF;
 IF involved<>ARRAY[t] THEN RAISE EXCEPTION 'Report on each delegated ticket separately' USING ERRCODE='42501'; END IF;
 SELECT v.* INTO b FROM dispatch_bound_work v JOIN dispatch_settings s ON s.connection_id=v.connection_id
   JOIN connector_connections c ON c.id=v.connection_id
   JOIN memory_projects pr ON pr.id=v.project_id AND pr.subject_id='household' AND pr.status='active' AND NOT pr.held
   WHERE v.ticket=t AND v.project_id=m.project_id AND s.mode IN ('on','paused') AND c.mode='operate'
     AND c.settings->'projects'->v.t3_project->>'collection'=pr.slug
     AND c.disconnected_at IS NULL AND reads_subject(p_principal,c.subject_id)
   FOR SHARE OF v,s,c;
 IF b.id IS NULL OR work_current_grant(t) IS DISTINCT FROM b.grant_id THEN
   RAISE EXCEPTION 'This ticket has no current worker assignment. Ask its lead to check the grant and assign the worker.' USING ERRCODE='42501'; END IF;
 IF attestation IS NULL OR b.id IS DISTINCT FROM (attestation->>'binding')::uuid THEN
   RAISE EXCEPTION 'The assigned worker must confirm this operation from its own T3 thread.' USING ERRCODE='42501'; END IF;
 SELECT model_pool,project_rules INTO pool,rules FROM dispatch_settings WHERE connection_id=b.connection_id;
 SELECT x INTO run_target FROM jsonb_array_elements(pool->'targets') x
   WHERE x->>'name'=b.target AND x->>'instance'=attestation->>'provider' AND x->>'model'=attestation->>'model';
 SELECT x INTO pin FROM unnest(m.tags) x WHERE x LIKE 'model:%' OR x LIKE 'model-require:%' LIMIT 1;
 pin:=coalesce(pin,rules->(m.project_id::text)->>'worker');
 IF run_target IS NULL OR (pin LIKE 'model-require:%' AND NOT model_pin_admits(pool,split_part(substr(pin,15),'@',1),
     attestation->>'provider',attestation->>'model') AND NOT (b.worker=b.lead AND (SELECT state FROM memory_work WHERE memory_id=t)='review'
     AND (op<>'report_work' OR body ? 'verified' OR body ? 'merged'))) THEN
   RAISE EXCEPTION 'The assigned thread must run on the target permitted for this work' USING ERRCODE='22023',HINT='pinned'; END IF;
 IF op='claim_work' AND ((cl IS NULL AND (branch IS NULL OR label IS NULL)) OR
   (label IS NOT NULL AND (label NOT LIKE 'T3 dispatch/'||b.grant_id||'/%' OR right(label,length(b.target)+3)<>' - '||b.target))) THEN
   RAISE EXCEPTION 'Claim with the current dispatch grant, worker label, assigned target and lane branch' USING ERRCODE='22023'; END IF;
 IF op='report_work' THEN
   cl:=(items->0->>'claim')::uuid;
   IF (body ? 'verified' OR body ? 'merged') AND b.worker<>b.lead THEN
     RAISE EXCEPTION 'Only the accountable lead verifies or records a merge' USING ERRCODE='42501'; END IF;
   IF body ? 'merged' THEN
     SELECT l.* INTO lane FROM work_lanes l WHERE l.id=(work_lane_of(t)).id FOR UPDATE;
     IF lane.tickets IS DISTINCT FROM ARRAY[t] THEN RAISE EXCEPTION 'A ticket assignment cannot merge a lane containing other work' USING ERRCODE='42501'; END IF;
   END IF;
   IF body ? 'supersedes' AND EXISTS(SELECT 1 FROM jsonb_array_elements_text(body->'supersedes') x
      WHERE NOT EXISTS(SELECT 1 FROM work_receipts r WHERE r.ticket=t AND r.id::text=x)) THEN
     RAISE EXCEPTION 'A ticket assignment only retires checks of its own ticket' USING ERRCODE='42501'; END IF;
 END IF;
 IF cl IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dispatch_work_actions h WHERE h.binding=b.id AND h.worker=b.worker
     AND h.principal_id=p_principal AND h.ticket=t AND h.claim_id=cl AND h.operation='claim_work') THEN
   RAISE EXCEPTION 'Only the assigned worker and login that took this claim may use it' USING ERRCODE='42501'; END IF;
 nonce:=(attestation->>'nonce')::uuid;
 -- Recover a lost reply without rotating a live claim or performing a second write. A fresh challenge also
 -- recovers the original initial claim after a server restart, under the same binding, login and arguments.
 SELECT h.* INTO prior FROM dispatch_work_actions h WHERE h.binding=b.id AND h.principal_id=p_principal AND h.ticket=t
   AND h.request_hash=sha256(convert_to(action::text,'UTF8'))
   AND (h.nonce=(attestation->>'nonce')::uuid OR op='claim_work' AND cl IS NULL AND h.claim_id=(memory_work_claim(t)).claim_id)
   ORDER BY h.recorded_at DESC LIMIT 1;
 IF prior.nonce IS NOT NULL THEN
   IF op='claim_work' AND (memory_work_claim(t)).claim_id IS DISTINCT FROM prior.claim_id THEN
     RAISE EXCEPTION 'That claim has ended' USING ERRCODE='22023'; END IF;
   RETURN prior.answer||jsonb_build_object('replayed',true);
 END IF;
 INSERT INTO dispatch_work_actions(nonce,transaction_id,ticket,binding,grant_id,worker,worker_run,principal_id,operation,report,claim_id,revision_before,request_hash)
   VALUES(nonce,pg_current_xact_id(),t,b.id,b.grant_id,b.worker,attestation->>'run',p_principal,op,rep,cl,m.revision,sha256(convert_to(action::text,'UTF8')))
   ON CONFLICT DO NOTHING;
 IF NOT FOUND THEN RAISE EXCEPTION 'This confirmation was already used. Retry the operation without dispatch_proof.' USING ERRCODE='22023'; END IF;
 IF op='claim_work' THEN
   answer:=claim_memory_work(p_principal,t,cl,label,rev,channel,client);
   IF branch IS NOT NULL THEN PERFORM work_lane_join(p_principal,t,branch,NULL); answer:=answer||jsonb_build_object('lane',branch); END IF;
   bound_claim:=(answer->'claim'->>'id')::uuid;
   -- The dispatch claim trigger can save the assignee as another revision before the outer claim returns.
   SELECT answer||jsonb_build_object('revision',r.revision,'assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label))
     INTO answer FROM memories r JOIN memory_work w ON w.memory_id=r.id WHERE r.id=t;
   UPDATE dispatch_work_actions SET claim_id=bound_claim WHERE dispatch_work_actions.nonce=(attestation->>'nonce')::uuid;
   INSERT INTO dispatch_claim_threads(claim_id,memory_id,connection_id,thread,how,found_at)
     VALUES(bound_claim,t,b.connection_id,b.worker,'claimed',now()) ON CONFLICT(claim_id) DO NOTHING;
 ELSIF op='release_work' THEN answer:=release_memory_work(p_principal,t,cl,channel,client);
 ELSE answer:=work_report(p_principal,rep,items,action->>'kind',body,branch,channel,client);
 END IF;
 UPDATE dispatch_work_actions h SET answer=work_call.answer,revision_after=(SELECT revision FROM memories WHERE id=t)
 WHERE h.nonce=work_call.nonce;
 RETURN answer;
END $$;

-- The lead's assignment is an ordinary authenticated dispatch decision, with the same replay log.
DO $$ DECLARE rule text; fn regprocedure;
BEGIN
 SELECT pg_get_expr(conbin,conrelid) INTO STRICT rule FROM pg_constraint
 WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check';
 ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check;
 EXECUTE 'ALTER TABLE dispatch_log ADD CONSTRAINT dispatch_log_event_check CHECK (event=''assign'' OR '||rule||')';
 FOREACH fn IN ARRAY ARRAY['dispatch_work_for_change(uuid,uuid,integer,boolean)'::regprocedure,
   'dispatch_require_work_proof(uuid,uuid[],uuid[],uuid,text)'::regprocedure,'dispatch_clear_moved_work_binding()'::regprocedure,
   'dispatch_work_execute(uuid,uuid,jsonb,jsonb,text,text)'::regprocedure,'dispatch_clear_work_binding()'::regprocedure,
   'dispatch_assign_work(uuid,uuid,uuid,uuid,uuid,text,uuid,uuid,text,text,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;
