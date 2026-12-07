-- A lead whose T3 thread is settled keeps taking work while it holds an unfinished ticket (docs/dev/dispatch.md, Leads).
-- Settled is how T3 files a thread away in its sidebar (t3_thread_organize settle), and T3 may settle a lead's thread on
-- its own when a run ends; a message Rhythm sends it (t3_thread_send, mode auto) still reaches it and starts a turn. 106's
-- dispatch_routable_leads left out every running lead whose thread is settled, so a route to a lead still holding open
-- tickets was refused and admission handed it no newly approved ticket. One view made again, no table, no row changed:
--
-- 1. dispatch_routable_leads: 106's view line for line, but a running lead whose thread is settled stays in it while an
--    approval in force handed to it names a ticket that is not Done or Cancelled (the test that keeps a lead open,
--    Dispatcher.CloseFinished). A thread archived, gone, not observed in the last five minutes, cancelled or rolled back,
--    or in another T3 project, and a settled one whose lead holds no unfinished ticket, stay out as before.
--
-- The view is dropped and made again rather than replaced: 106 made it over dispatch_leads.*, and 107 and 110 added
-- columns to dispatch_leads since, which CREATE OR REPLACE VIEW cannot put before observed_status. The engine reads it by
-- name and by column; no view or function reads it. It needs 106 and nothing after it. Nothing needs dispatch paused: an
-- engine of the release before reads the same view by the same columns and so routes to and hands work to such a lead too.

DO $$ BEGIN
 IF to_regclass('dispatch_routable_leads') IS NULL THEN
   RAISE EXCEPTION 'Migration 123 follows 106 (dispatch_routable_leads): upgrade to it first'; END IF;
 IF pg_get_viewdef('dispatch_routable_leads'::regclass) ~ 'work_approvals' THEN
   RAISE EXCEPTION 'dispatch_routable_leads keeps a settled lead with open tickets already: migration 123 has run, tell the maintainers'; END IF;
 IF pg_get_viewdef('dispatch_routable_leads'::regclass) !~ 'NOT t\.settled' THEN
   RAISE EXCEPTION 'dispatch_routable_leads is not the view migration 106 made: tell the maintainers'; END IF;
END $$;

DROP VIEW dispatch_routable_leads;

-- Leads that may take new approvals: launching, or running and freshly seen in their project, with a thread that is not
-- settled or a lead that holds an unfinished ticket.
CREATE VIEW dispatch_routable_leads AS
 SELECT l.*,t.status AS observed_status,t.runtime_mode AS observed_mode
 FROM dispatch_leads l JOIN memory_projects p ON p.id=l.project_id
 LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
 WHERE l.state='launching' OR l.state='running' AND (
   t.thread_id IS NULL AND l.created_at>now()-interval '5 minutes'
   OR t.collection=p.slug AND NOT t.archived AND t.gone_at IS NULL AND t.observed_at>=now()-interval '5 minutes'
     AND t.status NOT IN ('cancelled','rolled_back')
     AND (NOT t.settled OR EXISTS(SELECT 1 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
       WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND w.state NOT IN ('done','cancelled'))));

-- What it found, so a rehearsal can be checked by eye: the running leads whose thread is settled, those holding an
-- unfinished ticket (they take work again) and those holding none (they stay out, and close as before).
DO $$ DECLARE kept bigint; left_out bigint; BEGIN
 SELECT count(*) FILTER (WHERE x.holds),count(*) FILTER (WHERE NOT x.holds) INTO kept,left_out FROM (
   SELECT EXISTS(SELECT 1 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
     WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND w.state NOT IN ('done','cancelled')) AS holds
   FROM dispatch_leads l JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
   WHERE l.state='running' AND t.settled) x;
 RAISE NOTICE 'settled leads: % running lead(s) whose T3 thread is settled hold an unfinished ticket and take work again; % hold none and stay out',
  kept,left_out;
END $$;
