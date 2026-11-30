-- Agent sessions (docs/dev/agent-sessions.md): an agent runtime Rhythm reaches directly over the runtime's own MCP endpoint
-- (T3 Code), the sessions it observes there, the work a person or a receipt links them to, and the actions people ask of
-- them from Agent Team.
--
-- connector_connections takes a fourth origin, 'runtime': one environment of a built-in agent runtime, connected by a
-- person in Connections with the runtime's own sign-in (OAuth with PKCE), managed by Rhythm, its token in the engine's
-- credential file like an installed provider's key. account is the runtime's environment id, bound at the first sign-in
-- and never changed. settings hold the environment's address, its server version, the capability matrix read from its
-- tool list, the access the sign-in granted, a sign-in serial (the runtime matches a retried request id only within one
-- sign-in) and the runtime project -> Rhythm collection mappings: never a secret. projects lists the collections mapped.
--
-- agent_threads and agent_runs: what Rhythm last observed of each thread in a mapped project, and of its runs, one row
-- each, thread and run ids kept apart. Execution metadata only: ids, states, times, provider and model, branch, the
-- runtime's own title (shortened), parent and relationship. No prompt, message or transcript is kept. A thread of a
-- project that is no longer mapped is deleted with its runs; one the runtime stopped listing is marked gone.
--
-- agent_links: an evidenced association between a thread and a work item: made by a person (person), or by Rhythm when a
-- launch it sent for that work item was confirmed (launch). A link gives no execution authority, and making one changes
-- no work item, grant or claim. Removing one keeps the row (removed_at, removed_by).
--
-- agent_actions: every action a person asks of a session, recorded before it is sent under the request id the runtime
-- receives as its clientRequestId: the verb, the target, who asked through which dashboard version, the sign-in it was
-- sent under, a fingerprint of the payload (never the message) and of a message alone (to recognise it when it shows in
-- the session), then the runtime's answer and what observation confirmed. requested -> queued (the runtime queued a
-- message) -> confirmed (observed in the session); refused (the runtime or Rhythm said no; nothing happened); failed
-- (sent, and the runtime failed it); unknown (no answer, so Rhythm does not know yet; it is never sent again on its own).

DO $$
DECLARE c record;
BEGIN
 FOR c IN SELECT conname FROM pg_constraint WHERE conrelid='connector_connections'::regclass AND contype='c'
   AND pg_get_constraintdef(oid) LIKE '%origin%'
 LOOP
  EXECUTE format('ALTER TABLE connector_connections DROP CONSTRAINT %I',c.conname);
 END LOOP;
 FOR c IN SELECT conname FROM pg_constraint WHERE conrelid='connector_events'::regclass AND contype='c'
   AND pg_get_constraintdef(oid) LIKE '%event%'
 LOOP
  EXECUTE format('ALTER TABLE connector_events DROP CONSTRAINT %I',c.conname);
 END LOOP;
END $$;
ALTER TABLE connector_connections ADD CONSTRAINT connector_connections_origin_check
 CHECK(origin IN ('installed','adapter','plugin','runtime'));
ALTER TABLE connector_connections ADD CONSTRAINT connector_connections_managed_check
 CHECK(origin IN ('installed','runtime') OR managed_by='settings');
ALTER TABLE connector_connections ADD CONSTRAINT connector_connections_credential_check
 CHECK(credential_ref IS NULL OR origin IN ('installed','runtime') OR credential_ref='settings');
ALTER TABLE connector_events ADD CONSTRAINT connector_events_event_check
 CHECK(event IN ('installed','upgraded','reinstalled','refused','imported','connected','reconnected',
   'renamed','rotated','paused','observing','operating','disconnected','checked','mapped','signed-in'));

