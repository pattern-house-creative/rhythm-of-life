-- Finish (docs/dev/agent-work.md, History): the 14 tables dispatch no longer uses are dropped, with the freeze functions
-- that kept them as history, and a page may change a T3's dispatch settings where its operator allows it.
--
-- 1. The 13 pickup_* tables migrations 102, 105 and 106 kept as history, and agent_links (the manual session links: Agent
--    Team now finds a session's ticket by its lane and the launch that started it). DROP TABLE without CASCADE: a
--    dependency the checks below missed fails the migration rather than taking something else with it.
-- 2. One fact the live code still needs is kept first: the tickets a standing rule approved before migration 102 whose
--    approval had ended by then lived only in pickup_standing. Each becomes a withdrawn approval, so dispatch's
--    auto-approval (which never approves a ticket twice) still sees it.
-- 3. checked_tables() loses the two dropped names (the engine login's grants are made from it at every start);
--    dispatch_auto_approve no longer reads pickup_standing; work_answer_check takes A (Completed) or B (Didn't work) only,
--    as every open check now offers.
-- 4. Page settings: dispatch_settings.page_settings (off unless the operator turns it on, rhythm dispatch configure
--    --page-settings on), dispatch_page_allowed, and dispatch_set_rules taking a page's ship rule and lead pin under it,
--    for a project the page's own T3 dispatches (dispatch_page_project).
--
-- It needs migration 108 (agents outside T3). Nothing needs dispatch paused: nothing a running pass uses changes. Each
-- refusal below leaves the database exactly as it was and says what to settle; the NOTICE counts every table it drops,
-- by name, so a rehearsal's counts can be checked by eye. The dropped rows come back only from the backup taken before.

-- ---- what must hold first ----

DO $$
DECLARE old text[]:=ARRAY['pickup_assignments','pickup_capacity','pickup_followups','pickup_leads','pickup_manual_owners',
  'pickup_policies','pickup_receipts','pickup_resumes','pickup_route_decisions','pickup_route_requests','pickup_standing',
  'pickup_waits','pickup_work_outcomes','agent_links'];
 oids oid[]; missing text; r record; names text;
BEGIN
 IF to_regprocedure('work_outside_claim()') IS NULL THEN
   RAISE EXCEPTION 'Migration 109 follows 108 (agents outside T3): upgrade to it first'; END IF;
 IF to_regprocedure('dispatch_page_allowed(uuid,uuid)') IS NOT NULL OR to_regprocedure('dispatch_page_project(uuid,uuid)') IS NOT NULL OR EXISTS(SELECT 1 FROM information_schema.columns
   WHERE table_schema=current_schema() AND table_name='dispatch_settings' AND column_name='page_settings') THEN
   RAISE EXCEPTION 'Migration 109 has run in part: tell the maintainers'; END IF;
 SELECT t INTO missing FROM unnest(old) WITH ORDINALITY x(t,o) WHERE to_regclass(format('%I.%I',current_schema(),t)) IS NULL ORDER BY o LIMIT 1;
 IF missing IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 109 expects the old dispatch tables as migration 108 leaves them, and % is missing: tell the maintainers',missing; END IF;
 oids:=ARRAY(SELECT format('%I.%I',current_schema(),t)::regclass::oid FROM unnest(old) t);
 -- Anything outside Rhythm's own objects that still points at one: a reference, a view, a function.
 SELECT c.conrelid::regclass AS source,c.confrelid::regclass AS target,c.conname INTO r FROM pg_constraint c
  WHERE c.contype='f' AND c.confrelid=ANY(oids) AND NOT c.conrelid=ANY(oids) ORDER BY c.conrelid::regclass::text,c.conname LIMIT 1;
 IF r.conname IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 109 removes the old dispatch tables, but % still refers to % (%): remove that reference, then upgrade (if it is Rhythm''s own, tell the maintainers)',
     r.source,r.target,r.conname; END IF;
 SELECT w.ev_class::regclass AS view,d.refobjid::regclass AS target INTO r FROM pg_depend d JOIN pg_rewrite w ON w.oid=d.objid
  WHERE d.classid='pg_rewrite'::regclass AND d.refclassid='pg_class'::regclass AND d.refobjid=ANY(oids) AND NOT w.ev_class=ANY(oids)
  ORDER BY w.ev_class::regclass::text,d.refobjid::regclass::text LIMIT 1;
 IF r.view IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 109 removes the old dispatch tables, but the view % reads %: remove it, then upgrade (if it is Rhythm''s own, tell the maintainers)',
     r.view,r.target; END IF;
 names:='\m('||array_to_string(old,'|')||')\M';
 SELECT p.oid::regprocedure AS fn,(regexp_match(p.prosrc,names))[1] AS target INTO r FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname NOT LIKE 'pg\_toast%' AND p.prosrc ~ names
    AND NOT (p.pronamespace=current_schema()::regnamespace AND p.proname IN ('work_frozen','model_history_frozen','dispatch_history_frozen',
      'frozen_row_cleared','checked_tables','dispatch_auto_approve'))
  ORDER BY p.oid::regprocedure::text LIMIT 1;
 IF r.fn IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 109 removes the old dispatch tables, but the function % still names %: change or remove it, then upgrade (if it is Rhythm''s own, tell the maintainers)',
     r.fn,r.target; END IF;
 -- The install has not finished moving off them: a check asked the old way, with options of its own, is still open (any
 -- source: one carried from before the work layer, or one 102's reconcile command wrote until 106; Agent Team's Needs you
 -- clause), or a running lead has not had the rename message (the wake's condition). Each is settled on the version the
 -- install ran before, since this one does not start until the migration applies.
 SELECT q.ticket INTO r FROM work_receipts q JOIN memory_work w ON w.memory_id=q.ticket
  WHERE q.kind='check' AND q.answer IS NULL AND q.detail ? 'options' AND w.state NOT IN ('done','cancelled')
    AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=q.ticket AND s.detail->'supersedes' ? q.id::text)
    AND (q.source<>'carried' OR EXISTS(SELECT 1 FROM work_current_outcomes o WHERE o.item=q.ticket AND o.outcome=q.id))
  ORDER BY q.ticket LIMIT 1;
 IF r.ticket IS NOT NULL THEN
   RAISE EXCEPTION 'A check asked the old way, with its own options, is still open on ticket %: start the version you ran before, answer it under Needs you on Agent Team (move the ticket to Ready first if it is in Backlog), then upgrade',
     r.ticket; END IF;
 IF EXISTS(SELECT 1 FROM dispatch_log n WHERE n.kind='notice' AND n.event='upgrade' AND n.told_at IS NULL AND n.closed_at IS NULL
   AND (n.lead IS NULL OR EXISTS(SELECT 1 FROM dispatch_leads l WHERE l.id=n.lead AND l.state<>'closed'))
   AND EXISTS(SELECT 1 FROM agent_threads t WHERE t.connection_id=n.connection_id AND t.gone_at IS NULL AND NOT t.archived
     AND t.thread_id=coalesce((SELECT l.thread FROM dispatch_leads l WHERE l.id=n.lead),
       CASE WHEN n.to_role='orchestrator' THEN (SELECT s.orchestrator FROM dispatch_settings s WHERE s.connection_id=n.connection_id) END))) THEN
   RAISE EXCEPTION 'Rhythm''s message about the dispatch rename has not reached every running lead yet: start the version you ran before and resume dispatch until it is sent (rhythm dispatch inbox lists it), or end a lead that is gone with rhythm dispatch end <lead>, then upgrade';
 END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- ---- the one fact carried, and the counts ----

-- A ticket a standing rule approved before migration 102 whose approval had ended by then (102 carried those in force):
-- a withdrawn approval, ended by a rule, at its issue time (when it ended was never recorded), so dispatch_auto_approve
-- never approves it again and verify_grant answers withdrawn. A ticket with no project cannot be auto-approved.
CREATE TEMP TABLE finish_counts ON COMMIT DROP AS SELECT
 (SELECT count(*) FROM pickup_assignments) AS pickup_assignments,(SELECT count(*) FROM pickup_capacity) AS pickup_capacity,
 (SELECT count(*) FROM pickup_followups) AS pickup_followups,(SELECT count(*) FROM pickup_leads) AS pickup_leads,
 (SELECT count(*) FROM pickup_manual_owners) AS pickup_manual_owners,(SELECT count(*) FROM pickup_policies) AS pickup_policies,
 (SELECT count(*) FROM pickup_receipts) AS pickup_receipts,(SELECT count(*) FROM pickup_resumes) AS pickup_resumes,
 (SELECT count(*) FROM pickup_route_decisions) AS pickup_route_decisions,(SELECT count(*) FROM pickup_route_requests) AS pickup_route_requests,
 (SELECT count(*) FROM pickup_standing) AS pickup_standing,(SELECT count(*) FROM pickup_waits) AS pickup_waits,
 (SELECT count(*) FROM pickup_work_outcomes) AS pickup_work_outcomes,(SELECT count(*) FROM agent_links) AS agent_links,
 (SELECT count(*) FROM agent_links WHERE source='person') AS person_links,(SELECT count(*) FROM agent_links WHERE source='launch') AS launch_links,
 0::bigint AS standing_kept;
WITH kept AS (
 INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at,carried,withdrawn_at,withdrawn_how)
 SELECT s.item,m.project_id,s.id,'standing',s.item_revision,s.issued_at,true,s.issued_at,'rule'
 FROM pickup_standing s JOIN memories m ON m.id=s.item
 WHERE m.project_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=s.item)
 ON CONFLICT DO NOTHING RETURNING 1)
UPDATE finish_counts SET standing_kept=(SELECT count(*) FROM kept);

-- ---- the functions that named them ----

-- The list in force less the two dropped tables, in its order (098's way). Before the drop: after it the old list's text
-- could not be cast.
DO $$ DECLARE tables regclass[]:=ARRAY(SELECT t FROM unnest(checked_tables()) WITH ORDINALITY x(t,o)
    WHERE t::text NOT IN ('pickup_manual_owners','pickup_work_outcomes') ORDER BY o);
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- 106's body. The one change: the pickup_standing clause goes, since every ticket it named now has an approval (above).
CREATE OR REPLACE FUNCTION dispatch_auto_approve(p_connection uuid) RETURNS integer LANGUAGE plpgsql SECURITY DEFINER AS $$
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
   AND NOT EXISTS(SELECT 1 FROM dashboard_writes d WHERE d.dashboard_id=k.board AND d.kind='log'
     AND (d.target->>'log'='t3-work-dispatch' AND d.name=ANY(k.grant_writes) OR d.target->>'log'='t3-work-pickup')
     AND string_to_array(d.after->>'note',' ') && ARRAY['+'||m.id::text,'-'||m.id::text])
 ON CONFLICT DO NOTHING;
 GET DIAGNOSTICS n=ROW_COUNT;
 RETURN n;
END $$;

-- 108's body. The one change: a check is answered A (Completed) or B (Didn't work), the only options any open check offers
-- (a check asked the old way, with options of its own, was answered before this ran: P7).
CREATE OR REPLACE FUNCTION work_answer_check(p_principal uuid, p_receipt uuid, p_expected integer, p_choice text)
 RETURNS integer
 LANGUAGE plpgsql
 SECURITY DEFINER
AS $function$
DECLARE r work_receipts; m memories; label text; ship boolean; t uuid; lane work_lanes;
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
 IF p_choice IS NULL OR p_choice NOT IN ('A','B') THEN RAISE EXCEPTION 'Choose A (Completed) or B (Didn''t work)' USING ERRCODE='22023'; END IF;
 label:=CASE p_choice WHEN 'A' THEN 'Completed' ELSE 'Didn''t work' END;
 IF r.answer IS NOT NULL THEN
   IF r.answer=p_choice AND r.answered_by=p_principal THEN RETURN m.revision; END IF;
   RAISE EXCEPTION 'This request already has an answer' USING ERRCODE='22023';
 END IF;
 UPDATE work_receipts SET answer=p_choice,answered_by=p_principal,answered_at=clock_timestamp() WHERE id=p_receipt;
 rev:=m.revision;
 IF r.source='outside' AND p_choice='A' THEN
   -- Checked by the person: every ticket of that closing report still in Review becomes Done, unless it was closed again
   -- since (a newer check answers for it). A milestone too: the person's answer is the person's close (D19).
   FOR t IN SELECT x.ticket FROM work_receipts x WHERE x.report=(r.detail->'outside'->>'closing')::uuid AND x.kind='closing'
     ORDER BY x.ticket LOOP
     CONTINUE WHEN NOT EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=t AND w.state='review')
       OR EXISTS(SELECT 1 FROM work_receipts later WHERE later.ticket=t AND later.kind='closing'
         AND later.sequence>(SELECT max(y.sequence) FROM work_receipts y WHERE y.report=(r.detail->'outside'->>'closing')::uuid AND y.ticket=t));
     PERFORM work_move(p_principal,t,'done','owner',p_receipt,'Checked by the owner.','app','agent-team');
   END LOOP;
   SELECT revision INTO rev FROM memories WHERE id=r.ticket;
 END IF;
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

