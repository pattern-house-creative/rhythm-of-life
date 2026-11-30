-- Native pickup (docs/dev/native-pickup.md): Rhythm itself dispatches approved project work to a T3 lead and its workers,
-- keeps the claims of running workers alive, and records what happened, in place of an outside dispatcher.
--
-- pickup_control: one row. Which writer owns dispatch and claim renewal for the whole installation (legacy: an outside
-- dispatcher; native: this engine), its generation (moved on at every change of owner, so a write made under an older
-- owner is fenced out), the mode (off: no call to T3 at all; paused: no new launch, the work already running is followed
-- and its claims kept; on), the Projects dashboard whose pickup log carries the per-ticket approvals, and the T3
-- connection work is launched through. The owner changes only while paused, and becomes native only once every legacy
-- writer this file knows of is gone (pickup_legacy_writers).
--
-- Approvals are the receipts already kept: a person's "Good to go" on the Projects board is a log entry of
-- t3-work-pickup ("pickup/1 <project> +<item> -<item> ...") in dashboard_writes, its entry id the grant id, undone by its
-- Undo; pickup_standing holds one receipt per ticket that an adopted standing rule (pickup_policies) issued. The newest
-- receipt naming an item, in the item's own project, decides (pickup_current_grant): + grants, - withdraws.
--
-- pickup_leads and pickup_assignments: the dispatch ledger, kept apart from any claim's lifetime. An assignment is one
-- work item under one grant, made once (never twice for the same grant), reserved before the lead is launched, bound to
-- the worker T3 started for it, and ended when the ticket is finished or the grant withdrawn. A held assignment is one
-- whose launch outcome is unknown: its ticket is never launched again until a person settles it; a held one scoped
-- global stops every new launch until it is settled.
--
-- pickup_receipts: the supervisor's inbox: what workers reported on their tickets and what observation saw (verified,
-- rework, decision, help, interrupted, review), an approval withdrawn from running work, a release follow-up fallen due;
-- each wakes its lead once (woken_at) and waits for a person or a lead to acknowledge it.
-- pickup_waits: approved items waiting for capacity, with the routing step and rule that could not be met.
-- pickup_followups: a release follow-up due for a ticket. pickup_events: every change of control and every fence.
--
-- The claim guard (pickup_claim_guard) and the renewal (pickup_renew) are this engine's: a T3 pickup claim names its
-- grant ("T3 pickup/<grant>/<worker> - <agent>"), must match the current grant, an unassigned and unblocked item and,
-- under a native owner, an assignment Rhythm dispatched; the claim then assigns the item to the worker. Its refusals are
-- a bare RAISE EXCEPTION (code refused, in its own words), as an installation's guard's are; a worker other than the
-- first is refused as claimed. While an older installation-specific guard of the same kind is enabled
-- (pickup_legacy_writers), this one leaves claims to it.

CREATE TABLE pickup_control(
 singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),
 owner text NOT NULL DEFAULT 'legacy' CHECK(owner IN ('legacy','native')),
 generation integer NOT NULL DEFAULT 1 CHECK(generation>=1),
 mode text NOT NULL DEFAULT 'off' CHECK(mode IN ('off','paused','on')),
 board uuid REFERENCES dashboards ON DELETE SET NULL,
 grant_writes text[] NOT NULL DEFAULT ARRAY['setPickup','handoffPickup']
   CHECK(cardinality(grant_writes) BETWEEN 1 AND 8),
 connection_id uuid REFERENCES connector_connections ON DELETE SET NULL,
 brief text CHECK(brief IS NULL OR char_length(brief)<=1500),
 changed_by uuid REFERENCES principals ON DELETE SET NULL,
 changed_at timestamptz NOT NULL DEFAULT now(),
 reason text CHECK(reason IS NULL OR char_length(reason)<=300 AND reason !~ '[[:cntrl:]]')
);
INSERT INTO pickup_control DEFAULT VALUES;

CREATE TABLE pickup_events(
 id bigserial PRIMARY KEY,
 at timestamptz NOT NULL DEFAULT now(),
 principal_id uuid REFERENCES principals ON DELETE SET NULL,
 event text NOT NULL CHECK(event IN ('configured','switched','mode','fenced','imported','held','released','withdrawn','unattributed','legacy_writer',
   'waiting','woken')),
 owner text NOT NULL,
 generation integer NOT NULL,
 mode text NOT NULL,
 detail jsonb CHECK(detail IS NULL OR jsonb_typeof(detail)='object' AND length(detail::text)<=8192),
 reason text CHECK(reason IS NULL OR char_length(reason)<=300)
);

