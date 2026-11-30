-- Slim dispatch (docs/dev/dispatch.md): the word "pickup" becomes "dispatch", and the records that double-checked what T3
-- already enforces fold away.
--
-- 1. dispatch_settings (pickup_control renamed): one row per T3, keyed by its connection. The owner, generation and
--    accountability switches go; the first supervisor is the orchestrator; each project's rules (ship, auto-approve, its
--    lead's pin, its permission mode) are keyed by the project's id.
-- 2. dispatch_leads: the leads, carried from pickup_leads with their ids, and the leads a person appointed by hand
--    (pickup_manual_owners).
-- 3. work_approvals carries the lead it was handed to (lead, handed_at), when started work waits on another ticket
--    (blocked_at) and when no model it may use has usage (waiting, waiting_until). Assignments, routing requests and
--    waits fold into it.
-- 4. dispatch_log (pickup_events renamed): every settings change, every decision (pickup_route_decisions) and every
--    notice to a lead, the orchestrator or a person (the inbox pickup_receipts and the follow-ups) is one row.
-- 5. A claim of dispatched work is labelled "T3 dispatch/<approval>/<worker> - <target>", names its branch, and is checked
--    against the approval and the ticket's require pin (dispatch_claim_guard). A lead chooses its workers without asking.
-- 6. agent_runs is agent_turns. The folded tables are kept as history and refuse writes; two worthless ones are dropped.
--
-- It runs only while dispatch is paused and nothing is in flight under the old rules: each refusal leaves the database as
-- it was. Its notices give the counts it carried, one line each.

-- ---- what "in flight" means ----

DO $$ BEGIN
 IF EXISTS(SELECT 1 FROM pickup_control WHERE mode='on') THEN
   RAISE EXCEPTION 'Pause dispatch before upgrading (rhythm pickup pause): dispatch is being rebuilt'; END IF;
 IF EXISTS(SELECT 1 FROM memory_work_claims WHERE label LIKE 'T3 pickup/%' AND expires_at>now()) THEN
   RAISE EXCEPTION 'A dispatched worker still holds its claim: let it report its closing or release it before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_leads WHERE state='launching') THEN
   RAISE EXCEPTION 'A lead is waiting to launch: let it start, or release its tickets, before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_assignments WHERE state='held') THEN
   RAISE EXCEPTION 'A held assignment is not settled: settle it (rhythm pickup release or bind) before upgrading'; END IF;
 -- A decision whose execution receipt still has to reach its thread: one that succeeded and names an assignment still
 -- open. A refused decision (its result an error), or one whose assignments all ended, is history: it is never delivered.
 IF EXISTS(SELECT 1 FROM pickup_route_decisions d WHERE d.notify_thread IS NOT NULL AND NOT d.notified AND NOT d.result ? 'error'
     AND EXISTS(SELECT 1 FROM pickup_assignments a WHERE a.state<>'ended' AND a.id::text IN (SELECT jsonb_array_elements_text(
       CASE WHEN jsonb_typeof(d.result->'assignments')='array' THEN d.result->'assignments' ELSE '[]'::jsonb END)))) THEN
   RAISE EXCEPTION 'An execution receipt is not delivered yet: let it be delivered before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_choice_waits) THEN
   RAISE EXCEPTION 'A decision waits for a model: let it settle before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM agent_actions a JOIN principals p ON p.id=a.principal_id
     WHERE p.name='pickup' AND p.role='system' AND a.state IN ('requested','queued','unknown')) THEN
   RAISE EXCEPTION 'A launch or a message Rhythm sent is not settled yet: wait for it (at most 30 minutes) before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_leads WHERE state='running' AND thread IS NULL AND connection_id IS NOT NULL) THEN
   RAISE EXCEPTION 'A running lead has no thread: release its tickets (rhythm pickup release) before upgrading'; END IF;
 IF EXISTS(SELECT 1 FROM pickup_assignments WHERE state<>'ended' AND execution IS NOT NULL AND worker_thread IS NULL) THEN
   RAISE EXCEPTION 'A worker was sent its ticket and has not started it yet: let it start (or release the ticket) before upgrading'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- ---- before anything changes ----

-- The current outcomes as 105 reads them, to prove the carry of the outcome match (below).
CREATE TEMP TABLE dispatch_old_outcomes ON COMMIT DROP AS
 SELECT o.item,o.outcome,o.thread,o.connection_id,
   -- The lead whose assignment made it the owner (null for a lead a person registered by hand).
   (SELECT a.lead_id FROM pickup_assignments a JOIN pickup_leads l ON l.id=a.lead_id WHERE a.id=o.assignment AND l.thread=o.thread) AS lead
 FROM pickup_current_outcomes o;
-- The grant in force for every work item, as 105 reads it.
CREATE TEMP TABLE dispatch_old_grants ON COMMIT DROP AS
 SELECT w.memory_id AS ticket,pickup_current_grant(w.memory_id) AS grant_id FROM memory_work w;
-- Who leads each approval today: its assignment's lead, by (ticket, grant).
CREATE TEMP TABLE dispatch_handed ON COMMIT DROP AS
 SELECT a.item AS ticket,a.grant_id,a.lead_id AS lead,a.created_at AS handed_at,a.state,a.outcome,
   -- The lead knew of it: launched with it in its brief, its worker bound, or its arrival told.
   (a.state IN ('launched','bound','held') OR EXISTS(SELECT 1 FROM pickup_receipts r WHERE r.assignment=a.id AND r.kind='arrival'
     AND r.woken_at IS NOT NULL)) AS known,
   (SELECT max(r.woken_at) FROM pickup_receipts r WHERE r.assignment=a.id AND r.kind='arrival') AS told_at
 FROM pickup_assignments a;
-- The counts the notice gives, read before the carry.
CREATE TEMP TABLE dispatch_old_counts ON COMMIT DROP AS SELECT
 (SELECT count(*) FROM pickup_leads WHERE connection_id IS NOT NULL) AS leads,
 (SELECT count(*) FROM pickup_leads WHERE connection_id IS NULL) AS unconnected,
 (SELECT count(*) FROM pickup_followups) AS followups,
 (SELECT count(*) FROM pickup_route_decisions) AS decisions,
 (SELECT count(*) FROM pickup_receipts WHERE woken_at IS NULL AND acknowledged_at IS NULL AND kind IN ('arrival','blocked','unblocked','review',
   'interrupted','withdrawn','followup','resume','limited','mode_capped','owner_answer','team_check','missing_outcome','lead_escalation',
   'missing_lead')) AS notices,
 (SELECT count(*) FROM work_approvals a JOIN dispatch_handed h ON h.ticket=a.ticket AND h.grant_id=a.grant_id
   WHERE a.withdrawn_at IS NULL AND h.outcome='released' AND NOT EXISTS(SELECT 1 FROM pickup_manual_owners o JOIN connector_connections cc
     ON cc.id=o.connection_id WHERE o.item=a.ticket)) AS released,
 (SELECT coalesce(bool_or(owner='native' AND accountability),false) FROM pickup_control WHERE connection_id IS NOT NULL) AS accountable,
 (SELECT coalesce(sum(greatest(cardinality(supervisors)-1,0)),0)::int FROM pickup_control WHERE connection_id IS NOT NULL) AS supervisors;

-- The views over the folded records go first: the tables under them change.
DROP VIEW pickup_current_outcomes;
DROP VIEW pickup_owner_gaps;
DROP VIEW pickup_work_owners;
DROP VIEW pickup_routable_leads;
-- The receipts 105 matched for each hand registration: its thread and connection, and no assignment (or its ticket's open
-- one). After the carry they take the grant the ticket ends up with, so its current outcome stays.
CREATE TEMP TABLE dispatch_manual_receipts ON COMMIT DROP AS
 SELECT r.id AS receipt,o.item,o.connection_id,o.thread FROM pickup_manual_owners o JOIN work_receipts r ON r.ticket=o.item
   AND r.lead_thread=o.thread AND r.lead_connection=o.connection_id
   AND (r.assignment IS NULL OR r.assignment IN (SELECT a.id FROM pickup_assignments a WHERE a.item=o.item AND a.state<>'ended'));
-- A receipt's current outcome is matched by its approval's grant now, not by an assignment.
ALTER TABLE work_receipts DROP COLUMN assignment;

-- ---- leads ----

CREATE TABLE dispatch_leads(
 id uuid PRIMARY KEY,
 connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE,
 project_id uuid NOT NULL REFERENCES memory_projects ON DELETE CASCADE,
 t3_project text CHECK(t3_project IS NULL OR char_length(t3_project) BETWEEN 1 AND 200),
 request uuid UNIQUE,
 title text NOT NULL CHECK(char_length(title) BETWEEN 1 AND 120 AND title !~ '[[:cntrl:]]'),
 thread text CHECK(thread IS NULL OR char_length(thread) BETWEEN 1 AND 400 AND thread !~ '[[:cntrl:]]'),
 state text NOT NULL CHECK(state IN ('launching','running','held','closed')),
 source text NOT NULL CHECK(source IN ('orchestrator','owner','carried')),
 scope text CHECK(scope IS NULL OR scope ~ '^[a-z0-9][a-z0-9-]{0,62}$'),
 accepts boolean NOT NULL DEFAULT true,
 base_ref text CHECK(base_ref IS NULL OR char_length(base_ref) BETWEEN 1 AND 180),
 from_origin boolean NOT NULL DEFAULT false,
 requested_mode text CHECK(requested_mode IS NULL OR requested_mode IN ('approval-required','auto-accept-edits','auto','full-access')),
 runtime_mode text CHECK(runtime_mode IS NULL OR runtime_mode ~ '^[a-z][a-z0-9_-]{0,39}$'),
 provider text CHECK(provider IS NULL OR provider ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 model text CHECK(model IS NULL OR model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 effort text CHECK(effort IS NULL OR effort ~ '^[a-z]{1,20}$'),
 waiting text CHECK(waiting IS NULL OR char_length(waiting) BETWEEN 1 AND 300 AND waiting !~ '[[:cntrl:]]'),
 waiting_until timestamptz,
 reason text CHECK(reason IS NULL OR char_length(reason)<=300 AND reason !~ '[[:cntrl:]]'),
 appointed_by uuid REFERENCES principals ON DELETE SET NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 closed_at timestamptz,
 CHECK((state='closed')=(closed_at IS NOT NULL)),
 CHECK(state<>'running' OR thread IS NOT NULL),
 CHECK(source<>'owner' OR thread IS NOT NULL)
);
CREATE INDEX dispatch_leads_open ON dispatch_leads(connection_id,project_id) WHERE state<>'closed';
CREATE INDEX dispatch_leads_thread ON dispatch_leads(connection_id,thread) WHERE thread IS NOT NULL;
REVOKE ALL ON dispatch_leads FROM PUBLIC;

-- Each lead's project: the one its assignments' tickets share; else the one project of that slug of the T3's own
-- subject; else the one project of that slug. A lead whose slug names no project stays only in the frozen table.
CREATE TEMP TABLE dispatch_lead_projects ON COMMIT DROP AS
 SELECT l.id,l.project,
  (SELECT (array_agg(DISTINCT m.project_id))[1] FROM pickup_assignments a JOIN memories m ON m.id=a.item
    WHERE a.lead_id=l.id AND m.project_id IS NOT NULL HAVING count(DISTINCT m.project_id)=1) AS by_tickets,
  (SELECT array_agg(p.id ORDER BY p.id) FROM memory_projects p JOIN connector_connections c ON c.id=l.connection_id
    WHERE p.slug=l.project AND p.subject_id=c.subject_id) AS mine,
  (SELECT array_agg(p.id ORDER BY p.id) FROM memory_projects p WHERE p.slug=l.project) AS named
 FROM pickup_leads l WHERE l.connection_id IS NOT NULL;
DO $$ DECLARE r record; BEGIN
 SELECT * INTO r FROM dispatch_lead_projects WHERE by_tickets IS NULL AND coalesce(cardinality(mine),0)<>1 AND cardinality(named)>1 LIMIT 1;
 IF r.id IS NOT NULL THEN
   RAISE EXCEPTION 'Lead % names project slug %, which more than one project has: rename one before upgrading',r.id,r.project; END IF;
END $$;
INSERT INTO dispatch_leads(id,connection_id,project_id,t3_project,request,title,thread,state,source,scope,accepts,base_ref,from_origin,
  requested_mode,runtime_mode,provider,model,effort,created_at,closed_at)
SELECT l.id,l.connection_id,coalesce(x.by_tickets,CASE WHEN cardinality(x.mine)=1 THEN x.mine[1] END,x.named[1]),l.t3_project,l.request,
  regexp_replace(l.title,'[[:cntrl:]]',' ','g'),l.thread,l.state,'carried',nullif(l.route_scope,''),l.accepts_arrivals,l.base_ref,l.from_origin,
  l.requested_mode,l.runtime_mode,l.provider,l.model,l.effort,l.created_at,
  CASE WHEN l.state='closed' THEN coalesce(l.closed_at,l.created_at) END
FROM pickup_leads l JOIN dispatch_lead_projects x ON x.id=l.id
WHERE coalesce(x.by_tickets,CASE WHEN cardinality(x.mine)=1 THEN x.mine[1] END,x.named[1]) IS NOT NULL;

-- A lead a person registered by hand: the open carried lead of the same T3, project and thread, else one of its own.
INSERT INTO dispatch_leads(id,connection_id,project_id,t3_project,title,thread,state,source,appointed_by,created_at)
SELECT DISTINCT ON (o.connection_id,o.project,o.thread) gen_random_uuid(),o.connection_id,o.project,
  (SELECT t.project_id FROM agent_threads t WHERE t.connection_id=o.connection_id AND t.thread_id=o.thread),
  'Appointed by hand',o.thread,'running','owner',o.registered_by,o.registered_at
FROM pickup_manual_owners o
WHERE char_length(o.thread) BETWEEN 1 AND 400 AND o.thread !~ '[[:cntrl:]]' AND NOT EXISTS(SELECT 1 FROM dispatch_leads l
  WHERE l.connection_id=o.connection_id AND l.project_id=o.project AND l.thread=o.thread AND l.state<>'closed')
  AND EXISTS(SELECT 1 FROM connector_connections c WHERE c.id=o.connection_id)
  -- A finished ticket's registration is history: it makes no lead.
  AND EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=o.item AND w.state NOT IN ('done','cancelled'))
ORDER BY o.connection_id,o.project,o.thread,o.registered_at;
DO $$ DECLARE gone int; BEGIN
 SELECT count(*) INTO gone FROM pickup_manual_owners o WHERE NOT EXISTS(SELECT 1 FROM connector_connections c WHERE c.id=o.connection_id);
 IF gone>0 THEN
   RAISE NOTICE 'dispatch: % hand-registered lead(s) of a T3 connection deleted since are not carried (kept in pickup_manual_owners)',gone; END IF;
END $$;

-- ---- settings: one row per T3 ----

ALTER TABLE pickup_control RENAME TO dispatch_settings;
ALTER TABLE dispatch_settings ADD COLUMN orchestrator text
  CHECK(orchestrator IS NULL OR char_length(orchestrator) BETWEEN 1 AND 400 AND orchestrator !~ '[[:cntrl:]]');

DO $$ DECLARE k record; extra int; unknown int; BEGIN
 FOR k IN SELECT * FROM dispatch_settings LOOP
   IF k.connection_id IS NULL THEN
     RAISE NOTICE 'dispatch: no T3 connection is configured, so the settings row (mode %, % project rules) is not kept',
       k.mode,(SELECT count(*) FROM jsonb_object_keys(k.project_rules));
     CONTINUE;
   END IF;
   extra:=greatest(cardinality(k.supervisors)-1,0);
   IF extra>0 THEN
     RAISE NOTICE 'dispatch: % further supervisor thread(s) are no longer followed: only the first is the orchestrator',extra; END IF;
   SELECT count(*) INTO unknown FROM (SELECT jsonb_object_keys(k.project_rules) UNION SELECT jsonb_object_keys(k.runtime_modes)) x(slug)
     WHERE NOT EXISTS(SELECT 1 FROM memory_projects p WHERE p.slug=x.slug);
   IF unknown>0 THEN
     RAISE NOTICE 'dispatch: % project rule key(s) name no project and are not kept',unknown; END IF;
 END LOOP;
END $$;

-- The rules of every project of each slug, keyed by the project's id; a runtime mode joins them as its mode.
CREATE TEMP TABLE dispatch_old_rules ON COMMIT DROP AS
 SELECT connection_id,project_rules,runtime_modes FROM dispatch_settings WHERE connection_id IS NOT NULL;
UPDATE dispatch_settings s SET orchestrator=nullif(s.supervisors[1],''),
  grant_writes=array_replace(array_replace(s.grant_writes,'setPickup','setDispatch'),'handoffPickup','handoffDispatch'),
  project_rules=coalesce((SELECT jsonb_object_agg(p.id::text,coalesce(s.project_rules->p.slug,'{}'::jsonb)
      ||CASE WHEN s.runtime_modes ? p.slug THEN jsonb_build_object('mode',s.runtime_modes->>p.slug) ELSE '{}'::jsonb END)
    FROM memory_projects p WHERE s.project_rules ? p.slug OR s.runtime_modes ? p.slug),'{}'::jsonb);
DELETE FROM dispatch_settings WHERE connection_id IS NULL;
ALTER TABLE dispatch_settings DROP CONSTRAINT pickup_control_pkey;
ALTER TABLE dispatch_settings DROP COLUMN singleton, DROP COLUMN owner, DROP COLUMN generation,
  DROP COLUMN accountability, DROP COLUMN runtime_modes, DROP COLUMN supervisors;
ALTER TABLE dispatch_settings ALTER COLUMN connection_id SET NOT NULL;
ALTER TABLE dispatch_settings DROP CONSTRAINT pickup_control_connection_id_fkey,
  ADD CONSTRAINT dispatch_settings_connection_fkey FOREIGN KEY(connection_id) REFERENCES connector_connections ON DELETE CASCADE,
  ADD PRIMARY KEY(connection_id);
ALTER TABLE dispatch_settings ALTER COLUMN grant_writes SET DEFAULT ARRAY['setDispatch','handoffDispatch'];

-- The engine's two logins keep their ids, and every record keeps its attribution.
UPDATE principals SET name='dispatch' WHERE role='system' AND name='pickup';
UPDATE principals SET name='dispatch-operator' WHERE role='system' AND name='pickup-operator';

-- ---- the log: events, decisions and notices ----

ALTER TABLE pickup_events RENAME TO dispatch_log;
ALTER SEQUENCE pickup_events_id_seq RENAME TO dispatch_log_id_seq;
ALTER TABLE dispatch_log DROP CONSTRAINT pickup_events_detail_check;
UPDATE dispatch_log SET detail=coalesce(detail,'{}'::jsonb)||jsonb_build_object('owner',owner,'generation',generation);
ALTER TABLE dispatch_log ADD CONSTRAINT dispatch_log_detail_check CHECK(detail IS NULL OR jsonb_typeof(detail)='object' AND length(detail::text)<=16000);
ALTER TABLE dispatch_log DROP COLUMN owner, DROP COLUMN generation, ALTER COLUMN mode DROP NOT NULL;
ALTER TABLE dispatch_log
 ADD COLUMN kind text NOT NULL DEFAULT 'event' CHECK(kind IN ('event','decision','notice')),
 ADD COLUMN connection_id uuid REFERENCES connector_connections ON DELETE SET NULL,
 ADD COLUMN ticket uuid REFERENCES memories ON DELETE CASCADE,
 ADD COLUMN lead uuid REFERENCES dispatch_leads ON DELETE SET NULL,
 ADD COLUMN to_role text CHECK(to_role IS NULL OR to_role IN ('lead','orchestrator','person')),
 ADD COLUMN revision integer CHECK(revision IS NULL OR revision>=1),
 ADD COLUMN summary text CHECK(summary IS NULL OR char_length(summary)<=300 AND summary !~ '[[:cntrl:]]'),
 ADD COLUMN decision uuid,
 ADD COLUMN actor text CHECK(actor IS NULL OR char_length(actor) BETWEEN 1 AND 400 AND actor !~ '[[:cntrl:]]'),
 ADD COLUMN choice jsonb CHECK(choice IS NULL OR jsonb_typeof(choice)='object' AND length(choice::text)<=16000),
 ADD COLUMN result jsonb CHECK(result IS NULL OR jsonb_typeof(result)='object' AND length(result::text)<=64000),
 ADD COLUMN key text CHECK(key IS NULL OR char_length(key) BETWEEN 8 AND 200),
 ADD COLUMN due_at timestamptz,
 ADD COLUMN told_at timestamptz,
 ADD COLUMN closed_at timestamptz,
 ADD COLUMN closed_by uuid REFERENCES principals ON DELETE SET NULL,
 ADD COLUMN source_run text CHECK(source_run IS NULL OR char_length(source_run) BETWEEN 1 AND 400),
 ADD COLUMN outcome uuid,
 ADD COLUMN carried boolean NOT NULL DEFAULT false,
 ADD CONSTRAINT dispatch_log_notice CHECK(kind<>'notice' OR to_role IS NOT NULL AND key IS NOT NULL),
 ADD CONSTRAINT dispatch_log_decision CHECK(kind<>'decision' OR decision IS NOT NULL AND choice IS NOT NULL AND result IS NOT NULL);
ALTER TABLE dispatch_log DROP CONSTRAINT pickup_events_event_check, ADD CONSTRAINT dispatch_log_event_check CHECK(event IN (
  'configured','switched','mode','fenced','imported','held','released','withdrawn','unattributed','legacy_writer','waiting','woken',
  'resume','rules','orchestrator','upgrade','launched','bound','ended','appointed',
  'appoint','split','route','wake','propose','refused','self','worker','attach',
  'arrival','request','missing_lead','dependency','review','interrupted','blocked','unblocked','followup','limited',
  'mode_capped','owner_answer','team_check','missing_outcome','lead_escalation','pinned','moved'));
CREATE UNIQUE INDEX dispatch_log_key ON dispatch_log(key) WHERE key IS NOT NULL;
CREATE UNIQUE INDEX dispatch_log_decided ON dispatch_log(decision) WHERE kind='decision';
CREATE INDEX dispatch_log_untold ON dispatch_log(connection_id,id) WHERE kind='notice' AND told_at IS NULL AND closed_at IS NULL;
CREATE INDEX dispatch_log_recent ON dispatch_log(at DESC);
CREATE INDEX dispatch_log_ticket ON dispatch_log(ticket,id) WHERE ticket IS NOT NULL;
-- The events of the one T3 the install dispatched through.
UPDATE dispatch_log SET connection_id=(SELECT connection_id FROM dispatch_settings LIMIT 1) WHERE (SELECT count(*) FROM dispatch_settings)=1;

-- Decisions, each with its id, as they were recorded.
INSERT INTO dispatch_log(at,kind,event,connection_id,decision,actor,choice,result,detail,carried)
SELECT d.at,'decision',CASE WHEN d.decision->>'op' IN ('appoint','split','route','wake','propose','self','worker','attach') THEN d.decision->>'op'
    ELSE 'refused' END,
  d.connection_id,d.id,nullif(left(regexp_replace(d.actor,'[[:cntrl:]]','','g'),400),''),d.decision,d.result,jsonb_build_object('project',d.project),true
FROM pickup_route_decisions d;

-- ---- approvals carry their lead ----

ALTER TABLE work_approvals
 ADD COLUMN lead uuid REFERENCES dispatch_leads ON DELETE SET NULL,
 ADD COLUMN handed_at timestamptz,
 ADD COLUMN blocked_at timestamptz,
 ADD COLUMN waiting text CHECK(waiting IS NULL OR char_length(waiting) BETWEEN 1 AND 300 AND waiting !~ '[[:cntrl:]]'),
 ADD COLUMN waiting_until timestamptz,
 -- Given back by its lead (propose): admission leaves it to the orchestrator until it is handed again.
 ADD COLUMN given_back_at timestamptz,
 ADD CONSTRAINT work_approvals_handed CHECK(lead IS NULL OR handed_at IS NOT NULL),
 ADD CONSTRAINT work_approvals_given_back CHECK(given_back_at IS NULL OR lead IS NULL);
ALTER TABLE work_approvals DROP CONSTRAINT work_approvals_source_check,
  ADD CONSTRAINT work_approvals_source_check CHECK(source IN ('board','standing','owner'));
ALTER TABLE work_approvals DROP CONSTRAINT work_approvals_withdrawn_how_check,
  ADD CONSTRAINT work_approvals_withdrawn_how_check CHECK(withdrawn_how IN ('board','undo','rule','owner'));
CREATE INDEX work_approvals_lead ON work_approvals(lead) WHERE withdrawn_at IS NULL AND lead IS NOT NULL;
CREATE INDEX work_approvals_unhanded ON work_approvals(project_id) WHERE withdrawn_at IS NULL AND lead IS NULL;

-- 1. Each approval's assignment's lead, when that lead was carried, unless the assignment was released.
UPDATE work_approvals a SET lead=h.lead,handed_at=h.handed_at
FROM dispatch_handed h WHERE h.ticket=a.ticket AND h.grant_id=a.grant_id AND h.lead IS NOT NULL
  AND h.outcome IS DISTINCT FROM 'released' AND EXISTS(SELECT 1 FROM dispatch_leads l WHERE l.id=h.lead);
-- 2. A released assignment's approval was never launched again: with assignments gone, it is withdrawn, unless a person
-- registered a lead for its ticket by hand since (step 3 hands it to that lead).
UPDATE work_approvals a SET withdrawn_at=clock_timestamp(),withdrawn_how='owner'
FROM dispatch_handed h WHERE h.ticket=a.ticket AND h.grant_id=a.grant_id AND h.outcome='released' AND a.withdrawn_at IS NULL
  AND NOT EXISTS(SELECT 1 FROM pickup_manual_owners o JOIN connector_connections cc ON cc.id=o.connection_id WHERE o.item=a.ticket);
-- 3. A ticket a person registered a lead for by hand: its approval in force gets that lead unless its assignment's lead
-- owned it (a worker started under it); an open ticket with none in force gets an approval of the owner's.
CREATE TEMP TABLE dispatch_manual ON COMMIT DROP AS
 SELECT o.item,o.project,o.connection_id,o.thread,o.registered_by,o.registered_at,
   (SELECT l.id FROM dispatch_leads l WHERE l.connection_id=o.connection_id AND l.project_id=o.project AND l.thread=o.thread
     AND l.state<>'closed' ORDER BY (l.source='carried') DESC,l.created_at LIMIT 1) AS lead
 FROM pickup_manual_owners o;
UPDATE work_approvals a SET lead=x.lead,handed_at=coalesce(a.handed_at,x.registered_at)
FROM dispatch_manual x WHERE x.item=a.ticket AND a.withdrawn_at IS NULL AND x.lead IS NOT NULL
  AND NOT EXISTS(SELECT 1 FROM pickup_assignments s JOIN pickup_leads l ON l.id=s.lead_id
    WHERE s.item=a.ticket AND s.grant_id=a.grant_id AND l.thread IS NOT NULL AND (s.state<>'ended' OR s.outcome='returned')
      AND (s.state='bound' OR s.execution IS NOT NULL OR s.worker_thread IS NOT NULL));
CREATE TEMP TABLE dispatch_owner_approvals ON COMMIT DROP AS
 SELECT x.item,gen_random_uuid() AS grant_id,x.lead,x.thread,x.connection_id,x.registered_by,x.registered_at,m.project_id,m.revision
 FROM dispatch_manual x JOIN memories m ON m.id=x.item JOIN memory_work w ON w.memory_id=x.item
 WHERE x.lead IS NOT NULL AND m.project_id IS NOT NULL AND w.state NOT IN ('done','cancelled')
   AND NOT EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=x.item AND a.withdrawn_at IS NULL);
INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_by,given_at,carried,lead,handed_at)
SELECT item,project_id,grant_id,'owner',revision,registered_by,registered_at,true,lead,registered_at FROM dispatch_owner_approvals;
-- Every outcome receipt 105 matched for a hand registration of an open ticket takes the grant the ticket ends up with
-- under that lead (whatever grant it was written under, or none): 105 matched them by having no assignment, 106 matches
-- by the approval's grant. A finished ticket's receipts, and receipts that carry no outcome, stay as they were.
DO $$ DECLARE n int; BEGIN
 UPDATE work_receipts r SET grant_id=a.grant_id
 FROM dispatch_manual_receipts y JOIN dispatch_manual x ON x.item=y.item AND x.thread=y.thread AND x.connection_id=y.connection_id
 JOIN work_approvals a ON a.ticket=x.item AND a.withdrawn_at IS NULL AND a.lead=x.lead
 JOIN memory_work w ON w.memory_id=x.item AND w.state NOT IN ('done','cancelled')
 WHERE r.id=y.receipt AND r.outcome_kind IS NOT NULL AND r.grant_id IS DISTINCT FROM a.grant_id;
 GET DIAGNOSTICS n=ROW_COUNT;
 RAISE NOTICE 'dispatch: % outcome receipt(s) of hand-registered leads take their open ticket''s grant',n;
END $$;
-- 4. An assignment whose lead was not carried (no T3, or no project): its approval keeps when it was handed, so started
-- work shows as a gap the orchestrator is told of, and unstarted work goes to a lead again.
UPDATE work_approvals a SET handed_at=h.handed_at
FROM dispatch_handed h WHERE h.ticket=a.ticket AND h.grant_id=a.grant_id AND h.lead IS NOT NULL AND a.lead IS NULL AND a.handed_at IS NULL
  AND a.withdrawn_at IS NULL AND h.outcome IS DISTINCT FROM 'released' AND NOT EXISTS(SELECT 1 FROM dispatch_leads l WHERE l.id=h.lead);

-- ---- notices: the untold inbox and the follow-ups ----

INSERT INTO dispatch_log(at,kind,event,connection_id,ticket,to_role,lead,revision,summary,key,source_run,outcome,carried)
SELECT q.at,'notice',q.kind,coalesce(q.target_connection,a.connection_id,l.connection_id),q.item,
  CASE WHEN q.kind='mode_capped' THEN 'person'
    WHEN q.target_thread IS NOT NULL AND q.target_thread=s.orchestrator THEN 'orchestrator'
    WHEN q.target_thread IS NOT NULL AND t.id IS NOT NULL THEN 'lead'
    WHEN l.id IS NOT NULL THEN 'lead' ELSE 'person' END,
  CASE WHEN q.kind='mode_capped' THEN NULL
    WHEN q.target_thread IS NOT NULL AND q.target_thread=s.orchestrator THEN NULL
    WHEN q.target_thread IS NOT NULL AND t.id IS NOT NULL THEN t.id ELSE l.id END,
  q.revision,left(regexp_replace(q.summary,'[[:cntrl:]]',' ','g'),300),'carried:'||q.id,left(q.source_run,400),q.outcome_id,true
FROM pickup_receipts q
LEFT JOIN LATERAL (SELECT x.connection_id,x.lead_id FROM pickup_assignments x WHERE x.id=q.assignment OR q.assignment IS NULL AND x.item=q.item
  ORDER BY (x.id=q.assignment) DESC,x.created_at DESC LIMIT 1) a ON true
LEFT JOIN dispatch_leads l ON l.id=a.lead_id
LEFT JOIN dispatch_settings s ON s.connection_id=coalesce(q.target_connection,a.connection_id,l.connection_id)
LEFT JOIN LATERAL (SELECT y.id FROM dispatch_leads y WHERE y.thread=q.target_thread
  AND y.connection_id=coalesce(q.target_connection,a.connection_id,l.connection_id) ORDER BY (y.state<>'closed') DESC,y.created_at DESC LIMIT 1) t ON true
WHERE q.woken_at IS NULL AND q.acknowledged_at IS NULL AND q.kind IN ('arrival','blocked','unblocked','review','interrupted','withdrawn',
  'followup','resume','limited','mode_capped','owner_answer','team_check','missing_outcome','lead_escalation','missing_lead');

INSERT INTO dispatch_log(kind,event,connection_id,ticket,to_role,lead,revision,key,due_at,carried)
SELECT 'notice','followup',l.connection_id,f.item,CASE WHEN l.id IS NOT NULL THEN 'lead' ELSE 'person' END,l.id,m.revision,
  'followup:'||f.item||':'||extract(epoch FROM f.due_at)::bigint,f.due_at,true
FROM pickup_followups f JOIN memories m ON m.id=f.item
LEFT JOIN work_approvals a ON a.ticket=f.item AND a.withdrawn_at IS NULL
LEFT JOIN dispatch_leads l ON l.id=a.lead
ON CONFLICT(key) WHERE key IS NOT NULL DO NOTHING;

-- The arrivals a lead was told before 106 (or the brief it was launched with): kept as told, so a withdrawal reaches it.
INSERT INTO dispatch_log(at,kind,event,connection_id,ticket,to_role,lead,key,told_at,closed_at,carried)
SELECT coalesce(h.told_at,h.handed_at),'notice','arrival',l.connection_id,a.ticket,'lead',a.lead,'known:'||a.id,coalesce(h.told_at,h.handed_at),
  clock_timestamp(),true
FROM work_approvals a JOIN dispatch_handed h ON h.ticket=a.ticket AND h.grant_id=a.grant_id AND h.lead=a.lead AND h.known
JOIN dispatch_leads l ON l.id=a.lead WHERE a.withdrawn_at IS NULL
ON CONFLICT(key) WHERE key IS NOT NULL DO NOTHING;

-- Each running lead and each orchestrator is told once that the rules changed, once dispatch is on again.
INSERT INTO dispatch_log(kind,event,connection_id,to_role,lead,key,carried)
SELECT 'notice','upgrade',l.connection_id,'lead',l.id,'upgrade:106:'||l.id,true FROM dispatch_leads l WHERE l.state='running';
INSERT INTO dispatch_log(kind,event,connection_id,to_role,key,carried)
SELECT 'notice','upgrade',s.connection_id,'orchestrator','upgrade:106:orchestrator:'||s.connection_id,true FROM dispatch_settings s
WHERE s.orchestrator IS NOT NULL;

-- ---- agent_turns ----

ALTER TABLE agent_runs RENAME TO agent_turns;

-- ---- functions and views ----

DROP TRIGGER pickup_claim_guard ON memory_work_claims;
DROP TRIGGER pickup_execution_guard ON memory_work_claims;
DROP TRIGGER work_board_choice ON dashboard_writes;

CREATE FUNCTION work_current_grant(p_item uuid) RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT a.grant_id FROM work_approvals a JOIN memories m ON m.id=a.ticket
 WHERE a.ticket=p_item AND a.project_id=m.project_id AND a.withdrawn_at IS NULL
$$;

CREATE FUNCTION work_milestone(p_kind text,p_tags text[],p_words text) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
 SELECT p_kind='feature' AND (coalesce('milestone'=ANY(p_tags),false)
   OR coalesce(p_words,'') ~* '^[[:space:]]*milestone[[:space:]]*[:–—-]')
$$;

-- The T3 that dispatches a project: one whose mapping names the project's slug and that has settings, of the project's
-- own subject, or a household project for a T3 of a person who has no project of that slug: a slug names one project for
-- each T3. A person's own project is never the household T3's, nor another person's. With several, the T3 of the
-- project's own subject first, then the oldest.
CREATE FUNCTION dispatch_connection_of(p_project uuid) RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT s.connection_id FROM dispatch_settings s JOIN connector_connections c ON c.id=s.connection_id
 JOIN memory_projects p ON p.id=p_project AND (p.subject_id=c.subject_id OR p.subject_id='household'
   AND NOT EXISTS(SELECT 1 FROM memory_projects q WHERE q.subject_id=c.subject_id AND q.slug=p.slug))
 WHERE EXISTS(SELECT 1 FROM jsonb_each(CASE WHEN jsonb_typeof(c.settings->'projects')='object' THEN c.settings->'projects' ELSE '{}'::jsonb END) x
   WHERE x.value->>'collection'=p.slug)
 ORDER BY (p.subject_id=c.subject_id) DESC,c.created_at,c.id LIMIT 1
$$;

CREATE FUNCTION dispatch_ineligible(p_item uuid) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE
   WHEN w.memory_id IS NULL THEN 'not_work'
   WHEN m.scope='private' THEN 'private'
   WHEN m.hold IS NOT NULL THEN 'held'
   WHEN m.status='deprecated' OR NOT memory_work_listed(m.id) THEN 'not_listed'
   WHEN p.slug IS NULL OR p.held OR p.status<>'active' THEN 'no_project'
   WHEN w.state<>'ready' THEN 'not_ready'
   WHEN w.assignee_person IS NOT NULL OR w.assignee_label IS NOT NULL THEN 'assigned'
   WHEN EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=m.id AND c.expires_at>now()) THEN 'claimed'
   WHEN EXISTS(SELECT 1 FROM memory_work_waiting(m.id)) THEN 'blocked'
   WHEN work_milestone(w.work_type,m.tags,m.content) THEN 'milestone'
 END
 FROM memories m LEFT JOIN memory_work w ON w.memory_id=m.id LEFT JOIN memory_projects p ON p.id=m.project_id
 WHERE m.id=p_item
$$;

CREATE FUNCTION dispatch_lock_tickets(p_items uuid[]) RETURNS void LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 PERFORM 1 FROM memories m JOIN memory_work w ON w.memory_id=m.id
  WHERE m.id=ANY(p_items) AND m.scope='shared' AND work_current_grant(m.id) IS NOT NULL
  ORDER BY m.id FOR UPDATE OF m,w;
END $$;

-- The project's rule, from the settings row of whichever T3 keeps the project's rules.
CREATE FUNCTION dispatch_rule(p_project uuid,p_key text) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT s.project_rules->(p_project::text)->p_key FROM dispatch_settings s WHERE s.project_rules ? p_project::text LIMIT 1
$$;

-- A thread dispatch follows on a lane of this T3: an open lead's own thread, or a subagent an open lead started (T3 names
-- its parent and the relationship; a fork or a side chat of the lead's thread is not one). Any other session working the same branch (the owner's own, say) is not dispatch's: it keeps no claim alive,
-- is never moved and does not count for a ticket's pin.
CREATE FUNCTION dispatch_thread(p_connection uuid,p_thread text) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM dispatch_leads l WHERE l.connection_id=p_connection AND l.state<>'closed' AND l.thread IS NOT NULL
   AND (l.thread=p_thread OR l.thread=(SELECT t.parent_thread_id FROM agent_threads t WHERE t.connection_id=p_connection AND t.thread_id=p_thread
     AND t.relationship='subagent')))
$$;

-- Who leads each open dispatched ticket: its approval in force and that approval's lead, while the lead has a thread.
CREATE VIEW dispatch_owners AS
 SELECT a.ticket AS item,a.project_id,l.connection_id,l.thread,l.id AS lead,a.grant_id
 FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead AND l.thread IS NOT NULL AND l.state<>'closed'
 JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN memory_work w ON w.memory_id=a.ticket
 JOIN memory_projects p ON p.id=a.project_id
 WHERE a.withdrawn_at IS NULL AND m.scope='shared' AND m.hold IS NULL AND NOT p.held AND p.status='active'
   AND memory_work_listed(a.ticket) AND w.state NOT IN ('done','cancelled');

-- Started work that lost its lead: handed once, no lead now (or a closed one), and begun (Active or Review, or Ready
-- inside an open lane).
CREATE VIEW dispatch_owner_gaps AS
 SELECT a.ticket AS item,a.id AS approval,a.grant_id,a.lead,s.connection_id,s.orchestrator
 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket JOIN memories m ON m.id=a.ticket
 JOIN memory_projects p ON p.id=a.project_id
 JOIN dispatch_settings s ON s.connection_id=dispatch_connection_of(a.project_id)
 WHERE a.withdrawn_at IS NULL AND a.handed_at IS NOT NULL
   AND (a.lead IS NULL OR EXISTS(SELECT 1 FROM dispatch_leads l WHERE l.id=a.lead AND l.state='closed'))
   AND (w.state IN ('active','review') OR w.state='ready' AND (work_lane_of(a.ticket)).id IS NOT NULL)
   AND m.scope='shared' AND m.hold IS NULL AND NOT p.held AND memory_work_listed(a.ticket);

-- Leads that may take new approvals: launching, or running and freshly seen in their project.
CREATE VIEW dispatch_routable_leads AS
 SELECT l.*,t.status AS observed_status,t.runtime_mode AS observed_mode
 FROM dispatch_leads l JOIN memory_projects p ON p.id=l.project_id
 LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
 WHERE l.state='launching' OR l.state='running' AND (
   t.thread_id IS NULL AND l.created_at>now()-interval '5 minutes'
   OR t.collection=p.slug AND NOT t.settled AND NOT t.archived AND t.gone_at IS NULL AND t.observed_at>=now()-interval '5 minutes'
     AND t.status NOT IN ('cancelled','rolled_back'));

-- 098's current outcome, over the approval's lead: the newest outcome receipt its lead wrote under the approval in force.
-- A verified receipt awaits the owner's closing while the ticket stays in Review unchanged.
CREATE VIEW work_current_outcomes AS
 SELECT o.*,d.id AS outcome,d.revision,d.detail,d.answer,d.answered_at,d.written_at,d.episode,
   coalesce(d.detail->>'kind'='verified' AND w.state='review'
     AND (d.revision+(CASE WHEN d.source='carried' THEN 1 ELSE 0 END)=m.revision
         AND (work_milestone(w.work_type,m.tags,m.content) OR w.work_type='feature' AND EXISTS(SELECT 1 FROM memory_work_depends(o.item)))
       OR (work_open_ship_check(d.lane,o.item)).id IS NOT NULL)
     AND NOT EXISTS(SELECT 1 FROM memory_work_waiting(o.item)),false) AS awaiting_closure
 FROM dispatch_owners o JOIN memories m ON m.id=o.item JOIN memory_work w ON w.memory_id=o.item LEFT JOIN LATERAL (
   SELECT x.* FROM work_receipts x WHERE x.ticket=o.item AND x.outcome_kind IS NOT NULL AND x.lead_thread=o.thread
     AND x.lead_connection=o.connection_id AND x.grant_id IS NOT DISTINCT FROM o.grant_id ORDER BY x.sequence DESC LIMIT 1
 ) d ON true;