-- ---- settings from a page (docs/dev/agent-team.md, Settings from a page) ----

-- Whether a page may change this T3's ship rules, lead pins and model pool, as the operator allows it on the host.
ALTER TABLE dispatch_settings ADD COLUMN page_settings boolean NOT NULL DEFAULT false;

-- Why a page may not change this T3's dispatch settings now, or null: the page's login must be a person's app login, the
-- operator must have turned page settings on for this T3, and with memory scopes on the person must be a family admin.
CREATE FUNCTION dispatch_page_allowed(p_principal uuid,p_connection uuid) RETURNS text LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE k dispatch_settings; person text;
BEGIN
 IF NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled AND role='app') THEN
   RETURN 'Changing dispatch settings is not available to this login'; END IF;
 SELECT * INTO k FROM dispatch_settings WHERE connection_id=p_connection;
 IF k.connection_id IS NULL THEN
   RETURN 'Dispatch is not configured for this T3: rhythm dispatch configure --connection <id> sets it up'; END IF;
 IF NOT k.page_settings THEN
   RETURN 'Changing these from a page is off for this T3. On the engine''s host: rhythm dispatch configure --page-settings on'; END IF;
 IF scopes_on() THEN
   SELECT p.person_id INTO person FROM principals p WHERE p.id=p_principal;
   IF person IS NULL OR NOT EXISTS(SELECT 1 FROM memberships m WHERE m.person_id=person AND m.role='admin') THEN
     RETURN 'Only a Family admin changes these here (the operator makes one with rhythm family admin <id>)'; END IF;
 END IF;
 RETURN NULL;
