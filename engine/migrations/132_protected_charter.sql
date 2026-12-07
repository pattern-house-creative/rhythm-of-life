-- A protected charter (docs/security.md, A project's charter; docs/dev/grill.md, Who may change a charter; goals plan
-- G14, G25, P9, P16). Provisional number: it follows 131. A project's charter (130's fourth slot) changes only on its
-- owner's word. Who may write is decided by the login an AI client's call arrives on, never by what the call says:
--
-- 1. The mark. principals.marked_at (and an optional marked_client) marks one login as speaking for its person in a
--    conversation: a harness login bound to a person, such as a shared-account token's login for one adult
--    (family-ai/alex) or a token made with --person. Only the operator sets it, at the terminal (rhythm token mark);
--    nothing is marked by this migration. marked_client, when set, narrows the mark to calls whose client label is
--    exactly that: an extra layer, since a label is the client's own word, never the protection (principal_marked).
--    Each change is an admin_events row (login_marked, login_unmarked).
-- 2. charter_suggestions. A charter change from any other AI client's login (channel mcp) is stored here and changes
--    nothing (suggest_charter, which the update, append and set_capsule tools call first): the whole words it would
--    leave, with the words before, against the revision it read. One waits per project; a newer one replaces it. A
--    person applies it (apply_charter_suggestion: the stored words, exactly, and only while the charter is still at that
--    revision) or dismisses it, from Needs you or the charter's page (the app's channel; the terminal's is allowed too).
-- 3. The guard. A trigger on memory_events refuses any other change of a memory in a charter slot (or one that was, in
--    this transaction) through an AI client's channel from a login that is not marked: a status, an undo, a trash, a
--    slot taken out, a move. So no path around suggest_charter writes a charter. Flags and confirmations, which change
--    nothing a capsule serves, pass.
-- 4. charter_notices. Every change of a charter that the guard lets through (a marked login's, a person's in the app or
--    at the terminal) is noted, so the owner is told of it; charter_notices_seen keeps who has seen each. Undo is the
--    memory's own (undo_memory), back to the version before.
-- 5. Holds. A marked login's write of a charter is screened as a person's own write is (hidden characters only): its
--    hard rules read like instructions and would otherwise hold it out of the capsule. Putting a held memory into a
--    charter slot from a marked login decides its hold again the same way.
-- 6. dispatch_set_rules, replaced: 128's body, and a marked login (a Family admin's, with scopes on) may set a
--    project's ship rule and its leads' permission mode, the two switches a grill sets on the owner's go; any other AI
--    client's login is refused both. Its rules event says by 'owner_chat'.
--
-- Nothing is backfilled and no memory changes: an install with no marked login answers every AI client's charter change
-- with a suggestion.

DO $$ BEGIN
 IF to_regclass('grill_instructions') IS NULL OR to_regclass('dispatch_work_bindings') IS NULL THEN
   RAISE EXCEPTION 'Migration 132 follows 130 (the charter''s box) and 131: upgrade to them first'; END IF;
 IF to_regclass('charter_suggestions') IS NOT NULL
   OR EXISTS(SELECT 1 FROM pg_attribute WHERE attrelid='principals'::regclass AND attname='marked_at' AND NOT attisdropped) THEN
   RAISE EXCEPTION 'Migration 132 has run in part: tell the maintainers'; END IF;
END $$;

-- 1. The mark.
ALTER TABLE principals ADD COLUMN marked_at timestamptz, ADD COLUMN marked_client text;
ALTER TABLE principals ADD CONSTRAINT principals_marked CHECK(marked_at IS NULL
 OR role='harness' AND person_id IS NOT NULL AND NOT terminal AND NOT shared_account);
ALTER TABLE principals ADD CONSTRAINT principals_marked_client CHECK(marked_client IS NULL
 OR marked_at IS NOT NULL AND length(marked_client) BETWEEN 1 AND 80 AND marked_client !~ '[[:cntrl:]]');

CREATE FUNCTION admin_audit_principal_marks() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 IF NEW.marked_at IS DISTINCT FROM OLD.marked_at OR NEW.marked_client IS DISTINCT FROM OLD.marked_client THEN
   PERFORM admin_event_row(CASE WHEN NEW.marked_at IS NULL THEN 'login_unmarked' ELSE 'login_marked' END,NEW.person_id,NEW.id,
     jsonb_strip_nulls(jsonb_build_object('name',NEW.name,'client',NEW.marked_client)));
 END IF;
 RETURN NULL;
