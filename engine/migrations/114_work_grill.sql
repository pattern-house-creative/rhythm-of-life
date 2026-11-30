-- Grill it on Projects (docs/dev/agent-team.md, Projects): a person starts a T3 session on a ticket no agent works, whose
-- first message is a prompt the install keeps, with the ticket's id put in where it says {ticket}. The session asks its
-- questions with its question tool, so they show under Needs you. It adds no event to dispatch's log. Four objects, and
-- one function replaced:
--
-- 1. dispatch_settings.grill_prompt: the prompt, a setting of each T3 that the operator sets on the host
--    (rhythm dispatch configure --grill-prompt "<text with {ticket}>"); null where Grill isn't set up. A page never sends
--    it, and no feed gives it: the cards say only whether Grill is offered.
-- 2. work_grills: each grill launch, by its request id (the launch in agent_actions it is, which names the ticket as its
--    work item), its ticket, the model pool target, permission mode and worktree it was sent with, so a second press while
--    one is starting or running answers with that session, and a retry of a launch whose answer was lost is sent as it
--    was. A grill is recorded in the same transaction as its launch action, with the ticket locked and
--    work_grill_refusal read again, so a Good to go or a claim that lands during the press is never grilled past.
-- 3. work_grill_refusal(ticket): why a ticket may not be grilled, in the words the card shows and the write is refused
--    with, or null: a ticket not in Backlog or Ready, one with an approval in force (work_current_grant's), handed to a
--    lead or not (an approved ticket is about to be worked, and a grill would rewrite its words: Undo its Good to go
--    first), and one a live claim holds.
-- 4. work_grill_live(ticket): whether the ticket's newest grill is live: its launch still open (starting, or its answer
--    lost), or confirmed with its session not yet listed (ten minutes), or listed and still running or holding a question
--    for a person. Agent Team reads the same with T3's own words (AgentTeam.Grills).
-- 5. dispatch_ineligible, replaced (migration 106's body, line for line, and one line more): a ticket with a live grill is
--    not eligible ('grilled'), so neither admission nor auto-approval hands it to a lead until the grill ends; a Good to
--    go given meanwhile waits.
--
-- It needs only migration 111 (the owner's Close), so it applies before or after 112 and 113. Nothing needs dispatch
-- paused.

DO $$ BEGIN
 IF to_regprocedure('work_owner_close(uuid,uuid,integer,text)') IS NULL THEN
   RAISE EXCEPTION 'Migration 114 follows 111 (the owner''s Close): upgrade to it first'; END IF;
 IF EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid='dispatch_settings'::regclass AND attname='grill_prompt' AND NOT attisdropped)
   OR to_regclass('work_grills') IS NOT NULL OR to_regprocedure('work_grill_refusal(uuid)') IS NOT NULL
   OR to_regprocedure('work_grill_live(uuid)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 114 has run in part: tell the maintainers'; END IF;
END $$;

-- One line or several, tabs kept, no other control character; it names the ticket at least once.
ALTER TABLE dispatch_settings ADD COLUMN grill_prompt text
 CHECK(grill_prompt IS NULL OR char_length(grill_prompt) BETWEEN 1 AND 4000 AND strpos(grill_prompt,'{ticket}')>0
   AND translate(grill_prompt,E'\n\t','') !~ '[[:cntrl:]]');

CREATE TABLE work_grills(
 request uuid PRIMARY KEY REFERENCES agent_actions ON DELETE CASCADE,
 ticket uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 -- The model pool's target T3 was sent: {name, instance, driver, model, effort, option, poolRevision}.
 target jsonb NOT NULL CHECK(jsonb_typeof(target)='object' AND length(target::text)<=2000),
 runtime_mode text CHECK(runtime_mode IS NULL OR runtime_mode ~ '^[a-z][a-z-]{0,39}$'),
 -- The worktree T3 makes for the session: {type: worktree, baseRef, startFromOrigin}.
 workspace jsonb CHECK(workspace IS NULL OR jsonb_typeof(workspace)='object' AND length(workspace::text)<=1000),
 created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX work_grills_ticket ON work_grills(ticket,created_at DESC);
REVOKE ALL ON work_grills FROM PUBLIC;

CREATE FUNCTION work_grill_refusal(p_ticket uuid) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE w memory_work; claim text;
BEGIN
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket;
 IF w.memory_id IS NULL THEN RETURN 'This memory is no work item.'; END IF;
 IF w.state NOT IN ('backlog','ready') THEN
   RETURN format('Grill is for a ticket in Backlog or Ready, and this one is %s.',initcap(w.state)); END IF;
 -- An approval in force, as work_current_grant reads it, that dispatch ever handed to a lead: given back to the
 -- orchestrator, it keeps when it was handed.
 IF EXISTS(SELECT 1 FROM work_approvals a JOIN memories m ON m.id=a.ticket
   WHERE a.ticket=p_ticket AND a.project_id=m.project_id AND a.withdrawn_at IS NULL AND a.handed_at IS NOT NULL) THEN
   RETURN 'Dispatch handed this ticket to a lead: Grill is for a ticket no agent works.'; END IF;
 -- Any other approval in force: the ticket is about to be worked.
 IF work_current_grant(p_ticket) IS NOT NULL THEN
   RETURN 'This ticket is approved for dispatch: Undo its Good to go to grill it first.'; END IF;
 claim:=(memory_work_claim(p_ticket)).label;
 IF claim IS NOT NULL THEN
   RETURN format('%s holds this ticket now: Grill is for a ticket no agent works.',claim); END IF;
 RETURN NULL;
END $$;

-- The ticket's newest grill is live: as AgentTeam.Grills reads it, with the thread's question as agent_threads keeps it.
CREATE FUNCTION work_grill_live(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce((
   SELECT a.state IN ('requested','queued','unknown')
     OR a.state='confirmed' AND a.receipt->>'threadId' IS NOT NULL AND (
       t.thread_id IS NULL AND coalesce(a.confirmed_at,a.created_at)>now()-interval '10 minutes'
       OR t.gone_at IS NULL AND NOT t.archived
         AND (t.status IN ('preparing','queued','starting','running','waiting') OR t.asks_owner_since IS NOT NULL))
   FROM work_grills g JOIN agent_actions a ON a.id=g.request
   LEFT JOIN agent_threads t ON t.connection_id=a.connection_id AND t.thread_id=a.receipt->>'threadId'
   WHERE g.ticket=p_ticket ORDER BY g.created_at DESC LIMIT 1),false)
$$;

-- Migration 106's body, line for line, with one line more: a ticket with a live grill is not eligible.
CREATE OR REPLACE FUNCTION dispatch_ineligible(p_item uuid) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE
   WHEN w.memory_id IS NULL THEN 'not_work'
   WHEN m.scope='private' THEN 'private'
   WHEN m.hold IS NOT NULL THEN 'held'
   WHEN m.status='deprecated' OR NOT memory_work_listed(m.id) THEN 'not_listed'
   WHEN p.slug IS NULL OR p.held OR p.status<>'active' THEN 'no_project'
   WHEN w.state<>'ready' THEN 'not_ready'
   WHEN w.assignee_person IS NOT NULL OR w.assignee_label IS NOT NULL THEN 'assigned'
   WHEN EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=m.id AND c.expires_at>now()) THEN 'claimed'
   WHEN work_grill_live(m.id) THEN 'grilled'
   WHEN EXISTS(SELECT 1 FROM memory_work_waiting(m.id)) THEN 'blocked'
   WHEN work_milestone(w.work_type,m.tags,m.content) THEN 'milestone'
 END
 FROM memories m LEFT JOIN memory_work w ON w.memory_id=m.id LEFT JOIN memory_projects p ON p.id=m.project_id
 WHERE m.id=p_item
$$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_grill_refusal(uuid)'::regprocedure,
  'work_grill_live(uuid)'::regprocedure,
  'dispatch_ineligible(uuid)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the T3s whose settings will hold a prompt (none until the operator
-- sets one), and the tickets in Backlog or Ready, with how many of them may be grilled (no approval in force, no claim).
DO $$ DECLARE t3s bigint; listed bigint; free bigint; BEGIN
 SELECT count(*) INTO t3s FROM dispatch_settings;
 SELECT count(*),count(*) FILTER (WHERE work_grill_refusal(w.memory_id) IS NULL) INTO listed,free
 FROM memory_work w WHERE w.state IN ('backlog','ready');
 RAISE NOTICE 'work grill: % T3(s) with dispatch settings, none with a grill prompt yet; % ticket(s) in Backlog or Ready, % of them unapproved and unclaimed',
   t3s,listed,free;
END $$;
