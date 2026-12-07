-- Supervision uses the existing dispatch pass and durable notice/decision log. Both owner switches start off.
ALTER TABLE dispatch_settings
 ADD COLUMN review_enabled boolean NOT NULL DEFAULT false,
 ADD COLUMN review_minutes integer NOT NULL DEFAULT 30 CHECK(review_minutes BETWEEN 10 AND 10080),
 ADD COLUMN review_next timestamptz,
 ADD COLUMN archive_enabled boolean NOT NULL DEFAULT false,
 ADD COLUMN archive_minutes integer NOT NULL DEFAULT 10080 CHECK(archive_minutes BETWEEN 1 AND 525600),
 ADD COLUMN archive_only text CHECK(length(archive_only) BETWEEN 1 AND 400 AND archive_only !~ '[[:cntrl:]]');

DO $$ DECLARE rule text;
BEGIN
 SELECT pg_get_expr(conbin,conrelid) INTO STRICT rule FROM pg_constraint
 WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check';
 ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check;
 EXECUTE 'ALTER TABLE dispatch_log ADD CONSTRAINT dispatch_log_event_check CHECK (event IN (''supervision'',''assessment'',''alignment'',''supervision_settings'') OR '||rule||')';
END $$;

CREATE TABLE dispatch_hygiene(
 connection_id uuid NOT NULL,thread_id text NOT NULL,checked_at timestamptz NOT NULL,reason text NOT NULL,
 PRIMARY KEY(connection_id,thread_id),FOREIGN KEY(connection_id,thread_id) REFERENCES agent_threads ON DELETE CASCADE);
REVOKE ALL ON dispatch_hygiene FROM PUBLIC;

-- Both ends of a comparison must be authorized on the same T3 connection. The payload contains
-- no ticket/receipt prose, credentials, branch names, plans or private memory. A fresh lookup fences delivery.
CREATE VIEW dispatch_supervision_work AS
 SELECT o.connection_id,o.item,o.grant_id,o.lead,o.thread,t.project_id AS t3_project,p.slug AS project,m.revision,w.state,
   CASE WHEN t.observed_at>=now()-interval '5 minutes' AND t.gone_at IS NULL AND NOT t.archived THEN t.provider END AS account,t.model, s.orchestrator, t.latest_run_id AS lead_run,
   greatest(a.handed_at,m.updated_at,receipt.written_at) AS progress,
   (memory_work_claim(m.id)).claim_id IS NOT NULL AS claimed,
   CASE
    WHEN a.waiting IS NOT NULL OR EXISTS(SELECT FROM model_limits ml WHERE ml.connection_id=o.connection_id AND ml.until>now()
      AND (ml.instance=t.provider AND ml.model IN (t.model,'*') OR ml.instance=worker.provider AND ml.model IN (worker.model,'*'))) OR EXISTS(SELECT FROM model_moves v WHERE v.connection_id=o.connection_id
      AND v.state IN ('waiting','sent') AND (v.thread=t.thread_id OR v.thread=ANY(lane.threads))) THEN 'capacity'
    WHEN o.awaiting_closure OR o.detail->>'kind'='person' AND o.answer IS NULL OR t.asks_owner_since IS NOT NULL OR worker.asks_owner_since IS NOT NULL
      OR EXISTS(SELECT FROM agent_threads ch WHERE ch.connection_id=o.connection_id AND ch.thread_id=ANY(lane.threads)
        AND ch.asks_owner_since IS NOT NULL AND ch.gone_at IS NULL) THEN 'human'
    WHEN EXISTS(SELECT FROM memory_work_waiting(o.item)) THEN 'dependency'
    WHEN worker.active_run_id IS NULL AND worker.status IN ('failed','interrupted','cancelled','rolled_back')
      AND (memory_work_claim(m.id)).claim_id IS NOT NULL AND worker.observed_at>=now()-interval '5 minutes'
      AND greatest(worker.updated_at,receipt.written_at)<now()-make_interval(mins=>s.review_minutes) THEN 'stopped worker'
    WHEN t.active_run_id IS NOT NULL OR t.status IN ('preparing','queued','starting','running','waiting')
      OR EXISTS(SELECT FROM agent_threads ch WHERE ch.connection_id=o.connection_id AND ch.thread_id=ANY(lane.threads)
        AND ch.gone_at IS NULL AND NOT ch.archived AND (ch.active_run_id IS NOT NULL OR ch.status IN ('preparing','queued','starting','running','waiting')))
      THEN 'busy'
    WHEN o.detail->>'kind'='team' AND (o.detail->>'checkAt')::timestamptz>now() THEN 'planned'
    WHEN w.state='review' THEN 'review'
    WHEN t.archived OR t.gone_at IS NOT NULL OR t.status IN ('failed','interrupted','cancelled','rolled_back') THEN 'stopped'
    WHEN t.observed_at<now()-interval '5 minutes' THEN 'unobserved'
    WHEN greatest(a.handed_at,m.updated_at,receipt.written_at,t.updated_at)<now()-make_interval(mins=>s.review_minutes)
      THEN 'idle without a next step'
    ELSE 'in progress' END AS health,
   lane.id AS lane, lane.branch, m.tags,
   ARRAY(SELECT DISTINCT md5(lower(match[1])) FROM regexp_matches(m.content,
      '(migration[[:space:]]+[0-9]{2,6}|[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)+\.(?:cs|sql|tsx?|js|kt|py|json|md))','gi') match) AS artifacts,
   EXISTS(SELECT FROM dispatch_log n WHERE n.ticket=o.item AND n.kind='notice' AND n.told_at IS NULL AND n.closed_at IS NULL) AS handoff,
   o.detail->>'kind' AS outcome
 FROM work_current_outcomes o JOIN work_approvals a ON a.ticket=o.item AND a.grant_id=o.grant_id AND a.withdrawn_at IS NULL
 JOIN memories m ON m.id=o.item JOIN memory_projects p ON p.id=o.project_id
 JOIN resources r ON r.id=m.id AND r.subject_id='household' AND r.scope='shared' AND r.status='current'
 JOIN memory_work w ON w.memory_id=m.id JOIN dispatch_settings s ON s.connection_id=o.connection_id
 JOIN dispatch_leads l ON l.id=o.lead AND l.state='running'
 JOIN agent_threads t ON t.connection_id=o.connection_id AND t.thread_id=o.thread AND t.project_id=l.t3_project AND t.collection=p.slug
 JOIN connector_connections c ON c.id=s.connection_id AND c.settings->'projects'->t.project_id->>'collection'=p.slug
 LEFT JOIN dispatch_work_bindings binding ON binding.approval=a.id AND binding.lead=o.lead AND binding.worker<>t.thread_id
 LEFT JOIN agent_threads worker ON worker.connection_id=t.connection_id AND worker.thread_id=binding.worker
   AND worker.project_id=l.t3_project AND worker.parent_thread_id=t.thread_id AND worker.relationship='subagent'
 LEFT JOIN LATERAL (SELECT x.* FROM work_lanes x WHERE x.connection_id=o.connection_id AND o.item=ANY(x.tickets)
   AND x.state='open' LIMIT 1) lane ON true
 LEFT JOIN LATERAL (SELECT q.written_at FROM work_receipts q WHERE q.ticket=o.item ORDER BY q.sequence DESC LIMIT 1) receipt ON true
 WHERE s.mode='on' AND s.review_enabled AND m.subject_id='household' AND p.subject_id='household' AND m.scope='shared'
   AND NOT p.held AND p.status='active' AND m.status<>'deprecated' AND m.hold IS NULL AND memory_work_listed(m.id)
   AND dispatch_connection_of(p.id)=s.connection_id;

