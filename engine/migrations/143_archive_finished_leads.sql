-- Archive inactive sessions of closed dispatch leads after the configured grace period.
-- Descendant sessions go before their parents. Existing protection and Undo still apply.
--
-- 1. dispatch_hygiene takes kind: read (the pass read the session in T3 just before archiving it, as before) or listed
--    (a finished session the records cannot prove safe, listed for a person with its reason). Rows already there are read.
-- 2. dispatch_archive_sessions (new): every unarchived session of a closed, dispatch-launched lead's tree (the lead's own
--    thread and the subagent sessions it and its workers started through T3, created by an agent over MCP), where the
--    owner's archive switch covers it, with hold and reason: protected (it holds work, a claim, a turn, a question, a usage
--    wait or a person's decision), waiting (idle for less than the grace, or its own workers are archived first), review
--    (finished, but the records cannot prove it safe) or none (eligible now).
-- 3. dispatch_archive_candidates: made again over 2, the sessions with no hold, by the same columns and parent_thread.
--
-- Settled is not needed: dispatch's own close of the lead, every ticket Done or Cancelled and verified, and the session
-- idle for the grace since its last activity (T3's updatedAt, or the lead's closure when later) stand in for it. The view
-- is dropped and made again: the engine reads it by name and column, and no view or function reads it. Nothing needs
-- dispatch paused: no row moves and nothing is archived when it runs.

DO $$ BEGIN
 IF to_regclass('dispatch_hygiene') IS NULL OR to_regclass('dispatch_archive_candidates') IS NULL THEN
   RAISE EXCEPTION 'Migration 143 follows 142 (dispatch supervision): upgrade to it first'; END IF;
 IF to_regclass('dispatch_archive_sessions') IS NOT NULL OR EXISTS(SELECT FROM pg_attribute
   WHERE attrelid='dispatch_hygiene'::regclass AND attname='kind' AND NOT attisdropped) THEN
   RAISE EXCEPTION 'Migration 143 has run already, or in part: tell the maintainers'; END IF;
END $$;

ALTER TABLE dispatch_hygiene ADD COLUMN kind text NOT NULL DEFAULT 'read' CHECK(kind IN ('read','listed'));

DROP VIEW dispatch_archive_candidates;

CREATE VIEW dispatch_archive_sessions AS
WITH RECURSIVE tree AS (
 SELECT l.id AS lead,l.connection_id,l.project_id,l.t3_project,l.thread AS lead_thread,l.closed_at,
   l.thread AS thread_id,NULL::text AS parent_thread,0 AS depth
 FROM dispatch_leads l
 JOIN agent_actions launched ON launched.id=l.request AND launched.verb='launch' AND launched.state='confirmed'
   AND launched.connection_id=l.connection_id AND launched.receipt->>'threadId'=l.thread
 WHERE l.state='closed' AND l.source='orchestrator' AND l.thread IS NOT NULL
   AND EXISTS(SELECT FROM work_approvals evidence WHERE evidence.lead=l.id)
 UNION ALL
 SELECT up.lead,up.connection_id,up.project_id,up.t3_project,up.lead_thread,up.closed_at,ch.thread_id,ch.parent_thread_id,up.depth+1
 FROM tree up JOIN agent_threads ch ON ch.connection_id=up.connection_id AND ch.parent_thread_id=up.thread_id
   AND ch.project_id=up.t3_project AND ch.relationship='subagent' AND ch.created_by IN ('agent','system') AND ch.creation_source='mcp'
 WHERE up.depth<8)
SELECT DISTINCT ON (t.connection_id,t.thread_id) t.connection_id,t.thread_id,t.project_id,x.lead_thread,x.parent_thread,
  t.latest_run_id,t.provider,t.model,s.archive_minutes,greatest(t.updated_at,x.closed_at) AS last_activity,x.lead,x.depth,
  why.r[1] AS hold,why.r[2] AS reason
