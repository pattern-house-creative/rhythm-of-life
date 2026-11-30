-- Agents outside T3 (docs/dev/work-layer.md, Outside T3; harness/hooks/work-hooks.md): a Claude Code or Codex session a
-- person runs on their own computer claims and reports like any agent, needs no approval to claim, and is refused only
-- where it would collide with dispatch. With no lead to verify its work, the person checks it.
--
-- 1. Token kind work-hook: a token that reads one project's open lane on one branch and one session's own claims through
--    POST /work-hook (work_hook_view), and nothing else, as the household or as one person. The admin audit records it like
--    the other token kinds.
-- 2. A plain claim through an AI client (channel mcp, not a dispatch label) is refused on a ticket whose approval in force
--    was ever handed to a lead, but for a lead's own milestone (work_outside_claim). A lane is dispatch's when it holds a
--    ticket handed to a lead (work_lane_dispatched), never by its T3 connection alone, and such a lane takes only tickets
--    handed to a lead of its T3 (work_lane_sides). A dispatched claim on a ticket a lane outside dispatch already holds
--    gives that lane its T3, as joining it does (work_lane_join, 106's body with that change).
-- 3. A closing report under a hooked label (Outside/<tag> - <client>) raises one check for the household: Mark completed
--    makes the report's tickets still in Review Done (work_outside_closing; work_answer_check, 106's body with that
--    branch). Its source, outside, is new, so no ship check reading and no merge report's auto-answer ever takes it for one.
--
-- It needs migrations 106 and 107 (slim dispatch and its project leads). Everything is additive: triggers fire on new rows
-- only, so nothing running changes meaning, and no work in flight has to be drained. A plain claim made before it on a
-- ticket dispatch holds keeps running until it ends or is released (a renewal is never checked again): the NOTICE names
-- each one. Each refusal below leaves the database as it was, in its own words.

DO $$
DECLARE roles text[]; persons text[]; sources text[];
BEGIN
 IF to_regclass('dispatch_settings') IS NULL OR NOT EXISTS(SELECT 1 FROM information_schema.columns
   WHERE table_schema=current_schema() AND table_name='dispatch_leads' AND column_name='project_lead') THEN
   RAISE EXCEPTION 'Migration 108 needs migrations 106 and 107 (slim dispatch and one project lead per project) applied first: upgrade to them, then run it';
 END IF;
 SELECT array_agg(DISTINCT x[1] ORDER BY x[1]) INTO roles FROM pg_constraint c CROSS JOIN LATERAL regexp_matches(pg_get_constraintdef(c.oid),'''([^'']+)''','g') x
  WHERE c.conrelid='principals'::regclass AND c.conname='principals_role_check';
 IF roles IS DISTINCT FROM ARRAY['app','capture','harness','ingest','legacy','reader','system'] THEN
   RAISE EXCEPTION 'Migration 108 expects the token roles migration 100 made: tell the maintainers';
 END IF;
 SELECT array_agg(DISTINCT x[1] ORDER BY x[1]) INTO persons FROM pg_constraint c CROSS JOIN LATERAL regexp_matches(pg_get_constraintdef(c.oid),'''([^'']+)''','g') x
  WHERE c.conrelid='principals'::regclass AND c.conname='principals_person_role';
 IF persons IS DISTINCT FROM ARRAY['app','capture','harness'] THEN
   RAISE EXCEPTION 'Migration 108 expects the tokens that may speak for a person as migration 067 left them: tell the maintainers';
 END IF;
 SELECT array_agg(DISTINCT x[1] ORDER BY x[1]) INTO sources FROM pg_constraint c CROSS JOIN LATERAL regexp_matches(pg_get_constraintdef(c.oid),'''([^'']+)''','g') x
  WHERE c.conrelid='work_receipts'::regclass AND c.conname='work_receipts_source_check';
 IF sources IS DISTINCT FROM ARRAY['agent','carried','engine'] OR EXISTS(SELECT 1 FROM work_receipts WHERE source NOT IN ('agent','engine','carried')) THEN
   RAISE EXCEPTION 'Migration 108 expects receipt sources as migration 102 made them: tell the maintainers';
 END IF;
 IF EXISTS(SELECT 1 FROM pg_proc WHERE pronamespace=current_schema()::regnamespace
   AND proname IN ('work_outside_claim','work_lane_dispatched','work_lane_sides','work_outside_closing','work_hook_view','work_hook_title')) THEN
   RAISE EXCEPTION 'Migration 108 has run in part: tell the maintainers';
 END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- ---- 1. the work-hook token ----

