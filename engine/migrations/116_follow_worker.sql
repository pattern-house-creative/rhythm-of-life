-- Dispatch follows a stopped worker (docs/dev/model-pool.md, Who is followed; docs/dev/dispatch.md, The claim guard): a
-- worker is followed by the live dispatched claim it holds, not only by its checkout's branch, and a lane's thread list
-- says who works it now. Three objects:
--
-- 1. dispatch_claim_threads: the T3 thread that made a dispatched claim, one row a claim id. An MCP call does not say
--    which thread made it, so the engine reads it from T3 after the call (Dispatcher.ClaimThreads): the thread whose own
--    successful claim_work answer names the claim, or whose claim_work, report_work or release_work input carries its
--    claim_id. Only the thread's id is kept. A row with no thread is a claim not found yet, with when to look again. A
--    plain table the engine's login writes, as it writes agent_threads.
-- 2. work_lane_observe (102's body, the newest, line for line, then changed): a lane also takes each thread found holding
--    a live dispatched claim on one of its tickets, whatever branch its checkout is on; and a thread seen before leaves
--    the lane once its checkout has left the lane's branch, unless it holds such a claim or a worker's usage-limit move of
--    it is still open (a stopped worker whose claim runs out while it waits is still moved and continued).
-- 3. model_move_rebase: a stopped thread whose newer run stopped on a usage limit too keeps its waiting move, which now
--    follows that run (the move pass read it superseded as "continued already" before).
--
-- It follows migration 115. Nothing needs dispatch paused: it adds a table and two functions and changes no row; the
-- lanes' thread lists change at the engine's next pass. Each refusal leaves the database as it was.

DO $$ BEGIN
 IF to_regprocedure('work_grill_hold(uuid)') IS NULL THEN
   RAISE EXCEPTION 'Migration 116 follows 115 (Grill it''s ticket lock): upgrade to it first'; END IF;
 IF to_regprocedure('work_lane_observe(uuid)') IS NULL OR to_regclass('work_lanes') IS NULL OR to_regclass('model_moves') IS NULL THEN
   RAISE EXCEPTION 'Migration 116 needs the work layer (102) and the model pool (105): this database has neither'; END IF;
 IF to_regclass('dispatch_claim_threads') IS NOT NULL OR to_regprocedure('model_move_rebase(uuid,uuid,text,text)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 116 has run in part: tell the maintainers'; END IF;
END $$;

-- The thread that made each dispatched claim, as the engine read it from T3. how: claimed (its claim_work answer names
-- the claim) or named (a later call's input carries its claim_id). tries and next_at pace the reads of a claim not found.
CREATE TABLE dispatch_claim_threads(
 claim_id uuid PRIMARY KEY,
 memory_id uuid NOT NULL REFERENCES memory_work ON DELETE CASCADE,
 connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE,
 thread text CHECK(thread IS NULL OR char_length(thread) BETWEEN 1 AND 400 AND thread !~ '[[:cntrl:]]'),
 how text CHECK(how IS NULL OR how IN ('claimed','named')),
 tries integer NOT NULL DEFAULT 0 CHECK(tries BETWEEN 0 AND 10000),
 tried_at timestamptz,
 next_at timestamptz NOT NULL DEFAULT now(),
 found_at timestamptz,
 created_at timestamptz NOT NULL DEFAULT now(),
 CHECK((thread IS NULL)=(how IS NULL) AND (thread IS NULL)=(found_at IS NULL))
);
CREATE INDEX dispatch_claim_threads_ticket ON dispatch_claim_threads(memory_id);
CREATE INDEX dispatch_claim_threads_thread ON dispatch_claim_threads(connection_id,thread) WHERE thread IS NOT NULL;
REVOKE ALL ON dispatch_claim_threads FROM PUBLIC;

-- The threads working a lane: each fresh thread of the lane's project, on its T3 connection, on the lane's branch; each
-- thread found holding a live dispatched claim on one of the lane's tickets; and each thread seen before, unless its
-- checkout has left the lane's branch while it holds no such claim and no worker's usage-limit move of it is open.
CREATE OR REPLACE FUNCTION work_lane_observe(p_connection uuid) RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 UPDATE work_lanes l SET threads=x.threads,connection_id=coalesce(l.connection_id,p_connection)
 FROM (SELECT l2.id,ARRAY(SELECT DISTINCT u FROM unnest(ARRAY(
     SELECT k FROM unnest(l2.threads) k
     WHERE NOT EXISTS(SELECT 1 FROM agent_threads t WHERE t.connection_id=p_connection AND t.thread_id=k AND t.branch IS NOT NULL AND t.branch<>l2.branch)
       OR EXISTS(SELECT 1 FROM dispatch_claim_threads h JOIN memory_work_claims c ON c.claim_id=h.claim_id AND c.memory_id=h.memory_id
         WHERE h.connection_id=p_connection AND h.thread=k AND h.memory_id=ANY(l2.tickets) AND c.expires_at>now() AND c.label LIKE 'T3 dispatch/%')
       OR EXISTS(SELECT 1 FROM model_moves r WHERE r.connection_id=p_connection AND r.thread=k AND r.role='worker' AND r.why='limit'
         AND r.state IN ('waiting','sent')))||ARRAY(
     SELECT t.thread_id FROM agent_threads t JOIN memory_projects p ON p.id=l2.project_id
     WHERE t.connection_id=p_connection AND t.collection=p.slug AND t.branch=l2.branch AND t.gone_at IS NULL
       AND t.observed_at>now()-interval '5 minutes' AND char_length(t.thread_id)<=400)||ARRAY(
     SELECT h.thread FROM dispatch_claim_threads h JOIN memory_work_claims c ON c.claim_id=h.claim_id AND c.memory_id=h.memory_id
     WHERE h.connection_id=p_connection AND h.thread IS NOT NULL AND h.memory_id=ANY(l2.tickets) AND c.expires_at>now()
       AND c.label LIKE 'T3 dispatch/%')) u ORDER BY u LIMIT 50) AS threads
   FROM work_lanes l2 WHERE l2.state='open' AND (l2.connection_id IS NULL OR l2.connection_id=p_connection)) x
 WHERE l.id=x.id AND l.threads IS DISTINCT FROM x.threads;
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n;
END $$;

-- A stopped thread's newer run stopped on a usage limit too: its waiting move follows that run, with the reason given.
CREATE FUNCTION model_move_rebase(p_principal uuid,p_id uuid,p_run text,p_reason text) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing the model pool''s records is not available to this login' USING ERRCODE='42501'; END IF;
 IF p_run IS NULL OR char_length(p_run) NOT BETWEEN 1 AND 400 THEN
   RAISE EXCEPTION 'A run id is 1 to 400 characters' USING ERRCODE='22023'; END IF;
 UPDATE model_moves SET source_run=p_run,reason=coalesce(left(p_reason,300),reason),updated_at=now()
 WHERE id=p_id AND why='limit' AND state='waiting';
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n>0;
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY['work_lane_observe(uuid)'::regprocedure,'model_move_rebase(uuid,uuid,text,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found: the open lanes, the threads they list whose checkout is on another branch now (each leaves its lane at
-- the next pass unless a claim or a waiting move keeps it), and the live dispatched claims whose threads the engine reads
-- from T3 at its next passes.
DO $$ DECLARE lanes bigint; away bigint; claims bigint; BEGIN
 SELECT count(*) INTO lanes FROM work_lanes WHERE state='open';
 SELECT count(*) INTO away FROM work_lanes l CROSS JOIN unnest(l.threads) k JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=k
   WHERE l.state='open' AND t.branch IS NOT NULL AND t.branch<>l.branch;
 SELECT count(*) INTO claims FROM memory_work_claims WHERE expires_at>now() AND label LIKE 'T3 dispatch/%';
 RAISE NOTICE 'follow worker: % open lane(s) list % thread(s) whose checkout is on another branch now; % live dispatched claim(s) wait for the engine to read their thread from T3.',
   lanes,away,claims;
END $$;
