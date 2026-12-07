SET CONSTRAINTS ALL IMMEDIATE;

-- Freeze the accounts eligible at the instant of upgrade. Keep old target names for ticket
-- pins, grants and already-bound workers. No account is inferred from a provider family.
CREATE FUNCTION dispatch_migrate_role(pool jsonb, pin text) RETURNS jsonb LANGUAGE plpgsql IMMUTABLE AS $$
DECLARE name text; t jsonb; required boolean; effort text;
BEGIN
 IF pin IS NULL THEN RETURN '{"source":"default","mode":"auto"}'; END IF;
 required:=pin LIKE 'model-require:%';
 name:=split_part(regexp_replace(pin,'^model(-require)?:',''),'@',1);
 SELECT x INTO t FROM jsonb_array_elements(pool->'targets') x WHERE x->>'name'=name LIMIT 1;
 effort:=coalesce(nullif(split_part(pin,'@',2),''),t->>'effort');
 IF required AND t IS NOT NULL THEN
   RETURN jsonb_strip_nulls(jsonb_build_object('source','account:'||(t->>'instance'),'mode','fixed','model',t->'model','effort',effort,'option',t->'option'));
 END IF;
 IF NOT required AND t IS NOT NULL AND EXISTS (SELECT FROM jsonb_array_elements(pool->'targets') a
         WHERE a->>'instance'=t->>'instance' AND NOT coalesce((a->>'pinOnly')::boolean,false))
    AND NOT EXISTS (SELECT FROM jsonb_array_elements(pool->'targets') a WHERE a->>'instance'<>t->>'instance'
         AND a->>'model'=t->>'model' AND NOT coalesce((a->>'pinOnly')::boolean,false)) THEN
   RETURN jsonb_strip_nulls(jsonb_build_object('source','default','mode','prefer','model',t->'model','effort',effort,'option',t->'option'));
 END IF;
 -- A family, a missing target, or a prefer pin that would introduce an account keeps the
 -- exact old order until the owner explicitly selects a replacement.
 RETURN jsonb_build_object('source','legacy','mode','auto','legacyPin',pin);
END $$;

CREATE FUNCTION dispatch_migrate_pools(pool jsonb) RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
 SELECT jsonb_build_object('defaultPool','Default','pools',jsonb_build_object('Default',coalesce(
    (SELECT jsonb_agg(jsonb_strip_nulls(jsonb_build_object('instance',member->'instance','model',member->'model',
      'effort',member->'effort','option',member->'option','reserve',reserve)) ORDER BY pos)
     FROM (SELECT DISTINCT ON (x->>'instance') x AS member,pos,
        coalesce((x->>'reserve')::boolean,false) OR coalesce(pool->'reserveInstances' ? (x->>'instance'),false) AS reserve
       FROM jsonb_array_elements(pool->'targets') WITH ORDINALITY a(x,pos)
       WHERE NOT coalesce((x->>'pinOnly')::boolean,false)
       ORDER BY x->>'instance',reserve,pos) members),'[]'::jsonb)),
    'orchestrator',dispatch_migrate_role(pool,pool->>'orchestrator'))
$$;
-- Keep the existing legacy document size check independently of the role settings.
DO $$ DECLARE old_name name;
BEGIN
 SELECT conname INTO STRICT old_name FROM pg_constraint
 WHERE conrelid='dispatch_settings'::regclass AND contype='c' AND conkey=ARRAY[(SELECT attnum FROM pg_attribute WHERE attrelid='dispatch_settings'::regclass AND attname='model_pool')];
 EXECUTE format('ALTER TABLE dispatch_settings DROP CONSTRAINT %I',old_name);
END $$;
ALTER TABLE dispatch_settings ADD CHECK (model_pool IS NULL OR jsonb_typeof(model_pool)='object'
 AND length((model_pool-'routing'-'legacyAuto'-'legacyImport')::text)<=16000);

-- Preserve the previous limit on the legacy project settings independently of the
-- new per-project role documents.
CREATE FUNCTION dispatch_legacy_project_rules(rules jsonb) RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
 SELECT coalesce(jsonb_object_agg(key,value-'leadRoute'-'workerRoute') FILTER (WHERE (value-'leadRoute'-'workerRoute')<>'{}'),'{}')
 FROM jsonb_each(rules)
$$;
DO $$ DECLARE old_name name;
BEGIN
 SELECT conname INTO STRICT old_name FROM pg_constraint
 WHERE conrelid='dispatch_settings'::regclass AND contype='c'
   AND conkey=ARRAY[(SELECT attnum FROM pg_attribute WHERE attrelid='dispatch_settings'::regclass AND attname='project_rules')];
 EXECUTE format('ALTER TABLE dispatch_settings DROP CONSTRAINT %I',old_name);
