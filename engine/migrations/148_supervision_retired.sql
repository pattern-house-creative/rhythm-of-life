-- A supervision review interrupted by an account move is retired (docs/dev/dispatch.md, Proactive supervision). A review is bound to the account its orchestrator ran on when it was told, and an assessment is accepted
-- only from that account. When the orchestrator's thread moves to another account before the review's assessments are
-- all in (a usage-limit move, a move between turns, the owner's move, a switch by hand in T3), the minute pass closes
-- that review and logs why as one dispatch event, supervision_retired, whose words a person reads on Agent Team's
-- timeline and in dispatch's event log; a fresh review then goes to the account the thread runs on now.
--
-- This migration only adds that event name to dispatch_log's event check, as 141 and 142 added theirs. No row changes,
-- no function changes and no ticket moves, so dispatch need not be paused. An engine of the release before runs against
-- it unchanged (it never writes the name); this release's engine writes it, so it needs the migration.

DO $$ BEGIN
 IF NOT EXISTS(SELECT FROM pg_attribute WHERE attrelid='resources'::regclass AND attname='relationship_record' AND NOT attisdropped)
   OR NOT EXISTS(SELECT FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check'
     AND pg_get_constraintdef(oid) LIKE '%''supervision_settings''%') THEN
   RAISE EXCEPTION 'Migration 148 follows 147 (star record): upgrade to it first'; END IF;
 IF EXISTS(SELECT FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check'
     AND pg_get_constraintdef(oid) LIKE '%''supervision_retired''%') THEN
   RAISE EXCEPTION 'Migration 148 has run already: tell the maintainers'; END IF;
END $$;

DO $$ DECLARE rule text;
BEGIN
 SELECT pg_get_expr(conbin,conrelid) INTO STRICT rule FROM pg_constraint
 WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check';
 ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check;
 EXECUTE 'ALTER TABLE dispatch_log ADD CONSTRAINT dispatch_log_event_check CHECK (event=''supervision_retired'' OR '||rule||')';
END $$;
