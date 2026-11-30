-- The owner's Close (docs/dev/agent-team.md, Projects; docs/dev/work-layer.md, Status by evidence): a ticket in Review
-- that is the owner's to close, a milestone above all, is marked Done from the Projects page with one line on what it
-- delivered, kept as its summary. No table changes; two functions:
--
-- 1. work_owner_close_refusal(ticket): why the owner may not close it from a page, in the words the page shows, or null.
--    The projects feed gives it on each card in Review (work.close), so the page draws Close only where the write below
--    takes it, and the write refuses in the same words. Refused: a ticket not in Review; one a check under Needs you
--    closes (its own open check, or an outside session's check whose closing report names it); one a live claim holds; an
--    ordinary ticket in the work layer (an approval in force, an open lane, or a lead's outcome), whose status moves by
--    evidence; a milestone or a feature that waits on other work (they stop at Review: no evidence closes them) with an
--    approval in force whose lead has not verified it since its newest closing report; and one with pieces still open.
-- 2. work_owner_close(principal, ticket, revision, summary): only the app's login (a person at the page; the AI clients'
--    harness login has no page write), at the revision the page read, refused in those words, else update_memory_work
--    makes it Done as the app channel with the summary (history: work_changed, client "Projects Close").
--
-- It follows migration 110 (shared-login checks). Nothing needs dispatch paused.

DO $$ BEGIN
 IF NOT EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid='dispatch_settings'::regclass AND attname='refused_options' AND NOT attisdropped) THEN
   RAISE EXCEPTION 'Migration 111 follows 110 (shared-login checks): upgrade to it first'; END IF;
 IF to_regprocedure('work_owner_close_refusal(uuid)') IS NOT NULL OR to_regprocedure('work_owner_close(uuid,uuid,integer,text)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 111 has run in part: tell the maintainers'; END IF;
END $$;

CREATE FUNCTION work_owner_close_refusal(p_ticket uuid) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE w memory_work; stops boolean; claim text; total integer; done integer; cancelled integer;
BEGIN
 SELECT * INTO w FROM memory_work WHERE memory_id=p_ticket;
 IF w.memory_id IS NULL THEN RETURN 'This memory is no work item.'; END IF;
 IF w.state<>'review' THEN RETURN format('Close is for a ticket in Review, and this one is %s.',initcap(w.state)); END IF;
 -- A check a person runs closes it: its own, or the check an outside session's closing report raised on that report's
 -- first ticket (its Mark completed makes each ticket of the report Done).
 IF EXISTS(SELECT 1 FROM work_open_checks(p_ticket)) OR EXISTS(
   SELECT 1 FROM work_receipts q JOIN work_receipts y ON y.report=(q.detail->'outside'->>'closing')::uuid AND y.kind='closing'
   WHERE q.kind='check' AND q.source='outside' AND q.answer IS NULL AND y.ticket=p_ticket
     AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=q.ticket AND s.detail->'supersedes' ? q.id::text)
     AND NOT EXISTS(SELECT 1 FROM work_receipts newer WHERE newer.ticket=p_ticket AND newer.kind='closing' AND newer.sequence>y.sequence)) THEN
   RETURN 'It waits for your check under Needs you: Mark completed there closes it.';
 END IF;
 claim:=(memory_work_claim(p_ticket)).label;
 IF claim IS NOT NULL THEN
   RETURN format('%s holds this ticket now: Close waits until it releases it or closes its work.',claim);
 END IF;
 stops:=coalesce(work_stops_at_review(p_ticket),false);
 IF NOT stops AND work_in_layer(p_ticket) THEN
   RETURN 'This ticket''s status moves by evidence: its lead''s check or your Mark completed under Needs you closes it.';
 END IF;
 SELECT count(*),count(*) FILTER (WHERE d.state='done'),count(*) FILTER (WHERE d.state='cancelled') INTO total,done,cancelled
 FROM memory_work_depends(p_ticket) d;
 IF done+cancelled<total THEN
   RETURN format('%s of %s pieces done. Close is offered once every piece is Done or Cancelled.',done,total-cancelled);
 END IF;
 IF stops AND work_current_grant(p_ticket) IS NOT NULL AND NOT EXISTS(
   SELECT 1 FROM work_current_outcomes o JOIN work_receipts v ON v.id=o.outcome
   WHERE o.item=p_ticket AND o.awaiting_closure AND v.outcome_kind='verified'
     AND NOT EXISTS(SELECT 1 FROM work_receipts c WHERE c.ticket=p_ticket AND c.kind='closing' AND c.sequence>v.sequence)) THEN
   RETURN 'Its lead verifies it first: then it is yours to close here.';
 END IF;
 RETURN NULL;
END $$;

CREATE FUNCTION work_owner_close(p_principal uuid, p_ticket uuid, p_expected integer, p_summary text) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; w memory_work; why text; reply jsonb;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'A person closes a ticket from the app' USING ERRCODE='42501'; END IF;
 -- Locked as update_memory_work locks them (the scopes setting, the memory, its work row), so nothing moves the ticket
 -- between the refusal's read and the change.
 m:=memory_for_change(p_principal,p_ticket,NULL,lock_memory_scopes());
 SELECT * INTO w FROM memory_work WHERE memory_id=m.id FOR UPDATE;
 IF w.memory_id IS NULL THEN RAISE EXCEPTION 'This memory is no work item' USING ERRCODE='22023'; END IF;
 IF p_expected IS NULL OR p_expected<>m.revision THEN
   RAISE EXCEPTION 'The ticket changed since this page read it (revision % now). Reload, then close it again',m.revision USING ERRCODE='40001'; END IF;
 why:=work_owner_close_refusal(m.id);
 IF why IS NOT NULL THEN RAISE EXCEPTION '%',why USING ERRCODE='22023'; END IF;
 reply:=update_memory_work(p_principal,m.id,jsonb_build_object('state','done','summary',p_summary),m.revision,'app','Projects Close');
 RETURN reply;
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_owner_close_refusal(uuid)'::regprocedure,
  'work_owner_close(uuid,uuid,integer,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the tickets in Review now, and how many of them the owner may close
-- from Projects once this release is in.
DO $$ DECLARE review bigint; closable bigint; BEGIN
 SELECT count(*),count(*) FILTER (WHERE work_owner_close_refusal(w.memory_id) IS NULL) INTO review,closable
 FROM memory_work w WHERE w.state='review';
 RAISE NOTICE 'owner close: % ticket(s) in Review, % of them the owner may close from Projects',review,closable;
END $$;
