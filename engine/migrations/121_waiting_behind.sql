-- Approved tickets that wait on other tickets go to their prerequisites' lead with them (docs/dev/dispatch.md, Tickets
-- that wait on others). The engine hands such a ticket through dispatch_hand, as every hand goes, and names it to its lead
-- with what it waits on; when its last prerequisite is finished its lead is told it can start. That last part reuses
-- dispatch_follow's unblocked notice, which reads the approval's blocked_at, so a handed ticket not started yet that waits
-- needs its blocked_at too. Approvals change only through the database's own functions, so one function is added:
--
-- 1. dispatch_mark_waiting(principal, connection): only the engine's own login (role system). Each approval in force
--    handed to an open lead of that T3 whose ticket is Ready and in no lane (not started, as dispatch_follow reads it)
--    and waits on an open work item gets blocked_at now, once (one that has it keeps it). dispatch_follow then tells its
--    lead unblocked, once, when it waits on nothing; a started ticket is dispatch_follow's own, as before. It answers how
--    many it marked. The engine calls it each pass before dispatch_follow, and after it hands tickets.
--
-- It needs 106 (dispatch_follow and work_approvals.blocked_at) and nothing of 117-120. Nothing needs dispatch paused: it
-- adds one function and changes no row. An engine of the release before never calls it.

DO $$ BEGIN
 IF to_regprocedure('dispatch_follow(uuid,uuid)') IS NULL OR NOT EXISTS(SELECT 1 FROM information_schema.columns
     WHERE table_schema=current_schema() AND table_name='work_approvals' AND column_name='blocked_at') THEN
   RAISE EXCEPTION 'Migration 121 follows 106 (dispatch_follow and an approval''s blocked_at): upgrade to it first'; END IF;
 IF to_regprocedure('dispatch_mark_waiting(uuid,uuid)') IS NOT NULL THEN
   RAISE EXCEPTION 'dispatch_mark_waiting exists already: migration 121 has run, tell the maintainers'; END IF;
END $$;

-- 1. A handed ticket not started that waits on other work: since when, once.
CREATE FUNCTION dispatch_mark_waiting(p_principal uuid,p_connection uuid) RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Following dispatched work is not available to this login' USING ERRCODE='42501'; END IF;
 UPDATE work_approvals a SET blocked_at=clock_timestamp()
 FROM dispatch_leads l,memory_work w
 WHERE l.id=a.lead AND l.connection_id=p_connection AND l.state<>'closed' AND w.memory_id=a.ticket
   AND a.withdrawn_at IS NULL AND a.blocked_at IS NULL AND w.state='ready' AND (work_lane_of(a.ticket)).id IS NULL
   AND EXISTS(SELECT 1 FROM memory_work_waiting(a.ticket));
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n;
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION dispatch_mark_waiting(uuid,uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 REVOKE ALL ON FUNCTION dispatch_mark_waiting(uuid,uuid) FROM PUBLIC;
END $$;

-- What it found, so a rehearsal can be checked by eye: the handed tickets not started that wait on other work now (the
-- engine's next pass marks each, and its lead is told when it can start), and the approvals with no lead that wait.
DO $$ DECLARE handed bigint; unhanded bigint; BEGIN
 SELECT count(*) FILTER (WHERE l.id IS NOT NULL),count(*) FILTER (WHERE a.lead IS NULL) INTO handed,unhanded
 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket LEFT JOIN dispatch_leads l ON l.id=a.lead AND l.state<>'closed'
 WHERE a.withdrawn_at IS NULL AND w.state='ready' AND (work_lane_of(a.ticket)).id IS NULL AND EXISTS(SELECT 1 FROM memory_work_waiting(a.ticket));
 RAISE NOTICE 'waiting behind: % handed ticket(s) not started wait on other work (the next pass marks each); % approved ticket(s) with no lead wait on other work',
   handed,unhanded;
END $$;