CREATE TABLE agent_threads(
 connection_id uuid NOT NULL REFERENCES connector_connections,
 thread_id text NOT NULL CHECK(char_length(thread_id) BETWEEN 1 AND 400 AND thread_id !~ '[[:cntrl:]]'),
 project_id text NOT NULL CHECK(char_length(project_id) BETWEEN 1 AND 200 AND project_id !~ '[[:cntrl:]]'),
 collection text NOT NULL CHECK(char_length(collection) BETWEEN 1 AND 80),
 title text CHECK(title IS NULL OR char_length(title)<=200 AND title !~ '[[:cntrl:]]'),
 parent_thread_id text CHECK(parent_thread_id IS NULL OR char_length(parent_thread_id) BETWEEN 1 AND 400),
 relationship text CHECK(relationship IS NULL OR relationship ~ '^[a-z][a-z0-9_-]{0,39}$'),
 created_by text CHECK(created_by IS NULL OR created_by ~ '^[a-z][a-z0-9_-]{0,39}$'),
 creation_source text CHECK(creation_source IS NULL OR creation_source ~ '^[a-z][a-z0-9_-]{0,39}$'),
 status text NOT NULL CHECK(status ~ '^[a-z][a-z0-9_-]{0,39}$'),
 provider text CHECK(provider IS NULL OR provider ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 model text CHECK(model IS NULL OR model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 runtime_mode text CHECK(runtime_mode IS NULL OR runtime_mode ~ '^[a-z][a-z0-9_-]{0,39}$'),
 branch text CHECK(branch IS NULL OR char_length(branch)<=200 AND branch !~ '[[:cntrl:]]'),
 latest_run_id text CHECK(latest_run_id IS NULL OR char_length(latest_run_id) BETWEEN 1 AND 400),
 active_run_id text CHECK(active_run_id IS NULL OR char_length(active_run_id) BETWEEN 1 AND 400),
 archived boolean NOT NULL DEFAULT false,
 -- The runtime's own times, then Rhythm's: first seen, last observed, and when it stopped being listed.
 created_at timestamptz,
 updated_at timestamptz,
 first_seen_at timestamptz NOT NULL DEFAULT now(),
 observed_at timestamptz NOT NULL DEFAULT now(),
 gone_at timestamptz,
 PRIMARY KEY(connection_id,thread_id)
);
CREATE INDEX agent_threads_recent ON agent_threads(connection_id,updated_at DESC);

CREATE TABLE agent_runs(
 connection_id uuid NOT NULL,
 run_id text NOT NULL CHECK(char_length(run_id) BETWEEN 1 AND 400 AND run_id !~ '[[:cntrl:]]'),
 thread_id text NOT NULL,
 ordinal integer CHECK(ordinal IS NULL OR ordinal>=0),
 status text NOT NULL CHECK(status ~ '^[a-z][a-z0-9_-]{0,39}$'),
 provider text CHECK(provider IS NULL OR provider ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 -- The model the run asked for and the one the runtime says executed it.
 model text CHECK(model IS NULL OR model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 executed_model text CHECK(executed_model IS NULL OR executed_model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 requested_at timestamptz,
 started_at timestamptz,
 completed_at timestamptz,
 observed_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(connection_id,run_id),
 FOREIGN KEY(connection_id,thread_id) REFERENCES agent_threads ON DELETE CASCADE
);
CREATE INDEX agent_runs_thread ON agent_runs(connection_id,thread_id,ordinal DESC);

CREATE TABLE agent_links(
 id uuid PRIMARY KEY,
 connection_id uuid NOT NULL REFERENCES connector_connections,
 thread_id text NOT NULL CHECK(char_length(thread_id) BETWEEN 1 AND 400 AND thread_id !~ '[[:cntrl:]]'),
 work_id uuid NOT NULL REFERENCES memory_work ON DELETE CASCADE,
 source text NOT NULL CHECK(source IN ('person','launch')),
 evidence text NOT NULL CHECK(char_length(evidence) BETWEEN 1 AND 300 AND evidence !~ '[[:cntrl:]]'),
 principal_id uuid REFERENCES principals ON DELETE SET NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 removed_at timestamptz,
 removed_by uuid REFERENCES principals ON DELETE SET NULL
);
CREATE UNIQUE INDEX agent_links_live ON agent_links(connection_id,thread_id,work_id) WHERE removed_at IS NULL;

CREATE TABLE agent_actions(
 id uuid PRIMARY KEY,
 connection_id uuid NOT NULL REFERENCES connector_connections,
 verb text NOT NULL CHECK(verb IN ('steer','interrupt','launch')),
 target text NOT NULL CHECK(char_length(target) BETWEEN 1 AND 400 AND target !~ '[[:cntrl:]]'),
 run_id text CHECK(run_id IS NULL OR char_length(run_id) BETWEEN 1 AND 400),
 work_id uuid REFERENCES memory_work ON DELETE SET NULL,
 fingerprint text NOT NULL CHECK(fingerprint ~ '^[0-9a-f]{64}$'),
 message_fingerprint text CHECK(message_fingerprint IS NULL OR message_fingerprint ~ '^[0-9a-f]{64}$'),
 sign_in integer NOT NULL CHECK(sign_in>=1),
 dashboard_id uuid REFERENCES dashboards ON DELETE SET NULL,
 dashboard_version int,
 write_name text,
 principal_id uuid NOT NULL REFERENCES principals,
 state text NOT NULL CHECK(state IN ('requested','queued','confirmed','refused','failed','unknown')),
 receipt jsonb CHECK(receipt IS NULL OR jsonb_typeof(receipt)='object' AND length(receipt::text)<=4096),
 code text CHECK(code IS NULL OR code ~ '^[a-z][a-z0-9_]{0,63}$'),
 reason text CHECK(reason IS NULL OR char_length(reason)<=300 AND reason !~ '[[:cntrl:]]'),
 attempts integer NOT NULL DEFAULT 0 CHECK(attempts>=0),
 created_at timestamptz NOT NULL DEFAULT now(),
 sent_at timestamptz,
 answered_at timestamptz,
 confirmed_at timestamptz,
 checked_at timestamptz
);
CREATE INDEX agent_actions_open ON agent_actions(created_at) WHERE state IN ('requested','queued','unknown');
CREATE INDEX agent_actions_target ON agent_actions(connection_id,target,created_at DESC);

REVOKE ALL ON agent_threads,agent_runs,agent_links,agent_actions FROM PUBLIC;

-- A dashboard that reads sessions names no star, like one that reads memories or collections (083, 088).
ALTER TABLE dashboard_versions DROP CONSTRAINT dashboard_versions_stars_check;
ALTER TABLE dashboard_versions ADD CONSTRAINT dashboard_versions_stars_check CHECK(jsonb_typeof(stars)='array'
 AND jsonb_array_length(stars)<=12 AND (jsonb_array_length(stars)>=1
 OR feeds @> '[{"kind":"memories"}]'::jsonb OR feeds @> '[{"kind":"projects"}]'::jsonb OR feeds @> '[{"kind":"sessions"}]'::jsonb));