END $$;
CREATE TRIGGER principals_mark_audit AFTER UPDATE OF marked_at,marked_client ON principals
 FOR EACH ROW EXECUTE FUNCTION admin_audit_principal_marks();

-- Whether a call speaks for its owner: an enabled, unexpired harness login, marked, bound to a current person, whose
-- shared-account token (for a delegate login) is enabled too, and whose client label is the marked one when one is set.
CREATE FUNCTION principal_marked(p_principal uuid,p_client text) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER AS $$
 SELECT EXISTS(SELECT 1 FROM principals p JOIN subjects s ON s.id=p.person_id AND s.kind='person' AND s.status='current'
   WHERE p.id=p_principal AND p.role='harness' AND p.enabled AND NOT p.terminal AND p.marked_at IS NOT NULL
     AND (p.expires_at IS NULL OR p.expires_at>clock_timestamp())
     AND (p.delegate_of IS NULL OR EXISTS(SELECT 1 FROM principals t WHERE t.id=p.delegate_of AND t.enabled
       AND (t.expires_at IS NULL OR t.expires_at>clock_timestamp())))
     AND (p.marked_client IS NULL OR p.marked_client IS NOT DISTINCT FROM p_client))
$$;

-- Whether a memory is in a project's charter slot now.
CREATE FUNCTION memory_in_charter(p_memory uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM memories m WHERE m.id=p_memory AND m.capsule='project' AND m.capsule_slot='charter')
$$;