END $$;
ALTER TABLE dispatch_settings ADD CHECK (jsonb_typeof(project_rules)='object' AND length(dispatch_legacy_project_rules(project_rules)::text)<=16000);

CREATE FUNCTION dispatch_migrate_pool_document(pool jsonb) RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
 SELECT coalesce(pool,'{}')||jsonb_build_object('routing',dispatch_migrate_pools(pool),'legacyAuto',
    NOT EXISTS(SELECT FROM jsonb_array_elements(pool->'targets') t WHERE NOT coalesce((t->>'auto')::boolean,false)))
$$;
UPDATE dispatch_settings SET project_rules=coalesce((SELECT jsonb_object_agg(key,(value-'lead'-'worker')
    || CASE WHEN value ? 'lead' THEN jsonb_build_object('leadRoute',dispatch_migrate_role(model_pool,value->>'lead')) ELSE '{}'::jsonb END
    || CASE WHEN value ? 'worker' THEN jsonb_build_object('workerRoute',dispatch_migrate_role(model_pool,value->>'worker')) ELSE '{}'::jsonb END)
    FROM jsonb_each(project_rules)),'{}'),
 model_pool=dispatch_migrate_pool_document(model_pool);
ALTER TABLE dispatch_settings ALTER COLUMN model_pool SET DEFAULT '{"routing":{"defaultPool":"Default","pools":{"Default":[]},"orchestrator":{"source":"default","mode":"auto"}}}';
ALTER TABLE dispatch_leads ADD COLUMN model_choice jsonb, ADD COLUMN model_resolution jsonb;
ALTER TABLE work_approvals ADD COLUMN model_choice jsonb, ADD COLUMN model_resolution jsonb;
DO $$ DECLARE rule text;
BEGIN
 SELECT pg_get_expr(conbin,conrelid) INTO STRICT rule FROM pg_constraint
 WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check';
 ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check;
 EXECUTE 'ALTER TABLE dispatch_log ADD CONSTRAINT dispatch_log_event_check CHECK (event=''select'' OR '||rule||')';
END $$;

-- The engine login has no UPDATE on approvals. Only the authenticated decision of
-- the current lead may record these two fields on an unclaimed, approved ticket.
CREATE FUNCTION dispatch_worker_selection(p_principal uuid,t uuid,g uuid,l uuid,c uuid,actor text,b uuid,v jsonb)
RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE saved uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) OR NOT EXISTS (SELECT FROM principals WHERE id=p_principal AND name='dispatch') THEN
   RAISE EXCEPTION 'A verified dispatch decision is required' USING ERRCODE='42501'; END IF;
 PERFORM dispatch_lock_tickets(ARRAY[t]);
 UPDATE work_approvals a SET model_choice=CASE WHEN b IS NULL THEN v ELSE a.model_choice END,
   model_resolution=CASE WHEN b IS NOT NULL THEN v ELSE NULL END
 FROM dispatch_leads lead JOIN memories m ON m.project_id=lead.project_id
 WHERE a.ticket=t AND a.grant_id=g AND a.withdrawn_at IS NULL AND a.lead=l AND lead.id=l AND lead.thread=actor
   AND lead.connection_id=c AND lead.state='running' AND a.project_id=lead.project_id AND m.id=t
   AND m.scope='shared' AND m.subject_id='household' AND m.hold IS NULL AND memory_work_listed(t)
   AND (memory_work_claim(t)).claim_id IS NULL AND work_current_grant(t)=g
   AND (b IS NULL OR EXISTS (SELECT FROM dispatch_work_bindings bind WHERE bind.approval=a.id AND bind.id=b)) RETURNING a.id INTO saved;
 IF saved IS NOT NULL AND b IS NULL THEN DELETE FROM dispatch_work_bindings WHERE approval=saved; END IF;
 RETURN saved IS NOT NULL;
END $$;

-- A bound worker may continue its existing claim after an authorized in-place move.
-- Initial claims still require the exact assigned target. The latest move wins.
CREATE FUNCTION dispatch_claim_target(b dispatch_bound_work, cl uuid, provider text, model text)
RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN mv.to_instance=provider AND mv.to_model=model AND mv.why<>'outside' THEN mv.to_target END
 FROM dispatch_work_actions a
 JOIN LATERAL (SELECT m.to_instance,m.to_model,m.to_target,m.why FROM model_moves m
     WHERE m.connection_id=b.connection_id AND m.thread=b.worker AND m.state IN ('sent','done')
       AND m.created_at>=a.recorded_at ORDER BY m.created_at DESC LIMIT 1) mv ON true
 WHERE a.binding=b.id AND a.claim_id=cl AND a.operation='claim_work' AND a.answer IS NOT NULL
 ORDER BY a.recorded_at LIMIT 1
