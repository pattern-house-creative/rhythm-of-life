-- A Household ticket's depends_on links are removed as its work fields are changed (docs/security.md,
-- Household tickets are team records; docs/dev/memory.md section 5; docs/dev/work-layer.md, Who may change a ticket).
-- Migration 146 permits any login that reads Family to change the work fields of a Family work item.
-- Dependency removal now uses the same permission. Other links keep their existing ownership checks.
--
-- The rule: a depends_on link whose source end (the ticket that waits) is a team record for this login (146's
-- memory_team_record: a Family work item, not held for review, in no capsule slot, and an enabled AI client's or app
-- login that reads Family) may be removed by that login, as it may change that ticket's state and priority. A depends_on
-- link says only whether the ticket that waits can start: list_work's blocked and dispatch's hold are read from it, so it
-- is a work field in all but name, and whoever may move the ticket's work along may also say it no longer waits.
--
-- Why only depends_on, and only from the ticket that waits, so private memories and other people's records stay
-- protected:
-- - Every other type (relates_to, drawn_from, caused_by and the rest) says what a memory means or where it came from,
--   and may join a ticket to a person's own Family note. Those keep 052's rule: the link's maker, another login of the
--   same person, or whoever may change its source end under the author lock (either end for relates_to and for an
--   automatic link). A link a person made between their ticket and their note stays theirs.
-- - The waiting ticket's end decides, never the other: a depends_on link that ends at a team record (another memory
--   waits on it) is not opened by that end.
-- - A Private ticket is never a team record (only a Family one is), and depends_on joins two memories of one scope only
--   (080), so a link between two Private tickets stays its owner's. unlink still needs both ends read by the caller
--   (052's memory_link_end), so no login reaches a memory it does not read.
-- - A ticket held for review or in a capsule slot (a charter) is no team record: its links keep the author lock.
-- - With scopes off nothing changes: every AI client's and app login may remove every made link then already.
--
-- 1. memory_team_unlink(principal, link, scoped): whether this login removes this made link as a team record's: a
--    depends_on link whose source end is a team record for it.
-- 2. memory_link_may_remove (052, as 062 replaced it) takes it as one more way, replaced in place from its current
--    definition (pg_get_functiondef), one line, refusing to run if that line is not there exactly once. unlink_memories
--    and connections' may_unlink both read memory_link_may_remove, so the two agree and an agent can tell before it
--    tries. The refusal's words, for every login still refused, are unchanged.
--
-- What keeps its rules: dismissing the map's suggestions between two memories (unlink's second part: whoever may change
-- either end under the author lock), a supersedes link (never unlinked), link_memories (146's) and every other writer.
-- Removing a link changes no memory, as before (052): no revision moves and no audit row is written. Dispatch reads what
-- an approved ticket waits on from its links on each pass (080's memory_work_waiting), so once the link is gone the
-- ticket goes to its lead under the approval it already has and its lead is told it can start (121's unblocked notice):
-- no new Good to go.
--
-- It follows migration 148 and changes no row: nothing is backfilled, no ticket moves, so dispatch need not be paused.

DO $$ BEGIN
 IF NOT EXISTS(SELECT FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check'
     AND pg_get_constraintdef(oid) LIKE '%''supervision_retired''%')
   OR to_regprocedure('memory_team_record(uuid,memories,boolean)') IS NULL
   OR to_regprocedure('memory_link_may_remove(uuid,made_links,boolean)') IS NULL THEN
   RAISE EXCEPTION 'Migration 150 follows 148 (supervision retired): upgrade to it first'; END IF;
 IF to_regprocedure('memory_team_unlink(uuid,made_links,boolean)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 150 has run already, or in part: tell the maintainers'; END IF;
END $$;

-- 1. Whether a login removes a made link as a team record's: a depends_on link from a ticket that is one for it.
CREATE FUNCTION memory_team_unlink(p_principal uuid,l made_links,p_scoped boolean) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce(l.type='depends_on'
   AND EXISTS(SELECT 1 FROM memories m WHERE m.id=l.source_id AND memory_team_record(p_principal,m,p_scoped)),false)
$$;

-- 2. Who may remove a made link, with that one more way.
DO $$ DECLARE fn regprocedure:='memory_link_may_remove(uuid,made_links,boolean)'::regprocedure; def text;
 anchor text:='AND memory_may_change(p_principal,m.subject_id,m.author_id,true)) END';
 replacement text:='AND memory_may_change(p_principal,m.subject_id,m.author_id,true))
     OR memory_team_unlink(p_principal,l,true) END';
BEGIN
 def:=pg_get_functiondef(fn);
 IF (length(def)-length(replace(def,anchor,'')))/length(anchor)<>1 THEN
   RAISE EXCEPTION 'Migration 150 found an unexpected %: tell the maintainers',fn; END IF;
 EXECUTE replace(def,anchor,replacement);
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION memory_team_unlink(uuid,made_links,boolean) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION memory_team_unlink(uuid,made_links,boolean),memory_link_may_remove(uuid,made_links,boolean) FROM PUBLIC;

-- What it found, for a rehearsal: the depends_on links from a Family work item, which until now only their maker, the
-- ticket's author or a Family admin removed.
DO $$ DECLARE links bigint; BEGIN
 SELECT count(*) INTO links FROM made_links l JOIN memories m ON m.id=l.source_id
 WHERE l.type='depends_on' AND l.lifecycle='active' AND m.subject_id='household' AND m.scope='shared' AND m.hold IS NULL
   AND m.capsule IS NULL AND EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id);
 RAISE NOTICE 'team record unlink: % depends_on link(s) from a Family work item may be removed by any login that reads Family once per-person scopes are on, as its work fields are changed; no row changed',
   links;
END $$;