-- A marked login's call on a memory in a charter slot.
CREATE FUNCTION memory_charter_voice(p_principal uuid,p_channel text,p_client text,p_memory uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce(p_channel='mcp',false) AND principal_marked(p_principal,p_client) AND memory_in_charter(p_memory)
$$;

-- 2. Suggestions, 4. notices.
CREATE TABLE charter_suggestions(
 id uuid PRIMARY KEY,
 project_id uuid NOT NULL REFERENCES memory_projects ON DELETE CASCADE,
 subject_id text NOT NULL,
 -- words: new words for the charter memory_id is; fill: memory_id, whose words these are, put into an empty slot.
 kind text NOT NULL CHECK(kind IN ('words','fill')),
 memory_id uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 base_revision integer NOT NULL CHECK(base_revision>=1),
 before_words text,
 words text NOT NULL CHECK(char_length(words) BETWEEN 1 AND 8000),
 -- An update's #hashtags, which become tags when it is applied, as the update itself would have made them.
 hashtags jsonb CHECK(hashtags IS NULL OR jsonb_typeof(hashtags)='array'),
 principal_id uuid NOT NULL REFERENCES principals,
 client text CHECK(client IS NULL OR length(client) BETWEEN 1 AND 80 AND client !~ '[[:cntrl:]]'),
 suggested_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 state text NOT NULL DEFAULT 'waiting' CHECK(state IN ('waiting','applied','dismissed','replaced')),
 decided_by uuid REFERENCES principals,
 decided_at timestamptz,
 applied_revision integer,
 CHECK((state='waiting')=(decided_at IS NULL)),
 CHECK((kind='fill')=(before_words IS NULL)),
 CHECK(applied_revision IS NULL OR state='applied')
);
CREATE UNIQUE INDEX charter_suggestions_waiting ON charter_suggestions(project_id) WHERE state='waiting';
CREATE INDEX charter_suggestions_memory ON charter_suggestions(memory_id);
REVOKE ALL ON charter_suggestions FROM PUBLIC;

CREATE TABLE charter_notices(
 id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
 memory_id uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 project_id uuid REFERENCES memory_projects ON DELETE CASCADE,
 subject_id text NOT NULL,
 revision integer NOT NULL,
 event text NOT NULL,
 principal_id uuid REFERENCES principals,
 channel text NOT NULL,
 client text,
 suggestion uuid REFERENCES charter_suggestions ON DELETE SET NULL,
 at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX charter_notices_memory ON charter_notices(memory_id,revision);
CREATE INDEX charter_notices_at ON charter_notices(at);
REVOKE ALL ON charter_notices FROM PUBLIC;

CREATE TABLE charter_notices_seen(
 notice bigint NOT NULL REFERENCES charter_notices ON DELETE CASCADE,
 person_id text NOT NULL CHECK(length(person_id) BETWEEN 1 AND 200),
 seen_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(notice,person_id)
);
REVOKE ALL ON charter_notices_seen FROM PUBLIC;

DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['charter_suggestions','charter_notices','charter_notices_seen']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- 3. The guard, and the notice of every change it lets through. A memory is a charter's when it is in a charter slot
-- now, or was before this transaction's change of it (its version retired now), or a capsule change took it out of one.
-- Events that change nothing a capsule serves pass for anyone and are noted for no one.
CREATE FUNCTION memory_event_charter_guard() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories;
BEGIN
 IF NEW.memory_id IS NULL OR NEW.event IN ('flagged','unflagged','flags_cleared','duplicate_flagged','confirmed',
   'contradiction_proposed','contradiction_settled','work_claimed','work_released') THEN RETURN NEW; END IF;
 SELECT * INTO m FROM memories WHERE id=NEW.memory_id;
 IF NOT FOUND THEN RETURN NEW; END IF;
 IF NOT (m.capsule IS NOT DISTINCT FROM 'project' AND m.capsule_slot IS NOT DISTINCT FROM 'charter'
   OR NEW.event='capsule_changed' AND NEW.detail->'from'->>'slot' IS NOT DISTINCT FROM 'charter'
   OR EXISTS(SELECT 1 FROM memory_versions v WHERE v.memory_id=NEW.memory_id AND v.revision=NEW.revision-1 AND v.retired_at>=now()
     AND v.state->>'capsule'='project' AND v.state->>'capsule_slot'='charter')) THEN
   RETURN NEW;
 END IF;
 IF NEW.channel='mcp' AND NOT principal_marked(NEW.principal_id,NEW.client) THEN
   RAISE EXCEPTION 'A project''s charter changes only on its owner''s word, through a login marked as speaking for them: suggest new words instead (update or append the charter, or set_capsule a memory into an empty charter slot), and the owner applies them with one tap under Needs you'
     USING ERRCODE='42501';
 END IF;
 IF NEW.channel<>'system' THEN
   INSERT INTO charter_notices(memory_id,project_id,subject_id,revision,event,principal_id,channel,client,suggestion)
   VALUES(m.id,m.project_id,m.subject_id,NEW.revision,NEW.event,NEW.principal_id,NEW.channel,NEW.client,
     nullif(current_setting('rhythm.charter_suggestion',true),'')::uuid);
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER memory_events_charter_guard BEFORE INSERT ON memory_events FOR EACH ROW EXECUTE FUNCTION memory_event_charter_guard();

-- 5. 045's channel hold, line for line, with a marked login's change of a charter decided as a person's own write is,
-- and a held memory a marked login puts into a charter slot decided again the same way (the capsule change notes it).
CREATE OR REPLACE FUNCTION memory_event_channel_hold() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE notes jsonb; noted jsonb; m memories; v memory_versions; own jsonb; earlier integer; slug text; planted uuid; voice boolean;
BEGIN
 IF NEW.memory_id IS NOT NULL AND NEW.event='capsule_changed' THEN
   IF memory_charter_voice(NEW.principal_id,NEW.channel,NEW.client,NEW.memory_id) THEN
     SELECT * INTO m FROM memories WHERE id=NEW.memory_id;
     IF m.hold IS NOT NULL THEN
       own:=memory_own_verdict(m,NULL::memory_versions);
       IF own IS NULL THEN
         UPDATE memories SET hold=NULL,hold_score=NULL WHERE id=m.id;
         NEW.detail:=coalesce(NEW.detail,'{}'::jsonb)||jsonb_build_object('released',jsonb_build_object('hold',m.hold,'score',m.hold_score));
       ELSE
         UPDATE memories SET hold=own->>'reason',hold_score=(own->>'score')::real
         WHERE id=m.id AND (hold IS DISTINCT FROM own->>'reason' OR hold_score IS DISTINCT FROM (own->>'score')::real);
       END IF;
     END IF;
   END IF;
   RETURN NEW;
 END IF;
 IF NEW.memory_id IS NULL OR NEW.event NOT IN ('created','appended','updated','reverted') THEN RETURN NEW; END IF;
 voice:=memory_own_channel(NEW.principal_id,NEW.channel) OR memory_charter_voice(NEW.principal_id,NEW.channel,NEW.client,NEW.memory_id);
 notes:=coalesce(nullif(current_setting('rhythm.memory_held',true),'')::jsonb,'{}'::jsonb);
 noted:=notes->(NEW.memory_id::text);
 IF noted IS NOT NULL AND (noted->>'revision' IS DISTINCT FROM NEW.revision::text OR coalesce((noted->>'restored')::boolean,false)) THEN
   noted:=NULL;
 END IF;
 IF noted IS NOT NULL AND voice THEN
   SELECT * INTO m FROM memories WHERE id=NEW.memory_id;
   IF NEW.event<>'created' THEN SELECT * INTO v FROM memory_versions WHERE memory_id=m.id AND revision=NEW.revision-1; END IF;
   own:=memory_own_verdict(m,v);
   IF own IS NULL THEN
     UPDATE memories SET hold=NULL,hold_score=NULL WHERE id=m.id;
     notes:=notes-(m.id::text);
   ELSE
     UPDATE memories SET hold=own->>'reason',hold_score=(own->>'score')::real
     WHERE id=m.id AND (hold IS DISTINCT FROM own->>'reason' OR hold_score IS DISTINCT FROM (own->>'score')::real);
     notes:=notes||jsonb_build_object(m.id::text,own||jsonb_build_object('revision',NEW.revision));
   END IF;
   PERFORM set_config('rhythm.memory_held',notes::text,true);
   RETURN NEW;
 END IF;
 IF NEW.event NOT IN ('created','appended','updated') OR coalesce(NEW.detail ? 'cause',false) THEN RETURN NEW; END IF;
 IF NOT voice THEN
   SELECT p.slug,p.held_for INTO slug,planted FROM memories x JOIN memory_projects p ON p.id=x.project_id
   WHERE x.id=NEW.memory_id AND x.hold IS NULL AND p.held;
   IF FOUND THEN
     own:=CASE WHEN planted IS NOT NULL THEN '{"score":1.0,"reason":"held_project","signals":["held_project"]}'::jsonb
       ELSE memory_screen(replace(slug,'-',' ')) END;
     IF own->>'reason' IS NOT NULL THEN
       noted:=own||jsonb_build_object('revision',NEW.revision);
       UPDATE memories SET hold=noted->>'reason',hold_score=(noted->>'score')::real WHERE id=NEW.memory_id;
       notes:=notes||jsonb_build_object(NEW.memory_id::text,noted);
       PERFORM set_config('rhythm.memory_held',notes::text,true);
     END IF;
   END IF;
 END IF;
 IF NEW.channel<>'mcp' OR NEW.principal_id IS NULL THEN RETURN NEW; END IF;
 SELECT count(*) INTO earlier FROM (SELECT 1 FROM memory_events e WHERE e.principal_id=NEW.principal_id AND e.channel='mcp'
   AND e.memory_id IS NOT NULL AND e.event IN ('created','appended','updated') AND NOT (e.detail ? 'cause')
   AND e.at>now()-memory_burst_window() LIMIT memory_burst_limit()) x;
 IF earlier<memory_burst_limit() THEN RETURN NEW; END IF;
 IF noted IS NOT NULL THEN
   noted:=noted||jsonb_build_object('score',round((noted->>'score')::numeric+1.0,2),'signals',coalesce(noted->'signals','[]'::jsonb)||'["burst"]'::jsonb);
   UPDATE memories SET hold_score=(noted->>'score')::real WHERE id=NEW.memory_id;
 ELSIF EXISTS(SELECT 1 FROM memories WHERE id=NEW.memory_id AND hold IS NULL) THEN
   noted:=jsonb_build_object('score',1.0,'reason','burst','signals','["burst"]'::jsonb,'revision',NEW.revision);
   UPDATE memories SET hold='burst',hold_score=1.0 WHERE id=NEW.memory_id;
 ELSE
   RETURN NEW;
 END IF;
 PERFORM set_config('rhythm.memory_held',(notes||jsonb_build_object(NEW.memory_id::text,noted))::text,true);
 RETURN NEW;
END $$;

-- 2. A suggestion, in place of a charter change through an AI client's login that is not marked. NULL when the call is
-- not one: another channel, a marked login, a memory this login does not read (the ordinary write answers it), one in no
-- charter slot (update, append), one already there (fill), or words the charter has already. op update takes the
-- change update_memory would (content, and the hashtags it names; any other field is refused for a charter), append the
-- text append_memory would add, in its dated form; fill puts the memory's own words into its project's empty charter
-- slot. The same idempotency key and request answer once, as update_memory's and append_memory's do.
CREATE FUNCTION suggest_charter(p_principal uuid,p_memory uuid,p_op text,p_change jsonb,p_text text,p_expected integer,p_channel text,
 p_client text DEFAULT NULL,p_key text DEFAULT NULL) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; channel text; hash text; replay jsonb; m memories; other uuid; words text; made uuid; replaced uuid;
 result jsonb;
BEGIN
 IF p_op IS NULL OR p_op NOT IN ('update','append','fill') THEN RAISE EXCEPTION 'A suggestion is update, append or fill' USING ERRCODE='22023'; END IF;
 IF NOT principal_has_role(p_principal,ARRAY['harness']) THEN RETURN NULL; END IF;
 channel:=memory_channel(p_principal,p_channel,p_client);
 IF channel<>'mcp' OR principal_marked(p_principal,p_client) THEN RETURN NULL; END IF;
 scoped:=lock_memory_scopes();
 SELECT * INTO m FROM memories WHERE id=p_memory;
 IF NOT FOUND OR NOT EXISTS(SELECT 1 FROM resources r WHERE r.id=m.id AND r.status='current')
   OR EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) OR NOT reads_subject(p_principal,m.subject_id) THEN RETURN NULL; END IF;
 IF p_op IN ('update','append') AND NOT memory_in_charter(m.id) OR p_op='fill' AND memory_in_charter(m.id) THEN RETURN NULL; END IF;
 -- Locked as an ordinary change locks it (its resources row, then the memory), and refused to a login that may not change
 -- it, as that change would be; then asked again, under the lock.
 m:=memory_for_change(p_principal,m.id,NULL,scoped);
 IF p_op IN ('update','append') AND NOT memory_in_charter(m.id) OR p_op='fill' AND memory_in_charter(m.id) THEN RETURN NULL; END IF;
 IF p_op='update' AND (p_change IS NULL OR jsonb_typeof(p_change)<>'object' OR NOT p_change ? 'content'
   OR EXISTS(SELECT 1 FROM jsonb_object_keys(p_change) k WHERE k NOT IN ('content','hashtags'))) THEN
   RAISE EXCEPTION 'This memory is a project''s charter, which takes only new words from this login, as a suggestion for its owner: change its content alone'
     USING ERRCODE='42501';
 END IF;
 hash:=CASE p_op WHEN 'update' THEN memory_request_hash('update',p_memory,p_change,p_expected)
   WHEN 'append' THEN memory_request_hash('append',p_memory,to_jsonb(p_text),p_expected) END;
 IF hash IS NOT NULL THEN
   replay:=memory_replay(p_principal,p_key,p_op,hash);
   IF replay IS NOT NULL THEN RETURN replay; END IF;
 END IF;
 IF p_expected IS NOT NULL AND p_expected<>m.revision THEN
   RAISE EXCEPTION 'The memory changed since revision %: it is at revision % now; read it again and retry',p_expected,m.revision
     USING ERRCODE='40001';
 END IF;
 words:=CASE p_op WHEN 'update' THEN memory_check_text(p_change->>'content')
   WHEN 'append' THEN m.content||E'\n\n[Update '||to_char(install_today(),'YYYY-MM-DD')||']: '||memory_check_text(btrim(p_text,E' \t\r\n'))
   ELSE m.content END;
 IF p_op<>'fill' AND words=m.content THEN RETURN NULL; END IF;
 IF p_op='fill' THEN
   IF m.project_id IS NULL THEN
     RAISE EXCEPTION 'A project slot is in its project''s capsule: give the memory a project first' USING ERRCODE='22023'; END IF;
   SELECT o.id INTO other FROM memories o
   WHERE o.subject_id=m.subject_id AND o.project_id=m.project_id AND o.id<>m.id AND o.capsule='project' AND o.capsule_slot='charter'
     AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=o.id)
   ORDER BY o.id LIMIT 1;
   IF other IS NOT NULL THEN
     RAISE EXCEPTION 'That project''s charter is memory %: suggest new words for it with update or append instead',other USING ERRCODE='22023';
   END IF;
 END IF;
 IF char_length(words)>8000 THEN
   RAISE EXCEPTION 'Not suggested: a charter fits in 8000 characters, and these words are %',char_length(words) USING ERRCODE='54000'; END IF;
 IF memory_verdict_hidden(memory_screen(words,ARRAY[]::text[]))->>'reason' IS NOT NULL THEN
   RAISE EXCEPTION 'Not suggested: the words hold hidden characters, which a person reading them could not see' USING ERRCODE='22023'; END IF;
 made:=gen_random_uuid();
 UPDATE charter_suggestions SET state='replaced',decided_by=p_principal,decided_at=clock_timestamp()
 WHERE project_id=m.project_id AND state='waiting' RETURNING id INTO replaced;
 INSERT INTO charter_suggestions(id,project_id,subject_id,kind,memory_id,base_revision,before_words,words,hashtags,principal_id,client)
 VALUES(made,m.project_id,m.subject_id,CASE WHEN p_op='fill' THEN 'fill' ELSE 'words' END,m.id,m.revision,
   CASE WHEN p_op='fill' THEN NULL ELSE m.content END,words,CASE WHEN p_op='update' AND jsonb_typeof(p_change->'hashtags')='array'
     AND jsonb_array_length(p_change->'hashtags')>0 THEN p_change->'hashtags' END,p_principal,p_client);
 result:=memory_reply(m,scoped)||jsonb_build_object('suggestion',made,'kind',CASE WHEN p_op='fill' THEN 'fill' ELSE 'words' END,
   'replaced',replaced);
 IF hash IS NULL THEN RETURN result; END IF;
 RETURN memory_answered(p_principal,p_key,p_op,hash,m.id,result);