-- The outcomes carry: every outcome 105 reads is the one 106 reads, but where the change of who leads is on purpose (its
-- lead closed, which is now a gap the orchestrator is told of, or the ticket finished).
DO $$ DECLARE differ uuid[]; moved int; v_accountable boolean; BEGIN
 SELECT accountable INTO v_accountable FROM dispatch_old_counts;
 -- An outcome lost, changed, or new where 105 showed none: refused. On purpose only where the old owner was an
 -- assignment's lead that is closed now or was not carried (a gap the orchestrator is told of), where the ticket
 -- finished, or where the new outcome is a newer report of the same lead thread under the same grant (105 matched the
 -- receipts of an assignment that ended returned; 106 reads the lead's later report too).
 SELECT coalesce(array_agg(coalesce(x.item,n.item) ORDER BY coalesce(x.item,n.item)),'{}') INTO differ
  FROM dispatch_old_outcomes x FULL JOIN work_current_outcomes n ON n.item=x.item
  JOIN memory_work w ON w.memory_id=coalesce(x.item,n.item)
  WHERE (x.outcome IS NOT NULL OR n.outcome IS NOT NULL) AND x.outcome IS DISTINCT FROM n.outcome AND w.state NOT IN ('done','cancelled')
    AND NOT (x.lead IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dispatch_leads l WHERE l.id=x.lead AND l.state<>'closed'))
    AND NOT EXISTS(SELECT 1 FROM work_receipts ro JOIN work_receipts rn ON rn.id=n.outcome WHERE ro.id=x.outcome AND rn.ticket=ro.ticket
      AND rn.lead_thread=ro.lead_thread AND rn.lead_connection IS NOT DISTINCT FROM ro.lead_connection
      AND rn.grant_id IS NOT DISTINCT FROM ro.grant_id AND rn.sequence>ro.sequence)
    -- With accountability off, 105 showed no outcome at all.
    AND (v_accountable OR x.item IS NOT NULL);
 IF cardinality(differ)>0 THEN
   RAISE EXCEPTION 'Outcome carry-over differs on % accepted tickets (%): their current outcome would change; tell the maintainers',
     cardinality(differ),array_to_string(differ[1:5],', ')||CASE WHEN cardinality(differ)>5 THEN ', ...' ELSE '' END; END IF;
 SELECT count(*) INTO moved FROM dispatch_old_outcomes x FULL JOIN work_current_outcomes n ON n.item=x.item
  WHERE x.item IS NULL OR n.item IS NULL OR x.outcome IS DISTINCT FROM n.outcome;
 RAISE NOTICE 'dispatch: % accepted ticket(s) keep their current outcome, % change who leads them (a closed lead, finished work or newly handed work)',
  (SELECT count(*) FROM dispatch_old_outcomes x JOIN work_current_outcomes n ON n.item=x.item WHERE x.outcome IS NOT DISTINCT FROM n.outcome),moved;
END $$;


-- The approvals in force not handed to a lead, of the projects this T3 dispatches, eligible now: never handed, or handed
-- and given back before the work started. Oldest first. given_back: its lead gave it back (propose), so admission leaves
-- it to the orchestrator.
CREATE FUNCTION dispatch_candidates(p_connection uuid)
RETURNS TABLE(ticket uuid,approval uuid,project_id uuid,project text,grant_id uuid,revision integer,handed_at timestamptz,given_back boolean)
LANGUAGE sql STABLE AS $$
 SELECT m.id,a.id,p.id,p.slug,a.grant_id,m.revision,a.handed_at,a.given_back_at IS NOT NULL
 FROM work_approvals a JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN memory_projects p ON p.id=a.project_id
 WHERE a.withdrawn_at IS NULL AND a.lead IS NULL AND dispatch_connection_of(a.project_id)=p_connection
   AND dispatch_ineligible(m.id) IS NULL AND (a.handed_at IS NULL OR (work_lane_of(m.id)).id IS NULL)
 ORDER BY a.given_at,m.created_at,m.id
$$;

-- A T3's settings row, held for the caller's transaction; refused when it has none, when dispatch is off there, or (on)
-- when it is not on.
CREATE FUNCTION dispatch_fenced(p_connection uuid,p_on boolean) RETURNS dispatch_settings LANGUAGE plpgsql AS $$
DECLARE k dispatch_settings;
BEGIN
 SELECT * INTO k FROM dispatch_settings WHERE connection_id=p_connection FOR SHARE;
 IF k.connection_id IS NULL OR k.mode='off' OR p_on AND k.mode<>'on' THEN
   RAISE EXCEPTION 'Dispatch does not run on this T3 now (%)',coalesce(k.mode,'not configured') USING ERRCODE='22023';
 END IF;
 RETURN k;
END $$;

-- One notice, once per key: its id, or null when that key was written already.
CREATE FUNCTION dispatch_notice(p_connection uuid,p_event text,p_ticket uuid,p_role text,p_lead uuid,p_revision integer,p_summary text,
  p_key text,p_due timestamptz,p_run text,p_outcome uuid) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE n bigint;
BEGIN
 INSERT INTO dispatch_log(kind,event,connection_id,ticket,to_role,lead,revision,summary,key,due_at,source_run,outcome,mode)
 VALUES('notice',p_event,p_connection,p_ticket,p_role,p_lead,p_revision,nullif(left(regexp_replace(coalesce(p_summary,''),'[[:cntrl:]]',' ','g'),300),''),
   p_key,p_due,left(p_run,400),p_outcome,(SELECT mode FROM dispatch_settings WHERE connection_id=p_connection))
 ON CONFLICT(key) WHERE key IS NOT NULL DO NOTHING RETURNING id INTO n;
 RETURN n;
END $$;

-- The mode of one T3's dispatch (off, paused or on), as an operator or Agent Team sets it.
CREATE FUNCTION dispatch_set_mode(p_principal uuid,p_connection uuid,p_mode text,p_reason text) RETURNS dispatch_settings
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k dispatch_settings; was text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing dispatch is not available to this login' USING ERRCODE='42501'; END IF;
 IF p_mode IS NULL OR p_mode NOT IN ('off','paused','on') THEN
   RAISE EXCEPTION 'mode is off, paused or on' USING ERRCODE='22023'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||p_connection::text,0));
 SELECT * INTO k FROM dispatch_settings WHERE connection_id=p_connection FOR UPDATE;
 IF k.connection_id IS NULL THEN
   RAISE EXCEPTION 'Dispatch is not configured for this T3: rhythm dispatch configure --connection <id> sets it up' USING ERRCODE='22023'; END IF;
 IF p_mode=k.mode THEN RETURN k; END IF;
 IF p_mode='on' AND k.board IS NULL THEN
   RAISE EXCEPTION 'Configure the Projects board before dispatch is on (rhythm dispatch configure --board <id>)' USING ERRCODE='22023'; END IF;
 was:=k.mode;
 UPDATE dispatch_settings SET mode=p_mode,changed_by=p_principal,changed_at=now(),reason=left(nullif(btrim(p_reason),''),300)
 WHERE connection_id=p_connection RETURNING * INTO k;
 INSERT INTO dispatch_log(principal_id,event,mode,reason,connection_id,detail)
 VALUES(p_principal,'mode',k.mode,k.reason,p_connection,jsonb_build_object('from',was));
 RETURN k;
END $$;

-- One project's rules on the T3 that keeps them: ship, the types approved in advance, its lead's pin and its permission
-- mode (null keeps one; an empty text or array clears it). A type taken off withdraws its standing approvals that were
-- never handed to a lead and hold no claim.
CREATE FUNCTION dispatch_set_rules(p_principal uuid,p_connection uuid,p_project uuid,p_ship boolean,p_auto text[],p_lead text,p_mode text)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k dispatch_settings; rules jsonb; withdrawn integer:=0;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) OR NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled
   AND role='system' AND name='dispatch-operator') THEN
   RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
 IF p_project IS NULL OR NOT EXISTS(SELECT 1 FROM memory_projects WHERE id=p_project) THEN
   RAISE EXCEPTION 'No such project' USING ERRCODE='22023'; END IF;
 IF p_auto IS NOT NULL AND EXISTS(SELECT 1 FROM unnest(p_auto) t WHERE t IS NULL OR t NOT IN ('task','bug','feature','improvement')) THEN
   RAISE EXCEPTION 'Auto-approval lists task, bug, feature or improvement' USING ERRCODE='22023'; END IF;
 IF p_lead IS NOT NULL AND p_lead<>'' AND p_lead !~ '^model(-require)?:[a-z0-9][a-z0-9-]{0,39}(@[a-z]{1,20})?$' THEN
   RAISE EXCEPTION 'A lead pin is model:<name>[@effort] or model-require:<name>[@effort]' USING ERRCODE='22023'; END IF;
 IF p_mode IS NOT NULL AND p_mode<>'' AND p_mode NOT IN ('approval-required','auto-accept-edits','auto','full-access') THEN
   RAISE EXCEPTION 'A permission mode is approval-required, auto-accept-edits, auto or full-access' USING ERRCODE='22023'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||p_connection::text,0));
 SELECT * INTO k FROM dispatch_settings WHERE connection_id=p_connection FOR UPDATE;
 IF k.connection_id IS NULL THEN
   RAISE EXCEPTION 'Dispatch is not configured for this T3: rhythm dispatch configure --connection <id> sets it up' USING ERRCODE='22023'; END IF;
 IF EXISTS(SELECT 1 FROM dispatch_settings o WHERE o.connection_id<>p_connection AND o.project_rules ? p_project::text) THEN
   RAISE EXCEPTION 'This project''s rules are kept with another T3: change them there' USING ERRCODE='22023'; END IF;
 rules:=coalesce(k.project_rules->(p_project::text),'{}'::jsonb);
 IF p_ship IS NOT NULL THEN rules:=rules||jsonb_build_object('ship',p_ship); END IF;
 IF p_auto IS NOT NULL THEN rules:=rules||jsonb_build_object('autoApprove',to_jsonb(ARRAY(SELECT DISTINCT t FROM unnest(p_auto) t ORDER BY 1))); END IF;
 IF p_lead IS NOT NULL THEN rules:=CASE WHEN p_lead='' THEN rules-'lead' ELSE rules||jsonb_build_object('lead',p_lead) END; END IF;
 IF p_mode IS NOT NULL THEN rules:=CASE WHEN p_mode='' THEN rules-'mode' ELSE rules||jsonb_build_object('mode',p_mode) END; END IF;
 UPDATE dispatch_settings SET project_rules=CASE WHEN rules='{}'::jsonb THEN project_rules-(p_project::text)
   ELSE project_rules||jsonb_build_object(p_project::text,rules) END WHERE connection_id=p_connection;
 IF p_auto IS NOT NULL THEN
   UPDATE work_approvals a SET withdrawn_at=clock_timestamp(),withdrawn_by=p_principal,withdrawn_how='rule'
   FROM memory_work w
   WHERE a.source='standing' AND a.withdrawn_at IS NULL AND a.project_id=p_project AND w.memory_id=a.ticket
     AND NOT (w.work_type=ANY(p_auto)) AND (memory_work_claim(a.ticket)).claim_id IS NULL AND a.lead IS NULL AND a.handed_at IS NULL;
   GET DIAGNOSTICS withdrawn=ROW_COUNT;
 END IF;
 INSERT INTO dispatch_log(principal_id,event,mode,connection_id,detail)
 VALUES(p_principal,'rules',k.mode,p_connection,jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn));
 RETURN jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn);
END $$;

-- An approval in force handed to a lead (under the ticket's lock): one with no lead (admission, an appointment, a split,
-- a route, the owner), an unstarted one or one whose lead closed (a route, the owner). Answers whether it changed. The
-- lead hears of it in an arrival notice, sent once a model can run its workers.
CREATE FUNCTION dispatch_hand(p_principal uuid,p_ticket uuid,p_lead uuid,p_how text) RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE a work_approvals; l dispatch_leads; was dispatch_leads; m memories; w memory_work; started boolean; now_handed timestamptz;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Handing work to a lead is not available to this login' USING ERRCODE='42501'; END IF;
 IF p_how IS NULL OR p_how NOT IN ('admit','appoint','split','route','owner') THEN
   RAISE EXCEPTION 'A hand is admit, appoint, split, route or owner' USING ERRCODE='22023'; END IF;
 SELECT * INTO m FROM memories WHERE id=p_ticket FOR UPDATE;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 SELECT * INTO a FROM work_approvals WHERE ticket=p_ticket AND withdrawn_at IS NULL FOR UPDATE;
 SELECT * INTO l FROM dispatch_leads WHERE id=p_lead;
 IF a.id IS NULL OR l.id IS NULL OR l.state='closed' OR l.project_id<>a.project_id OR a.lead IS NOT DISTINCT FROM p_lead THEN RETURN false; END IF;
 IF a.lead IS NOT NULL THEN
   SELECT * INTO was FROM dispatch_leads WHERE id=a.lead;
   started:=w.state IN ('active','review') OR (memory_work_claim(p_ticket)).claim_id IS NOT NULL OR (work_lane_of(p_ticket)).id IS NOT NULL;
   IF p_how NOT IN ('route','owner') OR was.state<>'closed' AND started THEN RETURN false; END IF;
 END IF;
 -- A lead whose unstarted ticket goes to another lead, and that knew of it, is told once.
 IF was.id IS NOT NULL AND was.state<>'closed' AND (w.state IN ('active','review') OR EXISTS(SELECT 1 FROM dispatch_log n
     WHERE n.kind='notice' AND n.event='arrival' AND n.ticket=p_ticket AND n.lead=was.id AND n.told_at IS NOT NULL)) THEN
   PERFORM dispatch_notice(was.connection_id,'moved',p_ticket,'lead',was.id,m.revision,NULL,
     'moved:'||a.id||':'||was.id||':'||(extract(epoch FROM a.handed_at)*1000)::bigint,NULL,NULL,NULL);
 END IF;
 now_handed:=clock_timestamp();
 UPDATE work_approvals SET lead=p_lead,handed_at=now_handed,given_back_at=NULL,waiting=NULL,waiting_until=NULL WHERE id=a.id;
 UPDATE dispatch_log SET closed_at=now() WHERE kind='notice' AND event='arrival' AND ticket=p_ticket AND closed_at IS NULL AND told_at IS NULL;
 -- One arrival per hand: a ticket given back and handed to the same lead again is told again.
 PERFORM dispatch_notice(l.connection_id,'arrival',p_ticket,'lead',p_lead,m.revision,NULL,
   'arrival:'||a.id||':'||p_lead||':'||(extract(epoch FROM now_handed)*1000)::bigint,NULL,NULL,NULL);
 RETURN true;
END $$;