ALTER TABLE principals DROP CONSTRAINT principals_role_check,
 ADD CONSTRAINT principals_role_check CHECK(role IN ('legacy','system','harness','app','ingest','capture','reader','work-hook'));
-- A work-hook token may read as one person (rhythm token create <name> --role work-hook --person <id>): with memory scopes on
-- it sees that person's work and the household's, as their harness token does.
ALTER TABLE principals DROP CONSTRAINT principals_person_role,
 ADD CONSTRAINT principals_person_role CHECK(person_id IS NULL OR role IN ('harness','app','capture','work-hook'));

-- 101's body, with work-hook among the token kinds the admin audit records.
CREATE OR REPLACE FUNCTION admin_audit_principals() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE r principals:=CASE WHEN TG_OP='DELETE' THEN OLD ELSE NEW END; event text;
BEGIN
 IF NOT (r.role IN ('harness','ingest','legacy','capture','reader','work-hook') OR r.role='app' AND r.person_id IS NOT NULL) THEN RETURN NULL; END IF;
 event:=CASE WHEN TG_OP='INSERT' THEN 'token_made' WHEN TG_OP='DELETE' THEN 'token_deleted'
   WHEN NEW.enabled IS DISTINCT FROM OLD.enabled THEN CASE WHEN NEW.enabled THEN 'token_enabled' ELSE 'token_disabled' END END;
 IF event IS NOT NULL THEN
   PERFORM admin_event_row(event,r.person_id,r.id,jsonb_strip_nulls(jsonb_build_object('name',r.name,'role',r.role,'plugin',r.plugin,
     'terminal',CASE WHEN r.terminal THEN true END,'readProject',r.read_project,'readAs',r.read_as)));
 END IF;
 RETURN NULL;
END $$;

-- ---- 2. claims from outside dispatch ----

ALTER TABLE work_receipts DROP CONSTRAINT work_receipts_source_check,
 ADD CONSTRAINT work_receipts_source_check CHECK(source IN ('agent','engine','carried','outside'));

-- A plain claim through an AI client (docs/dev/work-layer.md, Outside T3): no approval needed, but never on a ticket whose
-- approval in force was ever handed to a lead, whether a lead is on it now, its lead is gone or it was given back: handed
-- work is dispatch's until the owner ends its dispatch, and a claim on it would put a second agent on one ticket (made
-- Active, it is started work the next pass routes to a lead under that claim). In force is dispatch's own test
-- (work_current_grant): not withdrawn, and given in the ticket's own project, so a ticket moved to another project has no
-- approval in force there, as dispatch's claim check reads it. One exception: a milestone, which the owner appoints a lead
-- to by hand and dispatch's claim check lets no dispatch label take, keeps its lead's plain claim; never a work hook's (a
-- label that starts Outside/). Fires on a new claim only, never on a renewal, and reads the new claim's own ticket, never
-- the row it overwrites.
CREATE FUNCTION work_outside_claim() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE a work_approvals; w memory_work; m memories;
BEGIN
 SELECT * INTO m FROM memories WHERE id=NEW.memory_id;
 SELECT * INTO a FROM work_approvals WHERE ticket=NEW.memory_id AND withdrawn_at IS NULL AND project_id=m.project_id;
 IF a.id IS NULL OR a.handed_at IS NULL THEN RETURN NULL; END IF;
 SELECT * INTO w FROM memory_work WHERE memory_id=NEW.memory_id;
 IF NEW.label NOT LIKE 'Outside/%' AND work_milestone(w.work_type,m.tags,m.content) THEN RETURN NULL; END IF;
 RAISE EXCEPTION 'Rhythm''s dispatch has handed this ticket to a lead in T3, so a claim outside dispatch is refused. If dispatch started you as that lead or its worker, claim it with the dispatch label your instructions give. To work it outside dispatch, the owner ends its dispatch first (rhythm dispatch end % --reason <why>, or Undo its Good to go on Projects), then claim it again',
   NEW.memory_id;
