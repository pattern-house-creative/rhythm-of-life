-- Public release calls (docs/dev/work-layer.md, Public release calls; docs/dev/dispatch.md, dispatch policy and Release
-- calls backstop). A project that publishes public versions opts in with one line in its Decisions note,
-- "Public release calls v1: on". There, every code ticket (its own "Completion checks v1:" lines name private-main, read
-- as work_report reads them) needs exactly one public release call before it is Done, kept as a tag:
-- public-release-ready (public-safe: it enters the Releases queue), public-release-private (stays private) or
-- public-release-pending (unclear: the open question, who settles it and the next step). public-release-shipped stays the
-- release coordinator's own step: nothing here sets or clears it, and a shipped ticket counts as called. Any other ticket
-- is not applicable by rule and carries no label. A project that has not opted in is never blocked or queued.
--
-- 1. Readers: release_calls_on(project) (the one canonical note of the project's decisions slot, picked as dispatch policy
--    and 093's pickup_policy_current pick it, has the line once with the value on; an "[Update ..]:" prefix is taken off;
--    any other value, or the line twice, is off), release_code_ticket(words), release_call(tags) (ready, private, pending,
--    shipped or null; two of the first three at once is no call), release_call_word(words) (a call's evidence or a done
--    summary read for the call it starts with, in any case: the word "ready" (alone, or followed by anything but a letter,
--    digit, - or _), "private: <reason>", "pending: <the open question>; <who settles it>; <next step>"), release_call_required(ticket), release_call_needed(ticket) (required and
--    no call yet) and release_call_open(ticket) (Done, required, and no call or a pending one: the backstop's).
-- 2. release_call_set(principal, ticket, call, reason, channel, client): the call as a tag, the other two call tags taken
--    off, kept as a version with an updated event whose detail names the call and its reason. The tag alone counts as the
--    call everywhere; no line in the ticket's words is read.
-- 3. release_call_tags(), a trigger on memories' tags: a change that adds one call tag to a memory that carries another
--    keeps only the new one, so setting a call removes the other two whoever sets it (update with tags included).
-- 4. work_report, line for line, two lines more: a lead's verification of a code ticket of an opted-in project (one not
--    shipped) needs a "public-release" entry in verified.checks whose evidence starts with the call word, refused in words
--    that say what to send; in the same transaction the matching tag is set. The receipt's evidence is the reason.
-- 5. update_memory_work, line for line, one line more: Done on such a ticket with no call is refused (an agent: set the
--    tag, then repeat; a person: pick the call), and an agent's Done on one called private or pending needs a summary that
--    starts with "private:" or "pending:" and the reason.
-- 6. work_owner_state(.., call) and work_owner_close(.., call): the owner's status menu and Close with the call picked
--    inline (ready, private or pending; required on Done of such a ticket with none, refused anywhere else), set in the
--    same transaction before the ticket moves. The older signatures call them with no call.
-- 7. dispatch_release_calls(connection, batch): the supervision backstop. Each pass it closes the release-call follow-ups
--    whose ticket no longer needs one, then raises a follow-up notice (event followup) to each opted-in project's lead on
--    each Done code ticket with no call or a pending one, at most `batch` untold at a time for a lead, and once a ticket:
--    a ticket raised before is raised again only when its follow-up closed without being told (its key names the ticket,
--    the lead and the ticket's revision, so such a ticket, changed since or with a new lead, takes a key of its own).
--
-- It follows migration 148 and changes no row: nothing is backfilled and no ticket moves, so dispatch need not be paused.
-- An engine of the release before runs against it: its owner writes call the older signatures (refused on Done of a code
-- ticket with no call in an opted-in project, and none is opted in until a person adds the line).

DO $$ BEGIN
 IF NOT EXISTS(SELECT FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check'
     AND pg_get_constraintdef(oid) LIKE '%''supervision_retired''%') THEN
   RAISE EXCEPTION 'Migration 149 follows 148 (supervision retired): upgrade to it first'; END IF;
 IF to_regprocedure('release_calls_on(uuid)') IS NOT NULL OR to_regprocedure('release_call_set(uuid,uuid,text,text,text,text)') IS NOT NULL
   OR to_regprocedure('work_owner_state(uuid,uuid,integer,text,text,text)') IS NOT NULL
   OR to_regprocedure('dispatch_release_calls(uuid,integer)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 149 has run already, or in part: tell the maintainers'; END IF;
END $$;

-- ---- 1. readers ----

-- A code ticket: its own "Completion checks v1:" lines name private-main, read as work_report reads them.
CREATE FUNCTION release_code_ticket(p_content text) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
 SELECT EXISTS(SELECT 1 FROM regexp_matches(coalesce(p_content,''),'(?:^|\n)(?:\[Update [^]]+\]: )?Completion checks v1: *([^\r\n]+)','g') line
   CROSS JOIN LATERAL unnest(string_to_array(line[1],',')) v WHERE btrim(v)='private-main')
$$;

-- The call a ticket's tags carry: shipped wins; else exactly one of ready, private and pending; else none.
CREATE FUNCTION release_call(p_tags text[]) RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT CASE WHEN 'public-release-shipped'=ANY(p_tags) THEN 'shipped'
   WHEN (SELECT count(DISTINCT t) FROM unnest(p_tags) t WHERE t IN ('public-release-ready','public-release-private','public-release-pending'))<>1 THEN NULL
   WHEN 'public-release-ready'=ANY(p_tags) THEN 'ready' WHEN 'public-release-private'=ANY(p_tags) THEN 'private' ELSE 'pending' END
$$;

-- The call a line of evidence or a done summary starts with, or null when it starts with none in its shape.
CREATE FUNCTION release_call_word(p_words text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT CASE WHEN p_words IS NULL THEN NULL
   WHEN p_words ~* '^[[:space:]]*ready($|[^[:alnum:]_-])' THEN 'ready'
   WHEN p_words ~* '^[[:space:]]*private:[[:space:]]*[^[:space:]]' THEN 'private'
   WHEN p_words ~* '^[[:space:]]*pending:[^;]*[^;[:space:]][^;]*;[^;]*[^;[:space:]][^;]*;[[:space:]]*[^[:space:]]' THEN 'pending' END
$$;

-- Whether a project has opted in: the one canonical note of its decisions slot (the household's, shared, not held, current,
-- not in the trash, in a household project not held; no second such note) declares "Public release calls v1: on" once.
CREATE FUNCTION release_calls_on(p_project uuid) RETURNS boolean LANGUAGE plpgsql STABLE AS $$
DECLARE notes text[]; vals text[];
BEGIN
 IF p_project IS NULL THEN RETURN false; END IF;
 notes:=ARRAY(SELECT m.content FROM memories m JOIN memory_projects p ON p.id=m.project_id
   WHERE m.project_id=p_project AND p.subject_id='household' AND NOT p.held AND m.subject_id='household' AND m.scope='shared'
     AND m.capsule='project' AND m.capsule_slot='decisions' AND m.status='canonical' AND m.hold IS NULL
     AND (m.valid_until IS NULL OR m.valid_until>now()) AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id));
 IF cardinality(notes)<>1 THEN RETURN false; END IF;
 vals:=ARRAY(SELECT btrim(substr(x.line,length('Public release calls v1:')+1))
   FROM (SELECT regexp_replace(y,'^\[Update [^]]{1,32}\]:\s*','') AS line FROM regexp_split_to_table(notes[1],E'\r?\n') y) x
   WHERE x.line LIKE 'Public release calls v1:%');
 RETURN cardinality(vals)=1 AND vals[1]='on';
END $$;

-- A work item that needs a call: a code ticket of an opted-in project.
CREATE FUNCTION release_call_required(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce((SELECT CASE WHEN release_code_ticket(m.content) THEN release_calls_on(m.project_id) ELSE false END
   FROM memories m WHERE m.id=p_ticket AND EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id)),false)
$$;

-- One that needs a call and has none yet.
CREATE FUNCTION release_call_needed(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce((SELECT CASE WHEN release_call(m.tags) IS NULL THEN release_call_required(m.id) ELSE false END
   FROM memories m WHERE m.id=p_ticket),false)
$$;

-- The backstop's: Done, needing a call, and with none or a pending one.
CREATE FUNCTION release_call_open(p_ticket uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce((SELECT CASE WHEN w.state='done' AND coalesce(release_call(m.tags),'pending')='pending' THEN release_call_required(m.id) ELSE false END
   FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=p_ticket),false)
$$;

-- How a call is given, in the words every refusal uses.
CREATE FUNCTION release_call_how() RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT 'ready, private: <one-line reason>, or pending: <the open question>; <who settles it>; <next step>'::text
$$;

-- Why a move to Done of this ticket waits on its call, or null: none yet (an agent sets the tag and repeats; a person picks
-- one), or an agent's Done of a ticket called private or pending whose summary does not start with that call and its reason.
CREATE FUNCTION release_call_done_refusal(p_ticket uuid,p_person boolean,p_summary text) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE m memories; v_call text;
BEGIN
 SELECT * INTO m FROM memories WHERE id=p_ticket;
 IF m.id IS NULL OR NOT release_call_required(p_ticket) THEN RETURN NULL; END IF;
 v_call:=release_call(m.tags);
 IF v_call IS NULL THEN
   RETURN CASE WHEN p_person THEN 'Pick its public release call first: Ready, Keep private or Pending. Nothing was changed.'
     ELSE 'This code ticket needs its public release call before Done: tag it public-release-ready, public-release-private or public-release-pending (update its tags), then repeat this update_work. For private or pending, start the done summary with "private: <one-line reason>" or "pending: <the open question>; <who settles it>; <next step>". Nothing was changed.' END;
 END IF;
 IF p_person OR v_call NOT IN ('private','pending') OR release_call_word(p_summary) IS NOT DISTINCT FROM v_call THEN RETURN NULL; END IF;
 RETURN format('This ticket''s public release call is %s: start the done summary with %s, then repeat this update_work. Nothing was changed.',
   v_call,CASE v_call WHEN 'private' THEN '"private: <one-line reason>"' ELSE '"pending: <the open question>; <who settles it>; <next step>"' END);
END $$;

-- ---- 2. the call set ----

CREATE FUNCTION release_call_set(p_principal uuid,p_ticket uuid,p_call text,p_reason text,p_channel text,p_client text) RETURNS integer
LANGUAGE plpgsql AS $$
DECLARE m memories; v_tags text[]; v_tag text:='public-release-'||p_call;
BEGIN
 IF p_call IS NULL OR p_call NOT IN ('ready','private','pending') THEN
   RAISE EXCEPTION 'A public release call is ready, private or pending' USING ERRCODE='22023'; END IF;
 SELECT * INTO m FROM memories WHERE id=p_ticket FOR UPDATE;
 IF m.id IS NULL THEN RAISE EXCEPTION 'Unknown memory' USING ERRCODE='P0002'; END IF;
 IF v_tag=ANY(m.tags) AND (SELECT count(*) FROM unnest(m.tags) t
     WHERE t IN ('public-release-ready','public-release-private','public-release-pending'))=1 THEN
   RETURN m.revision; END IF;
 v_tags:=memory_check_tags(ARRAY(SELECT t FROM unnest(m.tags) WITH ORDINALITY x(t,i)
   WHERE t NOT IN ('public-release-ready','public-release-private','public-release-pending') ORDER BY i)||v_tag);
 PERFORM memory_retire(m);
 UPDATE memories SET tags=v_tags,revision=revision+1,updated_at=greatest(now(),updated_at) WHERE id=m.id RETURNING * INTO m;
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(m.id,m.subject_id,m.revision,'updated',p_principal,p_channel,p_client,
   jsonb_build_object('fields',jsonb_build_array('tags'),'releaseCall',jsonb_strip_nulls(jsonb_build_object('call',p_call,'reason',left(p_reason,800)))));
 RETURN m.revision;
END $$;

-- The reason kept with the owner's call from a page.
CREATE FUNCTION release_call_owner_reason(p_call text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT CASE p_call WHEN 'private' THEN 'The owner''s call from the app.'
   WHEN 'pending' THEN 'The owner left it pending; the project lead settles it at the next batch.' END
$$;

-- ---- 3. one call at a time ----

CREATE FUNCTION release_call_tags() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE added text[];
BEGIN
 IF (SELECT count(*) FROM unnest(NEW.tags) t WHERE t IN ('public-release-ready','public-release-private','public-release-pending'))<2 THEN
   RETURN NEW; END IF;
 added:=ARRAY(SELECT t FROM unnest(NEW.tags) t WHERE t IN ('public-release-ready','public-release-private','public-release-pending')
   AND NOT t=ANY(OLD.tags));
 IF cardinality(added)=1 THEN
   NEW.tags:=ARRAY(SELECT t FROM unnest(NEW.tags) WITH ORDINALITY x(t,i)
     WHERE t=added[1] OR t NOT IN ('public-release-ready','public-release-private','public-release-pending') ORDER BY i);
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER memory_release_call BEFORE UPDATE OF tags ON memories FOR EACH ROW EXECUTE FUNCTION release_call_tags();

-- ---- 4 and 5. the lead's verification and a move to Done ----

DO $$ DECLARE fn regprocedure; def text; anchor text; addition text;
BEGIN
 FOR fn,anchor,addition IN VALUES
   -- The verification's check, beside its criterion's.
   ('work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure,
    'IF position(detail->>''criterion'' in m.content)=0 OR',
    'IF release_call_required(item) AND release_call(m.tags) IS DISTINCT FROM ''shipped''
       AND release_call_word(detail->''checks''->>''public-release'') IS NULL THEN
       RAISE EXCEPTION ''This code ticket needs its public release call: add "public-release" to verified.checks, its evidence starting with %. Nothing was recorded'',
         release_call_how() USING ERRCODE=''22023''; END IF;'),
   -- The tag, as the verification records it.
   ('work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure,
    'ship:=coalesce(dispatch_rule(m.project_id,''ship'')=''true''::jsonb,false);',
    'IF release_call_required(item) AND release_call(m.tags) IS DISTINCT FROM ''shipped'' THEN
       PERFORM release_call_set(p_principal,item,release_call_word(detail->''checks''->>''public-release''),detail->''checks''->>''public-release'',channel,p_client);
     END IF;'),
   ('update_memory_work(uuid,uuid,jsonb,integer,text,text)'::regprocedure,
    'v_type:=coalesce(p_change->>''type'',w.work_type);',
    'IF p_change->>''state''=''done'' AND w.state<>''done'' AND release_call_done_refusal(m.id,person,p_change->>''summary'') IS NOT NULL THEN
   RAISE EXCEPTION ''%'',release_call_done_refusal(m.id,person,p_change->>''summary'') USING ERRCODE=''22023''; END IF;')
 LOOP
   def:=pg_get_functiondef(fn);
   IF (length(def)-length(replace(def,anchor,'')))/length(anchor)<>1 THEN
     RAISE EXCEPTION 'Migration 149 found an unexpected %: tell the maintainers',fn; END IF;
   EXECUTE replace(def,anchor,addition||chr(10)||' '||anchor);
 END LOOP;
END $$;

-- ---- 6. the owner's status menu and Close, with the call picked inline ----

-- 112's work_owner_state, line for line, with the call: checked before anything ends, set before the ticket moves.
CREATE FUNCTION work_owner_state(p_principal uuid,p_ticket uuid,p_expected integer,p_state text,p_summary text,p_call text) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories; w memory_work; why text; ended jsonb; change jsonb; reply jsonb; final boolean; lane uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'A person changes a ticket''s status from the app' USING ERRCODE='42501'; END IF;
 -- Locked as update_memory_work locks them (the scopes setting, the memory, its work row), so nothing moves the ticket
 -- between the read of what it ends and the change.
 m:=memory_for_change(p_principal,p_ticket,NULL,lock_memory_scopes());
 SELECT * INTO w FROM memory_work WHERE memory_id=m.id FOR UPDATE;
 IF w.memory_id IS NULL THEN RAISE EXCEPTION 'This memory is no work item' USING ERRCODE='22023'; END IF;
 IF p_expected IS NULL OR p_expected<>m.revision THEN
   RAISE EXCEPTION 'The ticket changed since this page read it (revision % now). Reload, then change it again',m.revision USING ERRCODE='40001'; END IF;
 why:=work_owner_state_refusal(p_principal,m.id);
 IF why IS NOT NULL THEN RAISE EXCEPTION '%',why USING ERRCODE='22023'; END IF;
 IF p_state IS NULL OR p_state NOT IN ('backlog','ready','active','review','done','cancelled') THEN
   RAISE EXCEPTION 'state is backlog, ready, active, review, done or cancelled' USING ERRCODE='22023'; END IF;
 IF p_call IS NOT NULL AND p_call NOT IN ('ready','private','pending') THEN
   RAISE EXCEPTION 'call is ready, private or pending' USING ERRCODE='22023'; END IF;
 IF p_state=w.state THEN
   RETURN jsonb_build_object('id',m.id,'revision',m.revision,'state',w.state,'unchanged',true);
 END IF;
 final:=p_state IN ('done','cancelled');
 -- The summary is checked before anything ends: one line for Done or Cancelled, none for any other state.
 IF final THEN PERFORM memory_work_summary(p_summary);
 ELSIF p_summary IS NOT NULL THEN
   RAISE EXCEPTION 'A summary goes with Done or Cancelled: nothing was changed' USING ERRCODE='22023'; END IF;
 -- And the public release call: Done of a code ticket of an opted-in project with none takes one; a call goes with
 -- nothing else.
 IF p_state='done' AND release_call_needed(m.id) THEN
   IF p_call IS NULL THEN RAISE EXCEPTION 'Pick its public release call first: Ready, Keep private or Pending. Nothing was changed' USING ERRCODE='22023'; END IF;
 ELSIF p_call IS NOT NULL THEN
   RAISE EXCEPTION 'A public release call goes with Done on a code ticket that has none: nothing was changed' USING ERRCODE='22023';
 END IF;
 ended:=work_owner_state_end(p_principal,m.id,final,format('Set to %s on Projects.',initcap(p_state)),'Projects status');
 change:=jsonb_build_object('state',p_state);
 IF final THEN change:=change||jsonb_build_object('summary',p_summary); END IF;
 -- Back to Backlog or Ready, the ticket is nobody's: an agent's assignee goes once no live claim and no approval in force
 -- remain (whatever this change ended), so Good to go and dispatch take it again.
 IF p_state IN ('backlog','ready') AND w.assignee_label IS NOT NULL AND w.assignee_person IS NULL
   AND work_current_grant(m.id) IS NULL AND (memory_work_claim(m.id)).memory_id IS NULL THEN
   change:=change||jsonb_build_object('assignee',NULL);
 END IF;
 IF p_call IS NOT NULL THEN PERFORM release_call_set(p_principal,m.id,p_call,release_call_owner_reason(p_call),'app','Projects status'); END IF;
 reply:=update_memory_work(p_principal,m.id,change,(SELECT x.revision FROM memories x WHERE x.id=m.id),'app','Projects status');
 -- And out of its open lane, so a new claim may open a lane of its own and it moves by update_work again; a lane left with
 -- no ticket still open finishes, as one whose every ticket is finished does.
 IF p_state IN ('backlog','ready') THEN
   UPDATE work_lanes l SET tickets=array_remove(l.tickets,m.id) WHERE l.state='open' AND l.tickets @> ARRAY[m.id] RETURNING l.id INTO lane;
   IF lane IS NOT NULL THEN
     UPDATE work_lanes l SET state='finished',closed_at=clock_timestamp() WHERE l.id=lane AND l.state='open'
       AND NOT EXISTS(SELECT 1 FROM unnest(l.tickets) x JOIN memory_work o ON o.memory_id=x WHERE o.state NOT IN ('done','cancelled'));
   END IF;
 END IF;
 RETURN reply||jsonb_build_object('ended',ended,'leftLane',lane IS NOT NULL);
END $$;

CREATE OR REPLACE FUNCTION work_owner_state(p_principal uuid,p_ticket uuid,p_expected integer,p_state text,p_summary text) RETURNS jsonb
 LANGUAGE sql SECURITY DEFINER AS $$
 SELECT work_owner_state(p_principal,p_ticket,p_expected,p_state,p_summary,NULL::text)
$$;

-- 111's work_owner_close, line for line, with the call.
CREATE FUNCTION work_owner_close(p_principal uuid,p_ticket uuid,p_expected integer,p_summary text,p_call text) RETURNS jsonb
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
 IF p_call IS NOT NULL AND p_call NOT IN ('ready','private','pending') THEN
   RAISE EXCEPTION 'call is ready, private or pending' USING ERRCODE='22023'; END IF;
 IF release_call_needed(m.id) THEN
   IF p_call IS NULL THEN RAISE EXCEPTION 'Pick its public release call first: Ready, Keep private or Pending. Nothing was changed' USING ERRCODE='22023'; END IF;
   PERFORM release_call_set(p_principal,m.id,p_call,release_call_owner_reason(p_call),'app','Projects Close');
 ELSIF p_call IS NOT NULL THEN
   RAISE EXCEPTION 'A public release call goes with Done on a code ticket that has none: nothing was changed' USING ERRCODE='22023';
 END IF;
 reply:=update_memory_work(p_principal,m.id,jsonb_build_object('state','done','summary',p_summary),
   (SELECT x.revision FROM memories x WHERE x.id=m.id),'app','Projects Close');
 RETURN reply;
END $$;

CREATE OR REPLACE FUNCTION work_owner_close(p_principal uuid,p_ticket uuid,p_expected integer,p_summary text) RETURNS jsonb
 LANGUAGE sql SECURITY DEFINER AS $$
 SELECT work_owner_close(p_principal,p_ticket,p_expected,p_summary,NULL::text)
$$;

-- ---- 7. the supervision backstop ----

CREATE FUNCTION dispatch_release_calls(p_connection uuid,p_batch integer) RETURNS jsonb LANGUAGE plpgsql AS $$
DECLARE l dispatch_leads; t record; raised integer:=0; retired integer; untold integer; n bigint;
BEGIN
 PERFORM pg_advisory_xact_lock(hashtextextended('release-calls:'||p_connection::text,0));
 -- Settled (ready, private or shipped), reopened, or no longer a code ticket of an opted-in project: retired.
 UPDATE dispatch_log x SET closed_at=now(),reason='Its public release call is settled, or it needs none now.'
 WHERE x.kind='notice' AND x.event='followup' AND x.connection_id=p_connection AND x.closed_at IS NULL
   AND x.key LIKE 'release-call:%' AND NOT release_call_open(x.ticket);
 GET DIAGNOSTICS retired=ROW_COUNT;
 FOR l IN SELECT * FROM dispatch_leads d WHERE d.connection_id=p_connection AND d.project_lead AND d.state<>'closed' ORDER BY d.project_id LOOP
   CONTINUE WHEN NOT release_calls_on(l.project_id);
   SELECT count(*) INTO untold FROM dispatch_log x WHERE x.kind='notice' AND x.event='followup' AND x.connection_id=p_connection
     AND x.lead=l.id AND x.key LIKE 'release-call:%' AND x.told_at IS NULL AND x.closed_at IS NULL;
   CONTINUE WHEN untold>=p_batch;
   FOR t IN SELECT m.id,m.revision,release_call(m.tags) AS called FROM memories m JOIN memory_work w ON w.memory_id=m.id
     WHERE m.project_id=l.project_id AND w.state='done' AND m.subject_id='household' AND m.scope='shared' AND m.hold IS NULL
       AND m.status<>'deprecated' AND (m.valid_until IS NULL OR m.valid_until>now())
       AND NOT EXISTS(SELECT 1 FROM memory_trash z WHERE z.memory_id=m.id)
       AND coalesce(release_call(m.tags),'pending')='pending' AND release_code_ticket(m.content)
       AND NOT EXISTS(SELECT 1 FROM dispatch_log x WHERE x.ticket=m.id AND x.kind='notice' AND x.event='followup'
         AND x.key LIKE 'release-call:%' AND (x.told_at IS NOT NULL OR x.closed_at IS NULL))
     ORDER BY (SELECT max(s.recorded_at) FROM memory_work_states s WHERE s.memory_id=m.id AND s.state='done'),m.id
     LIMIT p_batch-untold LOOP
     n:=dispatch_notice(p_connection,'followup',t.id,'lead',l.id,t.revision,
       CASE WHEN t.called='pending' THEN 'Its public release call is pending.' ELSE 'It is Done with no public release call.' END,
       'release-call:'||t.id::text||':'||l.id::text||':'||t.revision::text,NULL,NULL,NULL);
     IF n IS NOT NULL THEN
       UPDATE dispatch_log SET detail=jsonb_build_object('releaseCall',coalesce(t.called,'missing'),'project',l.project_id) WHERE id=n;
       raised:=raised+1;
     END IF;
   END LOOP;
 END LOOP;
 RETURN jsonb_build_object('raised',raised,'retired',retired);
END $$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'release_code_ticket(text)'::regprocedure,
  'release_call(text[])'::regprocedure,
  'release_call_word(text)'::regprocedure,
  'release_calls_on(uuid)'::regprocedure,
  'release_call_required(uuid)'::regprocedure,
  'release_call_needed(uuid)'::regprocedure,
  'release_call_open(uuid)'::regprocedure,
  'release_call_how()'::regprocedure,
  'release_call_done_refusal(uuid,boolean,text)'::regprocedure,
  'release_call_set(uuid,uuid,text,text,text,text)'::regprocedure,
  'release_call_owner_reason(text)'::regprocedure,
  'release_call_tags()'::regprocedure,
  'work_owner_state(uuid,uuid,integer,text,text,text)'::regprocedure,
  'work_owner_state(uuid,uuid,integer,text,text)'::regprocedure,
  'work_owner_close(uuid,uuid,integer,text,text)'::regprocedure,
  'work_owner_close(uuid,uuid,integer,text)'::regprocedure,
  'dispatch_release_calls(uuid,integer)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, for a rehearsal: the projects opted in now (none until a person adds the line), and the Done code tickets
-- there with no call or a pending one, which the backstop raises with their project lead a batch at a time.
DO $$ DECLARE projects bigint; missing bigint; pending bigint; BEGIN
 SELECT count(*) INTO projects FROM memory_projects p WHERE release_calls_on(p.id);
 SELECT count(*) FILTER (WHERE release_call(m.tags) IS NULL),count(*) FILTER (WHERE release_call(m.tags)='pending') INTO missing,pending
 FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE w.state='done' AND release_call_required(m.id);
 RAISE NOTICE 'public release calls: % project(s) opted in; % Done code ticket(s) there have no call and % a pending one, for supervision to raise with each project lead a batch at a time; no row changed',
   projects,missing,pending;
END $$;
