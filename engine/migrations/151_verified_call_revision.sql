-- A verification that sets a ticket's public release call stays the ticket's current one (docs/dev/work-layer.md, Public release calls).
--
-- Since migration 149 a lead's verification of a code ticket writes its call as a tag, in the same transaction as the
-- receipt, and that raises the ticket's revision. The receipt kept the revision from before the tag. A milestone, a goal
-- above all, stops at Review for the owner, and work_current_outcomes (106) counts its verification only at the ticket's
-- own revision: so the verification was out of date the moment it was made, the owner was not offered Close ("Its lead
-- verifies it first: then it is yours to close here.") and the lead was told nothing. A second verification went through,
-- since the tag was there by then.
--
-- The receipt now takes the revision that setting the call leaves (release_call_set returns it, and it is unchanged when
-- the tag was there already). Any later change of the ticket still makes the verification out of date, as before.
-- work_report is replaced in place from its current definition (pg_get_functiondef): one statement of 149's, refusing to
-- run if it is not there exactly once.
--
-- It follows migration 150 and changes no row, so dispatch need not be paused. A milestone already left waiting this way
-- is counted below: its lead verifies it once more.

DO $$ DECLARE def text; BEGIN
 IF to_regprocedure('memory_team_unlink(uuid,made_links,boolean)') IS NULL
   OR to_regprocedure('release_call_set(uuid,uuid,text,text,text,text)') IS NULL THEN
   RAISE EXCEPTION 'Migration 151 follows 150 (team record unlink): upgrade to it first'; END IF;
 def:=pg_get_functiondef('work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure);
 IF position('rev:=release_call_set(' in def)>0 THEN
   RAISE EXCEPTION 'Migration 151 has run already: tell the maintainers'; END IF;
END $$;

DO $$ DECLARE fn regprocedure:='work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure; def text;
 anchor text:='PERFORM release_call_set(p_principal,item,release_call_word(detail->''checks''->>''public-release''),detail->''checks''->>''public-release'',channel,p_client);';
 replacement text:='rev:=release_call_set(p_principal,item,release_call_word(detail->''checks''->>''public-release''),detail->''checks''->>''public-release'',channel,p_client);
       UPDATE work_receipts SET revision=rev WHERE id=receipt;';
BEGIN
 def:=pg_get_functiondef(fn);
 IF (length(def)-length(replace(def,anchor,'')))/length(anchor)<>1 THEN
   RAISE EXCEPTION 'Migration 151 found an unexpected %: tell the maintainers',fn; END IF;
 EXECUTE replace(def,anchor,replacement);
END $$;

-- What it found, for a rehearsal: tickets in Review whose newest outcome is a verification that its own call put out of date.
DO $$ DECLARE waiting bigint; BEGIN
 SELECT count(*) INTO waiting FROM work_current_outcomes o JOIN memories m ON m.id=o.item JOIN memory_work w ON w.memory_id=o.item
 WHERE w.state='review' AND o.detail->>'kind'='verified' AND o.revision+1=m.revision
   AND EXISTS(SELECT 1 FROM memory_events e WHERE e.memory_id=m.id AND e.revision=m.revision AND e.event='updated' AND e.detail ? 'releaseCall');
 RAISE NOTICE 'verified call: % ticket(s) in Review whose verification its own public release call put out of date, for the lead to verify once more; no row changed',waiting;
END $$;
