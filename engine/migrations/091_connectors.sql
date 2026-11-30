-- The connector host (docs/dev/connectors.md; contracts/connectors/README.md): providers installed apart from the
-- engine, the connections people make to them, and the actions Rhythm asks them for.
--
-- connector_definitions: one row per installed provider, written by `rhythm connector install` (the cli's `connector
-- register`) after it read the provider's descriptor and checked it against this host: its version and the one before,
-- the protocol versions it speaks and the one chosen, where the engine reaches it, and the descriptor as it was read.
-- An upgrade replaces the row in place; connector_events keeps each install and upgrade.
--
-- connector_connections: one account (or environment) of one connector. The id is the connection's for good: renaming,
-- a new credential, a pause or a reconnect of the same verified account keep it, so every record it listed keeps its key
-- (ResourceKey(Subject, Provider, Account, ExternalId)) and every star, pin and dashboard that names one still resolves.
-- origin says what kind of connector it is: an installed provider's ('installed'), a built-in adapter's ('adapter',
-- imported once from rhythm.yaml, which stays its one writer: managed_by 'settings') or an ingest plugin's ('plugin',
-- likewise from rhythm.yaml). account is the provider's own id for the account, set by the first health check and never
-- changed: a credential that opens another account is refused, and that account gets a connection of its own. Two live
-- connections of one connector never hold the same account. The credential is never here: credential_ref names the
-- engine's file that holds it (connections/<id>.credential in the engine's data folder), or 'settings' for a connector
-- whose secret files rhythm.yaml's adapter names. mode: paused (nothing runs), observe (health, listing and reading)
-- or operate (also actions). Health and data age are kept apart: a check's state and time say whether Rhythm can reach
-- the account now, and the listing's times and count say how old what it holds is.
--
-- connector_requests: every action Rhythm asks a provider for, recorded before it is sent under the request id the
-- provider keys it by, and settled from the provider's answer or, when the answer was lost, from a read-back by that id:
-- applied or rejected from an answer, unknown while no answer has settled it, not_applied when a read-back found the
-- provider never received it. A request is never sent again to find out what happened.
--
-- dashboard_writes takes the 'action' kind: a dashboard's declared action on a connector's star, recorded with what it
-- replaced like a Sheet or Doc write (record_dashboard_write, replaced here as 027 left it but for the kinds).
--
-- Plain tables the engine's login reads and writes (Program.GrantLogin), like sync_jobs and job_cursors. A connection's
-- listing cursor is a job_cursors row (job 'connector-list', scope 'connection-<id>').

CREATE TABLE connector_definitions(
 id text PRIMARY KEY CHECK(id ~ '^[a-z][a-z0-9-]{1,30}$'),
 name text NOT NULL CHECK(char_length(name) BETWEEN 1 AND 60 AND name !~ '[[:cntrl:]]'),
 version text NOT NULL CHECK(version ~ '^[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}(-[0-9A-Za-z.-]{1,40})?$'),
 previous_version text CHECK(previous_version IS NULL OR previous_version ~ '^[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}(-[0-9A-Za-z.-]{1,40})?$'),
 protocols integer[] NOT NULL CHECK(cardinality(protocols) BETWEEN 1 AND 20),
 protocol integer NOT NULL CHECK(protocol=ANY(protocols)),
 endpoint text NOT NULL CHECK(endpoint ~ '^http://[a-z][a-z0-9-]{0,62}:[0-9]{1,5}$'),
 descriptor jsonb NOT NULL CHECK(jsonb_typeof(descriptor)='object' AND length(descriptor::text)<=65536),
 installed_at timestamptz NOT NULL DEFAULT now(),
 upgraded_at timestamptz
);

CREATE TABLE connector_events(
 id bigserial PRIMARY KEY,
 connector text NOT NULL,
 connection_id uuid,
 event text NOT NULL CHECK(event IN ('installed','upgraded','reinstalled','refused','imported','connected','reconnected',
   'renamed','rotated','paused','observing','operating','disconnected','checked')),
 version text,
 detail text CHECK(detail IS NULL OR char_length(detail)<=300 AND detail !~ '[[:cntrl:]]'),
 principal_id uuid REFERENCES principals ON DELETE SET NULL,
 at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX connector_events_connector ON connector_events(connector,at DESC);

CREATE TABLE connector_connections(
 id uuid PRIMARY KEY,
 connector text NOT NULL CHECK(connector ~ '^[a-z][a-z0-9-]{1,30}$'),
 origin text NOT NULL CHECK(origin IN ('installed','adapter','plugin')),
 subject_id text NOT NULL REFERENCES subjects(id),
 label text NOT NULL CHECK(char_length(label) BETWEEN 1 AND 60 AND label !~ '[[:cntrl:]]'),
 account text CHECK(account IS NULL OR char_length(account) BETWEEN 1 AND 500 AND account !~ '[[:cntrl:]]'),
 account_label text CHECK(account_label IS NULL OR char_length(account_label) BETWEEN 1 AND 200 AND account_label !~ '[[:cntrl:]]'),
 credential_ref text CHECK(credential_ref IS NULL OR credential_ref='settings' OR credential_ref ~ '^connection:[0-9a-f-]{36}$'),
 managed_by text NOT NULL CHECK(managed_by IN ('rhythm','settings')),
 mode text NOT NULL CHECK(mode IN ('paused','observe','operate')),
 -- The connection's own configuration, sent to its provider with every call (none in protocol 1's reference provider),
 -- and the Rhythm projects it may map to: never a secret (a key goes to the credential file).
 settings jsonb NOT NULL DEFAULT '{}' CHECK(jsonb_typeof(settings)='object' AND length(settings::text)<=4096),
 projects text[] NOT NULL DEFAULT '{}' CHECK(cardinality(projects)<=20),
 health_state text NOT NULL DEFAULT 'unchecked'
   CHECK(health_state IN ('unchecked','ok','unauthorized','unreachable','incompatible','error','ingest-only','not-configured')),
 health_reason text CHECK(health_reason IS NULL OR char_length(health_reason)<=300 AND health_reason !~ '[[:cntrl:]]'),
 health_checked_at timestamptz,
 listed_at timestamptz,
 listed_records integer CHECK(listed_records IS NULL OR listed_records>=0),
 list_failed_at timestamptz,
 list_reason text CHECK(list_reason IS NULL OR char_length(list_reason)<=300 AND list_reason !~ '[[:cntrl:]]'),
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 disconnected_at timestamptz,
 CHECK(origin='installed' OR managed_by='settings'),
 CHECK(credential_ref IS NULL OR origin='installed' OR credential_ref='settings')
);
-- One live binding per account and connector; a disconnected one may be connected again (the same row, so the same id).
CREATE UNIQUE INDEX connector_connections_account ON connector_connections(connector,account)
 WHERE account IS NOT NULL AND disconnected_at IS NULL;
-- A built-in adapter or a plugin is imported once: one row each, whatever happens to it later.
CREATE UNIQUE INDEX connector_connections_imported ON connector_connections(connector) WHERE origin IN ('adapter','plugin');

CREATE TABLE connector_requests(
 id uuid PRIMARY KEY,
 connection_id uuid NOT NULL REFERENCES connector_connections,
 action text NOT NULL CHECK(action ~ '^[a-z][a-z0-9.-]{0,63}$'),
 target text NOT NULL CHECK(char_length(target) BETWEEN 1 AND 200),
 input jsonb NOT NULL CHECK(jsonb_typeof(input)='object' AND length(input::text)<=8192),
 expected_revision text CHECK(expected_revision IS NULL OR char_length(expected_revision)<=200),
 -- What asked for it: a dashboard's declared write (dashboard, version, name), or an undo of one (undoes).
 dashboard_id uuid REFERENCES dashboards ON DELETE SET NULL,
 dashboard_version int,
 write_name text,
 undoes uuid,
 principal_id uuid NOT NULL REFERENCES principals,
 state text NOT NULL CHECK(state IN ('pending','applied','rejected','unknown','not_applied')),
 receipt jsonb CHECK(receipt IS NULL OR jsonb_typeof(receipt)='object' AND length(receipt::text)<=4096),
 before jsonb CHECK(before IS NULL OR length(before::text)<=4096),
 after jsonb CHECK(after IS NULL OR length(after::text)<=4096),
 code text CHECK(code IS NULL OR code ~ '^[a-z][a-z0-9_]{0,63}$'),
 reason text CHECK(reason IS NULL OR char_length(reason)<=300 AND reason !~ '[[:cntrl:]]'),
 -- The dashboard_writes row recorded once it was applied, so its Undo works like any write's.
 write_id uuid REFERENCES dashboard_writes ON DELETE SET NULL,
 attempts integer NOT NULL DEFAULT 0 CHECK(attempts>=0),
 created_at timestamptz NOT NULL DEFAULT now(),
 sent_at timestamptz,
 settled_at timestamptz,
 checked_at timestamptz
);
CREATE INDEX connector_requests_open ON connector_requests(created_at) WHERE state IN ('pending','unknown');
CREATE INDEX connector_requests_connection ON connector_requests(connection_id,created_at DESC);

REVOKE ALL ON connector_definitions,connector_events,connector_connections,connector_requests FROM PUBLIC;

ALTER TABLE dashboard_writes DROP CONSTRAINT dashboard_writes_kind_check;
ALTER TABLE dashboard_writes ADD CONSTRAINT dashboard_writes_kind_check CHECK(kind IN ('log','sheet','doc','action'));

-- As in 027, with the action kind beside sheet and doc.
CREATE OR REPLACE FUNCTION record_dashboard_write(p_principal uuid,p_dashboard uuid,p_version int,p_name text,p_target jsonb,
  p_summary text,p_before jsonb,p_after jsonb,p_stars text[] DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE declared jsonb; written uuid:=gen_random_uuid(); subject text;
BEGIN
 PERFORM dashboard_reader(p_principal,ARRAY['app'],'Writing from a dashboard');
 subject:=dashboard_write_scope(p_principal,p_dashboard,p_version,p_stars);
 declared:=dashboard_write_allowed(p_dashboard,p_version,p_name);
 IF declared->>'kind' NOT IN ('sheet','doc','action') THEN RAISE EXCEPTION 'Not a source write' USING ERRCODE='22023'; END IF;
 INSERT INTO dashboard_writes(id,dashboard_id,version,name,kind,target,summary,before,after,written_by,subject_id)
 VALUES(written,p_dashboard,p_version,p_name,declared->>'kind',p_target,p_summary,p_before,p_after,p_principal,subject);
 RETURN dashboard_write_json(written);
END $$;
DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION record_dashboard_write(uuid,uuid,int,text,jsonb,text,jsonb,jsonb,text[]) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION record_dashboard_write(uuid,uuid,int,text,jsonb,text,jsonb,jsonb,text[]) FROM PUBLIC;