-- Automatic permission attaches only to confirmed dispatch-launched leads and their explicitly bound workers.
-- A completed lane alone proves neither identity nor lack of other work.
CREATE VIEW dispatch_archive_candidates AS
 SELECT DISTINCT t.connection_id,t.thread_id,t.project_id,l.thread AS lead_thread,t.latest_run_id,t.provider,t.model,s.archive_minutes,
   greatest(t.updated_at,l.closed_at) AS last_activity
 FROM dispatch_settings s JOIN connector_connections c ON c.id=s.connection_id
 JOIN dispatch_leads l ON l.connection_id=s.connection_id AND l.state='closed' AND l.source='orchestrator'
 JOIN agent_actions launched ON launched.id=l.request AND launched.verb='launch' AND launched.state='confirmed'
   AND launched.connection_id=l.connection_id AND launched.receipt->>'threadId'=l.thread
 JOIN memory_projects p ON p.id=l.project_id AND p.subject_id='household' AND NOT p.held AND p.status='active'
 JOIN agent_threads t ON t.connection_id=s.connection_id AND t.project_id=l.t3_project AND t.collection=p.slug
   AND (t.thread_id=l.thread OR t.relationship='subagent' AND t.parent_thread_id=l.thread AND EXISTS(
    SELECT FROM work_approvals a JOIN dispatch_work_actions h ON h.ticket=a.ticket AND h.grant_id=a.grant_id
    WHERE a.lead=l.id AND h.worker=t.thread_id AND h.operation='claim_work' AND h.revision_after IS NOT NULL))
 WHERE s.mode='on' AND s.archive_enabled AND (s.archive_only IS NULL OR s.archive_only=t.thread_id)
   AND t.thread_id IS DISTINCT FROM s.orchestrator AND c.settings->'projects'->t.project_id->>'collection'=p.slug
   AND dispatch_connection_of(p.id)=s.connection_id AND t.created_by IN ('agent','system') AND t.creation_source='mcp'
   AND t.settled AND NOT t.archived AND t.gone_at IS NULL AND t.observed_at>=now()-interval '5 minutes'
   AND EXISTS(SELECT FROM work_approvals evidence WHERE evidence.lead=l.id)
   AND t.updated_at<=l.closed_at AND greatest(t.updated_at,l.closed_at)<=now()-make_interval(mins=>s.archive_minutes)
   AND t.provider IS NOT NULL AND t.model IS NOT NULL
   AND NOT EXISTS(SELECT FROM model_limits ml WHERE ml.connection_id=t.connection_id AND ml.instance=t.provider
    AND ml.model IN (t.model,'*') AND ml.until>now())
   AND t.active_run_id IS NULL AND t.status IN ('completed','idle') AND t.asks_owner_since IS NULL
   AND NOT EXISTS(SELECT FROM agent_turns r WHERE r.connection_id=t.connection_id AND r.thread_id=t.thread_id
    AND r.status IN ('starting','queued','running','waiting','preparing'))
   AND NOT EXISTS(SELECT FROM dispatch_leads active WHERE active.connection_id=t.connection_id AND active.state<>'closed'
    AND (active.thread IN (t.thread_id,l.thread) OR active.reports_to=l.id))
   AND NOT EXISTS(SELECT FROM agent_threads ch WHERE ch.connection_id=t.connection_id AND ch.parent_thread_id=t.thread_id
    AND NOT ch.archived AND ch.gone_at IS NULL)
   AND NOT EXISTS(SELECT FROM work_goal_looks ck WHERE ck.connection_id=t.connection_id AND ck.thread=t.thread_id AND ck.state='running')
   AND NOT EXISTS(SELECT FROM model_moves v WHERE v.connection_id=t.connection_id AND v.thread=t.thread_id AND v.state IN ('waiting','sent'))
   AND NOT EXISTS(SELECT FROM dispatch_log n WHERE n.connection_id=t.connection_id AND n.lead=l.id AND n.kind='notice'
    AND n.told_at IS NULL AND n.closed_at IS NULL)
   AND NOT EXISTS(SELECT FROM work_lanes x WHERE x.connection_id=t.connection_id AND x.state='open'
    AND (t.thread_id=ANY(x.threads) OR x.project_id=p.id AND x.branch=t.branch))
   AND NOT EXISTS(SELECT FROM dispatch_claim_threads h JOIN memory_work_claims cl ON cl.claim_id=h.claim_id
    WHERE h.connection_id=t.connection_id AND h.thread=t.thread_id AND cl.expires_at>now())
   AND NOT EXISTS(SELECT FROM agent_actions a WHERE a.connection_id=t.connection_id AND a.target=t.thread_id
    AND (a.state IN ('requested','queued','unknown') OR a.write_name='managedArchive' OR a.verb='unarchive'))
   AND NOT EXISTS(SELECT FROM (
    SELECT a.ticket FROM work_approvals a WHERE a.lead=l.id
    UNION SELECT h.ticket FROM dispatch_work_actions h JOIN work_approvals a ON a.ticket=h.ticket AND a.grant_id=h.grant_id
      JOIN dispatch_leads other ON other.id=a.lead WHERE h.worker=t.thread_id AND other.connection_id=t.connection_id
    UNION SELECT a.ticket FROM dispatch_work_bindings b JOIN work_approvals a ON a.id=b.approval
      JOIN dispatch_leads other ON other.id=b.lead WHERE b.worker=t.thread_id AND other.connection_id=t.connection_id
    UNION SELECT unnest(x.tickets) FROM work_lanes x WHERE x.connection_id=t.connection_id AND t.thread_id=ANY(x.threads)
    UNION SELECT h.ticket FROM dispatch_claim_threads cl JOIN dispatch_work_actions h ON h.claim_id=cl.claim_id
      WHERE cl.connection_id=t.connection_id AND cl.thread=t.thread_id
    UNION SELECT x.work_id FROM agent_actions x WHERE x.connection_id=t.connection_id AND x.work_id IS NOT NULL
      AND (x.target=t.thread_id OR x.receipt->>'threadId'=t.thread_id)
   ) attached LEFT JOIN memories m ON m.id=attached.ticket LEFT JOIN memory_work w ON w.memory_id=m.id
     LEFT JOIN resources r ON r.id=attached.ticket
    WHERE m.project_id IS DISTINCT FROM p.id OR m.subject_id IS DISTINCT FROM 'household' OR m.scope IS DISTINCT FROM 'shared'
     OR r.subject_id IS DISTINCT FROM 'household' OR r.scope IS DISTINCT FROM 'shared' OR r.status IS DISTINCT FROM 'current'
     OR m.hold IS NOT NULL OR NOT memory_work_listed(m.id) OR w.state IS NULL OR w.state NOT IN ('done','cancelled')
     OR (memory_work_claim(m.id)).claim_id IS NOT NULL OR (work_open_ship_check((work_lane_of(m.id)).id,m.id)).id IS NOT NULL
     OR EXISTS(SELECT FROM work_receipts q WHERE q.ticket=m.id AND q.kind='closing' AND NOT EXISTS(
       SELECT FROM work_receipts v WHERE v.ticket=m.id AND v.sequence>q.sequence AND v.outcome_kind='verified'))
     OR EXISTS(SELECT FROM dispatch_log n WHERE n.ticket=m.id AND n.kind='notice' AND n.told_at IS NULL AND n.closed_at IS NULL));