$$;

-- Newly offered models have stable generated names. For the old label and lane checks,
-- expose just this approval's checked binding alongside the old target aliases.
CREATE FUNCTION dispatch_role_pin_pool(pool jsonb,t uuid) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN pool ? 'routing' THEN coalesce((
   SELECT jsonb_set(pool,'{targets}',coalesce(pool->'targets','[]')||jsonb_build_array(
      a.model_resolution||jsonb_build_object('name',b.target)))
   FROM dispatch_bound_work b JOIN work_approvals a ON a.id=b.approval
   WHERE b.ticket=t AND a.model_resolution ? 'instance'
     AND NOT EXISTS(SELECT FROM jsonb_array_elements(pool->'targets') v WHERE v->>'name'=b.target)),pool)
 ELSE pool END
$$;

DO $$ DECLARE fn regprocedure; def text; anchor text;
BEGIN
 FOR fn,anchor IN VALUES ('dispatch_label_pin(uuid,text)'::regprocedure,'SELECT x INTO t FROM jsonb_array_elements('),
   ('work_lane_admits(uuid,uuid)'::regprocedure,'SELECT count(*),coalesce(bool_or(model_pin_admits(') LOOP
   def:=pg_get_functiondef(fn);
   IF strpos(def,anchor)=0 THEN RAISE EXCEPTION 'Unexpected function %',fn; END IF;
   EXECUTE replace(def,anchor,'pool:=dispatch_role_pin_pool(pool,p_ticket); '||anchor);
 END LOOP;
 fn:='dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text,text,text)'::regprocedure;
 def:=pg_get_functiondef(fn);
 anchor:='rules:=coalesce(k.project_rules';
 IF strpos(def,anchor)=0 THEN RAISE EXCEPTION 'Unexpected function %',fn; END IF;
 EXECUTE replace(def,anchor,$patch$IF k.model_pool ? 'routing' AND coalesce(k.model_pool->>'legacyImport','false')<>'true'
   AND (p_lead IS NOT NULL OR p_worker IS NOT NULL) THEN
   RAISE EXCEPTION 'Use dispatch routing to edit the account or model of a role.' USING ERRCODE='22023'; END IF;
 $patch$||anchor);
 FOREACH fn IN ARRAY ARRAY['dispatch_migrate_pool_document(jsonb)'::regprocedure,'dispatch_legacy_project_rules(jsonb)'::regprocedure,'dispatch_migrate_role(jsonb,text)'::regprocedure,'dispatch_migrate_pools(jsonb)'::regprocedure,
   'dispatch_worker_selection(uuid,uuid,uuid,uuid,uuid,text,uuid,jsonb)'::regprocedure,
   'dispatch_claim_target(dispatch_bound_work,uuid,text,text)'::regprocedure,'dispatch_role_pin_pool(jsonb,uuid)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- Keep every existing binding/proof check. Routed targets also include catalog models whose
-- stable name was never in the old target array. Recheck the exact settings snapshot used
-- by the engine against the rows locked by dispatch_work_execute.
DO $$ DECLARE def text; needle text;
BEGIN
 def:=pg_get_functiondef('dispatch_work_execute(uuid,uuid,jsonb,jsonb,text,text)'::regprocedure);
 needle:='IF run_target IS NULL OR (pin LIKE';
 IF strpos(def,needle)=0 THEN RAISE EXCEPTION 'Unexpected dispatch_work_execute definition'; END IF;
 EXECUTE replace(def,needle,$patch$IF pool ? 'routing' THEN
   IF (attestation->>'routedTarget' IS DISTINCT FROM b.target AND (attestation->>'routedTarget' IS NULL OR
       attestation->>'routedTarget' IS DISTINCT FROM dispatch_claim_target(b,coalesce(cl,(items->0->>'claim')::uuid),attestation->>'provider',attestation->>'model')))
      OR attestation->'routing' IS DISTINCT FROM pool->'routing'
      OR attestation->>'poolRevision' IS DISTINCT FROM coalesce(pool->>'savedAt','none')
      OR attestation->'roleRules' IS DISTINCT FROM coalesce(rules->(m.project_id::text),'{}'::jsonb)
      OR attestation->'ticketPins' IS DISTINCT FROM to_jsonb(ARRAY(SELECT x FROM unnest(m.tags) x WHERE x LIKE 'model:%' OR x LIKE 'model-require:%'))
   THEN RAISE EXCEPTION 'The assigned account or model is outside the current role. Read the ticket and its routing again.' USING ERRCODE='22023',HINT='pinned'; END IF;
 ELSIF run_target IS NULL OR (pin LIKE$patch$);
END $$;