END $$;
CREATE TRIGGER work_outside_claim AFTER INSERT OR UPDATE OF claim_id ON memory_work_claims FOR EACH ROW
 WHEN (NEW.channel='mcp' AND NEW.label NOT LIKE 'T3 dispatch/%' AND NEW.label NOT LIKE 'T3 pickup/%')
 EXECUTE FUNCTION work_outside_claim();

-- Whether a lane is dispatch's: it holds a ticket whose approval in force (not withdrawn, of the ticket's own project) was
-- handed to a lead of the lane's T3 (to any lead, while the lane has no T3). Its connection alone never makes it so: each
-- pass gives a lane the T3 of any fresh thread of its project seen on its branch (work_lane_observe), whoever started that
-- thread, the owner's own sessions included. Every reading of a lane as dispatch's or as outside dispatch is this one: the
-- claim rule below, dispatch status, the NOTICE, Agent Team.
CREATE FUNCTION work_lane_dispatched(p_lane uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM work_lanes l JOIN work_approvals a ON a.ticket=ANY(l.tickets) AND a.withdrawn_at IS NULL AND a.lead IS NOT NULL
   JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN dispatch_leads d ON d.id=a.lead
   WHERE l.id=p_lane AND (l.connection_id IS NULL OR d.connection_id=l.connection_id))
$$;

-- A lane dispatch works takes only tickets whose approval in force was handed to a lead of its T3, so a claim or a report
-- naming its branch from outside dispatch is refused; the other way round is work_lane_join's below. Read by the lane's
-- tickets before this change (the row as stored: this runs before it is written).
CREATE FUNCTION work_lane_sides() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE t uuid;
BEGIN
 IF NOT work_lane_dispatched(OLD.id) THEN RETURN NEW; END IF;
 FOR t IN SELECT x FROM unnest(NEW.tickets) x EXCEPT SELECT y FROM unnest(OLD.tickets) y LOOP
   IF NOT EXISTS(SELECT 1 FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead
     JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id
     WHERE a.ticket=t AND a.withdrawn_at IS NULL AND (NEW.connection_id IS NULL OR l.connection_id=NEW.connection_id)) THEN
     RAISE EXCEPTION 'Branch % is a lane Rhythm''s dispatch works in T3: claim this ticket on a branch of your own',NEW.branch;
   END IF;
 END LOOP;
 RETURN NEW;
END $$;
CREATE TRIGGER work_lane_sides BEFORE UPDATE OF tickets ON work_lanes FOR EACH ROW EXECUTE FUNCTION work_lane_sides();