-- The approval in force loses its lead (a lead's propose, or its lead ended on unstarted work); its untold arrival goes.
-- p_hold: its lead gave it back, so admission leaves it to the orchestrator until it is handed again.
CREATE FUNCTION dispatch_unhand(p_principal uuid,p_ticket uuid,p_reason text,p_hold boolean) RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE a work_approvals;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Handing work back is not available to this login' USING ERRCODE='42501'; END IF;
 SELECT * INTO a FROM work_approvals WHERE ticket=p_ticket AND withdrawn_at IS NULL FOR UPDATE;
 IF a.id IS NULL OR a.lead IS NULL THEN RETURN false; END IF;
 UPDATE work_approvals SET lead=NULL,waiting=NULL,waiting_until=NULL,given_back_at=CASE WHEN p_hold THEN clock_timestamp() END WHERE id=a.id;
 UPDATE dispatch_log SET closed_at=now() WHERE kind='notice' AND event='arrival' AND ticket=p_ticket AND closed_at IS NULL AND told_at IS NULL;
 INSERT INTO dispatch_log(principal_id,event,connection_id,ticket,lead,reason,detail)
 SELECT p_principal,'released',l.connection_id,p_ticket,a.lead,left(regexp_replace(coalesce(p_reason,''),'[[:cntrl:]]',' ','g'),300),
   jsonb_build_object('approval',a.id) FROM dispatch_leads l WHERE l.id=a.lead;
 RETURN true;
END $$;

-- The approval's arrival waits: no worker target its pin allows has usage (the reason and until when), or goes (null).
CREATE FUNCTION dispatch_wait(p_principal uuid,p_ticket uuid,p_waiting text,p_until timestamptz) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Recording a wait is not available to this login' USING ERRCODE='42501'; END IF;
 UPDATE work_approvals SET waiting=left(nullif(regexp_replace(coalesce(p_waiting,''),'[[:cntrl:]]',' ','g'),''),300),
   waiting_until=CASE WHEN nullif(p_waiting,'') IS NULL THEN NULL ELSE p_until END
 WHERE ticket=p_ticket AND withdrawn_at IS NULL
   AND (waiting IS DISTINCT FROM left(nullif(p_waiting,''),300) OR waiting_until IS DISTINCT FROM p_until);
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n>0;
END $$;

-- Every withdrawal of an approval a lead was told of tells it once; its untold arrival goes.
CREATE FUNCTION dispatch_approval_withdrawn() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE l dispatch_leads; w memory_work;
BEGIN
 SELECT * INTO l FROM dispatch_leads WHERE id=NEW.lead;
 SELECT * INTO w FROM memory_work WHERE memory_id=NEW.ticket;
 IF l.id IS NOT NULL AND l.state<>'closed' AND (w.state IN ('active','review') OR (work_lane_of(NEW.ticket)).id IS NOT NULL
   OR EXISTS(SELECT 1 FROM dispatch_log n WHERE n.kind='notice' AND n.event='arrival' AND n.ticket=NEW.ticket AND n.lead=NEW.lead
     AND n.told_at IS NOT NULL)) THEN
   PERFORM dispatch_notice(l.connection_id,'withdrawn',NEW.ticket,'lead',NEW.lead,(SELECT revision FROM memories WHERE id=NEW.ticket),NULL,
     'withdrawn:'||NEW.id,NULL,NULL,NULL);
 END IF;
 UPDATE dispatch_log SET closed_at=now() WHERE kind='notice' AND event='arrival' AND ticket=NEW.ticket AND closed_at IS NULL AND told_at IS NULL;
 RETURN NULL;
END $$;
CREATE TRIGGER dispatch_approval_withdrawn AFTER UPDATE OF withdrawn_at ON work_approvals FOR EACH ROW
 WHEN (OLD.withdrawn_at IS NULL AND NEW.withdrawn_at IS NOT NULL AND NEW.lead IS NOT NULL) EXECUTE FUNCTION dispatch_approval_withdrawn();

-- Why a dispatched label's target may not work this ticket (its require pin), or null: the target the label names is no
-- target of the pool of the approval's lead's T3, or it does not satisfy the pin.
CREATE FUNCTION dispatch_label_pin(p_ticket uuid,p_label text) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE parts text[]; pin text; v_name text; pool jsonb; t jsonb;
BEGIN
 parts:=regexp_match(p_label,'^T3 dispatch/[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}/[^/]+ - ([a-z][a-z0-9-]{0,39})$');
 IF parts IS NULL THEN RETURN NULL; END IF;
 SELECT substr(x,15) INTO pin FROM memories m, unnest(m.tags) x WHERE m.id=p_ticket AND x LIKE 'model-require:%' LIMIT 1;
 IF pin IS NULL THEN RETURN NULL; END IF;
 v_name:=split_part(pin,'@',1);
 SELECT s.model_pool INTO pool FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead JOIN dispatch_settings s ON s.connection_id=l.connection_id
 WHERE a.ticket=p_ticket AND a.withdrawn_at IS NULL;
 -- No approval in force with a lead on a T3 (withdrawn while a rework went on): no pool to judge the label by. The claim
 -- guard has required one before it asks; a T3 with no pool saved still refuses a target it does not name.
 IF NOT FOUND THEN RETURN NULL; END IF;
 SELECT x INTO t FROM jsonb_array_elements(CASE WHEN jsonb_typeof(pool->'targets')='array' THEN pool->'targets' ELSE '[]'::jsonb END) x
   WHERE x->>'name'=parts[1] LIMIT 1;
 IF t IS NULL THEN RETURN format('No target of the model pool is named %s: name the target your thread runs on',parts[1]); END IF;
 IF NOT model_pin_admits(pool,v_name,t->>'instance',t->>'model') THEN
   RETURN format('This ticket requires %s, and %s does not satisfy it: give it to a worker on a model that does',v_name,parts[1]); END IF;
 RETURN NULL;
END $$;

-- A dispatched claim (docs/dev/dispatch.md, The claim): labelled with the approval in force, a worker's own short name
-- and the pool target it runs on; the approval handed to a lead; the ticket waiting on nothing and no milestone; Active
-- work never taken over; and a require pin the named target satisfies.
CREATE FUNCTION dispatch_claim_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE g uuid; worker text; target text; parts text[]; a work_approvals; l dispatch_leads; w memory_work; m memories; pin text; v_name text;
 pool jsonb; t jsonb; before text;
BEGIN
 -- A renewal under the same label is the same claim; one that changes the label is checked like a new claim.
 IF TG_OP='UPDATE' AND OLD.claim_id=NEW.claim_id AND OLD.label IS NOT DISTINCT FROM NEW.label THEN RETURN NEW; END IF;
 IF NEW.label LIKE 'T3 pickup/%' THEN
   RAISE EXCEPTION 'Dispatch claims are labelled "T3 dispatch/<approval>/<you> - <target>" since Rhythm renamed pickup: read the newest message from Rhythm in your thread, then claim again';
 END IF;
 parts:=regexp_match(NEW.label,'^T3 dispatch/([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})/([^/]+) - ([a-z][a-z0-9-]{0,39})$');
 IF parts IS NULL THEN
   RAISE EXCEPTION 'A dispatch claim is labelled "T3 dispatch/<approval>/<you> - <target>", <you> at most 28 characters';
 END IF;
 IF char_length(parts[2])>28 OR parts[2] ~ '[[:cntrl:]]' THEN
   RAISE EXCEPTION 'Shorten the worker''s name in the label to at most 28 characters (it has %): "T3 dispatch/<approval>/<you> - <target>"',char_length(parts[2]);
 END IF;
 g:=parts[1]::uuid; worker:=parts[2]; target:=parts[3];
 IF work_current_grant(NEW.memory_id) IS DISTINCT FROM g THEN
   RAISE EXCEPTION 'This approval is not in force: check verify_grant and ask your lead'; END IF;
 SELECT * INTO a FROM work_approvals WHERE ticket=NEW.memory_id AND withdrawn_at IS NULL;
 SELECT * INTO l FROM dispatch_leads WHERE id=a.lead;
 IF a.lead IS NULL OR l.state='closed' THEN
   RAISE EXCEPTION 'Rhythm has not handed this approval to a lead: it is not yours to claim yet'; END IF;
 SELECT * INTO m FROM memories WHERE id=NEW.memory_id;
 SELECT * INTO STRICT w FROM memory_work WHERE memory_id=NEW.memory_id;
 IF EXISTS(SELECT 1 FROM memory_work_waiting(NEW.memory_id)) OR work_milestone(w.work_type,m.tags,m.content) THEN
   RAISE EXCEPTION 'This ticket waits on other work or is a milestone: it cannot be claimed now'; END IF;
 -- Its state before this claim: claiming a Ready ticket moved it to Active in this same transaction.
 SELECT s.state INTO before FROM memory_work_states s WHERE s.memory_id=NEW.memory_id AND s.recorded_at<now() ORDER BY s.revision DESC LIMIT 1;
 IF w.assignee_person IS NOT NULL OR coalesce(before,w.state)='active' AND w.assignee_label IS NOT NULL AND w.assignee_label<>worker THEN
   RAISE EXCEPTION 'Another worker (%) has this ticket in progress: it is not taken over',coalesce(w.assignee_label,'a person')
     USING ERRCODE='22023',HINT='claimed';
 END IF;
 -- A claim on a ticket in Review may be its verification (the lead verifies on whatever model it runs on) or rework: the
 -- pin is checked then at the rework's closing report (work_report).
 IF w.state<>'review' THEN
   pin:=dispatch_label_pin(NEW.memory_id,NEW.label);
   IF pin IS NOT NULL THEN RAISE EXCEPTION '%',pin USING ERRCODE='22023',HINT='pinned'; END IF;
 END IF;
 PERFORM update_memory_work(NEW.claimed_by,NEW.memory_id,jsonb_build_object('assignee',worker,'claim',NEW.claim_id),NULL,NEW.channel,NEW.client);
 RETURN NEW;
END $$;
CREATE TRIGGER dispatch_claim_guard AFTER INSERT OR UPDATE OF claim_id,label ON memory_work_claims FOR EACH ROW
 WHEN (NEW.label LIKE 'T3 dispatch/%' OR NEW.label LIKE 'T3 pickup/%') EXECUTE FUNCTION dispatch_claim_guard();
-- A dispatched claim keeps a dispatched label: renewing it under another kind of label would leave the approval unchecked.
CREATE FUNCTION dispatch_claim_relabel() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 RAISE EXCEPTION 'A dispatched claim keeps its "T3 dispatch/" label: release it and claim again to work under another' USING ERRCODE='22023';
END $$;
-- Only a renewal (the same claim, still live): a claim that ran out keeps its row, which the next claim, any label, takes.
CREATE TRIGGER dispatch_claim_relabel BEFORE UPDATE OF label ON memory_work_claims FOR EACH ROW
 WHEN (OLD.label LIKE 'T3 dispatch/%' AND NEW.label NOT LIKE 'T3 dispatch/%' AND OLD.claim_id=NEW.claim_id AND OLD.expires_at>now())
 EXECUTE FUNCTION dispatch_claim_relabel();

-- A dispatched claim names its branch: at commit its ticket is in an open lane.
CREATE FUNCTION dispatch_claim_lane() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=NEW.memory_id AND c.claim_id=NEW.claim_id)
    AND (work_lane_of(NEW.memory_id)).id IS NULL THEN
   RAISE EXCEPTION 'A dispatched claim names its branch (claim_work branch): nothing was claimed' USING ERRCODE='22023';
 END IF;
 RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER dispatch_claim_lane AFTER INSERT OR UPDATE OF claim_id ON memory_work_claims DEFERRABLE INITIALLY DEFERRED
 FOR EACH ROW WHEN (NEW.label LIKE 'T3 dispatch/%') EXECUTE FUNCTION dispatch_claim_lane();

-- A dispatched claim kept alive while one of its lane's threads runs (fenced: dispatch off, or not this T3's).
CREATE FUNCTION dispatch_renew(p_principal uuid,p_connection uuid,p_ticket uuid) RETURNS text LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE a work_approvals; c memory_work_claims; w memory_work; lane work_lanes;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Renewing dispatched claims is not available to this login' USING ERRCODE='42501'; END IF;
 BEGIN PERFORM dispatch_fenced(p_connection,false);
 EXCEPTION WHEN SQLSTATE '22023' THEN RETURN 'fenced'; END;
 SELECT * INTO a FROM work_approvals WHERE ticket=p_ticket AND withdrawn_at IS NULL;
 IF a.id IS NULL OR work_current_grant(p_ticket) IS DISTINCT FROM a.grant_id OR NOT EXISTS(SELECT 1 FROM dispatch_leads l
   WHERE l.id=a.lead AND l.connection_id=p_connection AND l.state<>'closed') THEN RETURN 'withdrawn'; END IF;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket;
 SELECT x.* INTO c FROM memory_work_claims x JOIN memories m ON m.id=x.memory_id
  WHERE x.memory_id=p_ticket AND m.hold IS NULL AND memory_work_listed(p_ticket) AND w.state='active'
    AND x.label LIKE 'T3 dispatch/'||a.grant_id::text||'/%' AND x.expires_at>clock_timestamp()
  FOR UPDATE OF x SKIP LOCKED;
 IF c.memory_id IS NULL THEN RETURN 'no_claim'; END IF;
 IF EXISTS(SELECT 1 FROM memory_work_waiting(p_ticket)) THEN RETURN 'blocked'; END IF;
 lane:=work_lane_of(p_ticket);
 IF lane.id IS NULL OR lane.connection_id IS DISTINCT FROM p_connection THEN RETURN 'no_lane'; END IF;
 IF NOT EXISTS(SELECT 1 FROM agent_threads t WHERE t.connection_id=p_connection AND t.thread_id=ANY(lane.threads) AND t.gone_at IS NULL
   AND NOT t.archived AND t.observed_at>now()-interval '5 minutes'
   AND (t.status IN ('preparing','queued','starting','running','waiting') OR t.active_run_id IS NOT NULL)
   AND dispatch_thread(p_connection,t.thread_id)) THEN RETURN 'idle'; END IF;
 IF c.expires_at>now()+interval '75 minutes' THEN RETURN 'fresh'; END IF;
 UPDATE memory_work_claims SET renewed_at=now(),expires_at=now()+make_interval(mins=>memory_work_claim_minutes())
  WHERE memory_id=p_ticket AND claim_id=c.claim_id;
 RETURN 'renewed';
END $$;

-- The follow-up of a T3's dispatched tickets, each fact told once (its key): Review entered, Ready again in its lane with
-- no claim, cancelled, waiting on another ticket and no longer; and each Active one's claim renewed while its lane works.
CREATE FUNCTION dispatch_follow(p_principal uuid,p_connection uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE r record; review int:=0; interrupted int:=0; blocked int:=0; unblocked int:=0; renewed int:=0; entered memory_work_states;
 lane work_lanes; claimed boolean; waits boolean; started boolean;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Following dispatched work is not available to this login' USING ERRCODE='42501'; END IF;
 FOR r IN SELECT a.*,w.state AS work_state,m.revision AS rev FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead
   JOIN memory_work w ON w.memory_id=a.ticket JOIN memories m ON m.id=a.ticket
   WHERE a.withdrawn_at IS NULL AND l.connection_id=p_connection AND l.state<>'closed' AND w.state<>'done' ORDER BY a.ticket LOOP
   lane:=work_lane_of(r.ticket);
   claimed:=(memory_work_claim(r.ticket)).claim_id IS NOT NULL;
   IF r.work_state='review' THEN
     -- When it entered Review: the newest Review row whose previous row is not Review (as work_report reads it), so a
     -- lead's verifying claim, which changes the assignee in Review, is no second entry.
     SELECT s.* INTO entered FROM memory_work_states s WHERE s.memory_id=r.ticket AND s.state='review'
       AND (SELECT q.state FROM memory_work_states q WHERE q.memory_id=r.ticket AND q.revision<s.revision ORDER BY q.revision DESC LIMIT 1)
         IS DISTINCT FROM 'review'
       ORDER BY s.revision DESC LIMIT 1;
     IF entered.state='review' AND NOT EXISTS(SELECT 1 FROM dispatch_log n WHERE n.kind='notice' AND n.event='review' AND n.ticket=r.ticket
       AND n.at>=entered.recorded_at) AND dispatch_notice(p_connection,'review',r.ticket,'lead',r.lead,r.rev,NULL,
         'review:'||r.id||':'||entered.revision,NULL,NULL,NULL) IS NOT NULL THEN review:=review+1; END IF;
   ELSIF r.work_state='ready' AND lane.id IS NOT NULL AND NOT claimed THEN
     IF dispatch_notice(p_connection,'interrupted',r.ticket,'lead',r.lead,r.rev,NULL,'interrupted:'||r.id||':'||r.rev,NULL,NULL,NULL) IS NOT NULL
       THEN interrupted:=interrupted+1; END IF;
   ELSIF r.work_state='cancelled' THEN
     IF dispatch_notice(p_connection,'interrupted',r.ticket,'lead',r.lead,r.rev,NULL,'cancelled:'||r.id,NULL,NULL,NULL) IS NOT NULL
       THEN interrupted:=interrupted+1; END IF;
     CONTINUE;
   END IF;
   started:=r.work_state IN ('active','review') OR r.work_state='ready' AND lane.id IS NOT NULL;
   waits:=EXISTS(SELECT 1 FROM memory_work_waiting(r.ticket));
   IF started AND waits AND r.blocked_at IS NULL THEN
     UPDATE work_approvals SET blocked_at=clock_timestamp() WHERE id=r.id;
     PERFORM dispatch_notice(p_connection,'blocked',r.ticket,'lead',r.lead,r.rev,NULL,
       'blocked:'||r.id||':'||(extract(epoch FROM clock_timestamp())*1000)::bigint,NULL,NULL,NULL);
     blocked:=blocked+1;
   ELSIF r.blocked_at IS NOT NULL AND NOT waits THEN
     UPDATE work_approvals SET blocked_at=NULL WHERE id=r.id;
     PERFORM dispatch_notice(p_connection,'unblocked',r.ticket,'lead',r.lead,r.rev,NULL,
       'unblocked:'||r.id||':'||(extract(epoch FROM r.blocked_at)*1000)::bigint,NULL,NULL,NULL);
     unblocked:=unblocked+1;
   END IF;
   IF r.work_state='active' AND lane.id IS NOT NULL AND dispatch_renew(p_principal,p_connection,r.ticket)='renewed' THEN renewed:=renewed+1; END IF;
 END LOOP;
 RETURN jsonb_build_object('review',review,'interrupted',interrupted,'blocked',blocked,'unblocked',unblocked,'renewed',renewed);
END $$;

-- The backstop of a require pin: a live dispatched claim in an open lane of this T3 whose fresh threads on its branch are
-- known and none runs on a model the pin allows ends, the ticket goes back to Ready and its lead is told once.
CREATE FUNCTION dispatch_pin_breach(p_principal uuid,p_connection uuid) RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE r record; pool jsonb; known int; ok boolean; n int:=0;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Checking pins is not available to this login' USING ERRCODE='42501'; END IF;
 SELECT model_pool INTO pool FROM dispatch_settings WHERE connection_id=p_connection;
 FOR r IN SELECT c.memory_id AS ticket,c.claim_id,a.lead,split_part(pin.p,'@',1) AS pin,work_lane_of(c.memory_id) AS lane
   FROM memory_work_claims c JOIN work_approvals a ON a.ticket=c.memory_id AND a.withdrawn_at IS NULL
   JOIN dispatch_leads l ON l.id=a.lead AND l.connection_id=p_connection
   JOIN memories m ON m.id=c.memory_id
   CROSS JOIN LATERAL (SELECT substr(x,15) AS p FROM unnest(m.tags) x WHERE x LIKE 'model-require:%' LIMIT 1) pin
   WHERE c.label LIKE 'T3 dispatch/%' AND c.expires_at>now() LOOP
   CONTINUE WHEN (r.lane).id IS NULL OR (r.lane).connection_id IS DISTINCT FROM p_connection;
   SELECT count(*),coalesce(bool_or(model_pin_admits(pool,r.pin,t.provider,t.model)),false) INTO known,ok
     FROM agent_threads t JOIN memory_projects p ON p.id=(r.lane).project_id
     WHERE t.connection_id=p_connection AND t.gone_at IS NULL AND NOT t.archived AND t.observed_at>now()-interval '5 minutes'
       AND t.provider IS NOT NULL AND t.model IS NOT NULL AND dispatch_thread(p_connection,t.thread_id)
       AND (t.thread_id=ANY((r.lane).threads) OR t.collection=p.slug AND t.branch=(r.lane).branch);
   CONTINUE WHEN known=0 OR ok;
   PERFORM work_end_claim(p_principal,r.ticket,'pinned','system','dispatch');
   PERFORM work_move(p_principal,r.ticket,'ready','pinned',NULL,NULL,'system','dispatch')
     WHERE EXISTS(SELECT 1 FROM memory_work WHERE memory_id=r.ticket AND state='active');
   PERFORM dispatch_notice(p_connection,'pinned',r.ticket,'lead',r.lead,(SELECT revision FROM memories WHERE id=r.ticket),r.pin,
     'pinned:'||r.ticket||':'||r.claim_id,NULL,NULL,NULL);
   n:=n+1;
 END LOOP;
 RETURN n;
END $$;

-- The terminal's end of a dispatched ticket: its approval withdrawn (its lead is told), its dispatched claim ended and
-- Active work back in Ready, its untold notices closed.
CREATE FUNCTION dispatch_end_ticket(p_principal uuid,p_ticket uuid,p_reason text) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE a work_approvals; l dispatch_leads; c memory_work_claims; ended boolean:=false; moved boolean:=false; why text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) OR NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled
   AND role='system' AND name='dispatch-operator') THEN
   RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
 why:=left(nullif(btrim(regexp_replace(coalesce(p_reason,''),'[[:cntrl:]]',' ','g')),''),300);
 IF why IS NULL THEN RAISE EXCEPTION 'Say why it ends: --reason <text>' USING ERRCODE='22023'; END IF;
 PERFORM 1 FROM memories WHERE id=p_ticket FOR UPDATE;
 SELECT * INTO a FROM work_approvals WHERE ticket=p_ticket AND withdrawn_at IS NULL FOR UPDATE;
 IF a.id IS NULL THEN RETURN jsonb_build_object('ticket',p_ticket,'ended',false,'reason','Nothing to end: that ticket is not dispatched'); END IF;
 SELECT * INTO l FROM dispatch_leads WHERE id=a.lead;
 UPDATE dispatch_log SET closed_at=now(),closed_by=p_principal WHERE kind='notice' AND ticket=p_ticket AND told_at IS NULL AND closed_at IS NULL;
 UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=p_principal,withdrawn_how='owner' WHERE id=a.id;
 SELECT * INTO c FROM memory_work_claims WHERE memory_id=p_ticket AND expires_at>now() AND label LIKE 'T3 dispatch/%';
 IF c.memory_id IS NOT NULL THEN
   ended:=work_end_claim(p_principal,p_ticket,'ended','cli','dispatch end');
   IF EXISTS(SELECT 1 FROM memory_work WHERE memory_id=p_ticket AND state='active') THEN
     PERFORM work_move(p_principal,p_ticket,'ready','ended',NULL,NULL,'cli','dispatch end'); moved:=true; END IF;
 END IF;
 INSERT INTO dispatch_log(principal_id,event,connection_id,ticket,lead,reason,detail)
 VALUES(p_principal,'ended',coalesce(l.connection_id,dispatch_connection_of(a.project_id)),p_ticket,a.lead,why,
   jsonb_build_object('ticket',p_ticket,'approval',a.id));
 RETURN jsonb_build_object('ticket',p_ticket,'ended',true,'withdrawn',true,'claimEnded',ended,'moved',moved);
END $$;

-- The owner appoints a lead by hand (D18): the open lead of that T3, project and thread, or a new one, and the ticket's
-- approval in force (one of the owner's when there is none) handed to it. A repeat with the same thread answers the same.
CREATE FUNCTION dispatch_appoint_owner(p_principal uuid,p_connection uuid,p_ticket uuid,p_revision integer,p_thread text,p_reference text)
RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k dispatch_settings; m memories; w memory_work; p memory_projects; a work_approvals; l dispatch_leads; v_lead uuid; ref text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) OR NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled
   AND role='system' AND name='dispatch-operator') THEN
   RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||p_connection::text,0));
 k:=dispatch_fenced(p_connection,false);
 SELECT * INTO m FROM memories WHERE id=p_ticket FOR UPDATE;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 SELECT * INTO p FROM memory_projects WHERE id=m.project_id;
 IF m.id IS NULL OR w.memory_id IS NULL OR m.revision IS DISTINCT FROM p_revision OR m.scope<>'shared' OR m.hold IS NOT NULL
   OR NOT memory_work_listed(p_ticket) OR p.id IS NULL OR p.held OR p.status<>'active' OR w.state NOT IN ('ready','active','review') THEN
   RAISE EXCEPTION 'Re-read the open project ticket and its revision' USING ERRCODE='22023'; END IF;
 ref:=btrim(coalesce(p_reference,''));
 IF char_length(ref) NOT BETWEEN 1 AND 500 OR ref ~ '[[:cntrl:]]' OR p_thread IS NULL OR NOT EXISTS(
   SELECT 1 FROM agent_threads t WHERE t.connection_id=p_connection AND t.thread_id=p_thread AND t.collection=p.slug
    AND NOT t.archived AND NOT t.settled AND t.gone_at IS NULL AND t.observed_at>now()-interval '5 minutes') THEN
   RAISE EXCEPTION 'Name the observed lead thread in the ticket''s project and the authorization reference' USING ERRCODE='22023'; END IF;
 SELECT * INTO l FROM dispatch_leads WHERE connection_id=p_connection AND project_id=p.id AND thread=p_thread AND state<>'closed'
   ORDER BY created_at LIMIT 1;
 SELECT * INTO a FROM work_approvals WHERE ticket=p_ticket AND withdrawn_at IS NULL FOR UPDATE;
 IF a.id IS NOT NULL AND a.lead IS NOT NULL AND a.lead IS NOT DISTINCT FROM l.id THEN RETURN l.id; END IF;
 IF a.lead IS NOT NULL AND EXISTS(SELECT 1 FROM dispatch_leads x WHERE x.id=a.lead AND x.state<>'closed') THEN
   RAISE EXCEPTION 'Its lead is %: end that lead first, or let the orchestrator route it',a.lead USING ERRCODE='22023'; END IF;
 v_lead:=l.id;
 IF v_lead IS NULL THEN
   v_lead:=gen_random_uuid();
   INSERT INTO dispatch_leads(id,connection_id,project_id,t3_project,title,thread,state,source,appointed_by,requested_mode)
   VALUES(v_lead,p_connection,p.id,(SELECT t.project_id FROM agent_threads t WHERE t.connection_id=p_connection AND t.thread_id=p_thread),
     'Appointed by hand',p_thread,'running','owner',p_principal,NULL);
 END IF;
 IF a.id IS NULL THEN
   INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_by,given_at)
   VALUES(p_ticket,p.id,gen_random_uuid(),'owner',m.revision,p_principal,clock_timestamp());
 END IF;
 IF NOT dispatch_hand(p_principal,p_ticket,v_lead,'owner') THEN
   RAISE EXCEPTION 'The ticket could not be handed to that lead' USING ERRCODE='22023'; END IF;
 INSERT INTO dispatch_log(principal_id,event,mode,connection_id,ticket,lead,detail)
 VALUES(p_principal,'appointed',k.mode,p_connection,p_ticket,v_lead,jsonb_build_object('thread',p_thread,'reference',ref));
 RETURN v_lead;
