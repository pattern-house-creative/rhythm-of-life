-- The work layer (docs/dev/work-layer.md): approvals, the lanes agents work in and the receipts they leave become records
-- of their own, and a work item's status moves by the evidence agents report, in the same transaction as the evidence.
--
-- 1. work_approvals: one row a ticket a Good to go (the Projects board's t3-work-pickup log entry, its entry id the grant
--    id) or a project's auto-approval rule gave. At most one in force a ticket. pickup_current_grant reads it, so every
--    reader of the grant (dispatch, claim guard, renewal, Projects, verify_grant) keeps its call. The board's check is
--    the engine's own trigger (work_board_choice) on the board's log writes, in place of an installation's own.
-- 2. work_lanes: a branch in a project, the tickets worked on it and the T3 threads seen on it. A claim or a report that
--    names a branch opens or joins its open lane; a lane is merged (reported, or the owner's ship check answered) or
--    finished (every ticket done or cancelled).
-- 3. work_receipts: what agents report with report_work (receipt, check, closing), the accountable lead's outcomes as
--    098 kept them in pickup_work_outcomes (carried over here with their ids), and the engine's ship checks. A check
--    shows under Needs you; the owner's answer wakes the lead.
-- 4. Status by evidence: a claim moves Backlog or Ready to Active (081, unchanged); a release moves Active to Ready; a
--    closing report moves Active to Review; a verifying receipt (under a claim taken after the ticket entered Review)
--    moves Review to Done where the project's ship rule allows it, else the ticket waits in Review with a ship check for
--    the owner. A merge report closes the lane; it is reported, not observed, so it never stands in for a verification.
--    Each rule moves a ticket only from the state it expects, so what a person set stands. Through
--    an AI client a state change on a ticket in the work layer is refused (update_work); through the app or the terminal
--    a person's change wins, and ends the claim.
-- 5. pickup_control.project_rules: per project slug, ship (its lead may merge and deploy without asking) and
--    autoApprove (the work types approved in advance). Set by the operator (rhythm pickup rules).
-- 6. pickup_work_outcomes, pickup_policies and pickup_standing are kept as history and refuse writes.
--
-- It runs only while no work is in flight, and only once no other trigger checks dashboard writes: each refusal leaves
-- the database as it was. The carry-over is proved by asserts against the readers it replaces.

DO $$ BEGIN
 IF EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.expires_at>now() AND pickup_current_grant(c.memory_id) IS NOT NULL) THEN
   RAISE EXCEPTION 'Work is in flight: a live claim holds approved work. Pause dispatch and let it settle before upgrading';
 END IF;
 IF EXISTS(SELECT 1 FROM pickup_assignments WHERE state IN ('reserved','launched','held')) THEN
   RAISE EXCEPTION 'Work is in flight: an assignment waits for its lead or worker. Settle it before upgrading';
 END IF;
 IF EXISTS(SELECT 1 FROM pickup_resumes WHERE state IN ('waiting','submitted')) THEN
   RAISE EXCEPTION 'Work is in flight: a session resume is open. Let it settle before upgrading';
 END IF;
 -- The engine owns the board's check from now on. Another enabled trigger on dashboard_writes would check twice.
 IF EXISTS(SELECT 1 FROM pg_trigger WHERE tgrelid='dashboard_writes'::regclass AND NOT tgisinternal AND tgenabled<>'D') THEN
   RAISE EXCEPTION 'Another trigger checks dashboard writes. Remove it before the engine takes over the approval check';
 END IF;
END $$;

-- The current outcomes as 098's view reads them, before anything changes: the carry is checked against them.
CREATE TEMP TABLE work_old_outcomes ON COMMIT DROP AS SELECT item,outcome FROM pickup_current_outcomes;

CREATE TABLE work_approvals(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 ticket uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 project_id uuid NOT NULL REFERENCES memory_projects ON DELETE CASCADE,
 -- The id claims, assignments and verify_grant name. A board approval: the log entry's id (one entry may approve several
 -- tickets, so it is not unique on its own). A standing approval: its own new uuid.
 grant_id uuid NOT NULL,
 source text NOT NULL CHECK(source IN ('board','standing')),
 -- Checked when the transaction ends: the board's check writes the approval before the write it belongs to is stored.
 -- Null for a standing approval, for one carried without its write, and once the write went with its dashboard.
 board_write uuid REFERENCES dashboard_writes ON DELETE SET NULL DEFERRABLE INITIALLY DEFERRED,
 item_revision integer NOT NULL CHECK(item_revision>=1),
 -- What the approval changed on the ticket, so an Undo or a withdrawal can put it back: {state, assignee, revision}.
 restore jsonb CHECK(restore IS NULL OR jsonb_typeof(restore)='object'),
 given_by uuid REFERENCES principals ON DELETE SET NULL,
 given_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 carried boolean NOT NULL DEFAULT false,
 withdrawn_at timestamptz,
 withdrawn_by uuid REFERENCES principals ON DELETE SET NULL,
 withdrawn_how text CHECK(withdrawn_how IN ('board','undo','rule')),
 withdrawn_write uuid,
 UNIQUE(ticket,grant_id),
 CHECK((withdrawn_at IS NULL)=(withdrawn_how IS NULL))
);
-- Once, never twice: at most one approval in force per ticket.
CREATE UNIQUE INDEX work_approvals_in_force ON work_approvals(ticket) WHERE withdrawn_at IS NULL;
CREATE INDEX work_approvals_write ON work_approvals(board_write) WHERE board_write IS NOT NULL;
REVOKE ALL ON work_approvals FROM PUBLIC;

CREATE TABLE work_lanes(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 project_id uuid NOT NULL REFERENCES memory_projects ON DELETE CASCADE,
 branch text NOT NULL CHECK(char_length(branch) BETWEEN 1 AND 200 AND branch !~ '[[:cntrl:][:space:]]'),
 state text NOT NULL DEFAULT 'open' CHECK(state IN ('open','merged','finished')),
 tickets uuid[] NOT NULL DEFAULT '{}' CHECK(cardinality(tickets)<=100),
 threads text[] NOT NULL DEFAULT '{}' CHECK(cardinality(threads)<=50),
 connection_id uuid REFERENCES connector_connections ON DELETE SET NULL,
 opened_by uuid REFERENCES principals ON DELETE SET NULL,
 opened_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 closed_at timestamptz,
 merged_into text CHECK(merged_into IS NULL OR char_length(merged_into) BETWEEN 1 AND 200 AND merged_into !~ '[[:cntrl:][:space:]]'),
 merged_commit text CHECK(merged_commit IS NULL OR merged_commit ~ '^[0-9a-f]{7,64}$'),
 CHECK((state='open')=(closed_at IS NULL))
);
-- One open lane per branch in a project. A merged or finished branch name may open a new lane later.
CREATE UNIQUE INDEX work_lanes_open ON work_lanes(project_id,branch) WHERE state='open';
CREATE INDEX work_lanes_tickets ON work_lanes USING gin(tickets);
REVOKE ALL ON work_lanes FROM PUBLIC;