-- 106's body. The one change: a ticket already in the open lane of the same branch (a ticket released from an outside lane
-- and handed to a lead since) gives that lane its T3 when it has none, as joining it does, so dispatch renews its claim and
-- the lane's pin check applies to the next ticket that joins.
CREATE OR REPLACE FUNCTION work_lane_join(p_principal uuid,p_ticket uuid,p_branch text,p_connection uuid) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; l work_lanes; cur work_lanes; b text:=btrim(coalesce(p_branch,'')); why text; v_connection uuid:=p_connection;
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
 IF v_connection IS NULL THEN
   SELECT l2.connection_id INTO v_connection FROM work_approvals a JOIN dispatch_leads l2 ON l2.id=a.lead
   WHERE a.ticket=p_ticket AND a.withdrawn_at IS NULL;
 END IF;
 PERFORM 1 FROM memory_work WHERE memory_id=p_ticket FOR UPDATE;
 cur:=work_lane_of(p_ticket);
 IF cur.id IS NOT NULL THEN
   IF cur.project_id=m.project_id AND cur.branch=b THEN
     IF cur.connection_id IS NULL AND v_connection IS NOT NULL THEN
       UPDATE work_lanes SET connection_id=v_connection WHERE id=cur.id;
     END IF;
     RETURN cur.id;
   END IF;
   RAISE EXCEPTION 'This ticket already works in lane on branch %',cur.branch USING ERRCODE='22023';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('work-lane:'||m.project_id::text||':'||b,0));
 SELECT * INTO l FROM work_lanes WHERE project_id=m.project_id AND branch=b AND state='open' FOR UPDATE;
 IF l.id IS NOT NULL THEN
   IF l.connection_id IS NULL AND v_connection IS NOT NULL THEN
     UPDATE work_lanes SET connection_id=v_connection WHERE id=l.id;
   END IF;
   why:=work_lane_admits(l.id,p_ticket);
   IF why IS NOT NULL THEN
     RAISE EXCEPTION '%: claim it on a new branch, which opens a new lane',why USING ERRCODE='22023',HINT='pinned'; END IF;
   UPDATE work_lanes SET tickets=tickets||p_ticket WHERE id=l.id;
   RETURN l.id;
 END IF;
 INSERT INTO work_lanes(project_id,branch,tickets,connection_id,opened_by) VALUES(m.project_id,b,ARRAY[p_ticket],v_connection,p_principal)
 RETURNING id INTO l.id;
 why:=work_lane_admits(l.id,p_ticket);
 IF why IS NOT NULL THEN
   RAISE EXCEPTION '%: claim it on a branch whose threads run on a model it allows',why USING ERRCODE='22023',HINT='pinned'; END IF;
 RETURN l.id;
END $$;

-- ---- 3. the person's check of outside work ----

-- One check for the household a closing report under a hooked label raises, on its first ticket (work_report walks
-- tickets in id order); its answer moves every ticket the report closed. It supersedes this ticket's earlier unanswered
-- one, so Needs you shows the newest. Never on a ticket an approval's lead follows: dispatch's lead verifies those.
CREATE FUNCTION work_outside_closing() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE v_report uuid:=md5('outside/'||NEW.report::text)::uuid; v_branch text; older jsonb; act text;
BEGIN
 IF EXISTS(SELECT 1 FROM work_receipts WHERE report=v_report) THEN RETURN NULL; END IF;
 IF EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=NEW.ticket AND a.withdrawn_at IS NULL AND a.lead IS NOT NULL) THEN
   RETURN NULL; END IF;
 SELECT l.branch INTO v_branch FROM work_lanes l WHERE l.id=NEW.lane;
 SELECT coalesce(jsonb_agg(r.id::text ORDER BY r.sequence),'[]') INTO older FROM work_receipts r
  WHERE r.source='outside' AND r.answer IS NULL AND r.ticket=NEW.ticket;
 act:=CASE WHEN v_branch IS NOT NULL THEN 'Check the work on branch '||v_branch||', merge it if that is still to do, then mark this completed.'
   ELSE 'Check this work, merge it if that is still to do, then mark this completed.' END;
 INSERT INTO work_receipts(report,ticket,lane,kind,outcome,detail,for_person,revision,grant_id,claim_label,claimed_at,
   principal_id,channel,client,source)
 VALUES(v_report,NEW.ticket,NEW.lane,'check',left(act,600),
   jsonb_build_object('kind','person','owner','household','action',act,
     'reason','A session outside T3 ('||NEW.claim_label||') finished it. Outside work has no lead, so you check it.',
     'resumes','The tickets its closing report names become Done.',
     'outside',jsonb_build_object('closing',NEW.report,'label',NEW.claim_label))
   ||CASE WHEN jsonb_array_length(older)>0 THEN jsonb_build_object('supersedes',older) ELSE '{}'::jsonb END,
   'household',NEW.revision,NEW.grant_id,NEW.claim_label,NEW.claimed_at,NEW.principal_id,NEW.channel,NEW.client,'outside');
 RETURN NULL;
