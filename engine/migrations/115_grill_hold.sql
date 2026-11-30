-- Grill it's ticket lock as a checked function (docs/dev/agent-team.md, Projects; docs/dev/engine.md, Database login): Grill
-- it records a grill with its launch in one step, the ticket locked, so a Good to go or a claim that lands while the person
-- presses waits on that lock and then refuses the grill (migration 114). The engine took that lock itself, with SELECT ...
-- FOR UPDATE on the ticket's memory row, and PostgreSQL asks UPDATE rights for a row lock, which the engine's own login has
-- on no memory table: they change only through their checked functions (checked_tables()). So on an install with its own
-- engine login every press was refused ("permission denied for table memories") and nothing was recorded, while the
-- database tests, run as the table owner, passed. One object:
--
-- 1. work_grill_hold(ticket): locks the ticket's memory row FOR UPDATE, as the owner, in the caller's transaction, and
--    nothing more: it changes no row and returns nothing. The lock lasts until that transaction ends, as the engine's own
--    did. AgentTeam.BeginGrill calls it, then reads work_grill_refusal again in a statement of its own, as before. The
--    engine's login gets EXECUTE when migrate gives it every function (Engine.GrantLogin).
--
-- It follows migration 114 (Grill it). Nothing needs dispatch paused: it adds a function and changes no row.

DO $$ BEGIN
 IF to_regprocedure('work_grill_refusal(uuid)') IS NULL OR to_regclass('work_grills') IS NULL THEN
   RAISE EXCEPTION 'Migration 115 follows 114 (Grill it): upgrade to it first'; END IF;
 IF to_regprocedure('work_grill_hold(uuid)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 115 has run in part: tell the maintainers'; END IF;
END $$;

CREATE FUNCTION work_grill_hold(p_ticket uuid) RETURNS void LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 PERFORM 1 FROM memories WHERE id=p_ticket FOR UPDATE;
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION work_grill_hold(uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 REVOKE ALL ON FUNCTION work_grill_hold(uuid) FROM PUBLIC;
END $$;