END $$;

-- Why a page on this T3 may not change a project's rules, or null: only the T3 that dispatches the project
-- (dispatch_connection_of) keeps them from a page, so a page on one T3 never sets the rules of a project another T3
-- dispatches, where page settings may be off. A project no T3 dispatches yet takes its rules on the engine's host only:
-- its rules would otherwise sit with the page's T3 and bind the T3 that comes to dispatch it.
CREATE FUNCTION dispatch_page_project(p_project uuid,p_connection uuid) RETURNS text LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE home uuid:=dispatch_connection_of(p_project);
BEGIN
 IF home IS NULL THEN
   RETURN 'No T3 dispatches this project yet, so a page does not change its rules: map it to a T3 project, or set them on the engine''s host with rhythm dispatch rules <project>'; END IF;
 -- A project another T3 dispatches now whose rules this one still keeps: dispatch_rule reads them here, and no page can
 -- change them (that T3 refuses rules kept with another), so the operator does.
 IF home<>p_connection AND EXISTS(SELECT 1 FROM dispatch_settings s WHERE s.connection_id=p_connection AND s.project_rules ? p_project::text) THEN
   RETURN 'Another T3 dispatches this project now, but this T3 keeps its rules, which dispatch still applies: change them on the engine''s host with rhythm dispatch rules <project> --connection <id>'; END IF;
 IF home<>p_connection THEN
   RETURN 'Another T3 dispatches this project: change its rules from a page on that T3, or on the engine''s host with rhythm dispatch rules <project> --connection <id>'; END IF;
 RETURN NULL;