END $$;
CREATE TRIGGER work_outside_closing AFTER INSERT ON work_receipts FOR EACH ROW
 WHEN (NEW.kind='closing' AND NEW.source='agent' AND NEW.claim_label LIKE 'Outside/%') EXECUTE FUNCTION work_outside_closing();

-- 106's body (107 replaced neither this nor work_lane_join). The one change: the person's check of outside work answered
-- Completed makes each ticket its closing report closed Done while it is still in Review and was not closed again since.
CREATE OR REPLACE FUNCTION work_answer_check(p_principal uuid, p_receipt uuid, p_expected integer, p_choice text)
 RETURNS integer
 LANGUAGE plpgsql
 SECURITY DEFINER
AS $function$
DECLARE r work_receipts; m memories; label text; idx integer; ship boolean; t uuid; lane work_lanes;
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

-- ---- 4. what the work hook reads ----

-- A ticket's first line as a brief names it to a model: no control characters, no line or paragraph separator, no
-- bidirectional, zero-width or other format character that could make it read other than it is, at most 80 characters.
CREATE FUNCTION work_hook_title(p_content text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT CASE WHEN char_length(t)>80 THEN left(t,79)||'…' ELSE t END
 FROM (SELECT btrim(regexp_replace(split_part(coalesce(p_content,''),E'\n',1),
   '[[:cntrl:]\u061c\u200b-\u200f\u2028\u2029\u202a-\u202e\u2060-\u2064\u2066-\u2069\ufeff]','','g')) AS t) x
$$;

-- POST /work-hook (contracts/README.md section 7): for a work-hook token, one project's open lane on one branch, the live
-- claims of one session's tag and the count of its receipts. Ids, first lines and states only: never a ticket's text
-- past its first line, a held ticket's title, a receipt's words, a claim's id, another project's lane or a memory that is
-- no work item. A ticket is seen as the token's person reads it: with memory scopes on, the household's and that person's.
CREATE FUNCTION work_hook_view(p_principal uuid,p_project text,p_branch text,p_tag text) RETURNS jsonb
LANGUAGE plpgsql STABLE SECURITY DEFINER AS $$
DECLARE who principals; scoped boolean; proj memory_projects; lane work_lanes; pattern text; tickets jsonb:='[]'; more integer:=0;
 mine jsonb; receipts bigint;
BEGIN
 SELECT p.* INTO who FROM principals p WHERE p.id=p_principal AND p.role='work-hook' AND p.enabled AND NOT p.terminal
   AND (p.expires_at IS NULL OR p.expires_at>clock_timestamp())
   AND (p.person_id IS NULL OR EXISTS(SELECT 1 FROM subjects s WHERE s.id=p.person_id AND s.status='current'));
 IF who.id IS NULL THEN RAISE EXCEPTION 'Reading work briefs is not available to this login' USING ERRCODE='42501'; END IF;
 IF p_tag IS NULL OR p_tag !~ '^[0-9a-f]{8}$' THEN
   RAISE EXCEPTION 'session is the hook''s 8 lower-case hex characters' USING ERRCODE='22023'; END IF;
 IF p_project IS NULL OR p_project !~ '^[a-z0-9][a-z0-9-]{0,63}$' THEN
   RAISE EXCEPTION 'project is a project''s slug' USING ERRCODE='22023'; END IF;
 IF p_branch IS NOT NULL AND (char_length(p_branch) NOT BETWEEN 1 AND 200 OR p_branch ~ '[[:cntrl:][:space:]]') THEN
   RAISE EXCEPTION 'branch is 1 to 200 characters with no spaces, or none' USING ERRCODE='22023'; END IF;
 scoped:=scopes_on();
 pattern:='Outside/'||p_tag||' - %';
 -- With scopes on, the token's person's own project of that slug first, else the household's.
 SELECT q.* INTO proj FROM memory_projects q WHERE q.slug=p_project AND q.status='active' AND NOT q.held
   AND (q.subject_id='household' OR scoped AND q.subject_id=who.person_id)
   ORDER BY (q.subject_id='household'),q.created_at LIMIT 1;
 IF proj.id IS NOT NULL AND p_branch IS NOT NULL THEN
   SELECT * INTO lane FROM work_lanes WHERE project_id=proj.id AND branch=p_branch AND state='open';
 END IF;
 IF lane.id IS NOT NULL THEN
   WITH seen AS (
     SELECT m.id,m.hold,m.content,m.tags,w.state,w.work_type,x.ord,row_number() OVER (ORDER BY x.ord) AS n
     FROM unnest(lane.tickets) WITH ORDINALITY x(id,ord) JOIN memories m ON m.id=x.id JOIN memory_work w ON w.memory_id=m.id
     WHERE m.project_id=proj.id AND w.state IN ('backlog','ready','active','review') AND memory_work_listed(m.id)
       AND (NOT scoped OR m.subject_id='household' OR m.subject_id=who.person_id))
   SELECT coalesce(jsonb_agg(jsonb_build_object(
       'id',s.id,'title',CASE WHEN s.hold IS NULL THEN work_hook_title(s.content) END,'state',s.state,
       'waits',EXISTS(SELECT 1 FROM memory_work_waiting(s.id)),'milestone',work_milestone(s.work_type,s.tags,s.content),
       'dispatched',EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=s.id AND a.withdrawn_at IS NULL AND a.project_id=proj.id AND a.handed_at IS NOT NULL),
       'claim',(SELECT jsonb_build_object('label',c.label,'mine',c.label LIKE pattern,
           'until',to_char(c.expires_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'))
         FROM memory_work_claims c WHERE c.memory_id=s.id AND c.expires_at>now()),
       -- A hooked claim that ran out with the ticket Active, within the last week, and nothing moved it since.
       'ranOut',(SELECT to_char(c.expires_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') FROM memory_work_claims c
         WHERE c.memory_id=s.id AND c.label LIKE 'Outside/%' AND c.expires_at<=now() AND c.expires_at>now()-interval '7 days' AND s.state='active'
           AND NOT EXISTS(SELECT 1 FROM memory_work_states st WHERE st.memory_id=s.id AND st.recorded_at>c.expires_at)),
       -- The newest of the person's checks covering this ticket: open, or answered Didn't work.
       'check',(SELECT CASE WHEN r.answer IS NULL THEN 'open' WHEN r.answer='B' THEN 'notWorking' END FROM work_receipts r
         WHERE r.source='outside' AND r.kind='check'
           AND EXISTS(SELECT 1 FROM work_receipts y WHERE y.report=(r.detail->'outside'->>'closing')::uuid AND y.ticket=s.id AND y.kind='closing')
           AND NOT EXISTS(SELECT 1 FROM work_receipts sp WHERE sp.ticket=r.ticket AND sp.detail->'supersedes' ? r.id::text)
         ORDER BY r.sequence DESC LIMIT 1)
     ) ORDER BY s.ord) FILTER (WHERE s.n<=20),'[]'::jsonb),count(*) FILTER (WHERE s.n>20)
   INTO tickets,more FROM seen s;
 END IF;
 SELECT coalesce(jsonb_agg(jsonb_build_object('id',x.id,'title',x.title,'state',x.state,'branch',x.branch,'until',x.until) ORDER BY x.at),'[]'::jsonb)
 INTO mine FROM (
   SELECT m.id,CASE WHEN m.hold IS NULL THEN work_hook_title(m.content) END AS title,w.state,(work_lane_of(m.id)).branch AS branch,c.expires_at AS at,
     to_char(c.expires_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') AS until
   FROM memory_work_claims c JOIN memories m ON m.id=c.memory_id JOIN memory_work w ON w.memory_id=m.id
   WHERE c.label LIKE pattern AND c.expires_at>now() AND memory_work_listed(m.id)
     AND (NOT scoped OR m.subject_id='household' OR m.subject_id=who.person_id)
   ORDER BY c.expires_at LIMIT 10) x;
 SELECT count(*) INTO receipts FROM work_receipts r JOIN memories m ON m.id=r.ticket
  WHERE r.source='agent' AND r.claim_label LIKE pattern AND (NOT scoped OR m.subject_id='household' OR m.subject_id=who.person_id);
 RETURN jsonb_build_object(
   'project',CASE WHEN proj.id IS NOT NULL THEN jsonb_build_object('slug',proj.slug,'name',proj.name) END,
   'lane',CASE WHEN lane.id IS NOT NULL THEN jsonb_build_object('branch',lane.branch,'tickets',tickets,'more',more) END,
   'mine',mine,'receipts',receipts,'asOf',to_char(now() AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'));
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'admin_audit_principals()'::regprocedure,
  'work_outside_claim()'::regprocedure,
  'work_lane_dispatched(uuid)'::regprocedure,
  'work_lane_sides()'::regprocedure,
  'work_lane_join(uuid,uuid,text,uuid)'::regprocedure,
  'work_outside_closing()'::regprocedure,
  'work_answer_check(uuid,uuid,integer,text)'::regprocedure,
  'work_hook_title(text)'::regprocedure,
  'work_hook_view(uuid,text,text,text)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal's counts can be checked by eye: the three counts, then a line for each live plain claim the
-- rule above would refuse now (each keeps running until it ends or is released) and for each open lane outside dispatch
-- (work_lane_dispatched), at most 20 of each. Nothing is refused on any of them.
DO $$ DECLARE r record; held bigint; lanes bigint; hooked bigint; BEGIN
 CREATE TEMP TABLE outside_held ON COMMIT DROP AS
  SELECT c.memory_id AS ticket,c.label,c.expires_at,p.slug,a.lead,w.state
  FROM memory_work_claims c JOIN work_approvals a ON a.ticket=c.memory_id AND a.withdrawn_at IS NULL AND a.handed_at IS NOT NULL
  JOIN memory_work w ON w.memory_id=c.memory_id JOIN memories m ON m.id=c.memory_id LEFT JOIN memory_projects p ON p.id=m.project_id
  WHERE c.expires_at>now() AND c.channel='mcp' AND c.label NOT LIKE 'T3 dispatch/%' AND c.label NOT LIKE 'T3 pickup/%'
    AND a.project_id=m.project_id AND NOT (c.label NOT LIKE 'Outside/%' AND work_milestone(w.work_type,m.tags,m.content));
 SELECT count(*) INTO held FROM outside_held;
 SELECT count(*) INTO lanes FROM work_lanes l WHERE l.state='open' AND NOT work_lane_dispatched(l.id);
 SELECT count(*) INTO hooked FROM memory_work_claims WHERE expires_at>now() AND label LIKE 'Outside/%';
 RAISE NOTICE 'outside work: % live plain claims on tickets dispatch holds keep running until they end; % open lanes outside dispatch; % live claims labelled Outside/',
   held,lanes,hooked;
 FOR r IN SELECT * FROM outside_held ORDER BY slug,ticket LIMIT 20 LOOP
   RAISE NOTICE 'outside work: ticket % in project % (%) is claimed by "%" until % UTC while dispatch holds it (%): the claim keeps running until it ends',
     r.ticket,coalesce(r.slug,'none'),r.state,r.label,to_char(r.expires_at AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI'),
     CASE WHEN r.lead IS NULL THEN 'handed, no lead on it now' ELSE 'lead '||r.lead END;
 END LOOP;
 FOR r IN SELECT p.slug,l.branch,cardinality(l.tickets) AS n,l.opened_at FROM work_lanes l JOIN memory_projects p ON p.id=l.project_id
   WHERE l.state='open' AND NOT work_lane_dispatched(l.id) ORDER BY p.slug,l.branch LIMIT 20 LOOP
   RAISE NOTICE 'outside work: lane % in project % is outside dispatch: % tickets, opened %',r.branch,r.slug,r.n,to_char(r.opened_at AT TIME ZONE 'UTC','YYYY-MM-DD');
 END LOOP;
END $$;