END $$;

-- Auto-approval (102's work_issue_standing, per T3): each Ready ticket of a project this T3 keeps rules for whose type its
-- rule lists, shared, waiting on and depending on nothing, not flagged for an owner decision, with no lead, never
-- approved before (by a rule, before 102, or on the board).
CREATE FUNCTION dispatch_auto_approve(p_connection uuid) RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||p_connection::text,0));
 PERFORM dispatch_fenced(p_connection,true);
 INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at)
 SELECT m.id,p.id,gen_random_uuid(),'standing',m.revision,clock_timestamp()
 FROM dispatch_settings k CROSS JOIN LATERAL jsonb_each(k.project_rules) r
 JOIN memory_projects p ON p.id::text=r.key AND p.status='active' AND NOT p.held
 JOIN memories m ON m.project_id=p.id JOIN memory_work w ON w.memory_id=m.id
 WHERE k.connection_id=p_connection AND jsonb_typeof(r.value->'autoApprove')='array' AND r.value->'autoApprove' ? w.work_type
   AND m.scope='shared' AND NOT ('owner-decision'=ANY(m.tags)) AND dispatch_ineligible(m.id) IS NULL
   AND NOT EXISTS(SELECT 1 FROM memory_work_depends(m.id))
   AND NOT EXISTS(SELECT 1 FROM dispatch_owners o WHERE o.item=m.id)
   AND NOT EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=m.id)
   AND NOT EXISTS(SELECT 1 FROM pickup_standing s WHERE s.item=m.id)
   AND NOT EXISTS(SELECT 1 FROM dashboard_writes d WHERE d.dashboard_id=k.board AND d.kind='log'
     AND (d.target->>'log'='t3-work-dispatch' AND d.name=ANY(k.grant_writes) OR d.target->>'log'='t3-work-pickup')
     AND string_to_array(d.after->>'note',' ') && ARRAY['+'||m.id::text,'-'||m.id::text])
 ON CONFLICT DO NOTHING;
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n;
END $$;

-- ---- replaced in place ----

-- 102's state writer and claim ender, also for an engine job (channel system, its name as the client): its events name
-- the job and no principal, as memory_events requires (038). The pin backstop is one.
CREATE OR REPLACE FUNCTION work_move(p_principal uuid,p_ticket uuid,p_to text,p_cause text,p_receipt uuid,p_summary text,p_channel text,p_client text)
RETURNS integer LANGUAGE plpgsql AS $$
DECLARE m memories; w memory_work; c memory_work_claims; before jsonb; after jsonb; v_summary text;
 v_principal uuid:=CASE WHEN p_channel='system' THEN NULL ELSE p_principal END; v_job text:=CASE WHEN p_channel='system' THEN p_client END;
