-- One project lead per project (docs/dev/dispatch.md, The project lead): the first lead appointed in a project is its
-- project lead, and every later lead of the project answers to it. A conflict inside a project goes to its project lead,
-- which settles it; the orchestrator is brought in only across projects, for a project lead that is unavailable, and for
-- a release step a project's policy reserves for it.
--
-- 1. dispatch_leads.project_lead and reports_to: set when a lead is made (DispatchStore.Relate), at most one open project
--    lead per project on a T3. Leads open now keep neither: nothing is backfilled, and the next lead appointed in each
--    project becomes its project lead.
-- 2. agent_threads.asks_owner_since: when the engine last found the thread holding a question for the owner, rewritten
--    each pass, so the operator's commands can say which work waits behind a lead's question.
-- 3. The log's new events: escalate, settle and replace (decisions), project_lead (an event), conflict, release,
--    lead_unavailable and settled (notices).
--
-- It writes no notice and wakes nobody: running leads learn the new rules with their next ordinary wake. It runs only
-- while dispatch is paused and no lead is launching: each refusal leaves the database as it was.

DO $$ BEGIN
 IF EXISTS(SELECT 1 FROM dispatch_settings WHERE mode='on') THEN
   RAISE EXCEPTION 'Pause dispatch before upgrading (rhythm dispatch pause): leads are being given a project lead'; END IF;
 IF EXISTS(SELECT 1 FROM dispatch_leads WHERE state='launching') THEN
   RAISE EXCEPTION 'A lead is waiting to launch: let it start before upgrading, so it is appointed under one rule'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

ALTER TABLE dispatch_leads
 ADD COLUMN project_lead boolean NOT NULL DEFAULT false,
 ADD COLUMN reports_to uuid REFERENCES dispatch_leads ON DELETE SET NULL,
 ADD CONSTRAINT dispatch_leads_reports CHECK(NOT (project_lead AND reports_to IS NOT NULL)),
 ADD CONSTRAINT dispatch_leads_not_self CHECK(reports_to IS DISTINCT FROM id);
-- One open project lead per project on a T3, even across two engines.
CREATE UNIQUE INDEX dispatch_leads_project_lead ON dispatch_leads(connection_id,project_id) WHERE project_lead AND state<>'closed';
CREATE INDEX dispatch_leads_reports ON dispatch_leads(reports_to) WHERE reports_to IS NOT NULL;

ALTER TABLE agent_threads ADD COLUMN asks_owner_since timestamptz;

ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check, ADD CONSTRAINT dispatch_log_event_check CHECK(event IN (
  'configured','switched','mode','fenced','imported','held','released','withdrawn','unattributed','legacy_writer','waiting','woken',
  'resume','rules','orchestrator','upgrade','launched','bound','ended','appointed',
  'appoint','split','route','wake','propose','refused','self','worker','attach',
  'arrival','request','missing_lead','dependency','review','interrupted','blocked','unblocked','followup','limited',
  'mode_capped','owner_answer','team_check','missing_outcome','lead_escalation','pinned','moved',
  'escalate','settle','replace','project_lead','conflict','release','lead_unavailable','settled'));

-- What it found, so a rehearsal's counts can be checked by eye: the open leads and their projects, then one line for each
-- project with open leads (its slug, its T3's label, how many leads by state).
DO $$ DECLARE r record; BEGIN
 RAISE NOTICE 'project lead: % open leads in % projects keep no project lead; the next lead appointed in each project becomes it',
   (SELECT count(*) FROM dispatch_leads WHERE state<>'closed'),
   (SELECT count(DISTINCT (connection_id,project_id)) FROM dispatch_leads WHERE state<>'closed');
 FOR r IN SELECT p.slug,c.label,count(*) AS open,count(*) FILTER (WHERE l.state='running') AS running,count(*) FILTER (WHERE l.state='held') AS held
   FROM dispatch_leads l JOIN memory_projects p ON p.id=l.project_id JOIN connector_connections c ON c.id=l.connection_id
   WHERE l.state<>'closed' GROUP BY p.slug,c.label,l.connection_id,l.project_id ORDER BY p.slug,c.label LOOP
   RAISE NOTICE 'project lead: project % on T3 "%": % open leads (% running, % held), none its project lead yet', r.slug,r.label,r.open,r.running,r.held;
 END LOOP;
END $$;
