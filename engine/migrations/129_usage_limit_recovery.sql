-- T3 can finish work on an account before the reset it previously predicted. A completed turn
-- ends only the automatic limits it disproves. Keep the time Rhythm observed each limit.
ALTER TABLE model_limits ADD COLUMN last_tried_at timestamptz;
ALTER TABLE model_limits DROP CONSTRAINT model_limits_until_from_check;
ALTER TABLE model_limits ADD CONSTRAINT model_limits_until_from_check
 CHECK(until_from IN ('notice','snooze','words','guess','owner','carried','run'));

-- Recalculate existing waits once so an old predicted reset cannot suppress the first retry.
UPDATE model_moves SET next_at=now()
 WHERE why='limit' AND state='waiting' AND until IS NOT NULL AND next_at>=until AND next_at>now();

CREATE FUNCTION model_limits_recover(p_principal uuid,p_connection uuid) RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE ended integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Only dispatch can reconcile observed usage' USING ERRCODE='42501'; END IF;
 UPDATE model_limits l SET until=now(),until_from='run',guesses=0
 WHERE l.connection_id=p_connection AND l.until>now() AND l.set_by<>'owner'
   AND EXISTS (SELECT 1 FROM agent_turns r
     WHERE r.connection_id=l.connection_id AND r.provider=l.instance AND r.status='completed'
       AND (l.model='*' OR l.model=r.executed_model)
       AND r.requested_at>l.observed_at AND r.completed_at>=r.requested_at AND r.completed_at<=now());
 GET DIAGNOSTICS ended=ROW_COUNT;
 IF ended>0 THEN
   -- Re-evaluate the pool and each thread's current pin, even when an old reset is days away.
   UPDATE model_moves SET next_at=now()
   WHERE connection_id=p_connection AND why='limit' AND state='waiting' AND until IS NOT NULL AND next_at>now();
 END IF;
 RETURN ended;
END $$;

-- Keep the limit in force for every other picker while one already-authorized stopped thread
-- tries a stale estimate. Lock both the instance-wide and the model-specific row, in fixed order.
CREATE FUNCTION model_limit_try(p_principal uuid,p_connection uuid,p_instance text,p_model text,p_interval interval)
RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE l model_limits%ROWTYPE; found_limit boolean:=false;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Only dispatch can retry an observed limit' USING ERRCODE='42501'; END IF;
 IF p_interval IS NULL OR p_interval<interval '1 hour' THEN
   RAISE EXCEPTION 'The retry interval must be at least one hour' USING ERRCODE='22023'; END IF;
 FOR l IN SELECT * FROM model_limits WHERE connection_id=p_connection AND instance=p_instance
   AND model IN (p_model,'*') AND until>now() ORDER BY model='*' FOR UPDATE LOOP
   found_limit:=true;
   IF l.set_by='owner' OR l.until_from NOT IN ('snooze','guess','carried')
     OR greatest(l.observed_at,l.last_tried_at)+p_interval>now() THEN RETURN false; END IF;
 END LOOP;
 IF NOT found_limit THEN RETURN false; END IF;
 UPDATE model_limits SET last_tried_at=now() WHERE connection_id=p_connection AND instance=p_instance
   AND model IN (p_model,'*') AND until>now();
 RETURN true;
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY['model_limits_recover(uuid,uuid)'::regprocedure,
   'model_limit_try(uuid,uuid,text,text,interval)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;
