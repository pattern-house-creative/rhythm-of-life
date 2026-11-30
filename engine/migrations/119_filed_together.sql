-- Agent-filed bugs go to the project's lead together (docs/dev/dispatch.md, Filing what an agent finds; docs/dev/work-layer.md,
-- Approvals). The owner chose "all at once, no cap": every agent-filed bug approved on its own and eligible is a
-- candidate at once, so admission hands all of them to the lead that fits each, else the project lead, in the same pass,
-- and the lead groups them as it groups the tickets a person approved. Nothing limits how many wait or are worked at once.
--
-- 1. dispatch_candidates(connection): 117's body without its one clause more, which made an approval of source `filed`
--    a candidate only while no other open `filed` approval of its project was handed (or started) and none older waited.
--    That is 106's body, line for line. Unchanged from 117: no lead is launched and no request goes to the orchestrator
--    for an agent-filed bug (the engine's admission), and one its lead gave back is the orchestrator's like any other.
--    The engine keeps a running lead open while such a bug of its project waits (Dispatcher.CloseFinished): no table
--    changes for that.
--
-- It follows migration 117 (agents filing the work they find) and needs nothing of 118. Nothing needs dispatch paused: no
-- row changes, and the waiting bugs are handed at the engine's next pass.

DO $$ BEGIN
 IF to_regclass('work_agent_filings') IS NULL OR to_regprocedure('dispatch_candidates(uuid)') IS NULL THEN
   RAISE EXCEPTION 'Migration 119 follows 117 (agents filing the work they find): upgrade to it first'; END IF;
 IF (SELECT prosrc FROM pg_proc WHERE oid=to_regprocedure('dispatch_candidates(uuid)')) !~ 'b\.source=''filed''' THEN
   RAISE EXCEPTION 'dispatch_candidates hands agent-filed bugs together already: migration 119 has run, tell the maintainers'; END IF;
END $$;

-- 1. 106's candidates: every approval in force not handed to a lead, of the projects this T3 dispatches, eligible now,
-- agent-filed bugs among them all at once. Oldest first. given_back: its lead gave it back (propose), so admission leaves
-- it to the orchestrator.
CREATE OR REPLACE FUNCTION dispatch_candidates(p_connection uuid)
RETURNS TABLE(ticket uuid,approval uuid,project_id uuid,project text,grant_id uuid,revision integer,handed_at timestamptz,given_back boolean)
LANGUAGE sql STABLE AS $$
 SELECT m.id,a.id,p.id,p.slug,a.grant_id,m.revision,a.handed_at,a.given_back_at IS NOT NULL
 FROM work_approvals a JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN memory_projects p ON p.id=a.project_id
 WHERE a.withdrawn_at IS NULL AND a.lead IS NULL AND dispatch_connection_of(a.project_id)=p_connection
   AND dispatch_ineligible(m.id) IS NULL AND (a.handed_at IS NULL OR (work_lane_of(m.id)).id IS NULL)
 ORDER BY a.given_at,m.created_at,m.id
$$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION dispatch_candidates(uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 REVOKE ALL ON FUNCTION dispatch_candidates(uuid) FROM PUBLIC;
END $$;

-- What it found, so a rehearsal can be checked by eye: the agent-filed bugs approved on their own that wait for a lead now
-- (the engine's next pass hands each eligible one to its project's lead), and in how many projects.
DO $$ DECLARE waiting bigint; projects bigint; BEGIN
 SELECT count(*),count(DISTINCT a.project_id) INTO waiting,projects
 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
 WHERE a.source='filed' AND a.withdrawn_at IS NULL AND a.lead IS NULL AND a.given_back_at IS NULL AND w.state NOT IN ('done','cancelled');
 RAISE NOTICE 'filed together: % agent-filed bug(s) approved on their own wait for a lead in % project(s); each eligible one is a candidate now, all at once',
   waiting,projects;
END $$;