-- A project's adopted standing pickup rule: the Decisions note and revision it was adopted at, the original grant id
-- and the owner's approval reference. It authorizes nothing once that note changes (pickup_policy_current).
CREATE TABLE pickup_policies(
 project text PRIMARY KEY CHECK(project ~ '^[a-z0-9][a-z0-9-]{0,63}$'),
 note uuid NOT NULL,
 revision integer NOT NULL CHECK(revision>=1),
 grant_id uuid NOT NULL UNIQUE,
 approval text NOT NULL CHECK(char_length(btrim(approval)) BETWEEN 1 AND 240 AND approval !~ '[[:cntrl:]]'),
 source text NOT NULL CHECK(source IN ('adopted','import')),
 adopted_by uuid REFERENCES principals ON DELETE SET NULL,
 adopted_at timestamptz NOT NULL DEFAULT now(),
 revoked_at timestamptz,
 revoked_by uuid REFERENCES principals ON DELETE SET NULL
);

-- One per-ticket receipt a standing rule issued: never a second for an item that already has any receipt.
CREATE TABLE pickup_standing(
 id uuid PRIMARY KEY,
 project text NOT NULL,
 item uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 item_revision integer NOT NULL,
 policy_grant uuid NOT NULL,
 policy_note uuid NOT NULL,
 policy_revision integer NOT NULL,
 issued_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 UNIQUE(item)
);

