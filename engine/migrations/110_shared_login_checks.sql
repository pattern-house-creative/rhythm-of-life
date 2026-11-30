-- Checks on a shared login (docs/dev/agent-team.md, Checks on Needs you): with memory scopes off, every check can be
-- answered from the household's app login, whoever it names.
--
-- A check is addressed to a person's id or to household (report_work, kind check). Until now work_answer_check took an
-- answer only from the household's login for a household check, or from the named person's own app login for a person's
-- check. With memory scopes off (every install's default) the app has one shared login that speaks for no person, so a
-- check that named a person could not be answered at all. Now, while scopes are off, a check that names a person is the
-- household's, as every memory is; with scopes on the rule stays as it was: only that person's own app login answers it.
-- Agent Team's feed reads the same rule (canAnswer), so the page and this function agree. Checks already open are answerable
-- too: nothing is rewritten, the check keeps the person it names.
--
-- It needs migration 109. It changes the answer function and adds the dispatch fields for model option refusals.
-- The NOTICE counts the open checks that name a
-- person, which the household's login answers from now on while scopes are off. The number is provisional: another change
-- may take 110 first, and this one is renumbered then (docs/dev/migration-compat.md).

DO $$
BEGIN
 IF to_regprocedure('dispatch_page_allowed(uuid,uuid)') IS NULL THEN
   RAISE EXCEPTION 'Migration 110 follows 109 (finish): upgrade to it first'; END IF;
END $$;

-- 109's body. The one change: the person a check names is required only while memory scopes are on.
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
 -- The one change: with memory scopes off the household is one reader and its shared app login speaks for no person, so a
 -- check that names a person is the household's to answer. With scopes on, only that person's own app login answers it.
 IF scopes_on() AND r.for_person<>'household' AND r.for_person IS DISTINCT FROM (SELECT person_id FROM principals WHERE id=p_principal) THEN
   RAISE EXCEPTION 'This check is for %: only their own sign-in answers it',r.for_person USING ERRCODE='42501'; END IF;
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


DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION work_answer_check(uuid,uuid,integer,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 REVOKE ALL ON FUNCTION work_answer_check(uuid,uuid,integer,text) FROM PUBLIC;
END $$;

-- Keep the exact pool pick across a restart. Two targets may use the same provider and model.
ALTER TABLE dispatch_leads ADD COLUMN picked_target text, ADD COLUMN picked_option text, ADD COLUMN pool_revision text;
-- A full-size valid pool still has room for every refusal. Saving the pool clears this separate field atomically.
ALTER TABLE dispatch_settings ADD COLUMN refused_options jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(refused_options)='object');

-- What it changed, so a rehearsal's count can be checked by eye against the live database's.
DO $$ DECLARE n bigint; BEGIN
 SELECT count(*) INTO n FROM work_receipts q JOIN memory_work w ON w.memory_id=q.ticket
 WHERE q.kind='check' AND q.answer IS NULL AND q.for_person<>'household' AND w.state IN ('ready','active','review')
   AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=q.ticket AND s.detail->'supersedes' ? q.id::text);
 RAISE NOTICE 'shared login checks: % open check(s) name a person; memory scopes are %, so %',n,
   CASE WHEN scopes_on() THEN 'on' ELSE 'off' END,
   CASE WHEN scopes_on() THEN 'only that person''s own app login answers each' ELSE 'the household''s app login answers them' END;
END $$;