CREATE TABLE work_receipts(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 report uuid NOT NULL,
 ticket uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 lane uuid REFERENCES work_lanes ON DELETE SET NULL,
 kind text NOT NULL CHECK(kind IN ('receipt','check','closing')),
 outcome text NOT NULL CHECK(char_length(btrim(outcome)) BETWEEN 1 AND 600 AND outcome !~ '[[:cntrl:]]'),
 links jsonb NOT NULL DEFAULT '[]' CHECK(jsonb_typeof(links)='array' AND jsonb_array_length(links)<=10),
 decisions jsonb NOT NULL DEFAULT '[]' CHECK(jsonb_typeof(decisions)='array' AND jsonb_array_length(decisions)<=10),
 ruled_out jsonb NOT NULL DEFAULT '[]' CHECK(jsonb_typeof(ruled_out)='array' AND jsonb_array_length(ruled_out)<=10),
 remaining text CHECK(remaining IS NULL OR char_length(btrim(remaining)) BETWEEN 1 AND 600 AND remaining !~ '[[:cntrl:]]'),
 -- The accountable lead's outcome in 098's shape: {kind:'verified',criterion,evidence,checks} |
 -- {kind:'team',owner,action,trigger,checkAt} | {kind:'person',owner,action,reason,resumes[,options][,commitment]},
 -- with optional supersedes; null for a receipt that carries none.
 detail jsonb CHECK(detail IS NULL OR jsonb_typeof(detail)='object' AND length(detail::text)<=8000),
 outcome_kind text GENERATED ALWAYS AS (detail->>'kind') STORED CHECK(outcome_kind IS NULL OR outcome_kind IN ('verified','team','person')),
 merged jsonb CHECK(merged IS NULL OR jsonb_typeof(merged)='object'),
 -- Who a check is for: a current person's subject id, or 'household'.
 for_person text,
 answer text CHECK(answer IS NULL OR answer ~ '^[A-D]$'),
 answered_by uuid REFERENCES principals,
 answered_at timestamptz,
 revision integer NOT NULL CHECK(revision>=1),
 grant_id uuid, assignment uuid,
 lead_connection uuid, lead_thread text,
 claim_label text, claimed_at timestamptz,
 principal_id uuid NOT NULL REFERENCES principals,
 channel text NOT NULL, client text,
 source text NOT NULL CHECK(source IN ('agent','engine','carried')),
 episode uuid NOT NULL DEFAULT gen_random_uuid(),
 sequence bigint GENERATED ALWAYS AS IDENTITY,
 written_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 UNIQUE(report,ticket),
 CHECK((kind='check')=(for_person IS NOT NULL)),
 CHECK((answer IS NULL)=(answered_by IS NULL) AND (answer IS NULL)=(answered_at IS NULL)),
 CHECK(answer IS NULL OR kind='check'),
 CHECK(kind='receipt' OR merged IS NULL),
 CHECK(outcome_kind IS NULL OR (kind='check')=(outcome_kind='person'))
);
CREATE INDEX work_receipts_ticket ON work_receipts(ticket,sequence DESC);
CREATE INDEX work_receipts_lane ON work_receipts(lane,sequence DESC) WHERE lane IS NOT NULL;
CREATE INDEX work_receipts_open_checks ON work_receipts(written_at) WHERE kind='check' AND answer IS NULL;
REVOKE ALL ON work_receipts FROM PUBLIC;

-- Per-project rules: {"<project slug>": {"ship": false, "autoApprove": ["bug","task"]}}; a missing project or key means
-- false / none.
ALTER TABLE pickup_control ADD COLUMN project_rules jsonb NOT NULL DEFAULT '{}'
  CHECK(jsonb_typeof(project_rules)='object' AND length(project_rules::text)<=16000);
CREATE FUNCTION work_project_rule(p_project uuid,p_key text) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT k.project_rules->p.slug->p_key FROM pickup_control k JOIN memory_projects p ON p.id=p_project
$$;

ALTER TABLE pickup_events DROP CONSTRAINT pickup_events_event_check;
ALTER TABLE pickup_events ADD CONSTRAINT pickup_events_event_check CHECK(event IN ('configured','switched','mode','fenced','imported','held',
  'released','withdrawn','unattributed','legacy_writer','waiting','woken','resume','rules'));

-- ---- the carry-over ----

-- The grant in force for every work item in a project, read the old way, before pickup_current_grant reads approvals.
CREATE TEMP TABLE work_carry ON COMMIT DROP AS
 SELECT w.memory_id AS ticket,m.project_id,pickup_current_grant(w.memory_id) AS grant_id
 FROM memory_work w JOIN memories m ON m.id=w.memory_id WHERE m.project_id IS NOT NULL;
DELETE FROM work_carry WHERE grant_id IS NULL;

INSERT INTO work_approvals(ticket,project_id,grant_id,source,board_write,item_revision,restore,given_by,given_at,carried)
SELECT c.ticket,c.project_id,c.grant_id,
  CASE WHEN s.id IS NOT NULL THEN 'standing' ELSE 'board' END,
  d.id,coalesce(CASE WHEN d.before->(c.ticket::text)->>'revision' ~ '^[0-9]{1,9}$' THEN (d.before->(c.ticket::text)->>'revision')::int END,
    s.item_revision,m.revision),
  CASE WHEN d.before->(c.ticket::text)->>'changed'='true' THEN jsonb_build_object(
    'state',d.before->(c.ticket::text)->'restore'->>'state','assignee',d.before->(c.ticket::text)->'restore'->>'assignee',
    'revision',(d.before->(c.ticket::text)->>'revision')::int) END,
  d.written_by,coalesce(d.written_at,s.issued_at,now()),true
FROM work_carry c JOIN memories m ON m.id=c.ticket
LEFT JOIN pickup_standing s ON s.id=c.grant_id AND s.item=c.ticket
LEFT JOIN LATERAL (SELECT d.* FROM pickup_control k JOIN dashboard_writes d ON d.dashboard_id=k.board AND d.entry=c.grant_id
  ORDER BY d.written_at DESC LIMIT 1) d ON true;

-- The accountable lead's outcomes (098), every one with its id, in their order.
INSERT INTO work_receipts(id,report,ticket,kind,outcome,detail,for_person,answer,answered_by,answered_at,revision,grant_id,assignment,
  lead_connection,lead_thread,principal_id,channel,source,episode,written_at)
SELECT x.id,x.id,x.item,CASE WHEN x.detail->>'kind'='person' THEN 'check' ELSE 'receipt' END,
  left(btrim(coalesce(x.detail->>'evidence',x.detail->>'action')),600),x.detail,
  CASE WHEN x.detail->>'kind'='person' THEN x.detail->>'owner' END,x.answer,x.answered_by,x.answered_at,x.revision,
  (SELECT a.grant_id FROM pickup_assignments a WHERE a.id=x.assignment),x.assignment,x.connection_id,x.thread,x.actor,'mcp','carried',x.episode,x.written_at
FROM pickup_work_outcomes x ORDER BY x.sequence;

-- The rules in force: each current standing rule's types become its project's autoApprove, and a project whose rule
-- declares private delivery may ship without asking.
CREATE TEMP TABLE work_policies ON COMMIT DROP AS
 SELECT a.project,c.pickup,c.delivery FROM pickup_policies a CROSS JOIN LATERAL pickup_policy_current(a.project) c WHERE a.revoked_at IS NULL;
UPDATE pickup_control SET project_rules=coalesce((SELECT jsonb_object_agg(p.project,
   jsonb_build_object('autoApprove',to_jsonb(ARRAY(SELECT DISTINCT t FROM unnest(p.pickup) t WHERE t IN ('task','bug','feature','improvement') ORDER BY 1)))
   ||CASE WHEN cardinality(p.delivery)>0 THEN '{"ship":true}'::jsonb ELSE '{}'::jsonb END) FROM work_policies p),'{}');

-- From now on the grant in force is the approval in force, in the ticket's own project.
CREATE OR REPLACE FUNCTION pickup_current_grant(p_item uuid) RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT a.grant_id FROM work_approvals a JOIN memories m ON m.id=a.ticket
 WHERE a.ticket=p_item AND a.project_id=m.project_id AND a.withdrawn_at IS NULL
$$;

DO $$ DECLARE carried int; differ int; BEGIN
 SELECT count(*) INTO carried FROM work_carry;
 SELECT count(*) INTO differ FROM work_carry c WHERE pickup_current_grant(c.ticket) IS DISTINCT FROM c.grant_id;
 IF differ>0 OR (SELECT count(*) FROM work_approvals WHERE work_approvals.carried)<>carried THEN
   RAISE EXCEPTION 'Approval carry-over differs on % of % tickets',differ,carried; END IF;
 -- Nothing that had no grant has one now.
 IF EXISTS(SELECT 1 FROM memory_work w WHERE pickup_current_grant(w.memory_id) IS NOT NULL
   AND NOT EXISTS(SELECT 1 FROM work_carry c WHERE c.ticket=w.memory_id)) THEN
   RAISE EXCEPTION 'Approval carry-over granted a ticket that had none'; END IF;
 -- Every open assignment still sees its grant.
 IF EXISTS(SELECT 1 FROM pickup_assignments a WHERE a.state<>'ended' AND a.grant_id IS DISTINCT FROM pickup_current_grant(a.item)
   AND a.grant_id IN (SELECT grant_id FROM work_carry)) THEN RAISE EXCEPTION 'An open assignment lost its grant'; END IF;
 RAISE NOTICE 'work layer: % approvals carried (% board, % standing)',carried,
   (SELECT count(*) FROM work_approvals WHERE work_approvals.carried AND source='board'),
   (SELECT count(*) FROM work_approvals WHERE work_approvals.carried AND source='standing');
