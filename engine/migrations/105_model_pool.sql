-- The model pool (docs/dev/model-pool.md): the owner's own ordered list of targets (a name, a T3 provider instance, a
-- model, an effort, and whether it is the reserve or used only when a pin names it), one list per T3. Every launch, move
-- and check picks the first target the rules allow that has usage; a thread stopped on a usage limit moves to the next
-- target and carries on in its own thread, and moves back when usage returns. Nothing about which models or accounts an
-- install has is written in the code.
--
-- 1. pickup_control.model_pool: the pool and the orchestrator's pin (NULL: no pool saved, the engine builds one from what
--    T3 lists, and writes its targets back here with "auto": true so the claim check below can read them).
--    pickup_control.model_offer: what that T3 last said it can run (orchestrator_capabilities, as the engine read it, with
--    when), so the operator's commands, which do not reach T3 themselves, check a pool against it.
-- 2. model_limits: which instance and model of one T3 is out of usage, and until when ('*' is every model of the
--    instance). model_moves: each change of a followed thread's model, from, to and why, and each stop Rhythm read. Both
--    change only through the functions below (checked_tables()).
-- 3. pickup_resumes and pickup_capacity are kept as history and refuse writes; their two-provider rule check goes. A
--    live usage limit and each thread still away from its model after a confirmed resume are carried over, proved by
--    asserts and said in a notice. A frozen row still lets a foreign key clear its reference (a deleted ticket's
--    assignment, a deleted login), here and on the tables migration 102 froze, so deleting what it names keeps working.
-- 4. A pin on a ticket (a tag model:<name>[@effort], or model-require:<name>[@effort]): at most one a work item, and on
--    approved work the owner's to change (an AI client's change is refused). work_lane_admits refuses a ticket whose
--    require pin no thread of the lane satisfies.
--
-- It runs only while dispatch is paused and nothing is in flight under the old rules: each refusal leaves the database as
-- it was.

DO $$ BEGIN
 IF EXISTS(SELECT 1 FROM pickup_control WHERE mode='on') THEN
   RAISE EXCEPTION 'Pause dispatch before upgrading: the model pool changes how every launch is chosen'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_resumes WHERE state IN ('waiting','submitted')) THEN
   RAISE EXCEPTION 'A session resume is open. Let it settle before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_choice_waits) THEN
   RAISE EXCEPTION 'A decision waits for a model under the old rules. Let it settle or remove it before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_leads WHERE state='launching') THEN
   RAISE EXCEPTION 'A lead is waiting to launch. Let it start before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_assignments WHERE state='launched' AND execution='worker' AND worker_thread IS NULL) THEN
   RAISE EXCEPTION 'A worker request was sent on an old target and has no thread yet. Let it bind before upgrading'; END IF;
END $$;

ALTER TABLE pickup_control ADD COLUMN model_pool jsonb
  CHECK(model_pool IS NULL OR jsonb_typeof(model_pool)='object' AND length(model_pool::text)<=16000);
ALTER TABLE pickup_control ADD COLUMN model_offer jsonb
  CHECK(model_offer IS NULL OR jsonb_typeof(model_offer)='object' AND length(model_offer::text)<=64000);