BEGIN
 SELECT * INTO m FROM memories WHERE id=p_ticket FOR UPDATE;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 IF w.memory_id IS NULL OR w.state=p_to THEN RETURN m.revision; END IF;
 IF p_to IN ('done','cancelled') THEN v_summary:=memory_work_summary(left(btrim(p_summary),memory_work_summary_chars())); END IF;
 before:=memory_work_json(w.work_type,w.state,w.priority);
 PERFORM memory_retire(m);
 UPDATE memories SET revision=revision+1,updated_at=greatest(now(),updated_at) WHERE id=m.id RETURNING * INTO m;
 UPDATE memory_work SET state=p_to WHERE memory_id=m.id RETURNING * INTO w;
 INSERT INTO memory_work_states(memory_id,revision,work_type,state,priority,assignee_person,assignee_label)
 VALUES(m.id,m.revision,w.work_type,w.state,w.priority,w.assignee_person,w.assignee_label);
 after:=memory_work_json(w.work_type,w.state,w.priority);
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,job,detail)
 VALUES(m.id,m.subject_id,m.revision,'work_changed',v_principal,p_channel,p_client,v_job,
   jsonb_strip_nulls(jsonb_build_object('action','evidence','cause',p_cause,'receipt',p_receipt,'summary',v_summary))
   ||jsonb_build_object('from',before||jsonb_strip_nulls(jsonb_build_object('assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label))),
     'to',after||jsonb_strip_nulls(jsonb_build_object('assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label))),
     'fields',jsonb_build_array('work_state')));
 IF p_to IN ('done','cancelled') THEN
   SELECT * INTO c FROM memory_work_claims x WHERE x.memory_id=m.id AND x.expires_at>now() FOR UPDATE;
   IF c.memory_id IS NOT NULL THEN
     DELETE FROM memory_work_claims WHERE memory_id=m.id;
     INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,job,detail)
     VALUES(m.id,m.subject_id,m.revision,'work_released',v_principal,p_channel,p_client,v_job,jsonb_build_object('label',c.label,'cause',p_to));
   END IF;
 END IF;
 RETURN m.revision;
END $$;

CREATE OR REPLACE FUNCTION work_end_claim(p_principal uuid,p_ticket uuid,p_cause text,p_channel text,p_client text) RETURNS boolean
LANGUAGE plpgsql AS $$
DECLARE m memories; c memory_work_claims;
BEGIN
 SELECT * INTO m FROM memories WHERE id=p_ticket;
 SELECT * INTO c FROM memory_work_claims x WHERE x.memory_id=p_ticket AND x.expires_at>now() FOR UPDATE;
 IF c.memory_id IS NULL THEN RETURN false; END IF;
 DELETE FROM memory_work_claims WHERE memory_id=p_ticket;
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,job,detail)
 VALUES(m.id,m.subject_id,m.revision,'work_released',CASE WHEN p_channel='system' THEN NULL ELSE p_principal END,p_channel,p_client,
   CASE WHEN p_channel='system' THEN p_client END,jsonb_build_object('label',c.label,'cause',p_cause));
 RETURN true;
END $$;

CREATE OR REPLACE FUNCTION work_in_layer(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT work_current_grant(p_ticket) IS NOT NULL OR (work_lane_of(p_ticket)).id IS NOT NULL
   OR EXISTS(SELECT 1 FROM work_current_outcomes o WHERE o.item=p_ticket AND o.outcome IS NOT NULL)
$$;

CREATE OR REPLACE FUNCTION work_stops_at_review(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce(work_milestone(w.work_type,m.tags,m.content) OR w.work_type='feature' AND EXISTS(SELECT 1 FROM memory_work_depends(m.id)),false)
 FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=p_ticket
$$;

CREATE OR REPLACE FUNCTION work_open_checks(p_ticket uuid) RETURNS SETOF work_receipts LANGUAGE sql STABLE AS $$
 SELECT r.* FROM work_receipts r WHERE r.ticket=p_ticket AND r.kind='check' AND r.answer IS NULL
   AND NOT (r.source='engine' AND r.lead_thread IS NULL)
   AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=r.ticket AND s.detail->'supersedes' ? r.id::text)
   AND (r.source<>'carried' OR EXISTS(SELECT 1 FROM work_current_outcomes o WHERE o.item=r.ticket AND o.outcome=r.id))
$$;

-- A ticket joins the open lane on its project's branch, or opens it. With no T3 named, the lane's is the T3 of the
-- ticket's approval's lead, so a lane a dispatched claim opens knows its T3, and the lane's require-pin check (already
-- seen threads on the branch, before the lane learns them) applies to it.
CREATE OR REPLACE FUNCTION work_lane_join(p_principal uuid,p_ticket uuid,p_branch text,p_connection uuid) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; l work_lanes; cur work_lanes; b text:=btrim(coalesce(p_branch,'')); why text; v_connection uuid:=p_connection;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app','system']) THEN
   RAISE EXCEPTION 'Writing work is not available to this login' USING ERRCODE='42501'; END IF;
 IF principal_has_role(p_principal,ARRAY['harness','app']) THEN
   m:=memory_for_change(p_principal,p_ticket,NULL,lock_memory_scopes());
 ELSIF principal_has_role(p_principal,ARRAY['system']) THEN
   SELECT * INTO m FROM memories WHERE id=p_ticket FOR UPDATE;
 ELSE
   RAISE EXCEPTION 'Writing work is not available to this login' USING ERRCODE='42501';
 END IF;
 IF m.id IS NULL OR NOT EXISTS(SELECT 1 FROM memory_work WHERE memory_id=p_ticket) THEN
   RAISE EXCEPTION 'This memory is no work item: only a work item works in a lane' USING ERRCODE='22023'; END IF;
 IF m.project_id IS NULL THEN RAISE EXCEPTION 'A lane belongs to a project: put this work item in one first' USING ERRCODE='22023'; END IF;
 IF b='' OR char_length(b)>200 OR b ~ '[[:cntrl:][:space:]]' THEN
   RAISE EXCEPTION 'A branch is 1 to 200 characters with no spaces: nothing was changed' USING ERRCODE='22023'; END IF;
 IF v_connection IS NULL THEN
   SELECT l2.connection_id INTO v_connection FROM work_approvals a JOIN dispatch_leads l2 ON l2.id=a.lead
   WHERE a.ticket=p_ticket AND a.withdrawn_at IS NULL;
 END IF;
 PERFORM 1 FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 cur:=work_lane_of(p_ticket);
 IF cur.id IS NOT NULL THEN
   IF cur.project_id=m.project_id AND cur.branch=b THEN RETURN cur.id; END IF;
   RAISE EXCEPTION 'This ticket already works in lane on branch %',cur.branch USING ERRCODE='22023';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('work-lane:'||m.project_id::text||':'||b,0));
 SELECT * INTO l FROM work_lanes WHERE project_id=m.project_id AND branch=b AND state='open' FOR UPDATE;
 IF l.id IS NOT NULL THEN
   IF l.connection_id IS NULL AND v_connection IS NOT NULL THEN
     UPDATE work_lanes SET connection_id=v_connection WHERE id=l.id;
   END IF;
   why:=work_lane_admits(l.id,p_ticket);
   IF why IS NOT NULL THEN
     RAISE EXCEPTION '%: claim it on a new branch, which opens a new lane',why USING ERRCODE='22023',HINT='pinned'; END IF;
   UPDATE work_lanes SET tickets=tickets||p_ticket WHERE id=l.id;
   RETURN l.id;
 END IF;
 INSERT INTO work_lanes(project_id,branch,tickets,connection_id,opened_by) VALUES(m.project_id,b,ARRAY[p_ticket],v_connection,p_principal)
 RETURNING id INTO l.id;
 why:=work_lane_admits(l.id,p_ticket);
 IF why IS NOT NULL THEN
   RAISE EXCEPTION '%: claim it on a branch whose threads run on a model it allows',why USING ERRCODE='22023',HINT='pinned'; END IF;
 RETURN l.id;
END $$;

-- A lane admits a ticket whose require pin a thread working its branch satisfies: the lane's own threads, and every fresh
-- thread of its project on that T3 seen on its branch (the lane learns them within a minute; a claim is checked before).
CREATE OR REPLACE FUNCTION work_lane_admits(p_lane uuid,p_ticket uuid) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE pin text; v_name text; l work_lanes; pool jsonb; known int; ok boolean;
BEGIN
 SELECT substr(t,15) INTO pin FROM memories m, unnest(m.tags) t WHERE m.id=p_ticket AND t LIKE 'model-require:%' LIMIT 1;
 IF pin IS NULL THEN RETURN NULL; END IF;
 v_name:=split_part(pin,'@',1);
 SELECT * INTO l FROM work_lanes WHERE id=p_lane;
 IF l.connection_id IS NULL THEN RETURN NULL; END IF;
 SELECT model_pool INTO pool FROM dispatch_settings WHERE connection_id=l.connection_id;
 SELECT count(*),coalesce(bool_or(model_pin_admits(pool,v_name,t.provider,t.model)),false) INTO known,ok
   FROM agent_threads t LEFT JOIN memory_projects p ON p.id=l.project_id
   WHERE t.connection_id=l.connection_id AND t.gone_at IS NULL AND NOT t.archived AND t.provider IS NOT NULL AND t.model IS NOT NULL
     AND dispatch_thread(l.connection_id,t.thread_id)
     AND (t.thread_id=ANY(l.threads) OR t.collection=p.slug AND t.branch=l.branch AND t.observed_at>now()-interval '5 minutes');
 IF known=0 OR ok THEN RETURN NULL; END IF;
 RETURN format('This ticket requires %s, and the threads working branch %s run on other models',v_name,l.branch);
END $$;

-- ---- replaced in place: the work layer's own functions, on the new records ----

CREATE OR REPLACE FUNCTION update_memory_work(p_principal uuid, p_memory uuid, p_change jsonb, p_expected integer, p_channel text, p_client text DEFAULT NULL::text)
 RETURNS jsonb
 LANGUAGE plpgsql
 SECURITY DEFINER
AS $function$
DECLARE scoped boolean; channel text; m memories; w memory_work; c memory_work_claims; v_type text; v_state text; v_priority smallint;
 v_person text; v_label text; asg jsonb; v_summary text; before jsonb; after jsonb; fields text[]; ended boolean:=false;
 o work_current_outcomes; person boolean;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501';
 END IF;
 scoped:=lock_memory_scopes();
 channel:=memory_channel(p_principal,p_channel,p_client);
 person:=channel IN ('app','cli');
 IF jsonb_typeof(p_change)='object' AND p_change ? 'outcome' THEN
   RAISE EXCEPTION 'Outcomes are receipts now: report_work records them. Nothing was changed' USING ERRCODE='22023',HINT='evidence';
 END IF;
 IF p_change IS NULL OR jsonb_typeof(p_change)<>'object'
   OR EXISTS(SELECT 1 FROM jsonb_object_keys(p_change) k WHERE k NOT IN ('type','state','priority','summary','assignee','claim'))
   OR NOT (p_change ? 'type' OR p_change ? 'state' OR p_change ? 'priority' OR p_change ? 'assignee')
   OR jsonb_typeof(coalesce(p_change->'type','""'::jsonb))<>'string' OR jsonb_typeof(coalesce(p_change->'state','""'::jsonb))<>'string'
   OR jsonb_typeof(coalesce(p_change->'priority','null'::jsonb)) NOT IN ('number','null')
   OR jsonb_typeof(coalesce(p_change->'assignee','null'::jsonb)) NOT IN ('string','null')
   OR jsonb_typeof(coalesce(p_change->'summary','null'::jsonb)) NOT IN ('string','null')
   OR jsonb_typeof(coalesce(p_change->'claim','null'::jsonb)) NOT IN ('string','null') THEN
   RAISE EXCEPTION 'A work change names a state, a type, a priority or an assignee, a summary when the state becomes done or cancelled, and the claim id when the item is claimed'
     USING ERRCODE='22023';
 END IF;
 m:=memory_for_change(p_principal,p_memory,p_expected,scoped);
 SELECT * INTO w FROM memory_work WHERE memory_id=m.id FOR UPDATE;
 IF NOT FOUND THEN
   RAISE EXCEPTION 'This memory is no work item: create_work with its id makes it one' USING ERRCODE='22023';
 END IF;
 IF m.hold IS NOT NULL THEN
   RAISE EXCEPTION 'A work item held for review changes only once a person releases it' USING ERRCODE='22023',HINT='held';
 END IF;
 IF m.status='deprecated' THEN
   RAISE EXCEPTION 'A memory marked wrong (deprecated) is on no work list: set another status first if it is right after all'
     USING ERRCODE='22023',HINT='retracted';
 END IF;
 IF m.valid_until<=now() THEN
   RAISE EXCEPTION 'This memory stopped being true at %: it is history, not work to do (clear valid_until, or undo, if it is true again)',
     to_char(m.valid_until AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') USING ERRCODE='22023';
 END IF;
 IF channel='mcp' AND p_change ? 'state' AND p_change->>'state' IS DISTINCT FROM w.state AND work_in_layer(m.id) THEN
   RAISE EXCEPTION 'This ticket''s status moves by evidence: claim_work, release_work and report_work. Nothing was changed'
     USING ERRCODE='22023',HINT='evidence';
 END IF;
 IF NOT person AND p_change->>'state'='done' AND w.state<>'done' THEN
   IF EXISTS(SELECT 1 FROM dispatch_owner_gaps WHERE item=m.id) THEN
     RAISE EXCEPTION 'Reconcile the missing accountable lead before verifying this accepted work' USING ERRCODE='22023'; END IF;
   SELECT * INTO o FROM work_current_outcomes WHERE item=m.id;
   IF FOUND THEN
     RAISE EXCEPTION 'Accepted work needs current criterion and destination evidence in a verified outcome' USING ERRCODE='22023';
   END IF;
 END IF;
 v_type:=coalesce(p_change->>'type',w.work_type);
 v_state:=coalesce(p_change->>'state',w.state);
 IF v_type NOT IN ('task','bug','feature','improvement') THEN
   RAISE EXCEPTION 'work_type is task, bug, feature or improvement' USING ERRCODE='22023';
 END IF;
 IF v_state NOT IN ('backlog','ready','active','review','done','cancelled') THEN
   RAISE EXCEPTION 'state is backlog, ready, active, review, done or cancelled' USING ERRCODE='22023';
 END IF;
 IF p_change ? 'priority' THEN
   IF p_change->>'priority' IS NOT NULL AND p_change->>'priority' !~ '^[1-4]$' THEN
     RAISE EXCEPTION 'priority is 1 (first) to 4 (last), or none' USING ERRCODE='22023';
   END IF;
   v_priority:=(p_change->>'priority')::smallint;
 ELSE
   v_priority:=w.priority;
 END IF;
 IF p_change ? 'assignee' THEN
   asg:=memory_work_assignee(p_change->>'assignee');
   v_person:=asg->>'person'; v_label:=asg->>'label';
 ELSE
   v_person:=w.assignee_person; v_label:=w.assignee_label;
 END IF;
 before:=memory_work_json(w.work_type,w.state,w.priority);
 after:=memory_work_json(v_type,v_state,v_priority);
 IF after=before AND v_person IS NOT DISTINCT FROM w.assignee_person AND v_label IS NOT DISTINCT FROM w.assignee_label THEN
   RETURN memory_reply(m,scoped)||jsonb_build_object('work',after,'before',before,
     'assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label),'changed','[]'::jsonb,'unchanged',true);
 END IF;
 -- A live claim holds the item's state for an AI client: only its id moves it. A person's change wins.
 c:=memory_work_claim(m.id);
 IF NOT person AND v_state<>w.state AND c.memory_id IS NOT NULL AND c.claim_id::text IS DISTINCT FROM btrim(p_change->>'claim') THEN
   RAISE EXCEPTION 'This work item is claimed by % until %: only that claim moves its state. Change its type, priority or assignee, or ask its holder; a person can release the claim from the app',
     c.label,to_char(c.expires_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') USING ERRCODE='22023',HINT='claimed';
 END IF;
 IF v_state IN ('done','cancelled') AND v_state<>w.state THEN
   v_summary:=memory_work_summary(p_change->>'summary');
 ELSIF p_change->>'summary' IS NOT NULL THEN
   RAISE EXCEPTION 'A summary goes with a state that becomes done or cancelled: nothing was changed. Put other notes in the memory itself (append)'
     USING ERRCODE='22023';
 END IF;
 fields:=ARRAY(SELECT f FROM (VALUES ('work_state',v_state<>w.state),('work_type',v_type<>w.work_type),
   ('work_priority',v_priority IS DISTINCT FROM w.priority),
   ('work_assignee',v_person IS DISTINCT FROM w.assignee_person OR v_label IS DISTINCT FROM w.assignee_label)) x(f,d) WHERE d);
 PERFORM memory_retire(m);
 UPDATE memories SET revision=revision+1,updated_at=greatest(now(),updated_at) WHERE id=m.id RETURNING * INTO m;
 UPDATE memory_work SET work_type=v_type,state=v_state,priority=v_priority,assignee_person=v_person,assignee_label=v_label WHERE memory_id=m.id;
 INSERT INTO memory_work_states(memory_id,revision,work_type,state,priority,assignee_person,assignee_label)
 VALUES(m.id,m.revision,v_type,v_state,v_priority,v_person,v_label);
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(m.id,m.subject_id,m.revision,'work_changed',p_principal,channel,p_client,
   jsonb_strip_nulls(jsonb_build_object('action','update','summary',v_summary))
   ||jsonb_build_object('from',before||jsonb_strip_nulls(jsonb_build_object('assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label))),
     'to',after||jsonb_strip_nulls(jsonb_build_object('assignee',memory_work_assignee_json(v_person,v_label))),'fields',to_jsonb(fields)));
 -- The claim ends with done or cancelled, and with any change of state a person makes.
 IF c.memory_id IS NOT NULL AND v_state<>w.state AND (v_state IN ('done','cancelled') OR person) THEN
   DELETE FROM memory_work_claims WHERE memory_id=m.id;
   INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
   VALUES(m.id,m.subject_id,m.revision,'work_released',p_principal,channel,p_client,
     jsonb_build_object('label',c.label,'cause',CASE WHEN v_state IN ('done','cancelled') THEN v_state ELSE 'person' END));
   ended:=true;
 END IF;
 RETURN memory_reply(m,scoped)||jsonb_build_object('work',after,'before',before,'summary',v_summary,
   'assignee',memory_work_assignee_json(v_person,v_label),'claimEnded',ended,'changed',to_jsonb(fields),'unchanged',false);
END $function$;

CREATE OR REPLACE FUNCTION work_answer_check(p_principal uuid, p_receipt uuid, p_expected integer, p_choice text)
 RETURNS integer
 LANGUAGE plpgsql
 SECURITY DEFINER
AS $function$
DECLARE r work_receipts; m memories; label text; idx integer; ship boolean; t uuid; lane work_lanes;
 rev integer; tickets uuid[]; v_lead uuid; v_conn uuid; v_thread text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN RAISE EXCEPTION 'An authenticated person answers the request' USING ERRCODE='42501'; END IF;
 SELECT * INTO r FROM work_receipts WHERE id=p_receipt;
 IF r.id IS NULL OR r.kind<>'check' THEN RAISE EXCEPTION 'This request is no longer current. Reload the ticket' USING ERRCODE='22023'; END IF;
 m:=memory_for_change(p_principal,r.ticket,NULL,lock_memory_scopes());
 SELECT * INTO r FROM work_receipts WHERE id=p_receipt FOR UPDATE;
 ship:=r.source='engine' AND r.lead_thread IS NULL;
 IF p_expected IS NOT NULL AND p_expected<>m.revision THEN
   RAISE EXCEPTION 'The ticket changed since this page read it (revision % now). Reload, then answer again',m.revision USING ERRCODE='40001'; END IF;
 IF NOT EXISTS(SELECT 1 FROM memory_work WHERE memory_id=r.ticket AND state IN ('ready','active','review'))
   OR EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=r.ticket AND s.detail->'supersedes' ? r.id::text)
   OR r.source='carried' AND NOT EXISTS(SELECT 1 FROM work_current_outcomes o WHERE o.item=r.ticket AND o.outcome=r.id) THEN
   RAISE EXCEPTION 'This request is no longer current. Reload the ticket' USING ERRCODE='22023'; END IF;
 IF r.for_person<>'household' AND r.for_person IS DISTINCT FROM (SELECT person_id FROM principals WHERE id=p_principal) THEN
   RAISE EXCEPTION 'Sign in as the person named on this request' USING ERRCODE='42501'; END IF;
 IF p_choice IS NULL OR p_choice NOT IN ('A','B','C','D') THEN RAISE EXCEPTION 'Choose one of the current options' USING ERRCODE='22023'; END IF;
 idx:=ascii(p_choice)-ascii('A');
 label:=CASE WHEN r.detail ? 'options' THEN r.detail->'options'->>idx WHEN p_choice='A' THEN 'Completed' WHEN p_choice='B' THEN 'Didn''t work' END;
 IF label IS NULL THEN RAISE EXCEPTION 'Choose one of the current options' USING ERRCODE='22023'; END IF;
 IF r.answer IS NOT NULL THEN
   IF r.answer=p_choice AND r.answered_by=p_principal THEN RETURN m.revision; END IF;
   RAISE EXCEPTION 'This request already has an answer' USING ERRCODE='22023';
 END IF;
 UPDATE work_receipts SET answer=p_choice,answered_by=p_principal,answered_at=clock_timestamp() WHERE id=p_receipt;
 rev:=m.revision;
 IF ship AND p_choice='A' THEN
   -- Merged and deployed, as the owner says: the verified tickets in Review become Done.
   IF r.lane IS NOT NULL THEN
     SELECT * INTO lane FROM work_lanes WHERE id=r.lane FOR UPDATE;
     tickets:=ARRAY(SELECT x FROM unnest(lane.tickets) x ORDER BY x);
   ELSE tickets:=ARRAY[r.ticket]; END IF;
   FOREACH t IN ARRAY tickets LOOP
     -- Verified since its newest closing report: a ticket reworked after its verification waits for the next one.
     CONTINUE WHEN NOT EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=t AND w.state='review') OR work_stops_at_review(t)
       OR NOT EXISTS(SELECT 1 FROM work_receipts v WHERE v.ticket=t AND v.outcome_kind='verified' AND v.lane IS NOT DISTINCT FROM r.lane
         AND NOT EXISTS(SELECT 1 FROM work_receipts later WHERE later.ticket=t AND later.kind='closing' AND later.sequence>v.sequence));
     PERFORM work_move(p_principal,t,'done','owner',p_receipt,'Merged and deployed, as the owner confirmed.','app','agent-team');
   END LOOP;
   IF r.lane IS NOT NULL THEN
     UPDATE work_lanes SET state='merged',closed_at=coalesce(closed_at,clock_timestamp()) WHERE id=r.lane;
   END IF;
   SELECT revision INTO rev FROM memories WHERE id=r.ticket;
 END IF;
 -- The approval's lead hears the answer (else the open lead whose outcome it answers).
 SELECT a.lead,l.connection_id,l.thread INTO v_lead,v_conn,v_thread FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead
 WHERE a.ticket=r.ticket AND a.withdrawn_at IS NULL AND l.state<>'closed';
 IF v_lead IS NULL AND r.lead_thread IS NOT NULL THEN
   SELECT l.id,l.connection_id,l.thread INTO v_lead,v_conn,v_thread FROM dispatch_leads l
   WHERE l.connection_id=r.lead_connection AND l.thread=r.lead_thread AND l.state<>'closed' ORDER BY l.created_at DESC LIMIT 1;
 END IF;
 IF v_lead IS NOT NULL THEN
   PERFORM dispatch_notice(v_conn,'owner_answer',r.ticket,'lead',v_lead,rev,label,'owner-answer:'||p_receipt,NULL,
     (SELECT latest_run_id FROM agent_threads WHERE connection_id=v_conn AND thread_id=v_thread),
     CASE WHEN ship THEN (SELECT o.outcome FROM work_current_outcomes o WHERE o.item=r.ticket) ELSE p_receipt END);
 END IF;
 RETURN rev;
END $function$;

CREATE OR REPLACE FUNCTION work_report(p_principal uuid, p_report uuid, p_items jsonb, p_kind text, p_body jsonb, p_branch text, p_channel text, p_client text)
 RETURNS jsonb
 LANGUAGE plpgsql
 SECURITY DEFINER
AS $function$
#variable_conflict use_variable
DECLARE scoped boolean; channel text; tickets uuid[]; item uuid; it jsonb; m memories; w memory_work; c memory_work_claims;
 lane work_lanes; lane_id uuid; lanes uuid[]:='{}'; detail jsonb; merged jsonb; outcome text; remaining text; links jsonb:='[]';
 decisions jsonb:='[]'; ruled jsonb:='[]'; x jsonb; f text; v text; receipt uuid; receipts jsonb:='{}'; moves jsonb:='{}';
 o work_current_outcomes; own dispatch_owners; episode uuid; check_name text; rev integer; entered timestamptz; closing timestamptz;
 ship boolean; stops boolean; need_ship uuid[]:='{}'; checks uuid[]:='{}'; waiting text; branch text:=nullif(btrim(coalesce(p_branch,'')),'');
 supersedes jsonb; v_lead uuid; v_conn uuid; on_lane boolean; ended boolean; n integer; v_key uuid; sc work_receipts; i integer; t uuid; project uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Reporting work is not available to this login' USING ERRCODE='42501'; END IF;
 scoped:=lock_memory_scopes();
 channel:=memory_channel(p_principal,p_channel,p_client);
 IF p_report IS NULL THEN RAISE EXCEPTION 'report_id is required: make one per report and repeat it on a retry' USING ERRCODE='22023'; END IF;
 IF p_kind IS NULL OR p_kind NOT IN ('receipt','check','closing') THEN
   RAISE EXCEPTION 'kind is receipt, check or closing' USING ERRCODE='22023'; END IF;
 IF jsonb_typeof(p_items) IS DISTINCT FROM 'array' OR jsonb_array_length(p_items) NOT BETWEEN 1 AND 20 OR EXISTS(
   SELECT 1 FROM jsonb_array_elements(p_items) e WHERE jsonb_typeof(e)<>'object' OR jsonb_typeof(e->'ticket') IS DISTINCT FROM 'string'
     OR e->>'ticket' !~* '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$' OR jsonb_typeof(e->'claim') IS DISTINCT FROM 'string'
     OR e->>'claim' !~* '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$' OR jsonb_typeof(e->'revision') IS DISTINCT FROM 'number'
     OR e->>'revision' !~ '^[1-9][0-9]{0,8}$') THEN
   RAISE EXCEPTION 'A report names 1 to 20 tickets, each with the claim_id that holds it and the revision read' USING ERRCODE='22023'; END IF;
 tickets:=ARRAY(SELECT DISTINCT (e->>'ticket')::uuid FROM jsonb_array_elements(p_items) e ORDER BY 1);
 IF cardinality(tickets)<>jsonb_array_length(p_items) THEN RAISE EXCEPTION 'A ticket appears twice in this report' USING ERRCODE='22023'; END IF;

 -- The body, all of it checked before anything is read.
 IF jsonb_typeof(p_body) IS DISTINCT FROM 'object' OR length(p_body::text)>8000 THEN
   RAISE EXCEPTION 'A report is an object of at most 8,000 characters' USING ERRCODE='22023'; END IF;
 IF p_body ? 'options' OR EXISTS(SELECT 1 FROM jsonb_each(p_body) e WHERE jsonb_typeof(e.value)='object' AND e.value ? 'options') THEN
   RAISE EXCEPTION 'A question goes in your thread (Needs you shows it). A check takes no options' USING ERRCODE='22023'; END IF;
 IF EXISTS(SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k NOT IN
   ('outcome','links','decisions','ruled_out','remaining','verified','next','check','merged','supersedes')) THEN
   RAISE EXCEPTION 'A report takes outcome, links, decisions, ruled_out, remaining, verified, next, check, merged and supersedes' USING ERRCODE='22023'; END IF;
 outcome:=work_line(p_body->'outcome','outcome',600,true);
 remaining:=work_line(p_body->'remaining','remaining',600,false);
 IF p_body ? 'links' THEN
   IF jsonb_typeof(p_body->'links')<>'array' OR jsonb_array_length(p_body->'links')>10 THEN
     RAISE EXCEPTION 'links is at most 10 of {kind, ref}' USING ERRCODE='22023'; END IF;
   FOR x IN SELECT e FROM jsonb_array_elements(p_body->'links') e LOOP
     IF jsonb_typeof(x)<>'object' OR x->>'kind' IS NULL OR x->>'kind' NOT IN ('commit','pull_request','url')
       OR EXISTS(SELECT 1 FROM jsonb_object_keys(x) k WHERE k NOT IN ('kind','ref')) THEN
       RAISE EXCEPTION 'A link is {kind: commit, pull_request or url, ref}' USING ERRCODE='22023'; END IF;
     links:=links||jsonb_build_array(jsonb_build_object('kind',x->>'kind','ref',work_line(x->'ref','A link''s ref',300,true)));
   END LOOP;
 END IF;
 FOREACH f IN ARRAY ARRAY['decisions','ruled_out'] LOOP
   IF p_body ? f THEN
     IF jsonb_typeof(p_body->f)<>'array' OR jsonb_array_length(p_body->f)>10 THEN
       RAISE EXCEPTION '% is at most 10 lines',f USING ERRCODE='22023'; END IF;
     FOR x IN SELECT e FROM jsonb_array_elements(p_body->f) e LOOP
       v:=work_line(x,f,300,true);
       IF f='decisions' THEN decisions:=decisions||to_jsonb(v); ELSE ruled:=ruled||to_jsonb(v); END IF;
     END LOOP;
   END IF;
 END LOOP;
 IF p_kind<>'receipt' AND (p_body ? 'verified' OR p_body ? 'next' OR p_body ? 'merged') THEN
   RAISE EXCEPTION 'verified, next and merged go with kind receipt' USING ERRCODE='22023'; END IF;
 IF (p_kind='check')<>(p_body ? 'check') THEN
   RAISE EXCEPTION 'A check report carries check, and only a check report does' USING ERRCODE='22023'; END IF;
 IF p_body ? 'next' AND (p_body ? 'verified' OR p_body ? 'merged') THEN
   RAISE EXCEPTION 'At most one of verified, next and merged; merged may go with verified' USING ERRCODE='22023'; END IF;
 IF p_body ? 'verified' THEN
   x:=p_body->'verified';
   IF jsonb_typeof(x)<>'object' OR EXISTS(SELECT 1 FROM jsonb_object_keys(x) k WHERE k NOT IN ('criterion','evidence','checks')) THEN
     RAISE EXCEPTION 'verified is {criterion, evidence, checks}' USING ERRCODE='22023'; END IF;
   detail:=jsonb_build_object('kind','verified','criterion',work_line(x->'criterion','verified.criterion',800,true),
     'evidence',work_line(x->'evidence','verified.evidence',800,true));
   IF x ? 'checks' THEN
     IF jsonb_typeof(x->'checks')<>'object' OR (SELECT count(*) FROM jsonb_object_keys(x->'checks'))>20
       OR EXISTS(SELECT 1 FROM jsonb_object_keys(x->'checks') k WHERE length(btrim(k)) NOT BETWEEN 1 AND 160 OR k ~ '[[:cntrl:]]') THEN
       RAISE EXCEPTION 'Give a named destination and a single line of evidence for each check' USING ERRCODE='22023'; END IF;
     detail:=detail||jsonb_build_object('checks',(SELECT coalesce(jsonb_object_agg(e.key,work_line(e.value,'verified.checks',800,true)),'{}'::jsonb) FROM jsonb_each(x->'checks') e));
   END IF;
 ELSIF p_body ? 'next' THEN
   x:=p_body->'next';
   IF jsonb_typeof(x)<>'object' OR EXISTS(SELECT 1 FROM jsonb_object_keys(x) k WHERE k NOT IN ('owner','action','trigger','check_at')) THEN
     RAISE EXCEPTION 'next is {owner, action, trigger, check_at}' USING ERRCODE='22023'; END IF;
   detail:=jsonb_build_object('kind','team','owner',work_line(x->'owner','next.owner',800,true),'action',work_line(x->'action','next.action',800,true),
     'trigger',work_line(x->'trigger','next.trigger',800,true),'checkAt',work_line(x->'check_at','next.check_at',80,true));
   IF detail->>'checkAt' !~ '(Z|[+-][0-9]{2}:[0-9]{2})$' THEN
     RAISE EXCEPTION 'Give a future check time with an offset for this trigger' USING ERRCODE='22023'; END IF;
   BEGIN
     IF (detail->>'checkAt')::timestamptz<=now() THEN
       RAISE EXCEPTION 'Give a future check time with an offset for this trigger' USING ERRCODE='22023'; END IF;
   EXCEPTION WHEN datetime_field_overflow OR invalid_datetime_format THEN
     RAISE EXCEPTION 'Give a future check time with an offset for this trigger' USING ERRCODE='22023';
   END;
 ELSIF p_body ? 'check' THEN
   x:=p_body->'check';
   IF jsonb_typeof(x)<>'object' OR EXISTS(SELECT 1 FROM jsonb_object_keys(x) k WHERE k NOT IN ('owner','action','reason','resumes','commitment')) THEN
     RAISE EXCEPTION 'check is {owner, action, reason, resumes}' USING ERRCODE='22023'; END IF;
   detail:=jsonb_build_object('kind','person','owner',work_line(x->'owner','check.owner',800,true),'action',work_line(x->'action','check.action',800,true),
     'reason',work_line(x->'reason','check.reason',800,true),'resumes',work_line(x->'resumes','check.resumes',800,true));
   IF detail->>'owner'<>'household' AND NOT EXISTS(SELECT 1 FROM subjects WHERE id=detail->>'owner' AND kind='person' AND status='current') THEN
     RAISE EXCEPTION 'Name the person who can run the check: a person''s id, or household' USING ERRCODE='22023'; END IF;
   IF x ? 'commitment' THEN
     IF jsonb_typeof(x->'commitment')<>'string' OR x->>'commitment' !~* '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$' THEN
       RAISE EXCEPTION 'Name an existing open commitment of the same scope and owner' USING ERRCODE='22023'; END IF;
     detail:=detail||jsonb_build_object('commitment',lower(x->>'commitment'));
   END IF;
 END IF;
 IF p_body ? 'supersedes' THEN
   supersedes:=p_body->'supersedes';
   IF detail IS NULL OR jsonb_typeof(supersedes)<>'array' OR jsonb_array_length(supersedes)>10 OR EXISTS(
     SELECT 1 FROM jsonb_array_elements(supersedes) e WHERE jsonb_typeof(e)<>'string' OR e#>>'{}' !~ '^([0-9a-f]{8}|[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})$') THEN
     RAISE EXCEPTION 'supersedes goes with verified, next or check: at most 10 check ids or decision keys' USING ERRCODE='22023'; END IF;
   detail:=detail||jsonb_build_object('supersedes',supersedes);
 END IF;
 IF p_body ? 'merged' THEN
   x:=p_body->'merged';
   IF jsonb_typeof(x)<>'object' OR EXISTS(SELECT 1 FROM jsonb_object_keys(x) k WHERE k NOT IN ('into','commit'))
     OR jsonb_typeof(x->'into') IS DISTINCT FROM 'string' OR char_length(x->>'into') NOT BETWEEN 1 AND 200 OR x->>'into' ~ '[[:cntrl:][:space:]]'
     OR jsonb_typeof(x->'commit') IS DISTINCT FROM 'string' OR x->>'commit' !~ '^[0-9a-f]{7,64}$' THEN
     RAISE EXCEPTION 'merged is {into: the branch merged into, commit: its commit id in hex}' USING ERRCODE='22023'; END IF;
   merged:=jsonb_build_object('into',x->>'into','commit',x->>'commit');
 END IF;

 -- The same report again answers what it wrote; another report under the same id is refused.
 PERFORM pg_advisory_xact_lock(hashtextextended('work-report:'||p_report::text,0));
 IF EXISTS(SELECT 1 FROM work_receipts WHERE report=p_report) THEN
   IF ARRAY(SELECT r.ticket FROM work_receipts r WHERE r.report=p_report ORDER BY 1)=tickets AND NOT EXISTS(
     SELECT 1 FROM work_receipts r WHERE r.report=p_report AND (r.source<>'agent' OR r.principal_id<>p_principal
       OR (r.kind,r.outcome,r.links,r.decisions,r.ruled_out,r.remaining,r.detail,r.merged)
         IS DISTINCT FROM (p_kind,outcome,links,decisions,ruled,remaining,detail,merged))) THEN
     RETURN work_report_answer(p_report,NULL,NULL,NULL,true);
   END IF;
   RAISE EXCEPTION 'This report_id names a different report' USING ERRCODE='22023';
 END IF;

 -- Each ticket, in id order: the caller may change it, it is open, and the caller's claim holds it.
 FOREACH item IN ARRAY tickets LOOP
   it:=(SELECT e FROM jsonb_array_elements(p_items) e WHERE (e->>'ticket')::uuid=item);
   m:=memory_for_change(p_principal,item,(it->>'revision')::int,scoped);
   SELECT * INTO w FROM memory_work WHERE memory_id=item FOR UPDATE;
   IF NOT FOUND THEN RAISE EXCEPTION 'This memory is no work item: only work is reported on' USING ERRCODE='22023'; END IF;
   IF m.hold IS NOT NULL THEN
     RAISE EXCEPTION 'A work item held for review is reported on only once a person releases it' USING ERRCODE='22023',HINT='held'; END IF;
   IF m.status='deprecated' THEN
     RAISE EXCEPTION 'A memory marked wrong (deprecated) is on no work list' USING ERRCODE='22023',HINT='retracted'; END IF;
   IF m.valid_until<=now() THEN RAISE EXCEPTION 'This memory stopped being true: it is history, not work to report on' USING ERRCODE='22023'; END IF;
   IF w.state IN ('done','cancelled') THEN
     RAISE EXCEPTION 'This work item is % already: nothing is reported on finished work',w.state USING ERRCODE='22023'; END IF;
   c:=memory_work_claim(item);
   IF c.claim_id IS NULL OR c.claim_id<>(it->>'claim')::uuid THEN
     RAISE EXCEPTION 'Only the live claim holder reports. Claim it again, keep the new id' USING ERRCODE='22023',HINT='claimed'; END IF;
   -- Rework in Review is work: its closing report under a dispatched label is held to the ticket's require pin, as a
   -- claim on a ticket not in Review is (dispatch_claim_guard).
   IF p_kind='closing' AND w.state='review' AND dispatch_label_pin(item,c.label) IS NOT NULL THEN
     RAISE EXCEPTION 'Rework in Review: %',dispatch_label_pin(item,c.label) USING ERRCODE='22023',HINT='pinned'; END IF;
   lanes:=lanes||(work_lane_of(item)).id;
 END LOOP;
 IF (SELECT count(DISTINCT u) FROM unnest(lanes) u)>1 OR (SELECT count(DISTINCT u) FROM unnest(lanes) u)=1 AND array_position(lanes,NULL) IS NOT NULL THEN
   RAISE EXCEPTION 'Every ticket in one report works in the same lane, or none does' USING ERRCODE='22023'; END IF;
 lane_id:=lanes[1];
 IF branch IS NOT NULL THEN
   IF lane_id IS NULL THEN
     lanes:='{}';
     FOREACH item IN ARRAY tickets LOOP lanes:=lanes||work_lane_join(p_principal,item,branch,NULL); END LOOP;
     IF (SELECT count(DISTINCT u) FROM unnest(lanes) u)>1 THEN
       RAISE EXCEPTION 'Every ticket in one report works in the same lane: these are in different projects' USING ERRCODE='22023'; END IF;
     lane_id:=lanes[1];
   ELSIF (SELECT l.branch FROM work_lanes l WHERE l.id=lane_id)<>branch THEN
     RAISE EXCEPTION 'This ticket works in lane on branch %: report on that branch',(SELECT l.branch FROM work_lanes l WHERE l.id=lane_id)
       USING ERRCODE='22023';
   END IF;
 END IF;
 IF merged IS NOT NULL AND lane_id IS NULL THEN
   RAISE EXCEPTION 'merged reports a lane''s branch: name the branch the work is on' USING ERRCODE='22023'; END IF;

 -- What each kind needs of each ticket.
 FOREACH item IN ARRAY tickets LOOP
   SELECT * INTO m FROM memories WHERE id=item;
   SELECT * INTO w FROM memory_work WHERE memory_id=item;
   c:=memory_work_claim(item);
   IF detail IS NOT NULL THEN
     SELECT q.id INTO v_key FROM work_open_checks(item) q WHERE NOT coalesce(detail->'supersedes' ? q.id::text,false) ORDER BY q.sequence LIMIT 1;
     IF v_key IS NOT NULL THEN
       RAISE EXCEPTION 'A check a person must run is outstanding on this ticket (check %). Wait for its answer, or name it in supersedes if it is obsolete',v_key
         USING ERRCODE='22023'; END IF;
   END IF;
   IF detail->>'kind'='verified' THEN
     IF w.state<>'review' THEN
       RAISE EXCEPTION 'A verification is made on a ticket in Review, after its closing report' USING ERRCODE='22023'; END IF;
     -- A separate act: under a claim taken after the ticket last entered Review and after its newest closing report.
     SELECT max(s.recorded_at) INTO entered FROM memory_work_states s WHERE s.memory_id=item AND s.state='review'
       AND (SELECT p.state FROM memory_work_states p WHERE p.memory_id=item AND p.revision<s.revision ORDER BY p.revision DESC LIMIT 1)
         IS DISTINCT FROM 'review';
     SELECT max(r.written_at) INTO closing FROM work_receipts r WHERE r.ticket=item AND r.kind='closing';
     IF c.claimed_at<=greatest(entered,closing) THEN
       RAISE EXCEPTION 'Verify under a claim taken after the work entered Review: release this claim, claim the ticket again and keep the new id'
         USING ERRCODE='22023',HINT='claimed'; END IF;
     IF position(detail->>'criterion' in m.content)=0 OR EXISTS(SELECT 1 FROM memory_work_waiting(item)) THEN
       RAISE EXCEPTION 'Verify a criterion quoted from this ticket and resolve its outstanding dependencies and owner action' USING ERRCODE='22023'; END IF;
     FOR check_name IN SELECT DISTINCT btrim(v2) FROM regexp_matches(m.content,'(?:^|\n)(?:\[Update [^]]+\]: )?Completion checks v1: *([^\r\n]+)','g') line
      CROSS JOIN LATERAL unnest(string_to_array(line[1],',')) v2 LOOP
       IF check_name<>'' AND jsonb_typeof(detail->'checks'->check_name) IS DISTINCT FROM 'string' THEN
         RAISE EXCEPTION 'Record destination evidence for the required check %',check_name USING ERRCODE='22023'; END IF;
     END LOOP;
   END IF;
   IF detail ? 'commitment' AND NOT EXISTS(SELECT 1 FROM memories loop WHERE loop.id::text=detail->>'commitment'
     AND loop.subject_id=m.subject_id AND loop.scope=m.scope AND memory_open_loop(loop.id)='out'
     AND (loop.author_id IS NULL OR loop.author_id=detail->>'owner')) THEN
     RAISE EXCEPTION 'Name an existing open commitment of the same scope and owner' USING ERRCODE='22023'; END IF;
 END LOOP;

 -- The receipts, one a ticket, and what each moves.
 FOREACH item IN ARRAY tickets LOOP
   SELECT * INTO m FROM memories WHERE id=item;
   SELECT * INTO w FROM memory_work WHERE memory_id=item;
   c:=memory_work_claim(item);
   SELECT * INTO own FROM dispatch_owners ow WHERE ow.item=m.id;
   SELECT * INTO o FROM work_current_outcomes co WHERE co.item=m.id;
   episode:=CASE WHEN detail->>'kind'='team' AND o.detail->>'kind'='team' AND o.detail-'checkAt'-'supersedes'=detail-'checkAt'-'supersedes'
     THEN o.episode ELSE gen_random_uuid() END;
   INSERT INTO work_receipts(report,ticket,lane,kind,outcome,links,decisions,ruled_out,remaining,detail,merged,for_person,revision,grant_id,
     lead_connection,lead_thread,claim_label,claimed_at,principal_id,channel,client,source,episode)
   VALUES(p_report,item,lane_id,p_kind,outcome,links,decisions,ruled,remaining,detail,merged,
     CASE WHEN p_kind='check' THEN detail->>'owner' END,m.revision,work_current_grant(item),own.connection_id,own.thread,
     c.label,c.claimed_at,p_principal,channel,p_client,'agent',episode)
   RETURNING id INTO receipt;
   receipts:=receipts||jsonb_build_object(item::text,receipt);
   ended:=false;
   IF p_kind='closing' THEN
     waiting:='lead';
     IF w.state='active' THEN
       rev:=work_move(p_principal,item,'review','closing',receipt,NULL,channel,p_client);
       moves:=moves||jsonb_build_object(item::text,jsonb_build_object('moved',jsonb_build_object('from','active','to','review')));
     ELSE rev:=m.revision; END IF;
     ended:=work_end_claim(p_principal,item,'closing',channel,p_client);
     -- The approval's lead hears of it.
     v_lead:=NULL; v_conn:=NULL;
     SELECT ap.lead,l.connection_id INTO v_lead,v_conn FROM work_approvals ap JOIN dispatch_leads l ON l.id=ap.lead
     WHERE ap.ticket=item AND ap.withdrawn_at IS NULL AND l.state<>'closed';
     IF v_lead IS NOT NULL THEN
       PERFORM dispatch_notice(v_conn,'review',item,'lead',v_lead,rev,left(outcome,300),'report:'||receipt,NULL,NULL,o.outcome);
     END IF;
   ELSIF detail->>'kind'='verified' THEN
     ship:=coalesce(dispatch_rule(m.project_id,'ship')='true'::jsonb,false);
     stops:=work_stops_at_review(item);
     IF ship AND NOT stops AND merged IS NULL THEN
       PERFORM work_move(p_principal,item,'done','verified',receipt,outcome,channel,p_client);
       moves:=moves||jsonb_build_object(item::text,jsonb_build_object('moved',jsonb_build_object('from','review','to','done')));
       ended:=true;
     ELSE
       ended:=work_end_claim(p_principal,item,'verified',channel,p_client);
       IF NOT ship AND NOT stops AND NOT coalesce(lane_id=ANY(need_ship) OR item=ANY(need_ship),false) THEN
         need_ship:=need_ship||coalesce(lane_id,item);
       END IF;
       IF NOT ship AND NOT stops THEN waiting:='owner'; END IF;
     END IF;
   END IF;
   IF ended THEN
     moves:=jsonb_set(moves,ARRAY[item::text],coalesce(moves->(item::text),'{}'::jsonb)||'{"claimEnded":true}'::jsonb);
   END IF;
 END LOOP;

 -- One ship check a lane (or a ticket worked without one) while it waits for the owner. The lane is locked first, so a
 -- check the owner is answering at this moment is either seen answered (a new one is raised) or its answer sees this
 -- verification.
 IF cardinality(need_ship)>0 AND lane_id IS NOT NULL THEN PERFORM 1 FROM work_lanes WHERE id=lane_id FOR UPDATE; END IF;
 FOREACH v_key IN ARRAY need_ship LOOP
   on_lane:=lane_id IS NOT NULL AND v_key=lane_id;
   t:=CASE WHEN on_lane THEN tickets[1] ELSE v_key END;
   sc:=work_open_ship_check(CASE WHEN on_lane THEN lane_id END,t);
   IF sc.id IS NULL THEN
     SELECT count(*) INTO n FROM work_receipts r WHERE r.kind='check' AND r.source='engine' AND r.lead_thread IS NULL
       AND (on_lane AND r.lane=lane_id OR NOT on_lane AND r.ticket=v_key AND r.lane IS NULL);
     SELECT * INTO m FROM memories WHERE id=t;
     INSERT INTO work_receipts(report,ticket,lane,kind,outcome,detail,for_person,revision,grant_id,principal_id,channel,client,source)
     VALUES(work_ship_report(v_key,n),t,CASE WHEN on_lane THEN lane_id END,'check',
       left(CASE WHEN on_lane THEN 'Merge and deploy branch '||(SELECT l.branch FROM work_lanes l WHERE l.id=lane_id)||', then mark this completed.'
         ELSE 'Merge and deploy this verified work, then mark this completed.' END,600),
       jsonb_build_object('kind','person','owner','household',
         'action',CASE WHEN on_lane THEN 'Merge and deploy branch '||(SELECT l.branch FROM work_lanes l WHERE l.id=lane_id)||', then mark this completed.'
           ELSE 'Merge and deploy this verified work, then mark this completed.' END,
         'reason','This project''s lead may not merge and deploy without asking.',
         'resumes',CASE WHEN on_lane THEN 'The tickets verified in this lane become Done.' ELSE 'This ticket becomes Done.' END),
       'household',m.revision,work_current_grant(t),p_principal,channel,p_client,'engine')
     RETURNING id INTO receipt;
     checks:=checks||receipt;
   ELSE checks:=checks||sc.id; END IF;
 END LOOP;

 -- A merge: where the project may ship, the lane is merged and its tickets in Review that were verified since their
 -- newest closing report become Done (one verified in this same report among them). A merge is reported, not observed,
 -- so a ticket with only a closing report waits for its verification. Where the project may not ship, the merge is
 -- recorded on the lane and waits for the owner's ship check.
 IF merged IS NOT NULL THEN
   SELECT * INTO lane FROM work_lanes WHERE id=lane_id FOR UPDATE;
   project:=lane.project_id;
   IF coalesce(dispatch_rule(project,'ship')='true'::jsonb,false) THEN
     FOR t IN SELECT u FROM unnest(lane.tickets) u ORDER BY u LOOP
       SELECT * INTO w FROM memory_work WHERE memory_id=t FOR UPDATE;
       CONTINUE WHEN w.state IS DISTINCT FROM 'review' OR work_stops_at_review(t) OR NOT EXISTS(SELECT 1 FROM work_receipts v
         WHERE v.ticket=t AND v.lane=lane_id AND v.outcome_kind='verified'
           AND NOT EXISTS(SELECT 1 FROM work_receipts later WHERE later.ticket=t AND later.kind='closing' AND later.sequence>v.sequence));
       PERFORM work_move(p_principal,t,'done','merged',(receipts->>(CASE WHEN t=ANY(tickets) THEN t ELSE tickets[1] END)::text)::uuid,outcome,channel,p_client);
       moves:=jsonb_set(moves,ARRAY[t::text],coalesce(moves->(t::text),'{}'::jsonb)
         ||jsonb_build_object('moved',jsonb_build_object('from','review','to','done'))
         ||CASE WHEN t=ANY(tickets) THEN '{"claimEnded":true}'::jsonb ELSE '{}'::jsonb END);
     END LOOP;
     UPDATE work_lanes SET state='merged',closed_at=coalesce(closed_at,clock_timestamp()),merged_into=merged->>'into',merged_commit=merged->>'commit'
     WHERE id=lane_id;
     UPDATE work_receipts SET answer='A',answered_by=p_principal,answered_at=clock_timestamp()
     WHERE kind='check' AND source='engine' AND lead_thread IS NULL AND answer IS NULL AND work_receipts.lane=lane_id;
     IF waiting='owner' THEN waiting:=NULL; END IF;
     checks:='{}';
   ELSE
     UPDATE work_lanes SET merged_into=merged->>'into',merged_commit=merged->>'commit' WHERE id=lane_id;
   END IF;
 END IF;
 RETURN work_report_answer(p_report,moves,waiting,checks,false);
END $function$;

-- Good to go on the Projects board, under its new log name; an Undo of an entry written under the old one still works,
-- and a new entry under the old one is refused with the step that fixes it.
CREATE OR REPLACE FUNCTION work_board_choice() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE k dispatch_settings; who uuid; v_slug text; tokens text[]; token text; item uuid; key text; m memories; w memory_work;
 scoped boolean; undoing boolean:=TG_OP='UPDATE'; granted integer:=0; a work_approvals; changes jsonb; final_revision integer;
 v_subject text; person text; writer_person text; original jsonb; old_log boolean:=NEW.target->>'log'='t3-work-pickup';
BEGIN
 SELECT * INTO k FROM dispatch_settings s WHERE s.board=NEW.dashboard_id AND (NEW.name=ANY(s.grant_writes)
   OR old_log AND replace(NEW.name,'Pickup','Dispatch')=ANY(s.grant_writes)) ORDER BY s.connection_id LIMIT 1;
 IF k.connection_id IS NULL THEN RETURN NEW; END IF;
 IF undoing AND (OLD.undone_at IS NOT NULL OR NEW.undone_at IS NULL) THEN RETURN NEW; END IF;
 IF old_log AND NOT undoing THEN
   RAISE EXCEPTION 'This page writes Good to go under its old name: install its new version (Rhythm renamed pickup to dispatch)'
     USING ERRCODE='22023'; END IF;
 who:=CASE WHEN undoing THEN NEW.undone_by ELSE NEW.written_by END;
 IF NOT principal_has_role(who,ARRAY['app']) THEN RAISE EXCEPTION 'The Projects editor is required' USING ERRCODE='42501'; END IF;
 IF (NEW.after->>'note') IS NULL OR NEW.after->>'note' !~
     ('^'||CASE WHEN old_log THEN 'pickup' ELSE 'dispatch' END||'/1 [a-z0-9][a-z0-9-]{0,63}( [+-][0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}){1,20}$') THEN
   RAISE EXCEPTION 'Invalid Good to go selection' USING ERRCODE='22023'; END IF;
 IF NEW.entry IS NULL THEN RAISE EXCEPTION 'A Good to go is a log entry of its own' USING ERRCODE='22023'; END IF;
 v_slug:=split_part(NEW.after->>'note',' ',2);
 v_subject:=NEW.target->>'subject';
 tokens:=(string_to_array(NEW.after->>'note',' '))[3:];
 IF (SELECT count(DISTINCT substr(x,2)) FROM unnest(tokens) x)<>cardinality(tokens) THEN
   RAISE EXCEPTION 'The same task was selected twice' USING ERRCODE='22023'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||k.connection_id::text,0));
 scoped:=lock_memory_scopes();
 IF NOT undoing THEN
   IF (NEW.after->>'date') IS NULL OR NEW.after->>'date' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' OR (NEW.after->>'date')::date IS DISTINCT FROM install_today() THEN
     RAISE EXCEPTION 'Good to go uses today''s date on the Projects board' USING ERRCODE='22023'; END IF;
   -- The selection as a set: every unfinished prerequisite approved before or in this same write. Only a blocker in this
   -- project is approvable here; one in another project must be approved already. A withdrawal in this write wins.
   IF EXISTS(SELECT 1 FROM unnest(tokens) t WHERE left(t,1)='+') THEN
     PERFORM pg_advisory_xact_lock(hashtextextended('memory-depends:'||coalesce(v_subject,''),0));
     IF EXISTS (
       WITH RECURSIVE required(root,id) AS (
         SELECT substr(t,2)::uuid,dep.id FROM unnest(tokens) t
           CROSS JOIN LATERAL memory_work_waiting(substr(t,2)::uuid) dep WHERE left(t,1)='+'
         UNION
         SELECT r.root,dep.id FROM required r CROSS JOIN LATERAL memory_work_waiting(r.id) dep
       )
       SELECT 1 FROM required r JOIN memories b ON b.id=r.id
       LEFT JOIN memory_projects p ON p.id=b.project_id
       WHERE r.id=r.root OR b.hold IS NOT NULL OR p.slug IS NULL
         OR (p.slug=v_slug AND p.subject_id=v_subject AND ('-'||r.id)=ANY(tokens))
         OR (NOT (p.slug=v_slug AND p.subject_id=v_subject AND ('+'||r.id)=ANY(tokens)) AND work_current_grant(r.id) IS NULL)
     ) THEN RAISE EXCEPTION 'Approve every unfinished prerequisite first or together with its dependent work item' USING ERRCODE='22023'; END IF;
   END IF;
   NEW.before:='{}';
   NEW.written_at:=clock_timestamp();
   UPDATE resources SET indexed_at=NEW.written_at WHERE id=NEW.entry;
 ELSIF NOT EXISTS(SELECT 1 FROM work_approvals x WHERE x.board_write=NEW.id OR x.withdrawn_write=NEW.id AND x.withdrawn_how='board') THEN
   RAISE EXCEPTION 'This choice predates the work layer: give Good to go again' USING ERRCODE='22023';
 END IF;
 SELECT p.person_id INTO writer_person FROM principals p WHERE p.id=who;
 FOR token IN SELECT x FROM unnest(tokens) x ORDER BY substr(x,2) LOOP
   key:=substr(token,2); item:=key::uuid; changes:=NULL;
   m:=memory_for_change(who,item,NULL,scoped);
   SELECT * INTO w FROM memory_work WHERE memory_id=item FOR UPDATE;
   IF w.memory_id IS NULL OR m.subject_id IS DISTINCT FROM v_subject OR NOT EXISTS(SELECT 1 FROM memory_projects p
     WHERE p.id=m.project_id AND p.subject_id=v_subject AND p.slug=v_slug) THEN
     RAISE EXCEPTION 'This task is outside this Projects board' USING ERRCODE='22023'; END IF;
   final_revision:=m.revision;
   IF undoing THEN
     IF left(token,1)='+' THEN
       SELECT * INTO a FROM work_approvals x WHERE x.ticket=item AND x.board_write=NEW.id;
       -- A newer choice withdrew it: this Undo is stale.
       IF a.withdrawn_how='board' THEN RAISE EXCEPTION 'A newer Good to go choice exists for this task' USING ERRCODE='22023'; END IF;
       IF a.id IS NOT NULL AND a.withdrawn_at IS NULL THEN
         IF EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=item AND x.given_at>a.given_at)
           OR EXISTS(SELECT 1 FROM dashboard_writes d WHERE d.dashboard_id=NEW.dashboard_id AND d.undone_at IS NULL
             AND (d.name=ANY(k.grant_writes) OR d.target->>'log'='t3-work-pickup')
             AND d.written_at>NEW.written_at AND d.id<>NEW.id AND ('-'||key)=ANY(string_to_array(d.after->>'note',' '))) THEN
           RAISE EXCEPTION 'A newer Good to go choice exists for this task' USING ERRCODE='22023'; END IF;
         UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=who,withdrawn_how='undo',withdrawn_write=NEW.id WHERE id=a.id;
         IF a.restore IS NOT NULL AND m.revision=(a.restore->>'revision')::int AND (memory_work_claim(item)).claim_id IS NULL THEN
           changes:=jsonb_build_object('state',a.restore->>'state','assignee',a.restore->>'assignee');
         END IF;
       END IF;
     ELSE
       SELECT * INTO a FROM work_approvals x WHERE x.ticket=item AND x.withdrawn_write=NEW.id AND x.withdrawn_how='board';
       IF a.id IS NOT NULL THEN
         IF EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=item AND (x.given_at>a.given_at OR x.withdrawn_at IS NULL)) THEN
           RAISE EXCEPTION 'A newer Good to go choice exists for this task' USING ERRCODE='22023'; END IF;
         -- The same grant comes back, so nothing can be dispatched twice under it.
         UPDATE work_approvals SET withdrawn_at=NULL,withdrawn_by=NULL,withdrawn_how=NULL,withdrawn_write=NULL WHERE id=a.id;
         original:=OLD.before->key;
         IF original->>'changed'='true' AND m.revision=(original->>'revision')::int AND (memory_work_claim(item)).claim_id IS NULL THEN
           changes:=original->'restore';
         END IF;
       END IF;
     END IF;
   ELSIF left(token,1)='+' THEN
     person:=w.assignee_person;
     IF w.state NOT IN ('backlog','ready') OR w.assignee_label IS NOT NULL OR
         -- A person's ticket is handed off by that person, or through an app login the household shares (one with no
         -- person of its own), which acts for every current person of it.
         (person IS NOT NULL AND person IS DISTINCT FROM writer_person AND NOT (writer_person IS NULL AND
           EXISTS(SELECT 1 FROM subjects s WHERE s.id=person AND s.kind='person' AND s.status='current'))) OR
         (memory_work_claim(item)).claim_id IS NOT NULL OR m.hold IS NOT NULL OR
         NOT memory_work_listed(item) OR work_milestone(w.work_type,m.tags,m.content) THEN
       RAISE EXCEPTION 'This task can no longer be handed off. Refresh Projects' USING ERRCODE='22023'; END IF;
     -- An approval given in another project (the ticket moved since) is not in force here: it is withdrawn below and
     -- replaced by this one.
     SELECT * INTO a FROM work_approvals x WHERE x.ticket=item AND x.withdrawn_at IS NULL;
     IF a.id IS NOT NULL AND a.project_id=m.project_id AND w.state='ready' AND w.assignee_person IS NULL THEN
       RAISE EXCEPTION 'Already approved. Refresh Projects' USING ERRCODE='22023'; END IF;
     IF a.id IS NOT NULL THEN
       UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=who,withdrawn_how='board',withdrawn_write=NEW.id WHERE id=a.id;
     END IF;
     IF w.state<>'ready' OR w.assignee_person IS NOT NULL THEN
       PERFORM update_memory_work(who,item,'{"state":"ready","assignee":null}'::jsonb,m.revision,'app','Projects Good to go');
       SELECT revision INTO STRICT final_revision FROM memories WHERE id=item;
     END IF;
     INSERT INTO work_approvals(ticket,project_id,grant_id,source,board_write,item_revision,restore,given_by,given_at)
     VALUES(item,m.project_id,NEW.entry,'board',NEW.id,final_revision,
       CASE WHEN final_revision<>m.revision THEN jsonb_build_object('state',w.state,'assignee',w.assignee_person,'revision',final_revision) END,
       who,NEW.written_at);
     NEW.before:=NEW.before||jsonb_build_object(key,jsonb_build_object('revision',final_revision,'changed',final_revision<>m.revision,
       'restore',jsonb_build_object('state',w.state,'assignee',w.assignee_person)));
     granted:=granted+1;
   ELSE
     SELECT * INTO a FROM work_approvals x WHERE x.ticket=item AND x.withdrawn_at IS NULL AND x.project_id=m.project_id;
     IF a.id IS NULL THEN RAISE EXCEPTION 'Already withdrawn. Refresh Projects' USING ERRCODE='22023'; END IF;
     UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=who,withdrawn_how='board',withdrawn_write=NEW.id WHERE id=a.id;
     IF a.restore IS NOT NULL AND m.revision=(a.restore->>'revision')::int AND (memory_work_claim(item)).claim_id IS NULL THEN
       changes:=jsonb_build_object('state',a.restore->>'state','assignee',a.restore->>'assignee');
       PERFORM update_memory_work(who,item,changes,m.revision,'app','Projects Good to go');
       SELECT revision INTO STRICT final_revision FROM memories WHERE id=item;
       changes:=NULL;
     END IF;
     NEW.before:=NEW.before||jsonb_build_object(key,jsonb_build_object('revision',final_revision,'changed',final_revision<>m.revision,
       'restore',jsonb_build_object('state',w.state,'assignee',coalesce(w.assignee_person,w.assignee_label))));
   END IF;
   IF changes IS NOT NULL THEN
     PERFORM update_memory_work(who,item,changes,m.revision,'app','Projects Good to go');
   END IF;
 END LOOP;
 IF NOT undoing THEN NEW.summary:=format('Good to go: %s approved, %s withdrawn',granted,cardinality(tokens)-granted); END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER work_board_choice BEFORE INSERT OR UPDATE OF undone_at ON dashboard_writes
 FOR EACH ROW WHEN (NEW.kind='log' AND NEW.target->>'log' IN ('t3-work-dispatch','t3-work-pickup')) EXECUTE FUNCTION work_board_choice();