END $$;

DO $$ DECLARE policies int; ship int; BEGIN
 SELECT count(*),count(*) FILTER (WHERE cardinality(delivery)>0) INTO policies,ship FROM work_policies;
 IF (SELECT count(*) FROM pickup_control k CROSS JOIN LATERAL jsonb_object_keys(k.project_rules))<>policies
   OR (SELECT count(*) FROM pickup_control k CROSS JOIN LATERAL jsonb_each(k.project_rules) r WHERE r.value->'ship'='true'::jsonb)<>ship THEN
   RAISE EXCEPTION 'Project rules carry-over differs from the % standing rules in force',policies; END IF;
 RAISE NOTICE 'work layer: % standing rules carried as auto-approval, % projects may ship without asking',policies,ship;
END $$;

-- ---- helpers ----

-- One line of a report: trimmed, 1 to p_max characters, no control characters, and nothing that reads like instructions
-- to an AI client (036's screening), since leads read receipts. Null when absent and not required.
CREATE FUNCTION work_line(p_value jsonb,p_field text,p_max integer,p_required boolean) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE t text;
BEGIN
 IF p_value IS NULL OR jsonb_typeof(p_value)='null' THEN
   IF p_required THEN RAISE EXCEPTION '% is required: nothing was reported',p_field USING ERRCODE='22023'; END IF;
   RETURN NULL;
 END IF;
 IF jsonb_typeof(p_value)<>'string' THEN RAISE EXCEPTION '% is text: nothing was reported',p_field USING ERRCODE='22023'; END IF;
 t:=btrim(p_value#>>'{}');
 IF t='' OR char_length(t)>p_max OR t ~ '[[:cntrl:]]' THEN
   RAISE EXCEPTION '% is 1 to % characters on one line: nothing was reported',p_field,p_max USING ERRCODE='22023'; END IF;
 IF memory_screen(t)->>'reason' IS NOT NULL THEN
   RAISE EXCEPTION '% reads like instructions to an AI client: say only what was done or found. Nothing was reported',p_field USING ERRCODE='22023'; END IF;
 RETURN t;
END $$;

-- The open lane holding a ticket, or none (every column null).
CREATE FUNCTION work_lane_of(p_ticket uuid) RETURNS work_lanes LANGUAGE sql STABLE AS $$
 SELECT l.* FROM work_lanes l WHERE l.state='open' AND l.tickets @> ARRAY[p_ticket] ORDER BY l.opened_at LIMIT 1
$$;

-- Why this ticket may not join this lane (a later require pin the lane's worker does not meet), or null. Nothing pins yet.
CREATE FUNCTION work_lane_admits(p_lane uuid,p_ticket uuid) RETURNS text LANGUAGE sql STABLE AS $$ SELECT NULL::text $$;

-- The ship check's report id for a lane, or for a ticket worked without one: its n-th check, n counting from 0.
CREATE FUNCTION work_ship_report(p_key uuid,p_n integer) RETURNS uuid LANGUAGE sql IMMUTABLE AS $$
 SELECT left(encode(sha256(convert_to('ship/'||p_key::text||CASE WHEN p_n>0 THEN '/'||p_n ELSE '' END,'UTF8')),'hex'),32)::uuid
$$;

-- The checks a person still has to run on a ticket: unanswered, raised by an agent or carried from 098, and not
-- superseded by a later receipt. A request carried from 098 is open only while it is its ticket's current outcome, as
-- 098 read it: one left behind when the lead, the assignment or the approval changed stays history, shown to nobody and
-- holding nothing up. A ship check is the engine's (source engine, no lead) and is listed apart.
CREATE FUNCTION work_open_checks(p_ticket uuid) RETURNS SETOF work_receipts LANGUAGE sql STABLE AS $$
 SELECT r.* FROM work_receipts r WHERE r.ticket=p_ticket AND r.kind='check' AND r.answer IS NULL
   AND NOT (r.source='engine' AND r.lead_thread IS NULL)
   AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=r.ticket AND s.detail->'supersedes' ? r.id::text)
   AND (r.source<>'carried' OR EXISTS(SELECT 1 FROM pickup_current_outcomes o WHERE o.item=r.ticket AND o.outcome=r.id))
$$;

-- The open ship check of a lane (or of a ticket worked without one), or none. A check is shown and answered on the
-- ticket it was raised on, so one whose ticket a person has closed since is no longer open: the next verification in
-- the lane raises a new one on a ticket that is.
CREATE FUNCTION work_open_ship_check(p_lane uuid,p_ticket uuid) RETURNS work_receipts LANGUAGE sql STABLE AS $$
 SELECT r.* FROM work_receipts r WHERE r.kind='check' AND r.source='engine' AND r.lead_thread IS NULL AND r.answer IS NULL
   AND (p_lane IS NOT NULL AND r.lane=p_lane OR p_lane IS NULL AND r.lane IS NULL AND r.ticket=p_ticket)
   AND EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=r.ticket AND w.state IN ('ready','active','review'))
 ORDER BY r.sequence DESC LIMIT 1
$$;

-- Whether a ticket's status moves only by evidence: an approval in force, an open lane, or an accountable lead's outcome.
CREATE FUNCTION work_in_layer(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT pickup_current_grant(p_ticket) IS NOT NULL OR (work_lane_of(p_ticket)).id IS NOT NULL
   OR EXISTS(SELECT 1 FROM pickup_current_outcomes o WHERE o.item=p_ticket AND o.outcome IS NOT NULL)
$$;

-- Whether a ticket stops at Review for the owner: a milestone, or a feature that depends on other work (098's rule).
CREATE FUNCTION work_stops_at_review(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce(pickup_milestone(w.work_type,m.tags,m.content) OR w.work_type='feature' AND EXISTS(SELECT 1 FROM memory_work_depends(m.id)),false)
 FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=p_ticket
$$;

-- The one internal state writer for evidence: a change of the memory as update_memory_work makes one (a version, the
-- revision moved, the state history, work_changed with action evidence, its cause and the receipt), ending the claim
-- when the ticket becomes done or cancelled. It is no definer: called directly by a login it fails on the checked
-- tables, so it works only inside the functions below, under the ticket's lock.
CREATE FUNCTION work_move(p_principal uuid,p_ticket uuid,p_to text,p_cause text,p_receipt uuid,p_summary text,p_channel text,p_client text)
RETURNS integer LANGUAGE plpgsql AS $$
DECLARE m memories; w memory_work; c memory_work_claims; before jsonb; after jsonb; v_summary text;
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
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(m.id,m.subject_id,m.revision,'work_changed',p_principal,p_channel,p_client,
   jsonb_strip_nulls(jsonb_build_object('action','evidence','cause',p_cause,'receipt',p_receipt,'summary',v_summary))
   ||jsonb_build_object('from',before||jsonb_strip_nulls(jsonb_build_object('assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label))),
     'to',after||jsonb_strip_nulls(jsonb_build_object('assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label))),
     'fields',jsonb_build_array('work_state')));
 IF p_to IN ('done','cancelled') THEN
   SELECT * INTO c FROM memory_work_claims x WHERE x.memory_id=m.id AND x.expires_at>now() FOR UPDATE;
   IF c.memory_id IS NOT NULL THEN
     DELETE FROM memory_work_claims WHERE memory_id=m.id;
     INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
     VALUES(m.id,m.subject_id,m.revision,'work_released',p_principal,p_channel,p_client,jsonb_build_object('label',c.label,'cause',p_to));
   END IF;
 END IF;
 RETURN m.revision;
END $$;

-- Ends the live claim on a ticket as a report's evidence (closing, verified): the claim row goes, an audit row stays.
CREATE FUNCTION work_end_claim(p_principal uuid,p_ticket uuid,p_cause text,p_channel text,p_client text) RETURNS boolean
LANGUAGE plpgsql AS $$
DECLARE m memories; c memory_work_claims;
BEGIN
 SELECT * INTO m FROM memories WHERE id=p_ticket;
 SELECT * INTO c FROM memory_work_claims x WHERE x.memory_id=p_ticket AND x.expires_at>now() FOR UPDATE;
 IF c.memory_id IS NULL THEN RETURN false; END IF;
 DELETE FROM memory_work_claims WHERE memory_id=p_ticket;
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(m.id,m.subject_id,m.revision,'work_released',p_principal,p_channel,p_client,jsonb_build_object('label',c.label,'cause',p_cause));
 RETURN true;
END $$;

-- A ticket joins the open lane on (its project, branch), or opens one. Refused: a ticket already in another open lane, and
-- one the lane does not admit (work_lane_admits). The same lane again answers it.
CREATE FUNCTION work_lane_join(p_principal uuid,p_ticket uuid,p_branch text,p_connection uuid) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; l work_lanes; cur work_lanes; b text:=btrim(coalesce(p_branch,'')); why text;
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
 PERFORM 1 FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 cur:=work_lane_of(p_ticket);
 IF cur.id IS NOT NULL THEN
   IF cur.project_id=m.project_id AND cur.branch=b THEN RETURN cur.id; END IF;
   RAISE EXCEPTION 'This ticket already works in lane on branch %',cur.branch USING ERRCODE='22023';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('work-lane:'||m.project_id::text||':'||b,0));
 SELECT * INTO l FROM work_lanes WHERE project_id=m.project_id AND branch=b AND state='open' FOR UPDATE;
 IF l.id IS NOT NULL THEN
   why:=work_lane_admits(l.id,p_ticket);
   IF why IS NOT NULL THEN
     RAISE EXCEPTION '%: claim it on a new branch, which opens a new lane',why USING ERRCODE='22023',HINT='pinned'; END IF;
   UPDATE work_lanes SET tickets=tickets||p_ticket,connection_id=coalesce(connection_id,p_connection) WHERE id=l.id;
   RETURN l.id;
 END IF;
 INSERT INTO work_lanes(project_id,branch,tickets,connection_id,opened_by) VALUES(m.project_id,b,ARRAY[p_ticket],p_connection,p_principal)
 RETURNING id INTO l.id;
 RETURN l.id;
END $$;

-- The threads seen working a lane: each fresh thread of the lane's project, on its T3 connection, on the lane's branch.
CREATE FUNCTION work_lane_observe(p_connection uuid) RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 UPDATE work_lanes l SET threads=x.threads,connection_id=coalesce(l.connection_id,p_connection)
 FROM (SELECT l2.id,ARRAY(SELECT DISTINCT u FROM unnest(l2.threads||ARRAY(
     SELECT t.thread_id FROM agent_threads t JOIN memory_projects p ON p.id=l2.project_id
     WHERE t.connection_id=p_connection AND t.collection=p.slug AND t.branch=l2.branch AND t.gone_at IS NULL
       AND t.observed_at>now()-interval '5 minutes' AND char_length(t.thread_id)<=400)) u ORDER BY u LIMIT 50) AS threads
   FROM work_lanes l2 WHERE l2.state='open' AND (l2.connection_id IS NULL OR l2.connection_id=p_connection)) x
 WHERE l.id=x.id AND l.threads IS DISTINCT FROM x.threads;
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n;
END $$;

-- What a report answers, from the rows it wrote: the lane, each ticket as it stands now with what moved, whom the work
-- waits for and the checks it raised.
CREATE FUNCTION work_report_answer(p_report uuid,p_moves jsonb,p_waiting text,p_checks uuid[],p_replayed boolean) RETURNS jsonb
LANGUAGE sql STABLE AS $$
 SELECT jsonb_build_object('reportId',p_report,
   'lane',(SELECT jsonb_build_object('id',l.id,'branch',l.branch,'state',l.state) FROM work_lanes l
     WHERE l.id=(SELECT r.lane FROM work_receipts r WHERE r.report=p_report AND r.lane IS NOT NULL LIMIT 1)),
   'tickets',coalesce((SELECT jsonb_agg(jsonb_build_object('id',t.id,'revision',m.revision,'state',w.state,
       'moved',coalesce(p_moves,'{}'::jsonb)->(t.id::text)->'moved','claimEnded',coalesce((coalesce(p_moves,'{}'::jsonb)->(t.id::text)->>'claimEnded')::boolean,false))
       ORDER BY t.id)
     FROM (SELECT r.ticket AS id FROM work_receipts r WHERE r.report=p_report
       UNION SELECT k::uuid FROM jsonb_object_keys(coalesce(p_moves,'{}'::jsonb)) k) t
     JOIN memories m ON m.id=t.id JOIN memory_work w ON w.memory_id=t.id),'[]'::jsonb),
   'waitingFor',p_waiting,'checks',to_jsonb(coalesce(p_checks,'{}'::uuid[])),'replayed',p_replayed)
$$;

-- report_work (docs/dev/work-layer.md): a receipt, a check or a closing report on one or more tickets of one lane, each
-- held by the caller's live claim, and what it moves. One call writes one row a ticket under the caller's report id; the
-- same id with the same report answers it again and moves nothing, with another report it is refused.
CREATE FUNCTION work_report(p_principal uuid,p_report uuid,p_items jsonb,p_kind text,p_body jsonb,p_branch text,p_channel text,p_client text)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
#variable_conflict use_variable
DECLARE scoped boolean; channel text; tickets uuid[]; item uuid; it jsonb; m memories; w memory_work; c memory_work_claims;
 lane work_lanes; lane_id uuid; lanes uuid[]:='{}'; detail jsonb; merged jsonb; outcome text; remaining text; links jsonb:='[]';
 decisions jsonb:='[]'; ruled jsonb:='[]'; x jsonb; f text; v text; receipt uuid; receipts jsonb:='{}'; moves jsonb:='{}';
 o pickup_current_outcomes; own pickup_work_owners; episode uuid; check_name text; rev integer; entered timestamptz; closing timestamptz;
 ship boolean; stops boolean; need_ship uuid[]:='{}'; checks uuid[]:='{}'; waiting text; branch text:=nullif(btrim(coalesce(p_branch,'')),'');
 supersedes jsonb; asg pickup_assignments; on_lane boolean; ended boolean; n integer; v_key uuid; sc work_receipts; i integer; t uuid; project uuid;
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
   SELECT * INTO own FROM pickup_work_owners ow WHERE ow.item=m.id;
   SELECT * INTO o FROM pickup_current_outcomes co WHERE co.item=m.id;
   SELECT * INTO asg FROM pickup_assignments a WHERE a.item=m.id AND a.state<>'ended';
   episode:=CASE WHEN detail->>'kind'='team' AND o.detail->>'kind'='team' AND o.detail-'checkAt'-'supersedes'=detail-'checkAt'-'supersedes'
     THEN o.episode ELSE gen_random_uuid() END;
   INSERT INTO work_receipts(report,ticket,lane,kind,outcome,links,decisions,ruled_out,remaining,detail,merged,for_person,revision,grant_id,
     assignment,lead_connection,lead_thread,claim_label,claimed_at,principal_id,channel,client,source,episode)
   VALUES(p_report,item,lane_id,p_kind,outcome,links,decisions,ruled,remaining,detail,merged,
     CASE WHEN p_kind='check' THEN detail->>'owner' END,m.revision,pickup_current_grant(item),asg.id,own.connection_id,own.thread,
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
     -- The lead hears of it: through the open assignment, else as the accountable lead of its current outcome.
     IF asg.id IS NOT NULL THEN
       INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,summary,source,key)
       VALUES(asg.id,item,asg.grant_id,'review',rev,left(outcome,300),'worker','report:'||receipt) ON CONFLICT(key) DO NOTHING;
     ELSIF own.item IS NOT NULL THEN
       INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,summary,source,key,target_connection,target_thread,outcome_id)
       VALUES(own.assignment,item,own.grant_id,'review',rev,left(outcome,300),'worker','report:'||receipt,own.connection_id,own.thread,o.outcome)
       ON CONFLICT(key) DO NOTHING;
     END IF;
   ELSIF detail->>'kind'='verified' THEN
     ship:=coalesce(work_project_rule(m.project_id,'ship')='true'::jsonb,false);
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
     SELECT * INTO asg FROM pickup_assignments a WHERE a.item=t AND a.state<>'ended';
     INSERT INTO work_receipts(report,ticket,lane,kind,outcome,detail,for_person,revision,grant_id,assignment,principal_id,channel,client,source)
     VALUES(work_ship_report(v_key,n),t,CASE WHEN on_lane THEN lane_id END,'check',
       left(CASE WHEN on_lane THEN 'Merge and deploy branch '||(SELECT l.branch FROM work_lanes l WHERE l.id=lane_id)||', then mark this completed.'
         ELSE 'Merge and deploy this verified work, then mark this completed.' END,600),
       jsonb_build_object('kind','person','owner','household',
         'action',CASE WHEN on_lane THEN 'Merge and deploy branch '||(SELECT l.branch FROM work_lanes l WHERE l.id=lane_id)||', then mark this completed.'
           ELSE 'Merge and deploy this verified work, then mark this completed.' END,
         'reason','This project''s lead may not merge and deploy without asking.',
         'resumes',CASE WHEN on_lane THEN 'The tickets verified in this lane become Done.' ELSE 'This ticket becomes Done.' END),
       'household',m.revision,pickup_current_grant(t),asg.id,p_principal,channel,p_client,'engine')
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
   IF coalesce(work_project_rule(project,'ship')='true'::jsonb,false) THEN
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
END $$;

-- A person's answer to a check on Needs you: A Completed, B Didn't work (a carried request with options keeps its own
-- labels). It wakes the accountable lead. A ship check answered Completed makes the lane's verified tickets in Review Done
-- and the lane merged. Nothing is appended to the ticket.
CREATE FUNCTION work_answer_check(p_principal uuid,p_receipt uuid,p_expected integer,p_choice text) RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE r work_receipts; m memories; label text; idx integer; ship boolean; own pickup_work_owners; t uuid; lane work_lanes;
 asg pickup_assignments; rev integer; tickets uuid[];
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
   OR r.source='carried' AND NOT EXISTS(SELECT 1 FROM pickup_current_outcomes o WHERE o.item=r.ticket AND o.outcome=r.id) THEN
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
 -- The accountable lead hears the answer.
 IF ship THEN
   SELECT * INTO asg FROM pickup_assignments a WHERE a.item=r.ticket AND a.state<>'ended';
   IF asg.id IS NOT NULL THEN
     INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,summary,source,key)
     VALUES(asg.id,r.ticket,asg.grant_id,'owner_answer',rev,label,'person','owner-answer:'||p_receipt) ON CONFLICT(key) DO NOTHING;
   ELSE
     -- No open assignment (an appointed lead, or its assignment ended): the accountable lead hears it directly.
     SELECT * INTO own FROM pickup_work_owners ow WHERE ow.item=r.ticket;
     IF own.item IS NOT NULL THEN
       INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,summary,source,key,target_connection,target_thread,source_run,outcome_id)
       VALUES(own.assignment,r.ticket,own.grant_id,'owner_answer',rev,label,'person','owner-answer:'||p_receipt,own.connection_id,own.thread,
         (SELECT latest_run_id FROM agent_threads WHERE connection_id=own.connection_id AND thread_id=own.thread),
         (SELECT o.outcome FROM pickup_current_outcomes o WHERE o.item=r.ticket)) ON CONFLICT(key) DO NOTHING;
     END IF;
   END IF;
 ELSE
   SELECT * INTO own FROM pickup_work_owners ow WHERE ow.item=r.ticket;
   IF own.item IS NOT NULL OR r.lead_thread IS NOT NULL THEN
     INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,summary,source,key,target_connection,target_thread,source_run,outcome_id)
     VALUES(coalesce(r.assignment,own.assignment),r.ticket,coalesce(r.grant_id,own.grant_id),'owner_answer',rev,label,'person','owner-answer:'||p_receipt,
       coalesce(r.lead_connection,own.connection_id),coalesce(r.lead_thread,own.thread),
       (SELECT latest_run_id FROM agent_threads WHERE connection_id=coalesce(r.lead_connection,own.connection_id) AND thread_id=coalesce(r.lead_thread,own.thread)),
       p_receipt) ON CONFLICT(key) DO NOTHING;
   END IF;
 END IF;
 RETURN rev;
END $$;

-- The Projects board's Good to go (docs/dev/work-layer.md, Approvals): a t3-work-pickup log entry on the configured board
-- under one of its grant writes, "pickup/1 <project> +<item> -<item> ...". A + approves (Ready, nobody's), a - withdraws
-- (and puts back what the approval changed, while nothing moved since), an Undo takes the newest choice back. Every
-- other dashboard write passes untouched. It runs with the rights of the writer that stores the entry (the app's
-- write_dashboard_log and undo_dashboard_write), so it is no definer of its own.
CREATE FUNCTION work_board_choice() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE k pickup_control; who uuid; v_slug text; tokens text[]; token text; item uuid; key text; m memories; w memory_work;
 scoped boolean; undoing boolean:=TG_OP='UPDATE'; granted integer:=0; a work_approvals; changes jsonb; final_revision integer;
 v_subject text; person text; writer_person text; original jsonb;
BEGIN
 SELECT * INTO k FROM pickup_control;
 IF k.board IS NULL OR NEW.dashboard_id IS DISTINCT FROM k.board OR NOT (NEW.name=ANY(k.grant_writes)) THEN RETURN NEW; END IF;
 IF undoing AND (OLD.undone_at IS NOT NULL OR NEW.undone_at IS NULL) THEN RETURN NEW; END IF;
 who:=CASE WHEN undoing THEN NEW.undone_by ELSE NEW.written_by END;
 IF NOT principal_has_role(who,ARRAY['app']) THEN RAISE EXCEPTION 'The Projects editor is required' USING ERRCODE='42501'; END IF;
 IF (NEW.after->>'note') IS NULL OR NEW.after->>'note' !~
     '^pickup/1 [a-z0-9][a-z0-9-]{0,63}( [+-][0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}){1,20}$' THEN
   RAISE EXCEPTION 'Invalid Projects pickup selection' USING ERRCODE='22023'; END IF;
 IF NEW.entry IS NULL THEN RAISE EXCEPTION 'A Good to go is a log entry of its own' USING ERRCODE='22023'; END IF;
 v_slug:=split_part(NEW.after->>'note',' ',2);
 v_subject:=NEW.target->>'subject';
 tokens:=(string_to_array(NEW.after->>'note',' '))[3:];
 IF (SELECT count(DISTINCT substr(x,2)) FROM unnest(tokens) x)<>cardinality(tokens) THEN
   RAISE EXCEPTION 'The same task was selected twice' USING ERRCODE='22023'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-projects-pickup',0));
 scoped:=lock_memory_scopes();
 IF NOT undoing THEN
   IF (NEW.after->>'date') IS NULL OR NEW.after->>'date' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' OR (NEW.after->>'date')::date IS DISTINCT FROM install_today() THEN
     RAISE EXCEPTION 'Pickup choices use today on the Projects board' USING ERRCODE='22023'; END IF;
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
         OR (NOT (p.slug=v_slug AND p.subject_id=v_subject AND ('+'||r.id)=ANY(tokens)) AND pickup_current_grant(r.id) IS NULL)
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
     RAISE EXCEPTION 'This task is outside the Projects pickup board' USING ERRCODE='22023'; END IF;
   final_revision:=m.revision;
   IF undoing THEN
     IF left(token,1)='+' THEN
       SELECT * INTO a FROM work_approvals x WHERE x.ticket=item AND x.board_write=NEW.id;
       -- A newer choice withdrew it: this Undo is stale.
       IF a.withdrawn_how='board' THEN RAISE EXCEPTION 'A newer pickup choice exists for this task' USING ERRCODE='22023'; END IF;
       IF a.id IS NOT NULL AND a.withdrawn_at IS NULL THEN
         IF EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=item AND x.given_at>a.given_at)
           OR EXISTS(SELECT 1 FROM dashboard_writes d WHERE d.dashboard_id=NEW.dashboard_id AND d.name=ANY(k.grant_writes) AND d.undone_at IS NULL
             AND d.written_at>NEW.written_at AND d.id<>NEW.id AND ('-'||key)=ANY(string_to_array(d.after->>'note',' '))) THEN
           RAISE EXCEPTION 'A newer pickup choice exists for this task' USING ERRCODE='22023'; END IF;
         UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=who,withdrawn_how='undo',withdrawn_write=NEW.id WHERE id=a.id;
         IF a.restore IS NOT NULL AND m.revision=(a.restore->>'revision')::int AND (memory_work_claim(item)).claim_id IS NULL THEN
           changes:=jsonb_build_object('state',a.restore->>'state','assignee',a.restore->>'assignee');
         END IF;
       END IF;
     ELSE
       SELECT * INTO a FROM work_approvals x WHERE x.ticket=item AND x.withdrawn_write=NEW.id AND x.withdrawn_how='board';
       IF a.id IS NOT NULL THEN
         IF EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=item AND (x.given_at>a.given_at OR x.withdrawn_at IS NULL)) THEN
           RAISE EXCEPTION 'A newer pickup choice exists for this task' USING ERRCODE='22023'; END IF;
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
         NOT memory_work_listed(item) OR pickup_milestone(w.work_type,m.tags,m.content) THEN
       RAISE EXCEPTION 'This task can no longer be handed off. Refresh Projects' USING ERRCODE='22023'; END IF;
     -- An approval given in another project (the ticket moved since) is not in force here: it is withdrawn below and
     -- replaced by this one.
     SELECT * INTO a FROM work_approvals x WHERE x.ticket=item AND x.withdrawn_at IS NULL;
     IF a.id IS NOT NULL AND a.project_id=m.project_id AND w.state='ready' AND w.assignee_person IS NULL THEN
       RAISE EXCEPTION 'Already approved for pickup. Refresh Projects' USING ERRCODE='22023'; END IF;
     IF a.id IS NOT NULL THEN
       UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=who,withdrawn_how='board',withdrawn_write=NEW.id WHERE id=a.id;
     END IF;
     IF w.state<>'ready' OR w.assignee_person IS NOT NULL THEN
       PERFORM update_memory_work(who,item,'{"state":"ready","assignee":null}'::jsonb,m.revision,'app','Projects pickup');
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
     IF a.id IS NULL THEN RAISE EXCEPTION 'Pickup was already withdrawn. Refresh Projects' USING ERRCODE='22023'; END IF;
     UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_by=who,withdrawn_how='board',withdrawn_write=NEW.id WHERE id=a.id;
     IF a.restore IS NOT NULL AND m.revision=(a.restore->>'revision')::int AND (memory_work_claim(item)).claim_id IS NULL THEN
       changes:=jsonb_build_object('state',a.restore->>'state','assignee',a.restore->>'assignee');
       PERFORM update_memory_work(who,item,changes,m.revision,'app','Projects pickup');
       SELECT revision INTO STRICT final_revision FROM memories WHERE id=item;
       changes:=NULL;
     END IF;
     NEW.before:=NEW.before||jsonb_build_object(key,jsonb_build_object('revision',final_revision,'changed',final_revision<>m.revision,
       'restore',jsonb_build_object('state',w.state,'assignee',coalesce(w.assignee_person,w.assignee_label))));
   END IF;
   IF changes IS NOT NULL THEN
     PERFORM update_memory_work(who,item,changes,m.revision,'app','Projects pickup');
   END IF;
 END LOOP;
 IF NOT undoing THEN NEW.summary:=format('Good to go: %s approved, %s withdrawn',granted,cardinality(tokens)-granted); END IF;
 RETURN NEW;
END $$;

-- A lane whose every ticket is done or cancelled is finished, also when a person closed them by hand.
CREATE FUNCTION work_lane_settle() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 UPDATE work_lanes l SET state='finished',closed_at=clock_timestamp() WHERE l.state='open' AND l.tickets @> ARRAY[NEW.memory_id]
   AND NOT EXISTS(SELECT 1 FROM unnest(l.tickets) t JOIN memory_work w ON w.memory_id=t WHERE w.state NOT IN ('done','cancelled'));
 RETURN NULL;
END $$;

CREATE FUNCTION work_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 RAISE EXCEPTION '% is kept as history since migration 102',TG_TABLE_NAME USING ERRCODE='22023';
END $$;

-- Auto-approval (a project's autoApprove rule): one approval for each Ready ticket of a listed type that is shared, not
-- flagged for an owner decision, eligible, depending on nothing, with no accountable lead, and never approved before,
-- on the board or by a rule (a standing rule's receipt from before this migration counts). Under the native owner and
-- the generation read. Answers how many it approved.
CREATE FUNCTION work_issue_standing(p_generation integer) RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE n integer;
BEGIN
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-projects-pickup',0));
 PERFORM pickup_fenced(p_generation,true);
 INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at)
 SELECT m.id,p.id,gen_random_uuid(),'standing',m.revision,clock_timestamp()
 FROM pickup_control k CROSS JOIN LATERAL jsonb_each(k.project_rules) r
 JOIN memory_projects p ON p.slug=r.key AND p.status='active' AND NOT p.held
 JOIN memories m ON m.project_id=p.id JOIN memory_work w ON w.memory_id=m.id
 WHERE jsonb_typeof(r.value->'autoApprove')='array' AND r.value->'autoApprove' ? w.work_type
   AND m.scope='shared' AND NOT ('owner-decision'=ANY(m.tags)) AND pickup_ineligible(m.id) IS NULL
   AND NOT EXISTS(SELECT 1 FROM memory_work_depends(m.id))
   AND NOT EXISTS(SELECT 1 FROM pickup_work_owners o WHERE o.item=m.id)
   AND NOT EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=m.id)
   -- Nor one a standing rule approved before this migration, also where that rule was revoked or changed since (its
   -- receipt was not in force, so it was not carried): once, never twice, across the upgrade too.
   AND NOT EXISTS(SELECT 1 FROM pickup_standing s WHERE s.item=m.id)
   AND NOT EXISTS(SELECT 1 FROM dashboard_writes d WHERE d.dashboard_id=k.board AND d.name=ANY(k.grant_writes) AND d.kind='log'
     AND d.target->>'log'='t3-work-pickup' AND string_to_array(d.after->>'note',' ') && ARRAY['+'||m.id::text,'-'||m.id::text])
 ON CONFLICT DO NOTHING;
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n;
END $$;

-- The operator sets a project's rules: ship (its lead may merge and deploy without asking) and the types it approves in
-- advance. A type taken off withdraws its standing approvals on unclaimed tickets with no open assignment.
CREATE FUNCTION work_set_rules(p_principal uuid,p_project text,p_ship boolean,p_auto text[]) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k pickup_control; rules jsonb; withdrawn integer:=0;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
 IF NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled AND role='system' AND name='pickup-operator') THEN
   RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
 IF p_project IS NULL OR NOT EXISTS(SELECT 1 FROM memory_projects WHERE slug=p_project) THEN
   RAISE EXCEPTION 'No project by that slug' USING ERRCODE='22023'; END IF;
 IF p_auto IS NOT NULL AND EXISTS(SELECT 1 FROM unnest(p_auto) t WHERE t IS NULL OR t NOT IN ('task','bug','feature','improvement')) THEN
   RAISE EXCEPTION 'Auto-approval lists task, bug, feature or improvement' USING ERRCODE='22023'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-projects-pickup',0));
 SELECT * INTO STRICT k FROM pickup_control FOR UPDATE;
 rules:=coalesce(k.project_rules->p_project,'{}'::jsonb);
 IF p_ship IS NOT NULL THEN rules:=rules||jsonb_build_object('ship',p_ship); END IF;
 IF p_auto IS NOT NULL THEN rules:=rules||jsonb_build_object('autoApprove',to_jsonb(ARRAY(SELECT DISTINCT t FROM unnest(p_auto) t ORDER BY 1))); END IF;
 UPDATE pickup_control SET project_rules=project_rules||jsonb_build_object(p_project,rules);
 IF p_auto IS NOT NULL THEN
   UPDATE work_approvals a SET withdrawn_at=clock_timestamp(),withdrawn_by=p_principal,withdrawn_how='rule'
   FROM memory_projects p, memory_work w
   WHERE a.source='standing' AND a.withdrawn_at IS NULL AND p.id=a.project_id AND p.slug=p_project AND w.memory_id=a.ticket
     AND NOT (w.work_type=ANY(p_auto)) AND (memory_work_claim(a.ticket)).claim_id IS NULL
     AND NOT EXISTS(SELECT 1 FROM pickup_assignments x WHERE x.item=a.ticket AND x.state<>'ended');
   GET DIAGNOSTICS withdrawn=ROW_COUNT;
 END IF;
 INSERT INTO pickup_events(principal_id,event,owner,generation,mode,detail)
 VALUES(p_principal,'rules',k.owner,k.generation,k.mode,jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn));
 RETURN jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn);