FROM tree x
JOIN dispatch_settings s ON s.connection_id=x.connection_id
JOIN connector_connections c ON c.id=s.connection_id
JOIN memory_projects p ON p.id=x.project_id AND p.subject_id='household' AND NOT p.held AND p.status='active'
JOIN agent_threads t ON t.connection_id=x.connection_id AND t.thread_id=x.thread_id AND t.project_id=x.t3_project AND t.collection=p.slug
-- The tickets the session is tied to, as 142 found them: its lead's, those it acted on or was bound to, its lanes', its
-- claims' and its actions'. Each must be Done or Cancelled, unclaimed, verified after its closing report, in this
-- Household project and readable as before, with no check or notice waiting.
CROSS JOIN LATERAL (
 SELECT coalesce(bool_or(coalesce(m.project_id IS DISTINCT FROM p.id OR m.subject_id IS DISTINCT FROM 'household'
     OR m.scope IS DISTINCT FROM 'shared' OR r.subject_id IS DISTINCT FROM 'household' OR r.scope IS DISTINCT FROM 'shared'
     OR r.status IS DISTINCT FROM 'current' OR m.hold IS NOT NULL OR w.state IS NULL OR NOT memory_work_listed(m.id),true)),false) AS elsewhere,
   coalesce(bool_or(coalesce(w.state NOT IN ('done','cancelled') OR (memory_work_claim(m.id)).claim_id IS NOT NULL
     OR (work_open_ship_check((work_lane_of(m.id)).id,m.id)).id IS NOT NULL,false)),false) AS unfinished,
   coalesce(bool_or(EXISTS(SELECT FROM work_receipts q WHERE q.ticket=m.id AND q.kind='closing' AND NOT EXISTS(
     SELECT FROM work_receipts v WHERE v.ticket=m.id AND v.sequence>q.sequence AND v.outcome_kind='verified'))),false) AS unverified,
   coalesce(bool_or(EXISTS(SELECT FROM dispatch_log n WHERE n.ticket=m.id AND n.kind='notice' AND n.told_at IS NULL
     AND n.closed_at IS NULL)),false) AS notice
 FROM (
  SELECT a.ticket FROM work_approvals a WHERE a.lead=x.lead
  UNION SELECT h.ticket FROM dispatch_work_actions h JOIN work_approvals a ON a.ticket=h.ticket AND a.grant_id=h.grant_id
    JOIN dispatch_leads other ON other.id=a.lead WHERE h.worker=t.thread_id AND other.connection_id=t.connection_id
  UNION SELECT a.ticket FROM dispatch_work_bindings b JOIN work_approvals a ON a.id=b.approval
    JOIN dispatch_leads other ON other.id=b.lead WHERE b.worker=t.thread_id AND other.connection_id=t.connection_id
  UNION SELECT unnest(l.tickets) FROM work_lanes l WHERE l.connection_id=t.connection_id AND t.thread_id=ANY(l.threads)
  UNION SELECT h.ticket FROM dispatch_claim_threads cl JOIN dispatch_work_actions h ON h.claim_id=cl.claim_id
    WHERE cl.connection_id=t.connection_id AND cl.thread=t.thread_id
  UNION SELECT a.work_id FROM agent_actions a WHERE a.connection_id=t.connection_id AND a.work_id IS NOT NULL
    AND (a.target=t.thread_id OR a.receipt->>'threadId'=t.thread_id)
 ) attached LEFT JOIN memories m ON m.id=attached.ticket LEFT JOIN memory_work w ON w.memory_id=m.id
 LEFT JOIN resources r ON r.id=attached.ticket) tied