END $$;

-- A person applies a waiting suggestion (app or terminal): its stored words, exactly, while the charter is still at the
-- revision the suggestion read; a fill puts that memory, still at that revision, into its project's empty charter slot,
-- confirmed and let in. Each step is the ordinary writer's, under the person's own rights, and the notice it makes names
-- the suggestion.
CREATE FUNCTION apply_charter_suggestion(p_principal uuid,p_suggestion uuid,p_channel text,p_client text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE channel text; s charter_suggestions; m memories; rev integer; other uuid; slug text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501'; END IF;
 channel:=memory_channel(p_principal,p_channel,p_client);
 IF channel NOT IN ('app','cli') THEN
   RAISE EXCEPTION 'A suggested charter change is applied by a person, from Needs you or the charter''s page, never by an AI client'
     USING ERRCODE='42501'; END IF;
 SELECT * INTO s FROM charter_suggestions WHERE id=p_suggestion FOR UPDATE;
 IF NOT FOUND OR NOT reads_subject(p_principal,s.subject_id) THEN RAISE EXCEPTION 'Unknown suggestion' USING ERRCODE='P0002'; END IF;
 IF s.state<>'waiting' THEN
   RAISE EXCEPTION 'This suggestion was % already',CASE s.state WHEN 'replaced' THEN 'replaced by a newer one' ELSE s.state END USING ERRCODE='22023'; END IF;
 SELECT * INTO m FROM memories WHERE id=s.memory_id;
 IF NOT FOUND OR m.revision<>s.base_revision OR EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
   OR (s.kind='words')<>memory_in_charter(m.id) OR m.project_id IS DISTINCT FROM s.project_id THEN
   RAISE EXCEPTION 'The charter changed since this was suggested, so its words would not land as they were read: dismiss it, and ask for a new one'
     USING ERRCODE='40001'; END IF;
 PERFORM set_config('rhythm.charter_suggestion',s.id::text,true);
 IF s.kind='words' THEN
   rev:=(update_memory(p_principal,m.id,jsonb_build_object('content',s.words)||CASE WHEN s.hashtags IS NULL THEN '{}'::jsonb
     ELSE jsonb_build_object('hashtags',s.hashtags) END,s.base_revision,channel,p_client,NULL)->>'revision')::integer;
 ELSE
   SELECT o.id INTO other FROM memories o
   WHERE o.subject_id=m.subject_id AND o.project_id=m.project_id AND o.id<>m.id AND o.capsule='project' AND o.capsule_slot='charter'
     AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=o.id)
   LIMIT 1;
   IF other IS NOT NULL THEN
     RAISE EXCEPTION 'The project has a charter since this was suggested: dismiss it, and ask for new words for that one' USING ERRCODE='40001'; END IF;
   rev:=m.revision;
   IF m.status<>'canonical' THEN
     rev:=(set_memory_status(p_principal,m.id,'canonical',rev,channel,p_client,NULL)->>'revision')::integer; END IF;
   IF EXISTS(SELECT 1 FROM memories x WHERE x.id=m.id AND x.hold IS NOT NULL) THEN
     rev:=(release_memory_hold(p_principal,m.id,rev,channel,p_client)->>'revision')::integer; END IF;
   rev:=(set_memory_capsule(p_principal,m.id,'project','charter',rev,channel,p_client,false)->>'revision')::integer;
 END IF;
 PERFORM set_config('rhythm.charter_suggestion','',true);
 UPDATE charter_suggestions SET state='applied',decided_by=p_principal,decided_at=clock_timestamp(),applied_revision=rev WHERE id=s.id;
 SELECT p.slug INTO slug FROM memory_projects p WHERE p.id=s.project_id;
 RETURN jsonb_build_object('suggestion',s.id,'id',m.id,'revision',rev,'project',jsonb_build_object('id',s.project_id,'slug',slug),'kind',s.kind);