END $$;

-- 106's body. The one change, its first check: only a system or an app login calls it; the operator changes every rule; a
-- page (an app login) changes the ship rule and the lead pin where dispatch_page_allowed lets it, and never auto-approval
-- or the permission mode. The rules event says which.
CREATE OR REPLACE FUNCTION dispatch_set_rules(p_principal uuid,p_connection uuid,p_project uuid,p_ship boolean,p_auto text[],p_lead text,p_mode text)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k dispatch_settings; rules jsonb; withdrawn integer:=0; who text; reason text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN
   RAISE EXCEPTION 'Changing dispatch settings is not available to this login' USING ERRCODE='42501'; END IF;
 who:=CASE WHEN principal_has_role(p_principal,ARRAY['system']) AND EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled
     AND role='system' AND name='dispatch-operator') THEN 'operator' END;
 IF who IS NULL THEN
   IF p_auto IS NOT NULL OR p_mode IS NOT NULL THEN
     RAISE EXCEPTION 'Auto-approval and the permission mode are set on the engine''s host: rhythm dispatch rules <project>' USING ERRCODE='42501'; END IF;
   reason:=dispatch_page_allowed(p_principal,p_connection);
   IF reason IS NOT NULL THEN RAISE EXCEPTION '%',reason USING ERRCODE='42501'; END IF;
   who:='page';
 END IF;
 IF p_project IS NULL OR NOT EXISTS(SELECT 1 FROM memory_projects WHERE id=p_project) THEN
   RAISE EXCEPTION 'No such project' USING ERRCODE='22023'; END IF;
 IF who='page' THEN
   reason:=dispatch_page_project(p_project,p_connection);
   IF reason IS NOT NULL THEN RAISE EXCEPTION '%',reason USING ERRCODE='42501'; END IF;
 END IF;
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
 VALUES(p_principal,'rules',k.mode,p_connection,jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn,'by',who));
 RETURN jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn);