-- The first hold that applies: protections first, then the grace, then the order (a session's own workers are archived
-- before it), then what a person reviews.
CROSS JOIN LATERAL (SELECT CASE
 WHEN t.thread_id=s.orchestrator THEN ARRAY['protected','It is dispatch''s orchestrator.']
 WHEN NOT coalesce(t.created_by IN ('agent','system') AND t.creation_source='mcp',false)
   THEN ARRAY['protected','A person started this session.']
 WHEN EXISTS(SELECT FROM agent_actions a WHERE a.connection_id=t.connection_id AND a.target=t.thread_id
   AND (a.verb='unarchive' OR a.write_name='managedArchive' AND a.state='confirmed'))
   THEN ARRAY['protected','It was brought back from the archive, so automatic archive leaves it.']
 WHEN EXISTS(SELECT FROM agent_actions a WHERE a.connection_id=t.connection_id AND a.target=t.thread_id
   AND a.state IN ('requested','queued','unknown')) THEN ARRAY['protected','An earlier action on it is still open.']
 WHEN EXISTS(SELECT FROM dispatch_leads active WHERE active.connection_id=t.connection_id AND active.state<>'closed'
   AND (active.thread IN (t.thread_id,x.lead_thread) OR active.reports_to=x.lead)) THEN ARRAY['protected','It or its lead leads open work.']
 WHEN t.active_run_id IS NOT NULL OR t.status IN ('preparing','queued','starting','running','waiting')
   OR EXISTS(SELECT FROM agent_turns u WHERE u.connection_id=t.connection_id AND u.thread_id=t.thread_id
     AND u.status IN ('starting','queued','running','waiting','preparing')) THEN ARRAY['protected','It is running a turn.']
 WHEN t.asks_owner_since IS NOT NULL THEN ARRAY['protected','It holds a question for the owner.']
 WHEN EXISTS(SELECT FROM model_limits ml WHERE ml.connection_id=t.connection_id AND ml.instance=t.provider
     AND ml.model IN (t.model,'*') AND ml.until>now())
   OR EXISTS(SELECT FROM model_moves v WHERE v.connection_id=t.connection_id AND v.thread=t.thread_id AND v.state IN ('waiting','sent'))
   THEN ARRAY['protected','It waits for account capacity.']
 WHEN EXISTS(SELECT FROM dispatch_claim_threads h JOIN memory_work_claims cl ON cl.claim_id=h.claim_id
   WHERE h.connection_id=t.connection_id AND h.thread=t.thread_id AND cl.expires_at>now()) THEN ARRAY['protected','It holds a claim on a ticket.']
 WHEN EXISTS(SELECT FROM work_lanes l WHERE l.connection_id=t.connection_id AND l.state='open'
   AND (t.thread_id=ANY(l.threads) OR l.project_id=p.id AND l.branch=t.branch)) THEN ARRAY['protected','Its lane is still open.']
 WHEN EXISTS(SELECT FROM work_goal_looks ck WHERE ck.connection_id=t.connection_id AND ck.thread=t.thread_id AND ck.state='running')
   THEN ARRAY['protected','A checker look is running in it.']
 WHEN tied.notice OR EXISTS(SELECT FROM dispatch_log n WHERE n.connection_id=t.connection_id AND n.lead=x.lead AND n.kind='notice'
   AND n.told_at IS NULL AND n.closed_at IS NULL) THEN ARRAY['protected','A notice for it or its lead is not delivered yet.']
 WHEN tied.elsewhere THEN ARRAY['protected','Its work is held, private or in another project.']
 WHEN tied.unfinished THEN ARRAY['protected','Its work is not finished.']
 WHEN t.observed_at<now()-interval '5 minutes' THEN ARRAY['protected','T3 has not shown it in the last five minutes.']
 WHEN greatest(t.updated_at,x.closed_at)>now()-make_interval(mins=>s.archive_minutes)
   THEN ARRAY['waiting','It has been idle for less than the grace.']
 WHEN EXISTS(SELECT FROM agent_threads ch WHERE ch.connection_id=t.connection_id AND ch.parent_thread_id=t.thread_id
   AND NOT ch.archived AND ch.gone_at IS NULL AND ch.relationship='subagent' AND ch.created_by IN ('agent','system')
   AND ch.creation_source='mcp' AND ch.project_id=t.project_id) THEN ARRAY['waiting','Its workers are archived first.']
 WHEN EXISTS(SELECT FROM agent_actions a WHERE a.connection_id=t.connection_id AND a.target=t.thread_id AND a.write_name='managedArchive')
   THEN ARRAY['review','Review manually: T3 did not archive it when asked.']
 WHEN tied.unverified THEN ARRAY['review','Review manually: a closing report on its work was never verified.']
 WHEN t.provider IS NULL OR t.model IS NULL THEN ARRAY['review','Review manually: T3 has not shown its account and model.']
 WHEN t.status NOT IN ('completed','idle') THEN ARRAY['review',format('Review manually: its last run ended %s.',t.status)]
 WHEN EXISTS(SELECT FROM agent_threads ch WHERE ch.connection_id=t.connection_id AND ch.parent_thread_id=t.thread_id
   AND NOT ch.archived AND ch.gone_at IS NULL AND NOT coalesce(ch.relationship='subagent' AND ch.created_by IN ('agent','system')
     AND ch.creation_source='mcp' AND ch.project_id=t.project_id,false))
   THEN ARRAY['review','Review manually: a session under it was not started by dispatch''s lead or its workers. Archive that one by hand first.']
 END AS r) why
WHERE s.mode='on' AND s.archive_enabled AND (s.archive_only IS NULL OR s.archive_only=t.thread_id)
  AND c.settings->'projects'->t.project_id->>'collection'=p.slug AND dispatch_connection_of(p.id)=s.connection_id
  AND NOT t.archived AND t.gone_at IS NULL
ORDER BY t.connection_id,t.thread_id,x.closed_at DESC;

-- The sessions the pass may archive now, after its fresh read of each in T3.
CREATE VIEW dispatch_archive_candidates AS
 SELECT connection_id,thread_id,project_id,lead_thread,latest_run_id,provider,model,archive_minutes,last_activity,parent_thread
 FROM dispatch_archive_sessions WHERE hold IS NULL;

-- What it found, so a rehearsal can be checked by eye. Nothing is archived or listed when it runs.
DO $$ DECLARE eligible bigint; review bigint; waiting bigint; protected bigint; BEGIN
 SELECT count(*) FILTER (WHERE hold IS NULL),count(*) FILTER (WHERE hold='review'),count(*) FILTER (WHERE hold='waiting'),
   count(*) FILTER (WHERE hold='protected') INTO eligible,review,waiting,protected FROM dispatch_archive_sessions;
 RAISE NOTICE 'session hygiene: % session(s) of closed leads eligible for automatic archive, % for a person to review, % waiting and % protected; none is archived or listed now',
  eligible,review,waiting,protected;
END $$;