END $$;

-- ---- the writers replaced ----

-- 081's release, the same, and then a ticket still Active goes back to Ready: released with no closing report.
CREATE OR REPLACE FUNCTION release_memory_work(p_principal uuid,p_memory uuid,p_claim uuid,p_channel text,p_client text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; channel text; m memories; w memory_work; c memory_work_claims; moved boolean:=false;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501';
 END IF;
 scoped:=lock_memory_scopes();
 channel:=memory_channel(p_principal,p_channel,p_client);
 m:=memory_for_change(p_principal,p_memory,NULL,scoped);
 SELECT * INTO w FROM memory_work x WHERE x.memory_id=m.id FOR UPDATE;
 IF NOT FOUND THEN
   RAISE EXCEPTION 'This memory is no work item: only a work item is claimed' USING ERRCODE='22023';
 END IF;
 SELECT * INTO c FROM memory_work_claims x WHERE x.memory_id=m.id AND x.expires_at>now() FOR UPDATE;
 IF c.memory_id IS NULL THEN
   RETURN memory_reply(m,scoped)||jsonb_build_object('work',memory_work_json(w.work_type,w.state,w.priority),
     'assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label),'claim',NULL,'changed','[]'::jsonb,'unchanged',true);
 END IF;
 IF channel NOT IN ('app','cli') AND c.claim_id IS DISTINCT FROM p_claim THEN
   RAISE EXCEPTION 'This work item is claimed by % until %: only that claim''s id releases it through an AI client; a person can release it from the app',
     c.label,to_char(c.expires_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') USING ERRCODE='22023',HINT='claimed';
 END IF;
 DELETE FROM memory_work_claims WHERE memory_id=m.id;
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(m.id,m.subject_id,m.revision,'work_released',p_principal,channel,p_client,
   jsonb_build_object('label',c.label,'cause',CASE WHEN c.claim_id=p_claim THEN 'released' ELSE 'person' END));
 IF w.state='active' THEN
   PERFORM work_move(p_principal,m.id,'ready','release',NULL,NULL,channel,p_client);
   SELECT * INTO m FROM memories WHERE id=m.id;
   SELECT * INTO w FROM memory_work WHERE memory_id=m.id;
   moved:=true;
 END IF;
 RETURN memory_reply(m,scoped)||jsonb_build_object('work',memory_work_json(w.work_type,w.state,w.priority),
   'assignee',memory_work_assignee_json(w.assignee_person,w.assignee_label),'claim',memory_work_claim_json(c),
   'changed',CASE WHEN moved THEN jsonb_build_array('work_state') ELSE '[]'::jsonb END,'unchanged',false);
END $$;

-- 098's writer, with outcomes moved to receipts: an outcome is refused, an AI client's change of state on a ticket in the
-- work layer is refused (its status moves by evidence), and a person's change through the app or the terminal wins over a
-- live claim and ends it. Undo keeps its historical semantics.
CREATE OR REPLACE FUNCTION update_memory_work(p_principal uuid,p_memory uuid,p_change jsonb,p_expected integer,p_channel text,p_client text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; channel text; m memories; w memory_work; c memory_work_claims; v_type text; v_state text; v_priority smallint;
 v_person text; v_label text; asg jsonb; v_summary text; before jsonb; after jsonb; fields text[]; ended boolean:=false;
 o pickup_current_outcomes; person boolean;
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
   IF EXISTS(SELECT 1 FROM pickup_owner_gaps WHERE item=m.id) THEN
     RAISE EXCEPTION 'Reconcile the missing accountable lead before verifying this accepted work' USING ERRCODE='22023'; END IF;
   SELECT * INTO o FROM pickup_current_outcomes WHERE item=m.id;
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
END $$;

-- 098's outcome writer, kept for the operator's reconciliation alone (pickup reconcile): a team action or a person's
-- request on an unclaimed accepted ticket, written as a receipt. An AI client reports with report_work.
CREATE OR REPLACE FUNCTION pickup_record_outcome(p_principal uuid,ticket uuid,expected integer,claim uuid,d jsonb,operator_write boolean)
RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; w memory_work; c memory_work_claims; o pickup_current_outcomes; n uuid; k text:=d->>'kind'; f text; fields text[];
BEGIN
 IF NOT operator_write THEN
   RAISE EXCEPTION 'Outcomes are receipts now: report_work records them. Nothing was changed' USING ERRCODE='22023',HINT='evidence'; END IF;
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
 IF NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled AND role='system' AND name='pickup-operator') THEN
   RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;
 SELECT * INTO m FROM memories x WHERE x.id=$2 FOR UPDATE;
 SELECT * INTO w FROM memory_work x WHERE x.memory_id=$2 FOR UPDATE;
 SELECT * INTO o FROM pickup_current_outcomes x WHERE x.item=$2;
 IF expected IS NULL OR m.revision<>expected OR o.item IS NULL OR w.state IN ('done','cancelled','backlog') THEN
   RAISE EXCEPTION 'Re-read the open accepted ticket, its owner and its revision' USING ERRCODE='22023'; END IF;
 c:=memory_work_claim($2);
 IF c.claim_id IS NOT NULL THEN
   RAISE EXCEPTION 'Only the live claim holder records outcomes. Reconciliation requires an unclaimed ticket' USING ERRCODE='22023',HINT='claimed'; END IF;
 IF k IS NULL OR k NOT IN ('person','team') THEN RAISE EXCEPTION 'Reconciliation records outstanding work only' USING ERRCODE='22023'; END IF;
 fields:=CASE k WHEN 'team' THEN ARRAY['owner','action','trigger','checkAt'] WHEN 'person' THEN ARRAY['owner','action','reason','resumes'] END;
 IF jsonb_typeof(d)<>'object' OR length(d::text)>8000 THEN RAISE EXCEPTION 'Invalid work outcome' USING ERRCODE='22023'; END IF;
 FOREACH f IN ARRAY fields LOOP
   IF jsonb_typeof(d->f) IS DISTINCT FROM 'string' OR length(btrim(d->>f)) NOT BETWEEN 1 AND 800 OR d->>f ~ '[[:cntrl:]]' THEN
     RAISE EXCEPTION 'The outcome requires a single line for %',f USING ERRCODE='22023'; END IF;
 END LOOP;
 IF EXISTS(SELECT 1 FROM jsonb_object_keys(d) v WHERE v<>ALL(fields||ARRAY['kind','supersedes'])
    AND NOT(k='person' AND v IN ('options','commitment'))) OR
    (d ? 'options' AND (jsonb_typeof(d->'options')<>'array' OR jsonb_array_length(d->'options') NOT BETWEEN 2 AND 4 OR EXISTS(
      SELECT 1 FROM jsonb_array_elements(d->'options') v WHERE jsonb_typeof(v)<>'string' OR length(btrim(v#>>'{}')) NOT BETWEEN 1 AND 160 OR v#>>'{}' ~ '[[:cntrl:]]'))) OR
    (d ? 'supersedes' AND (jsonb_typeof(d->'supersedes')<>'array' OR EXISTS(
      SELECT 1 FROM jsonb_array_elements_text(d->'supersedes') v WHERE v !~ '^([0-9a-f]{8}|[0-9a-f-]{36})$'))) THEN
   RAISE EXCEPTION 'Invalid outcome fields, decision keys or choices' USING ERRCODE='22023'; END IF;
 IF k='person' AND d->>'owner'<>'household' AND NOT EXISTS(SELECT 1 FROM subjects WHERE id=d->>'owner' AND kind='person' AND status='current') THEN
   RAISE EXCEPTION 'Name the person who can perform the action' USING ERRCODE='22023'; END IF;
 IF o.detail=d THEN RETURN o.outcome; END IF;
 IF d ? 'commitment' AND NOT EXISTS(SELECT 1 FROM memories loop WHERE loop.id::text=d->>'commitment'
     AND loop.subject_id=m.subject_id AND loop.scope=m.scope AND memory_open_loop(loop.id)='out'
     AND (loop.author_id IS NULL OR loop.author_id=d->>'owner')) THEN
   RAISE EXCEPTION 'Name an existing open commitment of the same scope and owner' USING ERRCODE='22023'; END IF;
 IF o.outcome IS NOT NULL THEN RAISE EXCEPTION 'A current outcome already exists. Read it before changing it through the claim holder' USING ERRCODE='22023'; END IF;
 IF k='team' AND (d->>'checkAt' !~ '(Z|[+-][0-9]{2}:[0-9]{2})$' OR (d->>'checkAt')::timestamptz<=now()) THEN
   RAISE EXCEPTION 'Give a future check time with an offset for this trigger' USING ERRCODE='22023'; END IF;
 INSERT INTO work_receipts(report,ticket,kind,outcome,detail,for_person,revision,grant_id,assignment,lead_connection,lead_thread,
   principal_id,channel,client,source)
 VALUES(gen_random_uuid(),$2,CASE k WHEN 'person' THEN 'check' ELSE 'receipt' END,left(btrim(d->>'action'),600),d,
   CASE WHEN k='person' THEN d->>'owner' END,expected,o.grant_id,o.assignment,o.connection_id,o.thread,p_principal,'cli','pickup reconcile','engine')
 RETURNING id INTO n;
 RETURN n;
END $$;

-- 098's answer, routed to the check's answer. Nothing is appended to the ticket.
CREATE OR REPLACE FUNCTION pickup_answer_outcome(p_principal uuid,ticket uuid,request uuid,expected integer,choice text)
RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM work_receipts x WHERE x.id=$3 AND x.ticket=$2) THEN
   RAISE EXCEPTION 'This request is no longer current. Reload the ticket' USING ERRCODE='22023'; END IF;
 RETURN work_answer_check(p_principal,$3,$4,$5);
END $$;

-- 098's current outcome, the same columns, over receipts. A verified receipt awaits the owner's closing while the ticket
-- stays in Review unchanged: a milestone, a feature with dependencies, or a lane (or ticket) whose ship check is open.
CREATE OR REPLACE VIEW pickup_current_outcomes AS
 SELECT o.*,d.id AS outcome,d.revision,d.detail,d.answer,d.answered_at,d.written_at,d.episode,
   coalesce(d.detail->>'kind'='verified' AND w.state='review'
     AND (d.revision+(CASE WHEN d.source='carried' THEN 1 ELSE 0 END)=m.revision
         AND (pickup_milestone(w.work_type,m.tags,m.content) OR w.work_type='feature' AND EXISTS(SELECT 1 FROM memory_work_depends(o.item)))
       -- An open ship check is enough by itself: the ticket may be edited while it waits for the owner.
       OR (work_open_ship_check(d.lane,o.item)).id IS NOT NULL)
     AND NOT EXISTS(SELECT 1 FROM memory_work_waiting(o.item)),false) AS awaiting_closure
 FROM pickup_work_owners o JOIN memories m ON m.id=o.item JOIN memory_work w ON w.memory_id=o.item LEFT JOIN LATERAL (
   SELECT x.* FROM work_receipts x WHERE x.ticket=o.item AND x.outcome_kind IS NOT NULL AND x.lead_thread=o.thread
     AND x.lead_connection=o.connection_id AND x.assignment IS NOT DISTINCT FROM o.assignment ORDER BY x.sequence DESC LIMIT 1
 ) d ON true;

DO $$ DECLARE carried int; differ int; BEGIN
 SELECT count(*) INTO carried FROM pickup_work_outcomes;
 IF (SELECT count(*) FROM work_receipts WHERE source='carried')<>carried THEN
   RAISE EXCEPTION 'Outcome carry-over wrote % of % outcomes',(SELECT count(*) FROM work_receipts WHERE source='carried'),carried; END IF;
 SELECT count(*) INTO differ FROM work_old_outcomes x FULL JOIN pickup_current_outcomes n ON n.item=x.item
  WHERE x.item IS NULL OR n.item IS NULL OR x.outcome IS DISTINCT FROM n.outcome;
 IF differ>0 THEN RAISE EXCEPTION 'Outcome carry-over differs on % accepted tickets',differ; END IF;
 RAISE NOTICE 'work layer: % outcomes carried as receipts (% open checks)',carried,
   (SELECT count(*) FROM work_receipts WHERE source='carried' AND kind='check' AND answer IS NULL);
END $$;

CREATE TRIGGER work_board_choice BEFORE INSERT OR UPDATE OF undone_at ON dashboard_writes
 FOR EACH ROW WHEN (NEW.kind='log' AND NEW.target->>'log'='t3-work-pickup') EXECUTE FUNCTION work_board_choice();
CREATE TRIGGER work_lane_settle AFTER UPDATE OF state ON memory_work
 FOR EACH ROW WHEN (NEW.state IN ('done','cancelled') AND OLD.state IS DISTINCT FROM NEW.state) EXECUTE FUNCTION work_lane_settle();
CREATE TRIGGER work_frozen BEFORE INSERT OR UPDATE ON pickup_work_outcomes FOR EACH ROW EXECUTE FUNCTION work_frozen();
CREATE TRIGGER work_frozen BEFORE INSERT OR UPDATE ON pickup_policies FOR EACH ROW EXECUTE FUNCTION work_frozen();
CREATE TRIGGER work_frozen BEFORE INSERT OR UPDATE ON pickup_standing FOR EACH ROW EXECUTE FUNCTION work_frozen();

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_project_rule(uuid,text)'::regprocedure,
  'pickup_current_grant(uuid)'::regprocedure,
  'work_line(jsonb,text,integer,boolean)'::regprocedure,
  'work_lane_of(uuid)'::regprocedure,
  'work_lane_admits(uuid,uuid)'::regprocedure,
  'work_ship_report(uuid,integer)'::regprocedure,
  'work_open_checks(uuid)'::regprocedure,
  'work_open_ship_check(uuid,uuid)'::regprocedure,
  'work_in_layer(uuid)'::regprocedure,
  'work_stops_at_review(uuid)'::regprocedure,
  'work_move(uuid,uuid,text,text,uuid,text,text,text)'::regprocedure,
  'work_end_claim(uuid,uuid,text,text,text)'::regprocedure,
  'work_lane_join(uuid,uuid,text,uuid)'::regprocedure,
  'work_lane_observe(uuid)'::regprocedure,
  'work_report_answer(uuid,jsonb,text,uuid[],boolean)'::regprocedure,
  'work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure,
  'work_answer_check(uuid,uuid,integer,text)'::regprocedure,
  'work_board_choice()'::regprocedure,
  'work_lane_settle()'::regprocedure,
  'work_frozen()'::regprocedure,
  'work_issue_standing(integer)'::regprocedure,
  'work_set_rules(uuid,text,boolean,text[])'::regprocedure,
  'release_memory_work(uuid,uuid,uuid,text,text)'::regprocedure,
  'update_memory_work(uuid,uuid,jsonb,integer,text,text)'::regprocedure,
  'pickup_record_outcome(uuid,uuid,integer,uuid,jsonb,boolean)'::regprocedure,
  'pickup_answer_outcome(uuid,uuid,uuid,integer,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;
-- Meant for the functions above alone.
REVOKE ALL ON FUNCTION work_move(uuid,uuid,text,text,uuid,text,text,text),work_end_claim(uuid,uuid,text,text,text) FROM PUBLIC;

-- Direct table writes cannot impersonate an author, approve work or move a receipt.
DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['work_approvals','work_lanes','work_receipts']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
