-- A project's rules take a pin for its workers, beside the one for its leads (docs/dev/model-pool.md, Picking;
-- docs/dev/dispatch.md, The settings of each T3). A worker's target came from its ticket's pin tag alone, so a project
-- whose leads run on one account had its workers start on the pool's first target and moved back there when idle. The
-- worker pin is kept in the project's rules as `worker` (as the lead pin is `lead`): the engine names it in the brief and
-- each arrival for a ticket with no pin of its own, and moves the project's workers by it.
--
-- 1. dispatch_set_rules: 109's body line for line, but it takes p_worker last (null keeps the worker pin, an empty text
--    clears it, else model:<name>[@effort] or model-require:<name>[@effort], checked as the lead pin is), and a page sets
--    it where it may set the lead pin. p_worker defaults to null, so a call with 109's seven arguments (an engine of the
--    release before, a page of it) is the same call as before and changes no worker pin.
--
-- The function is dropped and made again rather than replaced: an argument added is a new function to PostgreSQL, and two
-- beside each other would make every seven-argument call ambiguous. Nothing in the database calls it; the engine calls it
-- by name. It needs 109 (dispatch_page_allowed, dispatch_page_project) and nothing after it. Nothing needs dispatch paused.

DO $$ BEGIN
 IF to_regprocedure('dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text,text)') IS NOT NULL THEN
   RAISE EXCEPTION 'dispatch_set_rules takes a worker pin already: migration 128 has run, tell the maintainers'; END IF;
 IF to_regprocedure('dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text)') IS NULL OR to_regprocedure('dispatch_page_allowed(uuid,uuid)') IS NULL
   OR to_regprocedure('dispatch_page_project(uuid,uuid)') IS NULL THEN
   RAISE EXCEPTION 'Migration 128 follows 109 (a page may change a project''s rules): upgrade to it first'; END IF;
 IF (SELECT prosrc FROM pg_proc WHERE oid=to_regprocedure('dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text)')) !~ 'dispatch_page_project' THEN
   RAISE EXCEPTION 'dispatch_set_rules is not the function migration 109 made: tell the maintainers'; END IF;
END $$;

-- Keep the first complete observed target even across restarts and before a worker claims its lane. On upgrade the
-- recorded first turn is the best baseline available. Where it is missing, start tracking from the current observation.
ALTER TABLE agent_threads ADD COLUMN first_provider text, ADD COLUMN first_model text, ADD COLUMN worker_launch_checked boolean NOT NULL DEFAULT false,
  ADD CHECK ((first_provider IS NULL) = (first_model IS NULL));
UPDATE agent_threads t SET first_provider=r.provider,first_model=r.model
  FROM agent_turns r WHERE (t.connection_id,t.thread_id)=(r.connection_id,r.thread_id) AND r.ordinal=1
    AND r.provider IS NOT NULL AND r.model IS NOT NULL;

-- A first turn on the recorded source proves that an off-target launch was a later switch in T3. Keep the event, time
-- and targets; as an outside switch it no longer supplies a reason to move back. No guess for a missing first turn.
UPDATE model_moves m SET why='outside',reason='Switched by hand in T3.'
  FROM agent_threads t WHERE (m.connection_id,m.thread)=(t.connection_id,t.thread_id)
    AND m.role='worker' AND m.why='launch' AND m.state='done'
    AND (m.from_instance,m.from_model)=(t.first_provider,t.first_model)
    AND (m.to_instance,m.to_model)<>(t.first_provider,t.first_model);
UPDATE agent_threads SET first_provider=provider,first_model=model
  WHERE first_provider IS NULL AND provider IS NOT NULL AND model IS NOT NULL;

DROP FUNCTION dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text);