END $$;

-- ---- the drop ----

DROP TABLE pickup_receipts, pickup_resumes, pickup_assignments, pickup_leads, pickup_manual_owners, pickup_work_outcomes,
  pickup_policies, pickup_standing, pickup_capacity, pickup_waits, pickup_route_requests, pickup_route_decisions,
  pickup_followups, agent_links;
DROP FUNCTION work_frozen(), model_history_frozen(), dispatch_history_frozen(), frozen_row_cleared(oid,jsonb,jsonb);

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'dispatch_auto_approve(uuid)'::regprocedure,
  'work_answer_check(uuid,uuid,integer,text)'::regprocedure,
  'dispatch_page_allowed(uuid,uuid)'::regprocedure,
  'dispatch_page_project(uuid,uuid)'::regprocedure,
  'dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
 REVOKE ALL ON FUNCTION checked_tables() FROM PUBLIC;
END $$;

-- What it did, so a rehearsal's counts can be checked by eye against the live database's.
DO $$ DECLARE c finish_counts; total bigint; connections bigint; BEGIN
 SELECT * INTO c FROM finish_counts;
 total:=c.pickup_assignments+c.pickup_capacity+c.pickup_followups+c.pickup_leads+c.pickup_manual_owners+c.pickup_policies
   +c.pickup_receipts+c.pickup_resumes+c.pickup_route_decisions+c.pickup_route_requests+c.pickup_standing+c.pickup_waits
   +c.pickup_work_outcomes+c.agent_links;
 SELECT count(*) INTO connections FROM dispatch_settings;
 RAISE NOTICE 'finish: dropped 14 old dispatch tables holding % rows (pickup_assignments %, pickup_capacity %, pickup_followups %, pickup_leads %, pickup_manual_owners %, pickup_policies %, pickup_receipts %, pickup_resumes %, pickup_route_decisions %, pickup_route_requests %, pickup_standing %, pickup_waits %, pickup_work_outcomes %, agent_links %)',
   total,c.pickup_assignments,c.pickup_capacity,c.pickup_followups,c.pickup_leads,c.pickup_manual_owners,c.pickup_policies,
   c.pickup_receipts,c.pickup_resumes,c.pickup_route_decisions,c.pickup_route_requests,c.pickup_standing,c.pickup_waits,
   c.pickup_work_outcomes,c.agent_links;
 RAISE NOTICE 'finish: % tickets a standing rule approved before migration 102 are kept as withdrawn approvals, so none is approved again',c.standing_kept;
 RAISE NOTICE 'finish: % session links made by a person and % made by a launch are gone; Agent Team finds a session''s ticket by its lane and its launch',
   c.person_links,c.launch_links;
 RAISE NOTICE 'finish: page settings are off on % T3 connection(s); rhythm dispatch configure --page-settings on lets a page change ship, the lead pin and the model pool',
   connections;
END $$;
