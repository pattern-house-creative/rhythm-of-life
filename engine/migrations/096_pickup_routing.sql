-- Keep every pre-upgrade lead, worker key, claim and open launch intact. Only rows admitted
-- by the project queue use the new execution guard.
ALTER TABLE pickup_leads ADD COLUMN route_scope text;
ALTER TABLE pickup_leads ADD COLUMN accepts_arrivals boolean NOT NULL DEFAULT true;
ALTER TABLE pickup_leads ADD COLUMN base_ref text;
ALTER TABLE pickup_leads ADD COLUMN from_origin boolean NOT NULL DEFAULT false;
ALTER TABLE pickup_assignments ADD COLUMN managed boolean NOT NULL DEFAULT false;
ALTER TABLE pickup_assignments ADD COLUMN execution text CHECK(execution IN ('self','worker'));
ALTER TABLE pickup_assignments ADD COLUMN execution_key text CHECK(execution_key ~ '^[0-9a-f]{64}$');
ALTER TABLE pickup_assignments ADD COLUMN claim_owner text;
ALTER TABLE pickup_assignments ADD COLUMN route_request uuid;
ALTER TABLE pickup_assignments ADD COLUMN dependency_wait timestamptz;

CREATE TABLE pickup_route_requests(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE,
 generation integer NOT NULL,
 project text NOT NULL,
 kind text NOT NULL CHECK(kind IN ('lead','dependency')),
 reason text NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 resolved_at timestamptz,
 wake uuid NOT NULL DEFAULT gen_random_uuid(),
 notified text,
 decision jsonb
);
CREATE UNIQUE INDEX pickup_route_pending ON pickup_route_requests(connection_id,generation,project,kind) WHERE resolved_at IS NULL;
CREATE TABLE pickup_route_decisions(
 id uuid PRIMARY KEY,
 connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE,
 project text NOT NULL,
 actor text NOT NULL,
 decision jsonb NOT NULL,
 result jsonb NOT NULL,
 at timestamptz NOT NULL DEFAULT now()
);
REVOKE ALL ON pickup_route_requests,pickup_route_decisions FROM PUBLIC;

ALTER TABLE pickup_route_decisions ADD COLUMN notify_thread text;
ALTER TABLE pickup_route_decisions ADD COLUMN wake uuid NOT NULL DEFAULT gen_random_uuid();
ALTER TABLE pickup_route_decisions ADD COLUMN notified boolean NOT NULL DEFAULT false;
ALTER TABLE pickup_route_requests ADD COLUMN message text;
CREATE TABLE pickup_route_readers(
 connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE, thread text NOT NULL,
 last_position bigint NOT NULL, PRIMARY KEY(connection_id,thread)
);
REVOKE ALL ON pickup_route_readers FROM PUBLIC;

-- An authenticated decision awaiting model capacity is retried against live grants, ownership
-- and permissions. Nothing is assigned or launched by the wait itself.
CREATE TABLE pickup_choice_waits(
 id uuid PRIMARY KEY, connection_id uuid NOT NULL REFERENCES connector_connections ON DELETE CASCADE,
 actor text NOT NULL, project text NOT NULL, choice jsonb NOT NULL, reason text NOT NULL,
 next_at timestamptz NOT NULL DEFAULT now()+interval '1 minute'
);
REVOKE ALL ON pickup_choice_waits FROM PUBLIC;
ALTER TABLE agent_threads ADD COLUMN settled boolean NOT NULL DEFAULT false;
ALTER TABLE agent_threads ADD COLUMN checkout_key text;
ALTER TABLE pickup_assignments ADD COLUMN checkout_key text;



ALTER TABLE pickup_receipts DROP CONSTRAINT pickup_receipts_kind_check;
ALTER TABLE pickup_receipts ADD CONSTRAINT pickup_receipts_kind_check CHECK(kind IN
 ('verified','rework','decision','help','interrupted','review','withdrawn','followup','mode_capped','resume','limited','answered','arrival','blocked','unblocked'));

-- Managed tickets have a designated execution before their first pickup claim. The original
-- guard still validates the live grant, dependencies, assignee, holder and claim generation.
CREATE FUNCTION pickup_execution_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE a pickup_assignments;
BEGIN
 SELECT * INTO a FROM pickup_assignments WHERE item=NEW.memory_id AND managed AND state<>'ended' FOR UPDATE;
 IF FOUND AND EXISTS(SELECT 1 FROM pickup_control WHERE owner='native') AND (a.execution IS NULL OR
    NEW.label IS DISTINCT FROM 'T3 pickup/'||a.grant_id||'/'||a.claim_owner
    OR a.state<>'bound') THEN
   RAISE EXCEPTION 'This ticket has no matching lead or worker execution' USING ERRCODE='22023';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER pickup_execution_guard BEFORE INSERT OR UPDATE OF claim_id ON memory_work_claims
 FOR EACH ROW EXECUTE FUNCTION pickup_execution_guard();

