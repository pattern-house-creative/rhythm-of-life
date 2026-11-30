-- A note on a ticket from Projects (docs/dev/agent-team.md, Projects; docs/dev/dispatch.md, The inbox and wake-ups): a
-- person adds a few lines in their own words to a ticket from its card. No new kind of record: the note is a dated update
-- on the ticket memory itself, as append writes one ("[Update YYYY-MM-DD]: ..."), written as the app's login and screened
-- as any memory text is; a note that would hold the ticket for review is refused instead. When an agent works the ticket
-- under dispatch, its lead is told with a notice in Rhythm's own words ("the owner added a note to ticket <id>: read it
-- again with get."), never the note's.
--
-- 1. The dispatch log takes the event `note`: a notice to a lead. Its check is rebuilt from the names it allows now with
--    `note` added, so no other migration's names are lost.
-- 2. work_owner_note_lead(ticket): the open lead a note on this ticket tells, or null: the lead the approval in force was
--    handed to (as work_current_grant reads it), else the lead of the approval a live dispatched claim names
--    ("T3 dispatch/<approval>/..."). A session outside T3, any other claim and a ticket no agent works have none.
-- 3. work_owner_note_tells(ticket): what a note on it does, in the words the card shows (the projects feed's work.note):
--    who is told and when, or that nobody is and the note waits on the ticket. Never the ticket's text or a claim's id.
-- 4. work_owner_note(principal, ticket, revision, text): only the app's login (a person at the page), at the revision the
--    page read, a note of 1 to 1000 characters; append_memory adds it as the app channel (history: appended, client
--    "Projects note"). A note that would hold the ticket for review (its words screened, or the ticket past its size) is
--    refused with the hold's reason as its hint, and nothing is saved: a held ticket would stop a dispatched claim's
--    renewal. Then, when work_owner_note_lead names a lead, one `note` notice to it, keyed by the ticket's new
--    revision, so a note is told once; an earlier note's notice to that lead not told yet is closed, since this one says
--    the same. The notice waits like any other: told at the lead's next wake, only while dispatch is on there, and while
--    the ticket is held for review (held some other way) it is not told at all until a person releases it
--    (DispatcherWake.Current).
--
-- It follows migration 111 (the owner's Close) and needs nothing of 112 or 114. Nothing needs dispatch paused: no notice
-- is written and nobody is woken by it.

DO $$ BEGIN
 IF to_regprocedure('work_owner_close(uuid,uuid,integer,text)') IS NULL THEN
   RAISE EXCEPTION 'Migration 113 follows 111 (the owner''s Close): upgrade to it first'; END IF;
 IF to_regprocedure('work_owner_note(uuid,uuid,integer,text)') IS NOT NULL OR to_regprocedure('work_owner_note_lead(uuid)') IS NOT NULL
   OR to_regprocedure('work_owner_note_tells(uuid)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 113 has run in part: tell the maintainers'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check') THEN
   RAISE EXCEPTION 'The dispatch log has no event check (dispatch_log_event_check): tell the maintainers'; END IF;
 IF pg_get_constraintdef((SELECT oid FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check')) ~ '''note''' THEN
   RAISE EXCEPTION 'The dispatch log takes note already: migration 113 has run in part, tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The event check: every name it takes now, in its order, and note.
DO $$ DECLARE names text[]; BEGIN
 names:=ARRAY(SELECT x.m[1] FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check')),'''([a-z_]+)''','g') WITH ORDINALITY x(m,o) ORDER BY x.o);
 IF cardinality(names)<40 OR NOT 'project_lead'=ANY(names) OR NOT 'arrival'=ANY(names) THEN
   RAISE EXCEPTION 'The dispatch log''s event check is not one this migration knows (% names): tell the maintainers',cardinality(names); END IF;
 EXECUTE format('ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check, ADD CONSTRAINT dispatch_log_event_check CHECK(event IN (%s))',
   (SELECT string_agg(quote_literal(n),',' ORDER BY o) FROM unnest(names||'note'::text) WITH ORDINALITY u(n,o)));
END $$;

-- 2. The open lead a note on this ticket tells, or null.
CREATE FUNCTION work_owner_note_lead(p_ticket uuid) RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT coalesce(
   (SELECT l.id FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead
    WHERE a.ticket=p_ticket AND a.grant_id=work_current_grant(p_ticket) AND a.withdrawn_at IS NULL AND l.state<>'closed'),
   (SELECT l.id FROM memory_work_claims c JOIN work_approvals a ON a.ticket=c.memory_id JOIN dispatch_leads l ON l.id=a.lead
    WHERE c.memory_id=p_ticket AND c.expires_at>now() AND c.label LIKE 'T3 dispatch/%' AND a.grant_id::text=lower(split_part(c.label,'/',2))
      AND l.state<>'closed' ORDER BY a.given_at DESC LIMIT 1))
$$;

-- 3. What a note on this ticket does, in the card's words.
CREATE FUNCTION work_owner_note_tells(p_ticket uuid) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE v_lead uuid; v_mode text; claim text;
BEGIN
 v_lead:=work_owner_note_lead(p_ticket);
 IF v_lead IS NOT NULL THEN
   SELECT s.mode INTO v_mode FROM dispatch_leads l LEFT JOIN dispatch_settings s ON s.connection_id=l.connection_id WHERE l.id=v_lead;
   RETURN CASE coalesce(v_mode,'off')
     WHEN 'on' THEN 'Its lead is told to read it again at its next wake.'
     WHEN 'paused' THEN 'Dispatch is paused: its lead is told to read it again once dispatch is resumed.'
     ELSE 'Dispatch is off: its lead is told to read it again once dispatch is on.' END;
 END IF;
 claim:=(memory_work_claim(p_ticket)).label;
 IF claim LIKE 'Outside/%' THEN
   RETURN format('A session outside T3 is working this ticket (%s): Rhythm can''t reach it, so the note waits on the ticket.',claim); END IF;
 IF claim IS NOT NULL THEN
   RETURN format('%s is working this ticket: Rhythm doesn''t tell it, so the note waits on the ticket.',claim); END IF;
 IF work_current_grant(p_ticket) IS NOT NULL THEN
   RETURN 'Approved and waiting for a lead: the lead reads the note with the ticket.'; END IF;
 RETURN 'No agent works this ticket: nobody is told, and the note waits on it.';
END $$;

-- 4. The note itself.
CREATE FUNCTION work_owner_note(p_principal uuid, p_ticket uuid, p_expected integer, p_text text) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; said text; v_lead uuid; l dispatch_leads; n bigint;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'A person adds a note from the app' USING ERRCODE='42501'; END IF;
 said:=btrim(coalesce(p_text,''),E' \t\r\n');
 IF said='' OR char_length(said)>1000 THEN
   RAISE EXCEPTION 'A note is a few lines in your own words, at most 1000 characters' USING ERRCODE='22023'; END IF;
 -- Locked as append_memory locks them (the scopes setting, then the memory), so the lead read below is the one the note
 -- reaches: dispatch_hand and dispatch_end_ticket lock the same memory first.
 m:=memory_for_change(p_principal,p_ticket,NULL,lock_memory_scopes());
 IF NOT EXISTS(SELECT 1 FROM memory_work WHERE memory_id=m.id) THEN RAISE EXCEPTION 'This memory is no work item' USING ERRCODE='22023'; END IF;
 IF p_expected IS NULL OR p_expected<>m.revision THEN
   RAISE EXCEPTION 'The ticket changed since this page read it (revision % now). Reload, then add the note again',m.revision USING ERRCODE='40001'; END IF;
 PERFORM append_memory(p_principal,m.id,said,m.revision,'app','Projects note',NULL);
 SELECT * INTO m FROM memories WHERE id=m.id;
 -- A note never holds its ticket: one that would (its words screened, or the ticket past its size) is refused, and the
 -- append goes with the refusal, so nothing is saved and no dispatched claim stops renewing over it.
 IF m.hold IS NOT NULL THEN
   RAISE EXCEPTION 'This note would hold the ticket for review: nothing was saved' USING ERRCODE='22023',HINT=m.hold; END IF;
 v_lead:=work_owner_note_lead(m.id);
 IF v_lead IS NOT NULL THEN
   SELECT * INTO l FROM dispatch_leads WHERE id=v_lead;
   -- An earlier note's notice to this lead not told yet says the same as this one: closed, and this one tells both.
   UPDATE dispatch_log SET closed_at=now() WHERE kind='notice' AND event='note' AND ticket=m.id AND lead=v_lead AND told_at IS NULL AND closed_at IS NULL;
   n:=dispatch_notice(l.connection_id,'note',m.id,'lead',v_lead,m.revision,NULL,'note:'||m.id||':'||m.revision,NULL,NULL,NULL);
 END IF;
 RETURN jsonb_build_object('work',m.id,'revision',m.revision,'hold',m.hold,'lead',v_lead,'notice',n);
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'work_owner_note_lead(uuid)'::regprocedure,
  'work_owner_note_tells(uuid)'::regprocedure,
  'work_owner_note(uuid,uuid,integer,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the open tickets a note would tell a lead about now (and on how many
-- of them dispatch is on, so the lead is told at its next wake), those a session Rhythm can't reach holds, and how many
-- event names the dispatch log takes now.
DO $$ DECLARE open_tickets bigint; leads bigint; running bigint; unreachable bigint; names integer; BEGIN
 SELECT count(*),count(*) FILTER (WHERE x.lead IS NOT NULL),
   count(*) FILTER (WHERE x.lead IS NOT NULL AND EXISTS(SELECT 1 FROM dispatch_leads l JOIN dispatch_settings s ON s.connection_id=l.connection_id
     WHERE l.id=x.lead AND s.mode='on')),
   count(*) FILTER (WHERE x.lead IS NULL AND (memory_work_claim(x.ticket)).label IS NOT NULL)
 INTO open_tickets,leads,running,unreachable
 FROM (SELECT w.memory_id AS ticket,work_owner_note_lead(w.memory_id) AS lead FROM memory_work w WHERE w.state IN ('backlog','ready','active','review')) x;
 SELECT count(*) INTO names FROM regexp_matches(pg_get_constraintdef((SELECT oid FROM pg_constraint
   WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check')),'''([a-z_]+)''','g');
 RAISE NOTICE 'owner note: % open ticket(s): a note tells a lead on % (% where dispatch is on), and nobody on % a session Rhythm can''t reach holds; the dispatch log takes % event names, note among them',
   open_tickets,leads,running,unreachable,names;
END $$;