-- Which instance and model of one T3 is out of usage, and until when. One row per key; a live row is one whose until is
-- in the future, and nothing deletes one: the next limit on the key overwrites it. model '*': every model of the instance.
-- until_from: where the time came from (T3's notice, the thread's snooze, the failure's words, a guess, the owner, or
-- carried from pickup_capacity); guesses: consecutive guessed resets on this key, each guess twice the one before.
CREATE TABLE model_limits(
 connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE,
 instance text NOT NULL CHECK(instance ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 model text NOT NULL CHECK(model='*' OR model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 usage_window text CHECK(usage_window IS NULL OR usage_window ~ '^[a-z][a-z0-9_]{0,39}$'),
 until timestamptz NOT NULL,
 until_from text NOT NULL CHECK(until_from IN ('notice','snooze','words','guess','owner','carried')),
 guesses integer NOT NULL DEFAULT 0 CHECK(guesses BETWEEN 0 AND 20),
 thread text CHECK(thread IS NULL OR char_length(thread) BETWEEN 1 AND 400),
 run text CHECK(run IS NULL OR char_length(run) BETWEEN 1 AND 400),
 set_by text NOT NULL CHECK(set_by IN ('observed','refused','owner','carried')),
 set_principal uuid REFERENCES principals ON DELETE SET NULL,
 observed_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(connection_id,instance,model)
);
REVOKE ALL ON model_limits FROM PUBLIC;

-- Each change of a followed thread's model, from, to and why, and each stop Rhythm classified (why limit, ignored when it
-- was no usage limit). A move that took a thread off its best target stays away (returned_at null) until the thread is
-- back on its first target or the owner switches it by hand; moving back reads those. key makes each stop, launch, move
-- and switch one row however many passes see it.
CREATE TABLE model_moves(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE,
 thread text NOT NULL CHECK(char_length(thread) BETWEEN 1 AND 400),
 role text NOT NULL CHECK(role IN ('orchestrator','lead','worker')),
 why text NOT NULL CHECK(why IN ('limit','learned','launch','back','pin','owner','outside','carried')),
 from_instance text CHECK(from_instance IS NULL OR from_instance ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 from_model text CHECK(from_model IS NULL OR from_model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 from_target text CHECK(from_target IS NULL OR from_target ~ '^[a-z][a-z0-9-]{0,39}$'),
 to_instance text CHECK(to_instance IS NULL OR to_instance ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 to_model text CHECK(to_model IS NULL OR to_model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 to_effort text CHECK(to_effort IS NULL OR to_effort ~ '^[a-z]{1,20}$'),
 to_target text CHECK(to_target IS NULL OR to_target ~ '^[a-z][a-z0-9-]{0,39}$'),
 source_run text CHECK(source_run IS NULL OR char_length(source_run) BETWEEN 1 AND 400),
 state text NOT NULL CHECK(state IN ('waiting','sent','done','superseded','gave_up','ignored')),
 attempts integer NOT NULL DEFAULT 0 CHECK(attempts>=0),
 next_at timestamptz NOT NULL DEFAULT now(),
 until timestamptz,
 request uuid,
 principal_id uuid REFERENCES principals ON DELETE SET NULL,
 reason text CHECK(reason IS NULL OR char_length(reason)<=300 AND reason !~ '[[:cntrl:]]'),
 key text NOT NULL UNIQUE CHECK(char_length(key) BETWEEN 8 AND 200),
 returned_at timestamptz,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CHECK(state NOT IN ('sent','done') OR to_instance IS NOT NULL AND to_model IS NOT NULL),
 CHECK(from_instance IS NOT NULL OR why IN ('carried','owner','outside') OR state='ignored'),
 CHECK(source_run IS NOT NULL OR why<>'limit')
);
-- At most one move in flight per thread.
CREATE UNIQUE INDEX model_moves_open ON model_moves(connection_id,thread) WHERE state IN ('waiting','sent');
CREATE INDEX model_moves_due ON model_moves(next_at) WHERE state IN ('waiting','sent');
CREATE INDEX model_moves_away ON model_moves(connection_id,thread)
  WHERE state='done' AND returned_at IS NULL AND why IN ('limit','learned','launch','carried');
CREATE INDEX model_moves_recent ON model_moves(created_at DESC);
REVOKE ALL ON model_moves FROM PUBLIC;

-- The two-provider rule grammar goes; the table becomes history.
DO $$ DECLARE c text; BEGIN
 SELECT conname INTO c FROM pg_constraint WHERE conrelid='pickup_resumes'::regclass AND contype='c'
   AND pg_get_constraintdef(oid) LIKE '%prefer|require%';
 IF c IS NULL THEN RAISE EXCEPTION 'pickup_resumes has no rule check to drop: the schema is not the expected one'; END IF;
 EXECUTE format('ALTER TABLE pickup_resumes DROP CONSTRAINT %I',c);
END $$;

-- Whether an update of a frozen row only clears what a foreign key clears on its own (ON DELETE SET NULL, when the row it
-- names is deleted): every other column as it was, each changed one a set-null reference now null. That update must pass,
-- or deleting a ticket (its assignment) or a login that history names is refused.
CREATE FUNCTION frozen_row_cleared(p_table oid,p_old jsonb,p_new jsonb) RETURNS boolean LANGUAGE plpgsql STABLE AS $$
DECLARE col text; o jsonb:=p_old; n jsonb:=p_new;
BEGIN
 FOR col IN SELECT a.attname FROM pg_constraint c JOIN pg_attribute a ON a.attrelid=c.conrelid AND a.attnum=ANY(c.conkey)
   WHERE c.conrelid=p_table AND c.contype='f' AND c.confdeltype='n' LOOP
   IF n->col='null'::jsonb THEN o:=o-col; n:=n-col; END IF;
 END LOOP;
 RETURN o=n;
END $$;

-- Kept as history from here on (both are dropped in a later release).
CREATE FUNCTION model_history_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='UPDATE' AND frozen_row_cleared(TG_RELID,to_jsonb(OLD),to_jsonb(NEW)) THEN RETURN NEW; END IF;
 RAISE EXCEPTION '% is kept as history since migration 105: the model pool replaced it',TG_TABLE_NAME USING ERRCODE='22023';
END $$;

-- 102's frozen tables likewise (pickup_policies' adopted_by and revoked_by are cleared when their login is deleted).
CREATE OR REPLACE FUNCTION work_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='UPDATE' AND frozen_row_cleared(TG_RELID,to_jsonb(OLD),to_jsonb(NEW)) THEN RETURN NEW; END IF;
 RAISE EXCEPTION '% is kept as history since migration 102',TG_TABLE_NAME USING ERRCODE='22023';
END $$;
CREATE TRIGGER model_history_frozen BEFORE INSERT OR UPDATE ON pickup_resumes FOR EACH ROW EXECUTE FUNCTION model_history_frozen();
CREATE TRIGGER model_history_frozen BEFORE INSERT OR UPDATE ON pickup_capacity FOR EACH ROW EXECUTE FUNCTION model_history_frozen();

-- A target's family, from the driver T3 names its provider instance by: the leading lowercase letters and digits of the
-- driver, lowercased (a driver "fooAgent" is the family "foo"; two instances of one driver are one family). Textual: it
-- knows no provider. The engine has the same rule (ModelPool.Family).
CREATE FUNCTION model_family(p_driver text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT CASE WHEN p_driver IS NULL THEN NULL
   ELSE coalesce(nullif(lower(substring(p_driver from '^[a-z0-9]+')),''),lower(p_driver)) END
$$;

-- True when a thread on (instance, model) satisfies the pin name under this pool: a target of that name on the same
-- instance and model, or a family (from the pool's recorded drivers) the instance belongs to.
CREATE FUNCTION model_pin_admits(p_pool jsonb,p_name text,p_instance text,p_model text) RETURNS boolean
LANGUAGE sql IMMUTABLE AS $$
 SELECT CASE
  WHEN EXISTS(SELECT 1 FROM jsonb_array_elements(coalesce(p_pool->'targets','[]')) t WHERE t->>'name'=p_name)
   THEN EXISTS(SELECT 1 FROM jsonb_array_elements(p_pool->'targets') t
               WHERE t->>'name'=p_name AND t->>'instance'=p_instance AND t->>'model'=p_model)
  ELSE EXISTS(SELECT 1 FROM jsonb_array_elements(coalesce(p_pool->'targets','[]')) t
               WHERE t->>'instance'=p_instance AND model_family(t->>'driver')=p_name)
 END
$$;

-- Why this ticket may not join this lane: it requires a model (model-require:<name>[@effort]) that no thread seen working
-- the lane runs on. A lane outside T3 (no connection) and a lane with no thread observed yet admit it.
CREATE OR REPLACE FUNCTION work_lane_admits(p_lane uuid,p_ticket uuid) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE pin text; v_name text; l work_lanes; pool jsonb; known int; ok boolean;
BEGIN
 SELECT substr(t,15) INTO pin FROM memories m, unnest(m.tags) t WHERE m.id=p_ticket AND t LIKE 'model-require:%' LIMIT 1;
 IF pin IS NULL THEN RETURN NULL; END IF;
 v_name:=split_part(pin,'@',1);
 SELECT * INTO l FROM work_lanes WHERE id=p_lane;
 IF l.connection_id IS NULL THEN RETURN NULL; END IF;
 SELECT model_pool INTO pool FROM pickup_control;
 SELECT count(*),coalesce(bool_or(model_pin_admits(pool,v_name,t.provider,t.model)),false) INTO known,ok
   FROM agent_threads t WHERE t.connection_id=l.connection_id AND t.thread_id=ANY(l.threads)
    AND t.gone_at IS NULL AND NOT t.archived AND t.provider IS NOT NULL AND t.model IS NOT NULL;
 IF known=0 OR ok THEN RETURN NULL; END IF;
 RETURN format('This ticket requires %s, and the threads working branch %s run on other models',v_name,l.branch);
END $$;

-- ---- the pin guard ----

-- At most one pin on a work item, on every channel; and which items had their pin changed in this transaction (the event
-- guard below reads it, since only the change's own event names its channel).
CREATE FUNCTION model_pin_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE before text[]; after text[];
BEGIN
 SELECT coalesce(array_agg(t ORDER BY t),'{}') INTO after FROM unnest(NEW.tags) t WHERE t ~ '^model(-require)?:';
 IF cardinality(after)>1 AND EXISTS(SELECT 1 FROM memory_work WHERE memory_id=NEW.id) THEN
   RAISE EXCEPTION 'A ticket carries one model pin at most: nothing was changed' USING ERRCODE='22023',HINT='pinned'; END IF;
 IF TG_OP='UPDATE' THEN
   SELECT coalesce(array_agg(t ORDER BY t),'{}') INTO before FROM unnest(OLD.tags) t WHERE t ~ '^model(-require)?:';
   IF before IS DISTINCT FROM after THEN
     PERFORM set_config('rhythm.model_pin_changed',
       coalesce(nullif(current_setting('rhythm.model_pin_changed',true),''),'')||NEW.id::text||',',true);
   END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER model_pin_guard BEFORE INSERT OR UPDATE OF tags ON memories FOR EACH ROW EXECUTE FUNCTION model_pin_guard();

-- A memory becomes a work item after its row is written: the one-pin rule holds then too.
CREATE FUNCTION model_pin_work_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (SELECT count(*) FROM memories m, unnest(m.tags) t WHERE m.id=NEW.memory_id AND t ~ '^model(-require)?:')>1 THEN
   RAISE EXCEPTION 'A ticket carries one model pin at most: nothing was changed' USING ERRCODE='22023',HINT='pinned'; END IF;
 RETURN NULL;
END $$;
CREATE TRIGGER model_pin_work_guard AFTER INSERT ON memory_work FOR EACH ROW EXECUTE FUNCTION model_pin_work_guard();

-- The change's own event names its channel: an AI client's (mcp) change of a pin on a ticket in the work layer is refused.
CREATE FUNCTION model_pin_event_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NEW.channel='mcp' AND NEW.memory_id IS NOT NULL
    AND position(NEW.memory_id::text||',' IN coalesce(current_setting('rhythm.model_pin_changed',true),''))>0
    AND work_in_layer(NEW.memory_id) THEN
   RAISE EXCEPTION 'A model pin on approved work is the owner''s to change. Nothing was changed'
     USING ERRCODE='22023',HINT='pinned';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER model_pin_event_guard AFTER INSERT ON memory_events FOR EACH ROW EXECUTE FUNCTION model_pin_event_guard();

-- ---- limits and moves, written only here ----

-- The engine (its system logins) and the app (a person's switch from Agent Team) write them; no other login does.

-- A usage limit on (connection, instance, model): the later until wins, except the owner's, which is exact. When another
-- model of the same instance stopped on the same window with a reset within two minutes of this one, the window is the
-- instance's: every model of it ('*') is limited too. set_principal: who marked it, for the owner's.
CREATE FUNCTION model_limit_set(p_principal uuid,p_connection uuid,p_instance text,p_model text,p_window text,p_until timestamptz,p_from text,
  p_guesses integer,p_thread text,p_run text,p_set_by text) RETURNS timestamptz
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE v_until timestamptz; twin timestamptz; who uuid:=CASE WHEN p_set_by='owner' THEN p_principal END;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing the model pool''s records is not available to this login' USING ERRCODE='42501'; END IF;
 INSERT INTO model_limits(connection_id,instance,model,usage_window,until,until_from,guesses,thread,run,set_by,set_principal)
 VALUES(p_connection,p_instance,p_model,p_window,p_until,p_from,coalesce(p_guesses,0),p_thread,p_run,p_set_by,who)
 ON CONFLICT(connection_id,instance,model) DO UPDATE SET
   until=CASE WHEN excluded.set_by='owner' THEN excluded.until ELSE greatest(model_limits.until,excluded.until) END,
   usage_window=coalesce(excluded.usage_window,model_limits.usage_window),until_from=excluded.until_from,
   guesses=excluded.guesses,thread=excluded.thread,run=excluded.run,set_by=excluded.set_by,
   set_principal=excluded.set_principal,observed_at=now()
 RETURNING until INTO v_until;
 IF p_window IS NOT NULL AND p_model<>'*' AND p_set_by<>'owner' THEN
   SELECT max(l.until) INTO twin FROM model_limits l WHERE l.connection_id=p_connection AND l.instance=p_instance
     AND l.model NOT IN (p_model,'*') AND l.usage_window=p_window AND l.until>now() AND abs(extract(epoch FROM l.until-v_until))<=120;
   IF twin IS NOT NULL THEN
     INSERT INTO model_limits(connection_id,instance,model,usage_window,until,until_from,guesses,thread,run,set_by,set_principal)
     VALUES(p_connection,p_instance,'*',p_window,greatest(twin,v_until),p_from,0,p_thread,p_run,p_set_by,who)
     ON CONFLICT(connection_id,instance,model) DO UPDATE SET until=greatest(model_limits.until,excluded.until),
       usage_window=excluded.usage_window,until_from=excluded.until_from,thread=excluded.thread,run=excluded.run,
       set_by=excluded.set_by,set_principal=excluded.set_principal,observed_at=now();
   END IF;
 END IF;
 RETURN v_until;
END $$;

-- The owner ends a live limit now. Answers how many keys it ended.
CREATE FUNCTION model_limit_clear(p_principal uuid,p_connection uuid,p_instance text,p_models text[]) RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing the model pool''s records is not available to this login' USING ERRCODE='42501'; END IF;
 UPDATE model_limits SET until=now(),until_from='owner',set_by='owner',set_principal=p_principal,guesses=0,observed_at=now()
 WHERE connection_id=p_connection AND instance=p_instance AND model=ANY(p_models) AND until>now();
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n;
END $$;

-- One move, once per key, and never while another move of the same thread is in flight: answers its id, or null. An
-- owner's or an outside switch made ends every away move of its thread (it is where the owner wants it). p_asker: who
-- asked for it (an owner's move).
CREATE FUNCTION model_move_add(p_principal uuid,p_connection uuid,p_thread text,p_role text,p_why text,p_from_instance text,p_from_model text,
  p_from_target text,p_to_instance text,p_to_model text,p_to_effort text,p_to_target text,p_source_run text,p_state text,
  p_next_at timestamptz,p_until timestamptz,p_reason text,p_key text,p_asker uuid) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE v_id uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing the model pool''s records is not available to this login' USING ERRCODE='42501'; END IF;
 INSERT INTO model_moves(connection_id,thread,role,why,from_instance,from_model,from_target,to_instance,to_model,to_effort,to_target,
   source_run,state,next_at,until,reason,key,principal_id)
 VALUES(p_connection,p_thread,p_role,p_why,p_from_instance,p_from_model,p_from_target,p_to_instance,p_to_model,p_to_effort,p_to_target,
   p_source_run,p_state,coalesce(p_next_at,now()),p_until,left(p_reason,300),p_key,p_asker)
 ON CONFLICT DO NOTHING RETURNING id INTO v_id;
 IF v_id IS NOT NULL AND p_why IN ('owner','outside') AND p_state='done' THEN
   UPDATE model_moves SET returned_at=now(),updated_at=now() WHERE connection_id=p_connection AND thread=p_thread AND state='done'
     AND returned_at IS NULL AND why IN ('limit','learned','launch','carried');
 END IF;
 RETURN v_id;
END $$;

-- A move goes on: only one still in flight (waiting or sent) changes. Fields given as null keep their value, but for a
-- wait's until when p_set_until: it is replaced, or cleared (the wait's cause changed).
CREATE FUNCTION model_move_set(p_principal uuid,p_id uuid,p_state text,p_attempts integer,p_next_at timestamptz,p_until timestamptz,p_request uuid,
  p_to_instance text,p_to_model text,p_to_effort text,p_to_target text,p_reason text,p_set_until boolean) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing the model pool''s records is not available to this login' USING ERRCODE='42501'; END IF;
 UPDATE model_moves SET state=p_state,attempts=coalesce(p_attempts,attempts),next_at=coalesce(p_next_at,next_at),
   until=CASE WHEN p_set_until THEN p_until ELSE coalesce(p_until,until) END,request=coalesce(p_request,request),to_instance=coalesce(p_to_instance,to_instance),
   to_model=coalesce(p_to_model,to_model),to_effort=CASE WHEN p_to_instance IS NULL THEN to_effort ELSE p_to_effort END,
   to_target=CASE WHEN p_to_instance IS NULL THEN to_target ELSE p_to_target END,reason=coalesce(left(p_reason,300),reason),updated_at=now()
 WHERE id=p_id AND state IN ('waiting','sent');
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n>0;
END $$;

-- A thread is back on the first target of its order: its away moves end. Answers how many.
CREATE FUNCTION model_moves_return(p_principal uuid,p_connection uuid,p_thread text) RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing the model pool''s records is not available to this login' USING ERRCODE='42501'; END IF;
 UPDATE model_moves SET returned_at=now(),updated_at=now() WHERE connection_id=p_connection AND thread=p_thread AND state='done'
   AND returned_at IS NULL AND why IN ('limit','learned','launch','carried');
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n;
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'frozen_row_cleared(oid,jsonb,jsonb)'::regprocedure,
  'model_history_frozen()'::regprocedure,
  'work_frozen()'::regprocedure,
  'model_family(text)'::regprocedure,
  'model_pin_admits(jsonb,text,text,text)'::regprocedure,
  'work_lane_admits(uuid,uuid)'::regprocedure,
  'model_pin_guard()'::regprocedure,
  'model_pin_work_guard()'::regprocedure,
  'model_pin_event_guard()'::regprocedure,
  'model_limit_set(uuid,uuid,text,text,text,timestamptz,text,integer,text,text,text)'::regprocedure,
  'model_limit_clear(uuid,uuid,text,text[])'::regprocedure,
  'model_move_add(uuid,uuid,text,text,text,text,text,text,text,text,text,text,text,text,timestamptz,timestamptz,text,text,uuid)'::regprocedure,
  'model_move_set(uuid,uuid,text,integer,timestamptz,timestamptz,uuid,text,text,text,text,text,boolean)'::regprocedure,
  'model_moves_return(uuid,uuid,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- Direct table writes cannot make up a limit or a move: the engine writes them only through the functions above.
DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['model_limits','model_moves']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- ---- the carry-over ----

-- A live usage limit: one row a model for the configured T3 (pickup_capacity named no T3; a control row with no
-- connection carries none, and says so).
DO $$ BEGIN
 IF (SELECT connection_id FROM pickup_control) IS NULL THEN
   IF EXISTS(SELECT 1 FROM pickup_capacity WHERE until>now()) THEN
     RAISE NOTICE 'model pool: no T3 connection is configured, so % live usage limits were not carried',
       (SELECT count(*) FROM pickup_capacity WHERE until>now());
   END IF;
 ELSE
   INSERT INTO model_limits(connection_id,instance,model,until,until_from,run,set_by)
   SELECT k.connection_id,c.provider,c.model,c.until,'carried',left(c.source_run,400),'carried'
   FROM pickup_capacity c CROSS JOIN pickup_control k WHERE c.until>now();
 END IF;
END $$;

-- A followed thread a usage-limit resume moved, still on the model the resume put it on: away from its first target, so
-- moving back treats it like any moved thread. Followed: a bound worker (not one doing its lead's work itself), a running
-- lead, or a supervisor.
CREATE TEMP TABLE model_carry_candidates ON COMMIT DROP AS
SELECT r.id,r.connection_id,r.thread,CASE r.role WHEN 'supervisor' THEN 'orchestrator' ELSE r.role END AS role,r.provider,r.model,r.effort
FROM pickup_resumes r JOIN agent_threads t ON t.connection_id=r.connection_id AND t.thread_id=r.thread
WHERE r.kind='usage_limit' AND r.state='confirmed' AND r.provider IS NOT NULL AND r.model IS NOT NULL
  AND t.provider=r.provider AND t.model=r.model AND (
   r.role='worker' AND EXISTS(SELECT 1 FROM pickup_assignments a WHERE a.connection_id=r.connection_id AND a.worker_thread=r.thread
     AND a.state='bound' AND a.execution IS DISTINCT FROM 'self')
   OR r.role='lead' AND EXISTS(SELECT 1 FROM pickup_leads l WHERE l.connection_id=r.connection_id AND l.thread=r.thread AND l.state='running')
   OR r.role='supervisor' AND EXISTS(SELECT 1 FROM pickup_control k WHERE k.connection_id=r.connection_id AND r.thread=ANY(k.supervisors)));

INSERT INTO model_moves(connection_id,thread,role,why,to_instance,to_model,to_effort,state,key,reason,created_at)
SELECT connection_id,thread,role,'carried',provider,model,effort,'done','carried:'||id,'Moved by a usage-limit resume before the model pool.',now()
FROM model_carry_candidates;

DO $$ DECLARE live int; carried int; moved int; expected int; BEGIN
 SELECT count(*) INTO live FROM pickup_capacity WHERE until>now();
 SELECT count(*) INTO carried FROM model_limits WHERE set_by='carried';
 IF (SELECT connection_id FROM pickup_control) IS NOT NULL AND carried<>live THEN
   RAISE EXCEPTION 'Limit carry-over differs: % live, % carried',live,carried; END IF;
 SELECT count(*) INTO expected FROM model_carry_candidates;
 SELECT count(*) INTO moved FROM model_moves WHERE why='carried';
 IF moved<>expected THEN RAISE EXCEPTION 'Move carry-over differs: % expected, % carried',expected,moved; END IF;
 RAISE NOTICE 'model pool: % limits carried, % displaced threads carried',carried,moved;
END $$;