-- T3 may omit an older thread from a partial listing. Only a recently seen live thread
-- accepts arrivals. A confirmed launch waits for its first observation, without racing
-- another lead into its place.
CREATE VIEW pickup_routable_leads AS
 SELECT l.*,t.status AS observed_status,t.runtime_mode AS observed_mode
 FROM pickup_leads l LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
 WHERE l.state='launching' OR l.state='running' AND (
   t.thread_id IS NULL AND l.source='native' AND l.created_at>now()-interval '5 minutes'
   OR t.collection=l.project AND NOT t.settled AND NOT t.archived AND t.gone_at IS NULL AND t.observed_at>=now()-interval '5 minutes'
     AND t.status NOT IN ('cancelled','rolled_back'));
REVOKE ALL ON pickup_routable_leads FROM PUBLIC;

CREATE FUNCTION pickup_route_lock(g integer) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-projects-pickup',0));
 PERFORM pickup_fenced(g,true);
 IF EXISTS(SELECT 1 FROM pickup_legacy_writers() WHERE enabled) THEN RAISE EXCEPTION 'A legacy pickup writer is enabled'; END IF;
END $$;

-- Run under the pickup lock. A single open request collects all unowned eligible tickets.
CREATE FUNCTION pickup_request(c uuid,g integer,p text,k text,why text) RETURNS uuid LANGUAGE plpgsql AS $$
DECLARE r uuid;
BEGIN
 INSERT INTO pickup_route_requests(connection_id,generation,project,kind,reason)
 VALUES(c,g,p,k,why) ON CONFLICT DO NOTHING RETURNING id INTO r;
 IF r IS NULL THEN SELECT id INTO STRICT r FROM pickup_route_requests WHERE connection_id=c AND generation=g AND project=p AND kind=k AND resolved_at IS NULL; END IF;
 RETURN r;
END $$;

CREATE FUNCTION pickup_admit(c uuid,g integer,p text,mode_limit text) RETURNS void LANGUAGE plpgsql AS $$
DECLARE ticket record; leads uuid[]; matches uuid[]; scopes text[]; owner_id uuid; req uuid; a uuid;
 modes text[]:=ARRAY['approval-required','auto-accept-edits','auto','full-access'];
BEGIN
 PERFORM pickup_route_lock(g);
 FOR ticket IN SELECT q.*,m.tags FROM pickup_candidates() q JOIN memories m ON m.id=q.item WHERE q.project=p LOOP
   PERFORM 1 FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=ticket.item FOR UPDATE OF m,w;
   CONTINUE WHEN pickup_ineligible(ticket.item) IS NOT NULL OR pickup_current_grant(ticket.item) IS DISTINCT FROM ticket.grant_id;
   SELECT array_agg(substr(tag,14)) INTO scopes FROM unnest(ticket.tags) tag WHERE tag LIKE 'pickup-scope:%';
   SELECT array_agg(l.id),array_agg(l.id) FILTER (WHERE l.route_scope=ANY(scopes)) INTO leads,matches
    FROM pickup_routable_leads l WHERE l.project=p AND l.connection_id=c
     AND l.accepts_arrivals AND (l.generation=g OR l.source='import')
     AND coalesce(array_position(modes,coalesce(l.observed_mode,l.requested_mode)),4)<=array_position(modes,mode_limit);
   owner_id:=NULL; req:=NULL;
   IF cardinality(scopes)=1 AND cardinality(matches)=1 THEN owner_id:=matches[1];
     ELSIF scopes IS NULL AND cardinality(leads)=1 AND EXISTS(SELECT 1 FROM pickup_leads WHERE id=leads[1] AND coalesce(route_scope,'')='')
       THEN owner_id:=leads[1]; END IF;
   IF owner_id IS NULL THEN
     req:=pickup_request(c,g,p,'lead','Choose the accountable project lead or resolve the scope of new work.');
   END IF;
   INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,generation,source,state,managed,route_request)
   VALUES(gen_random_uuid(),ticket.item,ticket.grant_id,p,ticket.revision,owner_id,
     encode(sha256(convert_to('worker/'||ticket.item::text||'/'||ticket.grant_id::text,'UTF8')),'hex'),c,g,'native',
     CASE WHEN owner_id IS NULL OR EXISTS(SELECT 1 FROM pickup_leads WHERE id=owner_id AND state='launching') THEN 'reserved' ELSE 'launched' END,true,req)
   ON CONFLICT DO NOTHING RETURNING id INTO a;
   IF a IS NOT NULL AND owner_id IS NOT NULL THEN
     INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,source,key)
       VALUES(a,ticket.item,ticket.grant_id,'arrival',ticket.revision,'observed','arrival:'||a);
   END IF;
 END LOOP;
END $$;
