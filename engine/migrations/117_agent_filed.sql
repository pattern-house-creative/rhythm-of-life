-- Agents file the work they find, with limits (docs/dev/dispatch.md, Filing what an agent finds; docs/dev/work-layer.md,
-- Agent-filed tickets). The orchestrator and a dispatch lead file a problem they hit while working with dispatch_handoff
-- op file, which Rhythm checks in the caller's own T3 run as it checks every op of that tool. The engine saves the ticket
-- in Backlog with the tag agent-filed, then records the filing here, in the decision's transaction. The tag alone grants
-- nothing: the limit and the automatic approval read this record, never the tag.
--
-- 1. The dispatch log takes the event `file`: the decision that filed a ticket. Its check is rebuilt from the names it
--    allows now with `file` added, so no other migration's names are lost.
-- 2. An approval may come from `filed`: an agent-filed bug approved on its own. The source check is rebuilt the same way.
-- 3. work_agent_filings: one row a filed ticket (the decision that filed it, who filed it: the orchestrator or which lead,
--    from which thread, the type it was filed as, the close tickets it named and why it differs from each, whether it was
--    approved on its own, and when). Written only through work_agent_file, so it is a checked table.
-- 4. work_agent_filed_reviewed(ticket): a person reviewed it since it was filed: a person's approval (a Good to go, the
--    owner's appointment; never the filing's own, nor the auto-approval rule's), or a person's own change of this ticket
--    through the app or the terminal (the status menu, Drop, a note, an edit, a Delete, an undo, a hold released). A
--    change by an AI client (a grill session's rewrite, an agent's append or retype) is no review, and nor is an event
--    a change elsewhere wrote on it (a copy flag taken off when another memory went).
-- 5. work_agent_filed_waiting(project): the agent-filed tickets of a project that count toward its limit of 3: filed as
--    something other than a bug or one now (so an AI client's retype to bug frees nothing; a person's is a review),
--    open, live and not reviewed, oldest first.
-- 6. work_agent_file(principal, ticket, decision, connection, by, lead, thread, differs): only the engine's own login
--    (role system), on a new ticket in Backlog that no filing and no approval names, saved for this decision (tagged
--    agent-filed, source dispatch, under the idempotency key dispatch-file:<decision>), so a person's own ticket is never
--    recorded as filed whatever the caller says. Under the project's own lock: a 4th
--    waiting ticket that is not a bug is refused (SQLSTATE 22023, the 3 open ids as its hint), so two filings at once never
--    pass the limit together. A bug in a project whose lead may merge and deploy without asking (its `ship` rule, read
--    where dispatch keeps it), shared, not held and not tagged owner-decision, is approved on its own: moved to Ready as
--    the engine (channel system, client dispatch) and given an approval of source `filed` that remembers it came from
--    Backlog, so a withdrawal puts it back. A retry of the same decision answers the same filing.
-- 7. dispatch_candidates(connection), 106's body line for line and one clause more: an approval of source `filed` is a
--    candidate only while no other open `filed` approval of its project is handed (or started) and none older waits that
--    could be handed now (one its lead gave back keeps its place, while the orchestrator is asked for it). So a project
--    works one agent-filed bug at a time, the rest wait approved, and every reader of the candidates (admission, an
--    appointment that takes every waiting ticket, dispatch status) sees the same. A later migration that replaces
--    dispatch_candidates copies this body, not 106's.
--
-- It follows migration 115 (Grill it's hold) and needs nothing of 116, 118 or 119. Nothing needs dispatch paused: no
-- notice is written and no ticket moves when it runs.

DO $$ BEGIN
 IF to_regprocedure('work_grill_hold(uuid)') IS NULL THEN
   RAISE EXCEPTION 'Migration 117 follows 115 (Grill it''s hold): upgrade to it first'; END IF;
 IF to_regclass('work_agent_filings') IS NOT NULL OR to_regprocedure('work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb)') IS NOT NULL
   OR to_regprocedure('work_agent_filed_waiting(uuid)') IS NOT NULL OR to_regprocedure('work_agent_filed_reviewed(uuid)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 117 has run in part: tell the maintainers'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check') THEN
   RAISE EXCEPTION 'The dispatch log has no event check (dispatch_log_event_check): tell the maintainers'; END IF;
 IF pg_get_constraintdef((SELECT oid FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check')) ~ '''file''' THEN
   RAISE EXCEPTION 'The dispatch log takes file already: migration 117 has run in part, tell the maintainers'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='work_approvals'::regclass AND conname='work_approvals_source_check') THEN
   RAISE EXCEPTION 'Approvals have no source check (work_approvals_source_check): tell the maintainers'; END IF;
 IF pg_get_constraintdef((SELECT oid FROM pg_constraint WHERE conrelid='work_approvals'::regclass AND conname='work_approvals_source_check')) ~ '''filed''' THEN
   RAISE EXCEPTION 'Approvals take the source filed already: migration 117 has run in part, tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The event check: every name it takes now, in its order, and file.
DO $$ DECLARE names text[]; BEGIN
 names:=ARRAY(SELECT x.m[1] FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check')),'''([a-z_]+)''','g') WITH ORDINALITY x(m,o) ORDER BY x.o);
 IF cardinality(names)<40 OR NOT 'project_lead'=ANY(names) OR NOT 'arrival'=ANY(names) OR NOT 'refused'=ANY(names) THEN
   RAISE EXCEPTION 'The dispatch log''s event check is not one this migration knows (% names): tell the maintainers',cardinality(names); END IF;
 EXECUTE format('ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check, ADD CONSTRAINT dispatch_log_event_check CHECK(event IN (%s))',
   (SELECT string_agg(quote_literal(n),',' ORDER BY o) FROM unnest(names||'file'::text) WITH ORDINALITY u(n,o)));
END $$;

-- 2. The approval's source check: every source it takes now, in its order, and filed.
DO $$ DECLARE names text[]; BEGIN
 names:=ARRAY(SELECT x.m[1] FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='work_approvals'::regclass AND conname='work_approvals_source_check')),'''([a-z_]+)''','g') WITH ORDINALITY x(m,o) ORDER BY x.o);
 IF NOT names @> ARRAY['board','standing','owner'] THEN
   RAISE EXCEPTION 'The approvals'' source check is not one this migration knows (%): tell the maintainers',array_to_string(names,','); END IF;
 EXECUTE format('ALTER TABLE work_approvals DROP CONSTRAINT work_approvals_source_check, ADD CONSTRAINT work_approvals_source_check CHECK(source IN (%s))',
   (SELECT string_agg(quote_literal(n),',' ORDER BY o) FROM unnest(names||'filed'::text) WITH ORDINALITY u(n,o)));
END $$;

-- 3. One row a ticket an agent filed.
CREATE TABLE work_agent_filings(
 ticket uuid PRIMARY KEY REFERENCES memories ON DELETE CASCADE,
 project_id uuid NOT NULL REFERENCES memory_projects ON DELETE CASCADE,
 connection_id uuid REFERENCES connector_connections ON DELETE SET NULL,
 -- The dispatch_handoff decision that filed it: one filing a decision.
 decision uuid NOT NULL UNIQUE,
 filed_by text NOT NULL CHECK(filed_by IN ('orchestrator','lead')),
 lead uuid REFERENCES dispatch_leads ON DELETE SET NULL,
 thread text NOT NULL CHECK(length(thread) BETWEEN 1 AND 400),
 work_type text NOT NULL CHECK(work_type IN ('task','bug','feature','improvement')),
 -- The close open tickets the filing named and why it differs from each: [{ticket, why}].
 differs jsonb NOT NULL DEFAULT '[]' CHECK(jsonb_typeof(differs)='array' AND jsonb_array_length(differs)<=10),
 approved boolean NOT NULL DEFAULT false,
 filed_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX work_agent_filings_project ON work_agent_filings(project_id,filed_at);
REVOKE ALL ON work_agent_filings FROM PUBLIC;

-- Direct table writes cannot make up a filing: the engine writes one only through work_agent_file.
DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['work_agent_filings']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- 4. A person reviewed the filed ticket: an approval of another source, or a change through a person's channel since.
CREATE FUNCTION work_agent_filed_reviewed(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM work_agent_filings f WHERE f.ticket=p_ticket AND (
   EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=f.ticket AND a.source IN ('board','owner'))
   OR EXISTS(SELECT 1 FROM memory_events e WHERE e.memory_id=f.ticket AND e.channel IN ('app','cli') AND e.at>=f.filed_at
     AND e.event IN ('updated','appended','work_changed','status_changed','due_set','due_changed','validity_changed','released',
       'trashed','reverted','flags_cleared'))))
$$;

-- 5. The agent-filed tickets of a project that count toward its limit: not bugs, open, live, not reviewed; oldest first.
CREATE FUNCTION work_agent_filed_waiting(p_project uuid) RETURNS TABLE(ticket uuid,filed_at timestamptz) LANGUAGE sql STABLE AS $$
 SELECT f.ticket,f.filed_at FROM work_agent_filings f
 JOIN memories m ON m.id=f.ticket AND m.project_id=p_project
 JOIN memory_work w ON w.memory_id=f.ticket
 JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.relationship_snapshot IS NULL AND r.status='current'
 WHERE (f.work_type<>'bug' OR w.work_type<>'bug') AND w.state NOT IN ('done','cancelled') AND m.status<>'deprecated'
   AND NOT work_agent_filed_reviewed(f.ticket)
 ORDER BY f.filed_at,f.ticket
$$;

-- 6. A ticket the engine saved for the orchestrator or a lead, recorded as agent-filed; a bug approved on its own where
-- the project ships on its own.
CREATE FUNCTION work_agent_file(p_principal uuid,p_ticket uuid,p_decision uuid,p_connection uuid,p_by text,p_lead uuid,p_thread text,p_differs jsonb)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; w memory_work; f work_agent_filings; a work_approvals; open_ones uuid[]; v_auto boolean; v_grant uuid; rev integer;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system']) THEN
   RAISE EXCEPTION 'Filing for an agent is not available to this login' USING ERRCODE='42501'; END IF;
 IF p_decision IS NULL OR p_by IS NULL OR p_by NOT IN ('orchestrator','lead') OR (p_by='lead')<>(p_lead IS NOT NULL)
    OR coalesce(length(p_thread),0) NOT BETWEEN 1 AND 400 OR p_differs IS NULL OR jsonb_typeof(p_differs)<>'array' THEN
   RAISE EXCEPTION 'A filing names its decision, who filed it (the orchestrator, or a lead and which) and its thread' USING ERRCODE='22023'; END IF;
 -- A retry of the same decision: the same filing, answered again.
 SELECT * INTO f FROM work_agent_filings WHERE decision=p_decision;
 IF f.ticket IS NOT NULL THEN
   IF f.ticket<>p_ticket THEN RAISE EXCEPTION 'This decision filed another ticket' USING ERRCODE='22023'; END IF;
   SELECT * INTO a FROM work_approvals x WHERE x.ticket=f.ticket AND x.source='filed' ORDER BY x.given_at DESC LIMIT 1;
   SELECT * INTO w FROM memory_work WHERE memory_id=f.ticket;
   RETURN jsonb_build_object('ticket',f.ticket,'revision',(SELECT revision FROM memories WHERE id=f.ticket),'state',w.state,
     'approved',f.approved,'grant',a.grant_id,'filedBy',f.filed_by,'replayed',true);
 END IF;
 SELECT * INTO m FROM memories WHERE id=p_ticket FOR UPDATE;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 IF w.memory_id IS NULL OR m.project_id IS NULL OR w.state<>'backlog'
    OR EXISTS(SELECT 1 FROM work_agent_filings x WHERE x.ticket=p_ticket) OR EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=p_ticket) THEN
   RAISE EXCEPTION 'Only a new ticket in Backlog is filed for an agent' USING ERRCODE='22023'; END IF;
 -- Only the ticket the engine saved for this decision: tagged agent-filed, source dispatch, under its idempotency key.
 IF NOT coalesce('agent-filed'=ANY(m.tags),false) OR m.source<>'dispatch' OR NOT EXISTS(SELECT 1 FROM memory_requests r
     WHERE r.memory_id=m.id AND r.idempotency_key='dispatch-file:'||replace(p_decision::text,'-','')) THEN
   RAISE EXCEPTION 'Only the ticket saved for this filing is filed for an agent' USING ERRCODE='22023'; END IF;
 -- One filing of a project at a time, so two never pass the limit together.
 PERFORM pg_advisory_xact_lock(hashtextextended('rhythm-agent-filed:'||m.project_id::text,0));
 IF w.work_type<>'bug' THEN
   open_ones:=ARRAY(SELECT x.ticket FROM work_agent_filed_waiting(m.project_id) x);
   IF cardinality(open_ones)>=3 THEN
     RAISE EXCEPTION 'This project has % agent-filed tickets waiting for a person''s review: nothing was filed',cardinality(open_ones)
       USING ERRCODE='22023',HINT=array_to_string(open_ones,',');
   END IF;
 END IF;
 v_auto:=w.work_type='bug' AND m.scope='shared' AND m.hold IS NULL AND NOT coalesce('owner-decision'=ANY(m.tags),false)
   AND coalesce(dispatch_rule(m.project_id,'ship')='true'::jsonb,false);
 INSERT INTO work_agent_filings(ticket,project_id,connection_id,decision,filed_by,lead,thread,work_type,differs,approved)
 VALUES(m.id,m.project_id,p_connection,p_decision,p_by,p_lead,p_thread,w.work_type,p_differs,v_auto);
 rev:=m.revision;
 IF v_auto THEN
   rev:=work_move(NULL,m.id,'ready','filed',NULL,NULL,'system','dispatch');
   v_grant:=gen_random_uuid();
   INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,restore,given_at)
   VALUES(m.id,m.project_id,v_grant,'filed',rev,jsonb_build_object('state','backlog','assignee',NULL,'revision',rev),clock_timestamp());
 END IF;
 RETURN jsonb_build_object('ticket',m.id,'revision',rev,'state',CASE WHEN v_auto THEN 'ready' ELSE w.state END,'approved',v_auto,
   'grant',v_grant,'filedBy',p_by,'replayed',false);
END $$;

-- 7. 106's candidates, with an agent-filed bug approved on its own handed one at a time per project.
CREATE OR REPLACE FUNCTION dispatch_candidates(p_connection uuid)
RETURNS TABLE(ticket uuid,approval uuid,project_id uuid,project text,grant_id uuid,revision integer,handed_at timestamptz,given_back boolean)
LANGUAGE sql STABLE AS $$
 SELECT m.id,a.id,p.id,p.slug,a.grant_id,m.revision,a.handed_at,a.given_back_at IS NOT NULL
 FROM work_approvals a JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN memory_projects p ON p.id=a.project_id
 WHERE a.withdrawn_at IS NULL AND a.lead IS NULL AND dispatch_connection_of(a.project_id)=p_connection
   AND dispatch_ineligible(m.id) IS NULL AND (a.handed_at IS NULL OR (work_lane_of(m.id)).id IS NULL)
   AND (a.source<>'filed' OR NOT EXISTS(SELECT 1 FROM work_approvals b JOIN memory_work bw ON bw.memory_id=b.ticket
     WHERE b.project_id=a.project_id AND b.source='filed' AND b.withdrawn_at IS NULL AND b.id<>a.id AND bw.state NOT IN ('done','cancelled')
       AND (b.lead IS NOT NULL OR bw.state IN ('active','review') OR (work_lane_of(b.ticket)).id IS NOT NULL
         OR (b.given_at,b.ticket)<(a.given_at,a.ticket) AND dispatch_ineligible(b.ticket) IS NULL)))
 ORDER BY a.given_at,m.created_at,m.id
$$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_agent_filed_reviewed(uuid)'::regprocedure,
  'work_agent_filed_waiting(uuid)'::regprocedure,
  'work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb)'::regprocedure,
  'dispatch_candidates(uuid)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the projects whose lead may merge and deploy without asking (where an
-- agent-filed bug would be approved on its own), the approvals in force by source, and how many event names the dispatch
-- log takes now.
DO $$ DECLARE shipping bigint; sources text; names integer; BEGIN
 SELECT count(DISTINCT r.key) INTO shipping FROM dispatch_settings s CROSS JOIN LATERAL jsonb_each(s.project_rules) r
 WHERE r.value->'ship'='true'::jsonb;
 SELECT coalesce(string_agg(x.source||' '||x.n,', ' ORDER BY x.source),'none') INTO sources
 FROM (SELECT source,count(*) AS n FROM work_approvals WHERE withdrawn_at IS NULL GROUP BY source) x;
 SELECT count(*) INTO names FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check')),'''([a-z_]+)''','g');
 RAISE NOTICE 'agent filed: % project(s) ship on their own, where an agent-filed bug is approved on its own; approvals in force: %; the dispatch log takes % event names, file among them',
   shipping,sources,names;
END $$;