-- 109's body. The one change: p_worker, the pin of the project's workers, checked, kept and cleared as p_lead is, and a
-- page sets it as it sets the lead pin.
CREATE FUNCTION dispatch_set_rules(p_principal uuid,p_connection uuid,p_project uuid,p_ship boolean,p_auto text[],p_lead text,p_mode text,
  p_worker text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k dispatch_settings; rules jsonb; withdrawn integer:=0; who text; reason text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing dispatch settings is not available to this login' USING ERRCODE='42501'; END IF;
 who:=CASE WHEN principal_has_role(p_principal,ARRAY['system']) AND EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled
     AND role='system' AND name='dispatch-operator') THEN 'operator' END;
 IF who IS NULL THEN
   IF p_auto IS NOT NULL OR p_mode IS NOT NULL THEN
     RAISE EXCEPTION 'Auto-approval and the permission mode are set on the engine''s host: rhythm dispatch rules <project>' USING ERRCODE='42501'; END IF;
   reason:=dispatch_page_allowed(p_principal,p_connection);
   IF reason IS NOT NULL THEN RAISE EXCEPTION '%',reason USING ERRCODE='42501'; END IF;
   who:='page';
 END IF;
 IF p_project IS NULL OR NOT EXISTS(SELECT 1 FROM memory_projects WHERE id=p_project) THEN
   RAISE EXCEPTION 'No such project' USING ERRCODE='22023'; END IF;
 IF who='page' THEN
   reason:=dispatch_page_project(p_project,p_connection);
   IF reason IS NOT NULL THEN RAISE EXCEPTION '%',reason USING ERRCODE='42501'; END IF;
 END IF;
 IF p_auto IS NOT NULL AND EXISTS(SELECT 1 FROM unnest(p_auto) t WHERE t IS NULL OR t NOT IN ('task','bug','feature','improvement')) THEN
   RAISE EXCEPTION 'Auto-approval lists task, bug, feature or improvement' USING ERRCODE='22023'; END IF;
 IF p_lead IS NOT NULL AND p_lead<>'' AND p_lead !~ '^model(-require)?:[a-z0-9][a-z0-9-]{0,39}(@[a-z]{1,20})?$' THEN
   RAISE EXCEPTION 'A lead pin is model:<name>[@effort] or model-require:<name>[@effort]' USING ERRCODE='22023'; END IF;
 IF p_worker IS NOT NULL AND p_worker<>'' AND p_worker !~ '^model(-require)?:[a-z0-9][a-z0-9-]{0,39}(@[a-z]{1,20})?$' THEN
   RAISE EXCEPTION 'A worker pin is model:<name>[@effort] or model-require:<name>[@effort]' USING ERRCODE='22023'; END IF;
 IF p_mode IS NOT NULL AND p_mode<>'' AND p_mode NOT IN ('approval-required','auto-accept-edits','auto','full-access') THEN
   RAISE EXCEPTION 'A permission mode is approval-required, auto-accept-edits, auto or full-access' USING ERRCODE='22023'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||p_connection::text,0));
 SELECT * INTO k FROM dispatch_settings WHERE connection_id=p_connection FOR UPDATE;
 IF k.connection_id IS NULL THEN
   RAISE EXCEPTION 'Dispatch is not configured for this T3: rhythm dispatch configure --connection <id> sets it up' USING ERRCODE='22023'; END IF;
 IF EXISTS(SELECT 1 FROM dispatch_settings o WHERE o.connection_id<>p_connection AND o.project_rules ? p_project::text) THEN
   RAISE EXCEPTION 'This project''s rules are kept with another T3: change them there' USING ERRCODE='22023'; END IF;
 rules:=coalesce(k.project_rules->(p_project::text),'{}'::jsonb);
 IF p_ship IS NOT NULL THEN rules:=rules||jsonb_build_object('ship',p_ship); END IF;
 IF p_auto IS NOT NULL THEN rules:=rules||jsonb_build_object('autoApprove',to_jsonb(ARRAY(SELECT DISTINCT t FROM unnest(p_auto) t ORDER BY 1))); END IF;
 IF p_lead IS NOT NULL THEN rules:=CASE WHEN p_lead='' THEN rules-'lead' ELSE rules||jsonb_build_object('lead',p_lead) END; END IF;
 IF p_worker IS NOT NULL THEN rules:=CASE WHEN p_worker='' THEN rules-'worker' ELSE rules||jsonb_build_object('worker',p_worker) END; END IF;
 IF p_mode IS NOT NULL THEN rules:=CASE WHEN p_mode='' THEN rules-'mode' ELSE rules||jsonb_build_object('mode',p_mode) END; END IF;
 UPDATE dispatch_settings SET project_rules=CASE WHEN rules='{}'::jsonb THEN project_rules-(p_project::text)
   ELSE project_rules||jsonb_build_object(p_project::text,rules) END WHERE connection_id=p_connection;
 IF p_auto IS NOT NULL THEN
   UPDATE work_approvals a SET withdrawn_at=clock_timestamp(),withdrawn_by=p_principal,withdrawn_how='rule'
   FROM memory_work w
   WHERE a.source='standing' AND a.withdrawn_at IS NULL AND a.project_id=p_project AND w.memory_id=a.ticket
     AND NOT (w.work_type=ANY(p_auto)) AND (memory_work_claim(a.ticket)).claim_id IS NULL AND a.lead IS NULL AND a.handed_at IS NULL;
   GET DIAGNOSTICS withdrawn=ROW_COUNT;
 END IF;
 INSERT INTO dispatch_log(principal_id,event,mode,connection_id,detail)
 VALUES(p_principal,'rules',k.mode,p_connection,jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn,'by',who));
 RETURN jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn);
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 REVOKE ALL ON FUNCTION dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text,text) FROM PUBLIC;
END $$;

-- What it found, so a rehearsal can be checked by eye: the projects whose rules pin their leads (none pins its workers yet).
DO $$ DECLARE leads bigint; BEGIN
 SELECT count(*) INTO leads FROM dispatch_settings s CROSS JOIN LATERAL jsonb_each(s.project_rules) r WHERE r.value ? 'lead';
 RAISE NOTICE 'worker pins: % project(s) pin their leads; none pins its workers until rhythm dispatch rules <project> --worker <pin> sets one',leads;
END $$;