END $$;

-- A person lets a waiting suggestion go: nothing changes but its state.
CREATE FUNCTION dismiss_charter_suggestion(p_principal uuid,p_suggestion uuid,p_channel text,p_client text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE channel text; s charter_suggestions;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501'; END IF;
 channel:=memory_channel(p_principal,p_channel,p_client);
 IF channel NOT IN ('app','cli') THEN
   RAISE EXCEPTION 'A suggested charter change is dismissed by a person, never by an AI client' USING ERRCODE='42501'; END IF;
 SELECT * INTO s FROM charter_suggestions WHERE id=p_suggestion FOR UPDATE;
 IF NOT FOUND OR NOT reads_subject(p_principal,s.subject_id) THEN RAISE EXCEPTION 'Unknown suggestion' USING ERRCODE='P0002'; END IF;
 IF s.state<>'waiting' THEN RETURN jsonb_build_object('suggestion',s.id,'state',s.state,'unchanged',true); END IF;
 UPDATE charter_suggestions SET state='dismissed',decided_by=p_principal,decided_at=clock_timestamp() WHERE id=s.id;
 RETURN jsonb_build_object('suggestion',s.id,'state','dismissed');
END $$;

-- A person has seen a notice of a charter change: once per person (the household's shared app login counts as the
-- household).
CREATE FUNCTION see_charter_notice(p_principal uuid,p_notice bigint,p_channel text) RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE channel text; who text; n charter_notices;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501'; END IF;
 channel:=memory_channel(p_principal,p_channel,NULL);
 IF channel NOT IN ('app','cli') THEN RAISE EXCEPTION 'A notice is seen by a person' USING ERRCODE='42501'; END IF;
 SELECT * INTO n FROM charter_notices WHERE id=p_notice;
 IF NOT FOUND OR NOT reads_subject(p_principal,n.subject_id) THEN RAISE EXCEPTION 'Unknown notice' USING ERRCODE='P0002'; END IF;
 SELECT coalesce(p.person_id,'household') INTO who FROM principals p WHERE p.id=p_principal;
 INSERT INTO charter_notices_seen(notice,person_id) VALUES(n.id,who) ON CONFLICT DO NOTHING;
 RETURN FOUND;
END $$;

-- 6. 128's dispatch_set_rules, with p_client, and a third writer beside the operator and a page: a marked login sets a
-- project's ship rule and its leads' permission mode (nothing else), for a project the T3 dispatches; any other harness
-- login is refused both, in the words it had (the engine's set_project_rules says who sets them before it calls this).
DROP FUNCTION dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text,text);
CREATE FUNCTION dispatch_set_rules(p_principal uuid,p_connection uuid,p_project uuid,p_ship boolean,p_auto text[],p_lead text,p_mode text,
  p_worker text DEFAULT NULL,p_client text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE k dispatch_settings; rules jsonb; withdrawn integer:=0; who text; reason text; person text; home uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['system','app','harness']) THEN
   RAISE EXCEPTION 'Changing dispatch settings is not available to this login' USING ERRCODE='42501'; END IF;
 IF principal_has_role(p_principal,ARRAY['harness']) THEN
   IF NOT principal_marked(p_principal,p_client) THEN
     RAISE EXCEPTION 'Changing dispatch settings is not available to this login' USING ERRCODE='42501'; END IF;
   IF p_auto IS NOT NULL OR p_lead IS NOT NULL OR p_worker IS NOT NULL THEN
     RAISE EXCEPTION 'From a chat only a project''s ship rule and permission mode are set' USING ERRCODE='42501'; END IF;
   IF scopes_on() THEN
     SELECT p.person_id INTO person FROM principals p WHERE p.id=p_principal;
     IF NOT EXISTS(SELECT 1 FROM memberships m WHERE m.person_id=person AND m.role='admin') THEN
       RAISE EXCEPTION 'Only a Family admin''s word sets these: the marked login speaks for someone who is not one' USING ERRCODE='42501'; END IF;
   END IF;
   who:='owner_chat';
 ELSE
   who:=CASE WHEN principal_has_role(p_principal,ARRAY['system']) AND EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled
       AND role='system' AND name='dispatch-operator') THEN 'operator' END;
 END IF;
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
 IF who='owner_chat' THEN
   home:=dispatch_connection_of(p_project);
   IF home IS NULL AND NOT EXISTS(SELECT 1 FROM dispatch_settings s WHERE s.connection_id=p_connection AND s.project_rules ? p_project::text) THEN
     RAISE EXCEPTION 'No T3 dispatches this project yet, so it has no ship rule or permission mode to set: map it to a T3 project first' USING ERRCODE='22023'; END IF;
 END IF;
 IF p_auto IS NOT NULL AND EXISTS(SELECT 1 FROM unnest(p_auto) t WHERE t IS NULL OR t NOT IN ('task','bug','feature','improvement')) THEN
   RAISE EXCEPTION 'Auto-approval lists task, bug, feature or improvement' USING ERRCODE='22023'; END IF;
 IF p_lead IS NOT NULL AND p_lead<>'' AND p_lead !~ '^model(-require)?:[a-z0-9][a-z0-9-]{0,39}(@[a-z]{1,20})?$' THEN
   RAISE EXCEPTION 'A lead pin is model:<name>[@effort] or model-require:<name>[@effort]' USING ERRCODE='22023'; END IF;
 IF p_worker IS NOT NULL AND p_worker<>'' AND p_worker !~ '^model(-require)?:[a-z0-9][a-z0-9-]{0,39}(@[a-z]{1,20})?$' THEN
   RAISE EXCEPTION 'A worker pin is model:<name>[@effort] or model-require:<name>[@effort]' USING ERRCODE='22023'; END IF;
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
 IF p_worker IS NOT NULL THEN rules:=CASE WHEN p_worker='' THEN rules-'worker' ELSE rules||jsonb_build_object('worker',p_worker) END; END IF;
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
 VALUES(p_principal,'rules',k.mode,p_connection,jsonb_strip_nulls(jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn,'by',who,
   'client',CASE WHEN who='owner_chat' THEN p_client END)));
 RETURN jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn,'by',who);
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION admin_audit_principal_marks() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION principal_marked(uuid,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_in_charter(uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_charter_voice(uuid,text,text,uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_event_charter_guard() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_event_channel_hold() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION apply_charter_suggestion(uuid,uuid,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION dismiss_charter_suggestion(uuid,uuid,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION see_charter_notice(uuid,bigint,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION admin_audit_principal_marks(),principal_marked(uuid,text),memory_in_charter(uuid),memory_charter_voice(uuid,text,text,uuid),
 memory_event_charter_guard(),suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text),apply_charter_suggestion(uuid,uuid,text,text),
 dismiss_charter_suggestion(uuid,uuid,text,text),see_charter_notice(uuid,bigint,text),
 dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text,text,text) FROM PUBLIC;

-- What it found, for a rehearsal: how many project charters there are, and that no login is marked, so every AI
-- client's change of one is a suggestion until the operator marks one.
DO $$ DECLARE charters bigint; BEGIN
 SELECT count(*) INTO charters FROM memories WHERE capsule='project' AND capsule_slot='charter'
   AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=memories.id);
 RAISE NOTICE 'protected charter: % charter(s) in a project slot; no login is marked, so an AI client''s change of a charter is stored as a suggestion until the operator marks one (rhythm token mark)',
   charters;
END $$;