-- ---- what goes ----

DROP FUNCTION pickup_claim_guard();
DROP FUNCTION pickup_execution_guard();
DROP FUNCTION pickup_admit(uuid,integer,text,text);
DROP FUNCTION pickup_request(uuid,integer,text,text,text);
DROP FUNCTION pickup_route_lock(integer);
DROP FUNCTION pickup_switch(uuid,text,text,integer,text);
DROP FUNCTION pickup_fenced(integer,boolean);
DROP FUNCTION pickup_legacy_writers();
DROP FUNCTION pickup_policy_current(text);
DROP FUNCTION pickup_register_owner(uuid,uuid,integer,integer,text,text);
DROP FUNCTION pickup_record_outcome(uuid,uuid,integer,uuid,jsonb,boolean);
DROP FUNCTION pickup_answer_outcome(uuid,uuid,uuid,integer,text);
DROP FUNCTION pickup_renew(uuid,integer,uuid);
DROP FUNCTION pickup_candidates();
DROP FUNCTION pickup_lock_work_items(uuid[]);
DROP FUNCTION pickup_ineligible(uuid);
DROP FUNCTION pickup_milestone(text,text[],text);
DROP FUNCTION pickup_current_grant(uuid);
DROP FUNCTION work_project_rule(uuid,text);
DROP FUNCTION work_issue_standing(integer);
DROP FUNCTION work_set_rules(uuid,text,boolean,text[]);

