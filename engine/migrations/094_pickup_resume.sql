-- Native pickup resumes stopped sessions in their own threads (docs/dev/native-pickup.md, Resume and handoff): a lead,
-- worker or supervisor whose run stopped on a provider usage limit, a worker whose ticket asks for its next step on
-- another model, and a session an operator hands to another model. Nothing is ever launched in its place.
--
-- pickup_control.supervisors: the threads that supervise pickup (an orchestrator's chat), on the configured connection,
-- resumed after a usage limit like a lead.
-- pickup_resumes: one row per resume: what stopped (its run) or what was asked, the rule its model is chosen by, the
-- target it was sent on, its state (waiting for capacity or for the run to end, submitted, confirmed, gave up, superseded
-- by something newer, ignored when the stop was no usage limit), bounded attempts with backoff, and the message it sent
-- (agent_actions, by request id). key makes each stop or request one row, however many passes see it.
-- pickup_capacity: a provider model that stopped on a confirmed usage limit, unavailable to routing until its reset.

ALTER TABLE pickup_control ADD COLUMN supervisors text[] NOT NULL DEFAULT '{}'
  CHECK(cardinality(supervisors)<=4 AND char_length(array_to_string(supervisors,''))<=1600);

ALTER TABLE pickup_events DROP CONSTRAINT pickup_events_event_check;
ALTER TABLE pickup_events ADD CONSTRAINT pickup_events_event_check CHECK(event IN ('configured','switched','mode','fenced','imported','held',
  'released','withdrawn','unattributed','legacy_writer','waiting','woken','resume'));

CREATE TABLE pickup_resumes(
 id uuid PRIMARY KEY,
 connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE,
 thread text NOT NULL CHECK(char_length(thread) BETWEEN 1 AND 400),
 role text NOT NULL CHECK(role IN ('lead','worker','supervisor')),
 assignment uuid REFERENCES pickup_assignments ON DELETE SET NULL,
 kind text NOT NULL CHECK(kind IN ('usage_limit','next_step','handoff')),
 -- The run that stopped (usage_limit), or the run that must finish first (next_step, handoff).
 source_run text CHECK(source_run IS NULL OR char_length(source_run) BETWEEN 1 AND 400),
 step text CHECK(step IS NULL OR step ~ '^[a-z_]{1,40}$'),
 rule text CHECK(rule IS NULL OR rule ~ '^(prefer|require):(claude|codex)(@(low|medium|high|xhigh|max))?$'),
 checkpoint text CHECK(checkpoint IS NULL OR char_length(checkpoint) BETWEEN 1 AND 900),
 provider text CHECK(provider IS NULL OR provider ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 model text CHECK(model IS NULL OR model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 effort text CHECK(effort IS NULL OR effort ~ '^[a-z]{1,20}$'),
 state text NOT NULL CHECK(state IN ('waiting','submitted','confirmed','gave_up','superseded','ignored')),
 attempts integer NOT NULL DEFAULT 0 CHECK(attempts>=0),
 next_at timestamptz NOT NULL DEFAULT now(),
 reset_at timestamptz,
 request uuid,
 submitted_at timestamptz,
 reason text CHECK(reason IS NULL OR char_length(reason)<=300 AND reason !~ '[[:cntrl:]]'),
 key text NOT NULL UNIQUE CHECK(char_length(key) BETWEEN 8 AND 200),
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX pickup_resumes_open ON pickup_resumes(next_at) WHERE state IN ('waiting','submitted');

CREATE TABLE pickup_capacity(
 provider text NOT NULL CHECK(provider ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 model text NOT NULL CHECK(model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 until timestamptz NOT NULL,
 source_run text,
 observed_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(provider,model)
);

REVOKE ALL ON pickup_resumes,pickup_capacity FROM PUBLIC;

-- The runtime mode a native lead is launched in (T3's permission modes, lowest first: approval-required,
-- auto-accept-edits, auto, full-access): full-access unless a project asks for less, by its pickup config
-- (runtime_modes, {project: mode}) or a "Pickup runtime mode v1: <mode>" line in its Decisions; the lower wins. T3 caps a
-- launch at the sign-in's level: the mode it actually got is observed, and a lower one is a receipt (mode_capped) for a
-- person, shown on Agent Team.
ALTER TABLE pickup_control ADD COLUMN runtime_modes jsonb NOT NULL DEFAULT '{}' CHECK(jsonb_typeof(runtime_modes)='object');
ALTER TABLE pickup_leads ADD COLUMN requested_mode text CHECK(requested_mode IS NULL OR requested_mode IN ('approval-required','auto-accept-edits','auto','full-access'));
ALTER TABLE pickup_leads ADD COLUMN runtime_mode text CHECK(runtime_mode IS NULL OR runtime_mode ~ '^[a-z][a-z0-9_-]{0,39}$');
ALTER TABLE pickup_receipts DROP CONSTRAINT pickup_receipts_kind_check;
ALTER TABLE pickup_receipts ADD CONSTRAINT pickup_receipts_kind_check CHECK(kind IN ('verified','rework','decision','help','interrupted','review',
  'withdrawn','followup','mode_capped','resume','limited'));

-- Report lines are now keyed by their words and how often they occur, not their place: an open assignment's baseline is
-- taken again on its next pass (every line its ticket holds then counts as seen), so no line is reported twice.
UPDATE pickup_assignments SET report_base=NULL WHERE state<>'ended';