CREATE TABLE pickup_leads(
 id uuid PRIMARY KEY,
 project text NOT NULL CHECK(project ~ '^[a-z0-9][a-z0-9-]{0,63}$'),
 connection_id uuid REFERENCES connector_connections ON DELETE SET NULL,
 t3_project text CHECK(t3_project IS NULL OR char_length(t3_project) BETWEEN 1 AND 200),
 -- The launch's request id: the agent_actions row and T3's clientRequestId.
 request uuid UNIQUE,
 title text NOT NULL CHECK(char_length(title) BETWEEN 1 AND 120),
 thread text CHECK(thread IS NULL OR char_length(thread) BETWEEN 1 AND 400),
 generation integer NOT NULL,
 source text NOT NULL CHECK(source IN ('native','import')),
 -- The model the lead was launched on (its coordination routing rule), when Rhythm chose one.
 provider text CHECK(provider IS NULL OR provider ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 model text CHECK(model IS NULL OR model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 effort text CHECK(effort IS NULL OR effort ~ '^[a-z]{1,20}$'),
 state text NOT NULL CHECK(state IN ('launching','running','closed')),
 created_at timestamptz NOT NULL DEFAULT now(),
 closed_at timestamptz
);

CREATE TABLE pickup_assignments(
 id uuid PRIMARY KEY,
 item uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 grant_id uuid NOT NULL,
 project text NOT NULL CHECK(project ~ '^[a-z0-9][a-z0-9-]{0,63}$'),
 revision integer NOT NULL CHECK(revision>=1),
 lead_id uuid REFERENCES pickup_leads ON DELETE SET NULL,
 -- The key the lead delegates the worker under: T3 makes the worker's thread id from it.
 worker_request text NOT NULL CHECK(worker_request ~ '^[0-9a-f]{64}$'),
 connection_id uuid REFERENCES connector_connections ON DELETE SET NULL,
 worker_thread text CHECK(worker_thread IS NULL OR char_length(worker_thread) BETWEEN 1 AND 400),
 -- Who claimed it (the worker part of its claim label) and when that claim was made: its claim generation.
 holder text CHECK(holder IS NULL OR char_length(holder) BETWEEN 1 AND 120),
 claimed_at timestamptz,
 generation integer NOT NULL,
 source text NOT NULL CHECK(source IN ('native','import')),
 state text NOT NULL CHECK(state IN ('reserved','launched','bound','held','ended')),
 hold_scope text CHECK(hold_scope IS NULL OR hold_scope IN ('ticket','global')),
 outcome text CHECK(outcome IS NULL OR outcome IN ('done','cancelled','withdrawn','released','returned','gone')),
 reason text CHECK(reason IS NULL OR char_length(reason)<=300 AND reason !~ '[[:cntrl:]]'),
 renewed_at timestamptz,
 -- How many report lines its ticket held when native pickup first read it: earlier lines are never reported again.
 report_base integer CHECK(report_base IS NULL OR report_base>=0),
 -- The routing step and the model the worker is delegated on, frozen when it was reserved.
 step text CHECK(step IS NULL OR step ~ '^[a-z_]{1,40}$'),
 provider text CHECK(provider IS NULL OR provider ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'),
 model text CHECK(model IS NULL OR model ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$'),
 effort text CHECK(effort IS NULL OR effort ~ '^[a-z]{1,20}$'),
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 ended_at timestamptz,
 UNIQUE(item,grant_id),
 CHECK((state='held')=(hold_scope IS NOT NULL)),
 CHECK((state='ended')=(outcome IS NOT NULL))
);
-- One open assignment per item: two ticks, two engines or a retried import can never dispatch one ticket twice.
CREATE UNIQUE INDEX pickup_assignments_open ON pickup_assignments(item) WHERE state<>'ended';
CREATE UNIQUE INDEX pickup_assignments_worker ON pickup_assignments(worker_request);

CREATE TABLE pickup_receipts(
 id bigserial PRIMARY KEY,
 assignment uuid REFERENCES pickup_assignments ON DELETE SET NULL,
 item uuid NOT NULL,
 grant_id uuid NOT NULL,
 kind text NOT NULL CHECK(kind IN ('verified','rework','decision','help','interrupted','review','withdrawn','followup')),
 revision integer CHECK(revision IS NULL OR revision>=1),
 summary text CHECK(summary IS NULL OR char_length(summary)<=1400),
 source text NOT NULL CHECK(source IN ('worker','observed','import')),
 -- A stable key so a retried import or a repeated observation records once.
 key text NOT NULL UNIQUE CHECK(char_length(key) BETWEEN 8 AND 200),
 at timestamptz NOT NULL DEFAULT now(),
 acknowledged_at timestamptz,
 acknowledged_by uuid REFERENCES principals ON DELETE SET NULL,
 -- When the assignment's lead was told about it (one bounded wake), or null while it waits for one.
 woken_at timestamptz
);
CREATE INDEX pickup_receipts_open ON pickup_receipts(at) WHERE acknowledged_at IS NULL;

CREATE TABLE pickup_followups(
 item uuid PRIMARY KEY REFERENCES memories ON DELETE CASCADE,
 due_at timestamptz NOT NULL,
 source text NOT NULL CHECK(source IN ('native','import')),
 created_at timestamptz NOT NULL DEFAULT now()
);

-- The ledger names the memory, not its work row: an undo can take a memory's work properties away and back again, and
-- an approval must never be dispatched twice because of it. Only deleting the memory for good takes its ledger along.
-- An approved item that waits for capacity: no model its routing rule allows is offered now (a required one, or neither
-- of a preferred pair), or its project's lead can't be launched on its coordination model. Rewritten each pass; gone once
-- it is reserved, no longer approved, or no longer eligible.
CREATE TABLE pickup_waits(
 item uuid PRIMARY KEY REFERENCES memories ON DELETE CASCADE,
 grant_id uuid NOT NULL,
 project text NOT NULL,
 step text NOT NULL,
 rule text NOT NULL,
 reason text NOT NULL CHECK(char_length(reason) BETWEEN 1 AND 300),
 since timestamptz NOT NULL DEFAULT now(),
 checked_at timestamptz NOT NULL DEFAULT now()
);

REVOKE ALL ON pickup_control,pickup_events,pickup_policies,pickup_standing,pickup_leads,pickup_assignments,pickup_receipts,pickup_followups,pickup_waits FROM PUBLIC;

-- The writers an outside dispatcher installed beside the work tables that compete with a native owner: its claim
-- renewal (a trigger on a status note), its standing receipts (a trigger normalizing them) and its claim guard (which
-- assigns the worker). Each is listed with whether it is enabled; a native owner is refused while any is.
CREATE FUNCTION pickup_legacy_writers() RETURNS TABLE(name text,relation text,enabled boolean) LANGUAGE sql STABLE AS $$
 SELECT t.tgname::text,t.tgrelid::regclass::text,t.tgenabled<>'D' FROM pg_trigger t
 WHERE NOT t.tgisinternal AND t.tgname IN ('rhythm_t3_lease_heartbeat','rhythm_projects_auto_guard','rhythm_projects_pickup_claim')
 ORDER BY 1
$$;

-- A tracking milestone: a feature tagged milestone, or one whose words start "Milestone:". It is never dispatched,
-- whatever it depends on. A feature that depends on other work is ordinary work once nothing it waits on is open.
CREATE FUNCTION pickup_milestone(p_kind text,p_tags text[],p_words text) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
 SELECT p_kind='feature' AND (coalesce('milestone'=ANY(p_tags),false)
   OR coalesce(p_words,'') ~* '^[[:space:]]*milestone[[:space:]]*[:–—-]')
$$;

-- A standing rule in force for a project: its adoption, while its Decisions note is still the one canonical memory of
-- the project's decisions slot at the revision adopted, with the pickup types and private delivery steps it declares.
CREATE FUNCTION pickup_policy_current(p_project text) RETURNS TABLE(grant_id uuid,note uuid,revision integer,pickup text[],delivery text[])
LANGUAGE sql STABLE AS $$
 SELECT a.grant_id,a.note,a.revision,
   (SELECT coalesce(array_agg(DISTINCT btrim(v)),'{}') FROM regexp_split_to_table(nullif(btrim(substr(l.line,length('Pickup types v1:')+1)),'manual'),',') v
     WHERE l.line IS NOT NULL),
   (SELECT coalesce(array_agg(DISTINCT btrim(v)),'{}') FROM regexp_split_to_table(nullif(btrim(substr(d.line,length('Private delivery v1:')+1)),'manual'),',') v
     WHERE d.line IS NOT NULL)
 FROM pickup_policies a JOIN memories m ON m.id=a.note AND m.revision=a.revision
 JOIN memory_projects p ON p.id=m.project_id AND p.slug=a.project AND NOT p.held AND p.status='active'
 LEFT JOIN LATERAL (SELECT x.line FROM (SELECT regexp_replace(y,'^\[Update [^]]{1,32}\]:\s*','') AS line
   FROM regexp_split_to_table(m.content,E'\r?\n') y) x WHERE x.line LIKE 'Pickup types v1:%') l ON true
 LEFT JOIN LATERAL (SELECT x.line FROM (SELECT regexp_replace(y,'^\[Update [^]]{1,32}\]:\s*','') AS line
   FROM regexp_split_to_table(m.content,E'\r?\n') y) x WHERE x.line LIKE 'Private delivery v1:%') d ON true
 WHERE a.project=p_project AND a.revoked_at IS NULL AND m.status='canonical' AND m.hold IS NULL
   AND m.capsule='project' AND m.capsule_slot='decisions' AND (m.valid_until IS NULL OR m.valid_until>now())
   AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
   AND (SELECT count(*) FROM memories o WHERE o.project_id=m.project_id AND o.capsule='project' AND o.capsule_slot='decisions'
     AND o.status='canonical' AND o.hold IS NULL AND (o.valid_until IS NULL OR o.valid_until>now())
     AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=o.id))=1
   -- A declaration made twice is ambiguous and authorizes nothing.
   AND (SELECT count(*) FROM regexp_split_to_table(m.content,E'\r?\n') y
     WHERE regexp_replace(y,'^\[Update [^]]{1,32}\]:\s*','') LIKE 'Pickup types v1:%')<=1
   AND (SELECT count(*) FROM regexp_split_to_table(m.content,E'\r?\n') y
     WHERE regexp_replace(y,'^\[Update [^]]{1,32}\]:\s*','') LIKE 'Private delivery v1:%')<=1
$$;

-- The grant in force for an item now: the newest receipt naming it in its own project, a + (its grant id) or a -
-- (none). Undone receipts never count.
CREATE FUNCTION pickup_current_grant(p_item uuid) RETURNS uuid LANGUAGE sql STABLE AS $$
 WITH it AS (SELECT m.id,m.subject_id,p.slug FROM memories m JOIN memory_projects p ON p.id=m.project_id WHERE m.id=p_item),
 r AS (
  SELECT d.written_at AS at,d.id::text AS tie,
    CASE WHEN ('+'||it.id::text)=ANY(string_to_array(d.after->>'note',' ')) THEN d.entry END AS grant_id
  FROM pickup_control k CROSS JOIN it JOIN dashboard_writes d ON d.dashboard_id=k.board
  WHERE d.name=ANY(k.grant_writes) AND d.kind='log' AND d.undone_at IS NULL
    AND d.target=jsonb_build_object('log','t3-work-pickup','subject',it.subject_id)
    AND (string_to_array(d.after->>'note',' '))[1:2]=ARRAY['pickup/1',it.slug]
    AND string_to_array(d.after->>'note',' ') && ARRAY['+'||it.id::text,'-'||it.id::text]
  UNION ALL
  SELECT s.issued_at,s.id::text,s.id FROM pickup_standing s JOIN it ON s.item=it.id AND s.project=it.slug
   -- Only while the rule that issued it is in force: a revoked rule or a changed Decisions note voids its receipts.
   WHERE EXISTS(SELECT 1 FROM pickup_policies a WHERE a.grant_id=s.policy_grant AND a.revoked_at IS NULL
     AND EXISTS(SELECT 1 FROM pickup_policy_current(a.project) c WHERE c.grant_id=s.policy_grant))
 )
 SELECT grant_id FROM r ORDER BY at DESC,tie DESC LIMIT 1
$$;

-- Why an item cannot be picked up now, or null when it can: a listed, shared, current work item in a project, Ready,
-- unassigned, unclaimed, not held, waiting on nothing open and no milestone.
CREATE FUNCTION pickup_ineligible(p_item uuid) RETURNS text LANGUAGE sql STABLE AS $$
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
   WHEN pickup_milestone(w.work_type,m.tags,m.content) THEN 'milestone'
 END
 FROM memories m LEFT JOIN memory_work w ON w.memory_id=m.id LEFT JOIN memory_projects p ON p.id=m.project_id
 WHERE m.id=p_item
$$;

-- What could be dispatched now: every eligible item with a grant in force and no open assignment, oldest first.
CREATE FUNCTION pickup_candidates() RETURNS TABLE(item uuid,project text,grant_id uuid,revision integer) LANGUAGE sql STABLE AS $$
 SELECT m.id,p.slug,g.grant_id,m.revision
 FROM memory_work w JOIN memories m ON m.id=w.memory_id JOIN memory_projects p ON p.id=m.project_id
 CROSS JOIN LATERAL (SELECT pickup_current_grant(m.id) AS grant_id) g
 WHERE w.state='ready' AND g.grant_id IS NOT NULL AND pickup_ineligible(m.id) IS NULL
   AND NOT EXISTS(SELECT 1 FROM pickup_assignments a WHERE a.item=m.id AND (a.state<>'ended' OR a.grant_id=g.grant_id))
 ORDER BY m.created_at,m.id
$$;

-- Fences a native write: refused unless this engine owns pickup under the generation the caller read and, for a new
-- dispatch (p_on), pickup is on. A pass that read "on" before a pause or an off reserves and issues nothing after it.
CREATE FUNCTION pickup_fenced(p_generation integer,p_on boolean) RETURNS pickup_control LANGUAGE plpgsql AS $$
DECLARE k pickup_control;
BEGIN
 SELECT * INTO STRICT k FROM pickup_control FOR SHARE;
 IF k.owner<>'native' OR k.generation<>p_generation OR p_on AND k.mode<>'on' THEN
   RAISE EXCEPTION 'Native pickup does not dispatch under generation % now (owner %, generation %, %)',p_generation,k.owner,k.generation,k.mode
     USING ERRCODE='22023';
 END IF;
 RETURN k;
END $$;

-- Changes the owner or the mode, under the generation the caller read. The owner changes only while paused and stays
-- paused, which moves the generation on; it becomes native only with a Projects board and a T3 connection configured
-- and no legacy writer enabled. Turning native pickup on checks the legacy writers again.
CREATE FUNCTION pickup_switch(p_principal uuid,p_owner text,p_mode text,p_expected integer,p_reason text) RETURNS pickup_control
LANGUAGE plpgsql AS $$
DECLARE k pickup_control; writers text; was text;
BEGIN
 IF p_owner NOT IN ('legacy','native') OR p_mode NOT IN ('off','paused','on') THEN
   RAISE EXCEPTION 'owner is legacy or native, mode off, paused or on' USING ERRCODE='22023';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-projects-pickup',0));
 SELECT * INTO STRICT k FROM pickup_control FOR UPDATE;
 IF k.generation<>p_expected THEN
   RAISE EXCEPTION 'Pickup control changed (generation % now): read it again',k.generation USING ERRCODE='22023';
 END IF;
 SELECT string_agg(name,', ') INTO writers FROM pickup_legacy_writers() WHERE enabled;
 IF p_owner<>k.owner THEN
   IF k.mode<>'paused' OR p_mode<>'paused' THEN
     RAISE EXCEPTION 'Pause pickup everywhere before the owner changes, and keep it paused across the switch' USING ERRCODE='22023';
   END IF;
   IF p_owner='native' AND (k.board IS NULL OR k.connection_id IS NULL) THEN
     RAISE EXCEPTION 'Configure the Projects board and the T3 connection before native pickup owns dispatch' USING ERRCODE='22023';
   END IF;
   -- A ticket native pickup launched whose worker has not shown up yet looks unclaimed to an outside dispatcher, which
   -- would launch it again: each is bound, ends, or is released by a person first.
   IF p_owner='legacy' AND EXISTS(SELECT 1 FROM pickup_assignments WHERE source='native' AND state IN ('reserved','launched','held')) THEN
     RAISE EXCEPTION 'Native pickup has launches whose workers are not bound yet; bind or release them (pickup status) before the owner changes'
       USING ERRCODE='22023';
   END IF;
 END IF;
 IF p_owner='native' AND writers IS NOT NULL AND (p_owner<>k.owner OR p_mode='on') THEN
   RAISE EXCEPTION 'Legacy pickup writers are still enabled: %',writers USING ERRCODE='22023';
 END IF;
 was:=k.owner;
 UPDATE pickup_control SET owner=p_owner,mode=p_mode,generation=generation+(CASE WHEN p_owner<>k.owner THEN 1 ELSE 0 END),
   changed_by=p_principal,changed_at=now(),reason=left(nullif(btrim(p_reason),''),300) RETURNING * INTO k;
 INSERT INTO pickup_events(principal_id,event,owner,generation,mode,reason,detail)
 VALUES(p_principal,CASE WHEN p_owner<>was THEN 'switched' ELSE 'mode' END,k.owner,k.generation,k.mode,k.reason,
   jsonb_build_object('from',was));
 RETURN k;
END $$;

-- The claim guard. A T3 pickup claim ("T3 pickup/<grant>/<worker> - <agent>") is made only for the grant in force on
-- an unassigned item that waits on nothing and is no milestone; under a native owner only for an assignment Rhythm
-- dispatched, and never by another worker than the one that first claimed it. The claim then assigns the item to its
-- worker and binds the assignment to this claim's generation. While an installation's own guard is enabled, it decides.
CREATE FUNCTION pickup_claim_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE k pickup_control; g uuid; worker text; w memory_work; m memories; a pickup_assignments;
BEGIN
 IF TG_OP='UPDATE' AND OLD.claim_id=NEW.claim_id THEN RETURN NEW; END IF;
 IF EXISTS(SELECT 1 FROM pickup_legacy_writers() x WHERE x.name='rhythm_projects_pickup_claim' AND x.enabled) THEN RETURN NEW; END IF;
 IF NEW.label !~ '^T3 pickup/[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}/.+ - [a-z][a-z0-9-]{0,39}$' THEN
   RAISE EXCEPTION 'A T3 pickup claim needs its current approval and worker label';
 END IF;
 g:=split_part(NEW.label,'/',2)::uuid;
 worker:=substr(NEW.label,48);
 SELECT * INTO STRICT k FROM pickup_control;
 SELECT * INTO m FROM memories WHERE id=NEW.memory_id;
 SELECT * INTO STRICT w FROM memory_work WHERE memory_id=NEW.memory_id;
 -- Unassigned, or assigned to this same worker (its claim ran out and it claims again); never another's.
 IF pickup_current_grant(NEW.memory_id) IS DISTINCT FROM g OR w.assignee_person IS NOT NULL
   OR w.assignee_label IS NOT NULL AND w.assignee_label IS DISTINCT FROM worker
   OR EXISTS(SELECT 1 FROM memory_work_waiting(NEW.memory_id)) OR pickup_milestone(w.work_type,m.tags,m.content) THEN
   RAISE EXCEPTION 'Pickup changed, was withdrawn, or is blocked. Refresh the queue';
 END IF;
 SELECT * INTO a FROM pickup_assignments x WHERE x.item=NEW.memory_id AND x.grant_id=g AND x.state<>'ended' FOR UPDATE;
 IF k.owner='native' AND a.id IS NULL THEN
   RAISE EXCEPTION 'Rhythm did not dispatch this work under that approval. Ask the project lead';
 END IF;
 IF a.id IS NOT NULL AND a.holder IS NOT NULL AND a.holder<>worker THEN
   RAISE EXCEPTION 'This work was dispatched to %; another worker cannot take it over',a.holder USING ERRCODE='22023',HINT='claimed';
 END IF;
 PERFORM update_memory_work(NEW.claimed_by,NEW.memory_id,jsonb_build_object('assignee',worker,'claim',NEW.claim_id),NULL,NEW.channel,NEW.client);
 IF a.id IS NOT NULL THEN
   UPDATE pickup_assignments SET holder=worker,claimed_at=NEW.claimed_at,updated_at=now() WHERE id=a.id;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER pickup_claim_guard AFTER INSERT OR UPDATE OF claim_id ON memory_work_claims
 FOR EACH ROW WHEN (NEW.label LIKE 'T3 pickup/%') EXECUTE FUNCTION pickup_claim_guard();

-- Renews the live claim of one bound assignment, as the native owner under the generation read, once the engine has
-- observed its worker running. Refused (with the reason, nothing changed): a fenced owner, an assignment no longer
-- bound, a grant withdrawn, no live claim of that worker under that grant, a claim of another generation (a changed
-- holder is never taken over), work that now waits on another item. A claim with more than 75 minutes left is fresh.
-- An expired claim is never brought back: the worker claims again itself.
CREATE FUNCTION pickup_renew(p_principal uuid,p_generation integer,p_assignment uuid) RETURNS text
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k pickup_control; a pickup_assignments; c memory_work_claims; w memory_work;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Renewing pickup claims is not available to this login' USING ERRCODE='42501';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-projects-pickup',0));
 SELECT * INTO STRICT k FROM pickup_control FOR SHARE;
 IF k.owner<>'native' OR k.generation<>p_generation OR k.mode='off' THEN RETURN 'fenced'; END IF;
 SELECT * INTO a FROM pickup_assignments WHERE id=p_assignment FOR UPDATE;
 IF a.id IS NULL OR a.state<>'bound' THEN RETURN 'unbound'; END IF;
 IF pickup_current_grant(a.item) IS DISTINCT FROM a.grant_id THEN RETURN 'withdrawn'; END IF;
 SELECT * INTO w FROM memory_work WHERE memory_id=a.item;
 SELECT x.* INTO c FROM memory_work_claims x JOIN memories m ON m.id=x.memory_id
  WHERE x.memory_id=a.item AND m.hold IS NULL AND memory_work_listed(a.item) AND w.state='active'
    AND w.assignee_person IS NULL AND w.assignee_label IS NOT NULL
    AND x.label='T3 pickup/'||a.grant_id::text||'/'||w.assignee_label AND x.expires_at>clock_timestamp()
  FOR UPDATE OF x SKIP LOCKED;
 IF c.memory_id IS NULL THEN RETURN 'no_claim'; END IF;
 IF a.holder IS DISTINCT FROM w.assignee_label OR a.claimed_at IS DISTINCT FROM c.claimed_at THEN RETURN 'changed_holder'; END IF;
 IF EXISTS(SELECT 1 FROM memory_work_waiting(a.item)) THEN RETURN 'blocked'; END IF;
 IF c.expires_at>now()+interval '75 minutes' THEN RETURN 'fresh'; END IF;
 UPDATE memory_work_claims SET renewed_at=now(),expires_at=now()+make_interval(mins=>memory_work_claim_minutes())
  WHERE memory_id=a.item AND claim_id=c.claim_id;
 UPDATE pickup_assignments SET renewed_at=now(),updated_at=now() WHERE id=a.id;
 RETURN 'renewed';
END $$;

DO $$
BEGIN
 EXECUTE format('ALTER FUNCTION pickup_renew(uuid,integer,uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION pickup_renew(uuid,integer,uuid) FROM PUBLIC;