-- The folded tables are kept as history: they refuse every write but the clearing of a reference whose row is deleted.
CREATE FUNCTION dispatch_history_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='UPDATE' AND frozen_row_cleared(TG_RELID,to_jsonb(OLD),to_jsonb(NEW)) THEN RETURN NEW; END IF;
 RAISE EXCEPTION '% is kept as history since migration 106: dispatch replaced it',TG_TABLE_NAME USING ERRCODE='22023';
END $$;
CREATE TRIGGER dispatch_history_frozen BEFORE INSERT OR UPDATE ON pickup_assignments FOR EACH ROW EXECUTE FUNCTION dispatch_history_frozen();
CREATE TRIGGER dispatch_history_frozen BEFORE INSERT OR UPDATE ON pickup_leads FOR EACH ROW EXECUTE FUNCTION dispatch_history_frozen();
CREATE TRIGGER dispatch_history_frozen BEFORE INSERT OR UPDATE ON pickup_receipts FOR EACH ROW EXECUTE FUNCTION dispatch_history_frozen();
CREATE TRIGGER dispatch_history_frozen BEFORE INSERT OR UPDATE ON pickup_route_requests FOR EACH ROW EXECUTE FUNCTION dispatch_history_frozen();
CREATE TRIGGER dispatch_history_frozen BEFORE INSERT OR UPDATE ON pickup_route_decisions FOR EACH ROW EXECUTE FUNCTION dispatch_history_frozen();
CREATE TRIGGER dispatch_history_frozen BEFORE INSERT OR UPDATE ON pickup_manual_owners FOR EACH ROW EXECUTE FUNCTION dispatch_history_frozen();
CREATE TRIGGER dispatch_history_frozen BEFORE INSERT OR UPDATE ON pickup_followups FOR EACH ROW EXECUTE FUNCTION dispatch_history_frozen();
CREATE TRIGGER dispatch_history_frozen BEFORE INSERT OR UPDATE ON pickup_waits FOR EACH ROW EXECUTE FUNCTION dispatch_history_frozen();
-- Empty (the precondition said so), and the read positions of the reply-line path ticket 2 removed.
DROP TABLE pickup_choice_waits;
DROP TABLE pickup_route_readers;

-- Every constraint and index of a renamed table under its new name.
DO $$ DECLARE r record; BEGIN
 FOR r IN SELECT c.conrelid::regclass AS t,c.conname,x.old,x.new FROM pg_constraint c
   JOIN (VALUES ('dispatch_settings','pickup_control_'),('dispatch_log','pickup_events_'),('agent_turns','agent_runs_')) x(new,old)
     ON c.conrelid=x.new::regclass AND c.conname LIKE x.old||'%' LOOP
   EXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I',r.t,r.conname,r.new||'_'||substr(r.conname,char_length(r.old)+1));
 END LOOP;
 FOR r IN SELECT i.indexrelid::regclass::text AS idx,x.old,x.new FROM pg_index i
   JOIN (VALUES ('dispatch_settings','pickup_control_'),('dispatch_log','pickup_events_'),('agent_turns','agent_runs_')) x(new,old)
     ON i.indrelid=x.new::regclass AND i.indexrelid::regclass::text LIKE x.old||'%' LOOP
   EXECUTE format('ALTER INDEX %I RENAME TO %I',r.idx,r.new||'_'||substr(r.idx,char_length(r.old)+1));
 END LOOP;
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_current_grant(uuid)'::regprocedure,
  'work_milestone(text,text[],text)'::regprocedure,
  'dispatch_connection_of(uuid)'::regprocedure,
  'dispatch_ineligible(uuid)'::regprocedure,
  'dispatch_lock_tickets(uuid[])'::regprocedure,
  'dispatch_rule(uuid,text)'::regprocedure,
  'dispatch_candidates(uuid)'::regprocedure,
  'dispatch_thread(uuid,text)'::regprocedure,
  'dispatch_fenced(uuid,boolean)'::regprocedure,
  'dispatch_notice(uuid,text,uuid,text,uuid,integer,text,text,timestamptz,text,uuid)'::regprocedure,
  'dispatch_set_mode(uuid,uuid,text,text)'::regprocedure,
  'dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text)'::regprocedure,
  'dispatch_hand(uuid,uuid,uuid,text)'::regprocedure,
  'dispatch_unhand(uuid,uuid,text,boolean)'::regprocedure,
  'dispatch_wait(uuid,uuid,text,timestamptz)'::regprocedure,
  'dispatch_approval_withdrawn()'::regprocedure,
  'dispatch_claim_guard()'::regprocedure,
  'dispatch_label_pin(uuid,text)'::regprocedure,
  'dispatch_claim_lane()'::regprocedure,
  'dispatch_renew(uuid,uuid,uuid)'::regprocedure,
  'dispatch_follow(uuid,uuid)'::regprocedure,
  'dispatch_pin_breach(uuid,uuid)'::regprocedure,
  'dispatch_end_ticket(uuid,uuid,text)'::regprocedure,
  'dispatch_appoint_owner(uuid,uuid,uuid,integer,text,text)'::regprocedure,
  'dispatch_auto_approve(uuid)'::regprocedure,
  'dispatch_history_frozen()'::regprocedure,
  'dispatch_claim_relabel()'::regprocedure,
  'work_in_layer(uuid)'::regprocedure,
  'work_move(uuid,uuid,text,text,uuid,text,text,text)'::regprocedure,
  'work_end_claim(uuid,uuid,text,text,text)'::regprocedure,
  'work_stops_at_review(uuid)'::regprocedure,
  'work_open_checks(uuid)'::regprocedure,
  'work_lane_join(uuid,uuid,text,uuid)'::regprocedure,
  'work_lane_admits(uuid,uuid)'::regprocedure,
  'work_board_choice()'::regprocedure,
  'work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure,
  'work_answer_check(uuid,uuid,integer,text)'::regprocedure,
  'update_memory_work(uuid,uuid,jsonb,integer,text,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- ---- asserts and the counts carried ----

DO $$ DECLARE c dispatch_old_counts; carried int; opened int; owners int; handed int; unhanded int; released int; made int; notices int;
 followups int; decisions int; differ int; rules int; orchestrators int; upgrades int; stray text; unplaced int;
BEGIN
 SELECT * INTO c FROM dispatch_old_counts;
 -- 1. Leads: every one with a T3 and a project is carried with its id; every open one keeps its state and thread.
 SELECT count(*) INTO carried FROM dispatch_leads WHERE source='carried';
 SELECT count(*) INTO unplaced FROM dispatch_lead_projects x WHERE coalesce(x.by_tickets,CASE WHEN cardinality(x.mine)=1 THEN x.mine[1] END,x.named[1]) IS NULL;
 IF carried<>c.leads-unplaced THEN RAISE EXCEPTION 'Lead carry-over wrote % of % leads',carried,c.leads-unplaced; END IF;
 IF EXISTS(SELECT 1 FROM pickup_leads o JOIN dispatch_lead_projects x ON x.id=o.id WHERE o.state<>'closed'
   AND coalesce(x.by_tickets,CASE WHEN cardinality(x.mine)=1 THEN x.mine[1] END,x.named[1]) IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dispatch_leads n WHERE n.id=o.id AND n.state=o.state
     AND n.thread IS NOT DISTINCT FROM o.thread)) THEN
   RAISE EXCEPTION 'An open lead was not carried with its state and thread'; END IF;
 SELECT count(*) INTO opened FROM dispatch_leads WHERE source='carried' AND state<>'closed';
 SELECT count(*) INTO owners FROM dispatch_leads WHERE source='owner';
 -- 2. Approvals: each keeps its assignment's lead (but where a lead a person registered by hand owns it), a released one
 -- is withdrawn, and the grant in force changes only for those and for the owner's new approvals.
 IF EXISTS(SELECT 1 FROM dispatch_handed h JOIN work_approvals a ON a.ticket=h.ticket AND a.grant_id=h.grant_id
   WHERE h.lead IS NOT NULL AND h.outcome IS DISTINCT FROM 'released' AND EXISTS(SELECT 1 FROM dispatch_leads l WHERE l.id=h.lead)
     AND a.lead IS DISTINCT FROM h.lead AND NOT EXISTS(SELECT 1 FROM dispatch_manual m WHERE m.item=h.ticket)) THEN
   RAISE EXCEPTION 'An approval lost the lead of its assignment'; END IF;
 SELECT count(*) INTO released FROM work_approvals WHERE withdrawn_how='owner' AND withdrawn_by IS NULL;
 IF released<>c.released THEN RAISE EXCEPTION 'Released approvals: % withdrawn, % expected',released,c.released; END IF;
 SELECT count(*) INTO made FROM dispatch_owner_approvals;
 SELECT count(*) INTO differ FROM dispatch_old_grants o WHERE o.grant_id IS DISTINCT FROM work_current_grant(o.ticket)
   AND NOT EXISTS(SELECT 1 FROM dispatch_owner_approvals x WHERE x.item=o.ticket)
   AND NOT EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=o.ticket AND a.grant_id=o.grant_id AND a.withdrawn_how='owner' AND a.withdrawn_by IS NULL);
 IF differ>0 THEN RAISE EXCEPTION 'The approval in force changed on % tickets',differ; END IF;
 SELECT count(*) FILTER (WHERE lead IS NOT NULL),count(*) FILTER (WHERE lead IS NULL) INTO handed,unhanded FROM work_approvals WHERE withdrawn_at IS NULL;
 -- 4. Notices and decisions: each untold one carried once.
 SELECT count(*) INTO notices FROM dispatch_log WHERE kind='notice' AND key LIKE 'carried:%';
 IF notices<>c.notices THEN RAISE EXCEPTION 'Notice carry-over wrote % of % untold notices',notices,c.notices; END IF;
 SELECT count(*) INTO followups FROM dispatch_log WHERE kind='notice' AND key LIKE 'followup:%' AND dispatch_log.carried;
 IF followups<>c.followups THEN RAISE EXCEPTION 'Follow-up carry-over wrote % of %',followups,c.followups; END IF;
 SELECT count(*) INTO decisions FROM dispatch_log WHERE kind='decision' AND dispatch_log.carried;
 IF decisions<>c.decisions THEN RAISE EXCEPTION 'Decision carry-over wrote % of %',decisions,c.decisions; END IF;
 -- 5. Rules: every slug that named a project is under each of its projects' ids, with the same value.
 IF EXISTS(SELECT 1 FROM dispatch_old_rules o CROSS JOIN LATERAL jsonb_each(o.project_rules) r JOIN memory_projects p ON p.slug=r.key
   JOIN dispatch_settings s ON s.connection_id=o.connection_id
   WHERE (s.project_rules->(p.id::text))-'mode' IS DISTINCT FROM r.value-'mode'
     OR o.runtime_modes ? r.key AND s.project_rules->(p.id::text)->>'mode' IS DISTINCT FROM o.runtime_modes->>r.key) THEN
   RAISE EXCEPTION 'Project rules were not carried under every project of their slug'; END IF;
 IF EXISTS(SELECT 1 FROM dispatch_old_rules o CROSS JOIN LATERAL jsonb_each_text(o.runtime_modes) r JOIN memory_projects p ON p.slug=r.key
   JOIN dispatch_settings s ON s.connection_id=o.connection_id WHERE s.project_rules->(p.id::text)->>'mode' IS DISTINCT FROM r.value) THEN
   RAISE EXCEPTION 'Runtime modes were not carried under every project of their slug'; END IF;
 SELECT count(DISTINCT k) INTO rules FROM dispatch_settings s CROSS JOIN LATERAL jsonb_object_keys(s.project_rules) k;
 -- 6. Nothing reads a folded table any more.
 SELECT string_agg(name,', ') INTO stray FROM (
   SELECT p.proname::text AS name FROM pg_proc p WHERE p.pronamespace=current_schema()::regnamespace
     AND p.proname NOT IN ('dispatch_history_frozen','work_frozen','model_history_frozen','frozen_row_cleared','checked_tables')
     AND p.prosrc ~ '(pickup_assignments|pickup_leads|pickup_receipts|pickup_route_|pickup_choice_waits|pickup_manual_owners|pickup_followups|pickup_waits|pickup_control|pickup_events|pickup_current_|pickup_work_owners|pickup_owner_gaps|pickup_routable_leads|pickup_ineligible|pickup_candidates|pickup_milestone|pickup_fenced|pickup_renew|pickup_request|pickup_lock_work_items|agent_runs|work_project_rule|work_issue_standing|work_set_rules)'
   UNION ALL SELECT v.viewname::text FROM pg_views v WHERE v.schemaname=current_schema()
     AND v.definition ~ '(pickup_assignments|pickup_leads|pickup_receipts|pickup_route_|pickup_choice_waits|pickup_manual_owners|pickup_followups|pickup_waits|pickup_control|pickup_events|pickup_current_|pickup_work_owners|pickup_owner_gaps|pickup_routable_leads|pickup_ineligible|pickup_candidates|pickup_milestone|pickup_fenced|pickup_renew|pickup_request|pickup_lock_work_items|agent_runs|work_project_rule|work_issue_standing|work_set_rules)') x;
 IF stray IS NOT NULL THEN RAISE EXCEPTION 'Still reading a folded table: %',stray; END IF;
 SELECT count(*) FILTER (WHERE orchestrator IS NOT NULL) INTO orchestrators FROM dispatch_settings;
 SELECT count(*) INTO upgrades FROM dispatch_log WHERE kind='notice' AND event='upgrade';
 RAISE NOTICE 'dispatch: % leads carried (% open), % hand-registered leads, % leads with no project and % with no T3 connection left as history',
   carried,opened,owners,unplaced,c.unconnected;
 RAISE NOTICE 'dispatch: % approvals carry their lead, % wait for one, % released approvals withdrawn, % owner approvals made',handed,unhanded,released,made;
 RAISE NOTICE 'dispatch: % notices, % follow-ups and % decisions carried; % upgrade notices wait until dispatch is on',notices,followups,decisions,upgrades;
 RAISE NOTICE 'dispatch: rules for % projects; % T3 row(s) with an orchestrator; % extra supervisors dropped',rules,orchestrators,c.supervisors;
 RAISE NOTICE 'dispatch: % open lead(s) whose project no longer maps to their T3; before resuming dispatch, fix that T3''s project mapping in Connections, or end each with rhythm dispatch end <lead> --reason <text>',
   (SELECT count(*) FROM dispatch_leads l WHERE l.state<>'closed' AND dispatch_connection_of(l.project_id) IS DISTINCT FROM l.connection_id);
END $$;
