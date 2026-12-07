-- The standing rules for agents (docs/security.md, The standing rules for agents; docs/dev/dispatch.md, Standing rules;
-- docs/dev/agent-work.md). The owner's rules for every agent's work, whatever the project (how tests are run, what an agent
-- may spend, what a check may ask of a person), held once in Rhythm: one canonical, shared Household memory in a new slot
-- of the core capsule, agent-rules. Every agent that reads the Family core capsule reads them there, and the engine gives
-- them word for word with every claim and grant (claim_work's and verify_grant's standing_rules), in a lead's brief and
-- wakes beside a charter's Hard rules, and to a supervision review that records a breach of one. The words are sections,
-- each starting with a heading line (# Name), so a finding names one rule by its heading. Nothing here reads them: the
-- engine splits them (StandingRules.cs).
--
-- 1. memories' core-slot check (025's, unnamed) dropped and made again under a name of its own with agent-rules among the
--    core slots, and a second check: a memory in agent-rules is the household's (Family), never a person's private one.
-- 2. set_memory_capsule, replaced: 130's body line for line, with agent-rules among the core slots in its check and its
--    refusal's words, and a private memory refused that slot in words that say why. Same arguments, so every caller is
--    answered as before.
-- 3. memory_in_agent_rules(memory): whether a memory is in the agent-rules slot now.
-- 4. The guard, 132's extended to this slot: a second trigger on memory_events refuses any change of a memory in the
--    agent-rules slot (or one that was, in this transaction: a status, an undo, a trash, a slot taken out, a move, new
--    words) through an AI client's channel from a login that is not marked. A person in the app or at the terminal, and a
--    marked login, may. Flags and confirmations, which change nothing a capsule serves, pass.
-- 5. memory_charter_voice, replaced: 132's, and a marked login's call on a memory in the agent-rules slot is its owner's
--    voice too, so its write is screened as a person's own (hidden characters only) and not held because rules read like
--    instructions.
-- 6. standing_rules(): the words of the one canonical, current Household memory in the agent-rules slot that is not held
--    for review and not in the trash; null for none, or two (the capsule serves none then either).
-- 7. Suggestions, 132's carried to this slot. The words change only on the owner's word, the first ones too, so an AI
--    client's change through a login that is not marked is stored as a suggestion that changes nothing, as a charter's
--    is: new words for the memory in the slot (update, append), or a Family memory offered for the empty slot
--    (set_capsule core agent-rules, op fill_agent_rules). charter_suggestions gets a slot (charter, or agent-rules with no
--    project); one waits for the slot, and a newer one replaces it. Words for this slot start with a heading line, so a
--    review can name the rule it finds broken. suggest_charter and apply_charter_suggestion are replaced in place (133's
--    and 132's bodies, line for line, with the slot carried); a person applies one with one tap under Needs you, only
--    while the slot is still as the suggestion read it, or lets it go (dismiss_charter_suggestion, unchanged).
--
-- It follows migration 144 and changes no memory: no memory is in the new slot until the owner applies a suggestion or
-- puts one there in the app. Each waiting or decided charter suggestion gets slot charter. Nothing needs dispatch paused.

DO $$ BEGIN
 IF to_regclass('dispatch_archive_sessions') IS NULL
   OR position('a ticket it worked on was deleted or ended' IN pg_get_viewdef('dispatch_archive_sessions'::regclass))=0
   OR to_regprocedure('memory_charter_voice(uuid,text,text,uuid)') IS NULL OR to_regprocedure('principal_marked(uuid,text)') IS NULL
   OR to_regprocedure('suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text)') IS NULL
   OR to_regprocedure('apply_charter_suggestion(uuid,uuid,text,text)') IS NULL THEN
   RAISE EXCEPTION 'Migration 145 follows 144 (archive gone tickets): upgrade to it first'; END IF;
 IF to_regprocedure('standing_rules()') IS NOT NULL OR to_regprocedure('memory_in_agent_rules(uuid)') IS NOT NULL
   OR to_regprocedure('suggestion_slot(uuid,text)') IS NOT NULL
   OR EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='memories'::regclass AND conname IN ('memories_core_slot','memories_agent_rules_household'))
   OR EXISTS(SELECT 1 FROM pg_attribute WHERE attrelid='charter_suggestions'::regclass AND attname='slot' AND NOT attisdropped) THEN
   RAISE EXCEPTION 'Migration 145 has run already, or in part: tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The core slots, agent-rules among them, and that slot the household's.
DO $$
DECLARE c record; dropped integer:=0;
BEGIN
 FOR c IN SELECT conname FROM pg_constraint WHERE conrelid='memories'::regclass AND contype='c'
   AND pg_get_constraintdef(oid) LIKE '%principles%'
 LOOP
  EXECUTE format('ALTER TABLE memories DROP CONSTRAINT %I',c.conname);
  dropped:=dropped+1;
 END LOOP;
 IF dropped<>1 THEN RAISE EXCEPTION 'Migration 145 found % checks of the core slots on memories, not one: tell the maintainers',dropped; END IF;
END $$;
ALTER TABLE memories ADD CONSTRAINT memories_core_slot CHECK(capsule IS DISTINCT FROM 'core'
 OR capsule_slot IN ('identity','preferences','constraints','principles','agent-rules'));
ALTER TABLE memories ADD CONSTRAINT memories_agent_rules_household CHECK(capsule_slot IS DISTINCT FROM 'agent-rules' OR subject_id='household');

-- 2. 130's writer, with agent-rules among the core slots, for a Family memory only.
CREATE OR REPLACE FUNCTION set_memory_capsule(p_principal uuid,p_memory uuid,p_capsule text,p_slot text,p_expected integer,p_channel text,
 p_client text DEFAULT NULL,p_clients boolean DEFAULT false) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; channel text; m memories; was jsonb; other uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501';
 END IF;
 scoped:=lock_memory_scopes();
 channel:=memory_channel(p_principal,p_channel,p_client);
 IF channel='mcp' AND NOT coalesce(p_clients,false) THEN
   RAISE EXCEPTION 'A capsule slot is set or cleared by a person, from the app or the terminal, never by an AI client'
     USING ERRCODE='42501';
 END IF;
 IF (p_capsule IS NULL)<>(p_slot IS NULL)
   OR p_capsule IS NOT NULL AND NOT (p_capsule='core' AND p_slot IN ('identity','preferences','constraints','principles','agent-rules')
     OR p_capsule='project' AND p_slot IN ('current-state','decisions','open-questions','charter')) THEN
   RAISE EXCEPTION 'A capsule slot is core identity, preferences, constraints, principles or agent-rules, or project current-state, decisions, open-questions or charter; or none to take the memory out of its slot'
     USING ERRCODE='22023';
 END IF;
 m:=memory_for_change(p_principal,p_memory,p_expected,scoped);
 IF m.capsule IS NOT DISTINCT FROM p_capsule AND m.capsule_slot IS NOT DISTINCT FROM p_slot THEN
   RETURN memory_reply(m,scoped)||jsonb_build_object('capsule',m.capsule,'slot',m.capsule_slot,'unchanged',true);
 END IF;
 IF p_capsule='project' AND m.project_id IS NULL THEN
   RAISE EXCEPTION 'A project slot is in its project''s capsule: give the memory a project first' USING ERRCODE='22023';
 END IF;
 IF p_slot='agent-rules' AND m.subject_id<>'household' THEN
   RAISE EXCEPTION 'The standing rules for agents are Family''s, read by every agent: put a Family memory in the agent-rules slot, never a private one'
     USING ERRCODE='22023';
 END IF;
 IF channel='mcp' AND p_capsule IS NOT NULL THEN
   SELECT o.id INTO other FROM memories o
   WHERE o.subject_id=m.subject_id AND o.id<>m.id AND o.capsule=p_capsule AND o.capsule_slot=p_slot
     AND (p_capsule<>'project' OR o.project_id=m.project_id)
     AND o.status<>'deprecated' AND (o.valid_until IS NULL OR o.valid_until>now())
     AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=o.id)
   ORDER BY o.id LIMIT 1;
   IF other IS NOT NULL THEN
     RAISE EXCEPTION 'That capsule slot is filled by memory %: take that one out of its slot first, then set this one',other
       USING ERRCODE='22023';
   END IF;
 END IF;
 was:=jsonb_build_object('capsule',m.capsule,'slot',m.capsule_slot);
 PERFORM memory_retire(m);
 UPDATE memories SET capsule=p_capsule,capsule_slot=p_slot,revision=revision+1,updated_at=greatest(now(),updated_at)
 WHERE id=m.id RETURNING * INTO m;
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(m.id,m.subject_id,m.revision,'capsule_changed',p_principal,channel,p_client,
   jsonb_build_object('fields',jsonb_build_array('capsule'),'from',was,'to',jsonb_build_object('capsule',m.capsule,'slot',m.capsule_slot)));
 RETURN memory_reply(m,scoped)||jsonb_build_object('capsule',m.capsule,'slot',m.capsule_slot,'changed',jsonb_build_array('capsule'));
END $$;

-- 3. Whether a memory is in the agent-rules slot now.
CREATE FUNCTION memory_in_agent_rules(p_memory uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM memories m WHERE m.id=p_memory AND m.capsule='core' AND m.capsule_slot='agent-rules')
$$;

-- 4. The guard. A memory is the standing rules' when it is in the agent-rules slot now, or was before this transaction's
-- change of it (its version retired now), or a capsule change took it out of that slot. Events that change nothing a
-- capsule serves pass for anyone.
CREATE FUNCTION memory_event_agent_rules_guard() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE m memories;
BEGIN
 IF NEW.memory_id IS NULL OR NEW.event IN ('flagged','unflagged','flags_cleared','duplicate_flagged','confirmed',
   'contradiction_proposed','contradiction_settled','work_claimed','work_released') THEN RETURN NEW; END IF;
 IF NEW.channel IS DISTINCT FROM 'mcp' OR principal_marked(NEW.principal_id,NEW.client) THEN RETURN NEW; END IF;
 SELECT * INTO m FROM memories WHERE id=NEW.memory_id;
 IF NOT FOUND THEN RETURN NEW; END IF;
 IF m.capsule IS NOT DISTINCT FROM 'core' AND m.capsule_slot IS NOT DISTINCT FROM 'agent-rules'
   OR NEW.event='capsule_changed' AND NEW.detail->'from'->>'slot' IS NOT DISTINCT FROM 'agent-rules'
   OR EXISTS(SELECT 1 FROM memory_versions v WHERE v.memory_id=NEW.memory_id AND v.revision=NEW.revision-1 AND v.retired_at>=now()
     AND v.state->>'capsule'='core' AND v.state->>'capsule_slot'='agent-rules') THEN
   RAISE EXCEPTION 'The standing rules for agents change only on the owner''s word, through a login marked as speaking for them: suggest new words instead (update or append the memory in the agent-rules slot, or set_capsule a Family memory into the empty slot), and the owner applies them with one tap under Needs you'
     USING ERRCODE='42501';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER memory_events_agent_rules_guard BEFORE INSERT ON memory_events FOR EACH ROW EXECUTE FUNCTION memory_event_agent_rules_guard();

-- 5. 132's voice, with the agent-rules slot beside a charter's.
CREATE OR REPLACE FUNCTION memory_charter_voice(p_principal uuid,p_channel text,p_client text,p_memory uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT coalesce(p_channel='mcp',false) AND principal_marked(p_principal,p_client) AND (memory_in_charter(p_memory) OR memory_in_agent_rules(p_memory))
$$;

-- 6. The standing rules' words as the Family core capsule serves them, or null.
CREATE FUNCTION standing_rules() RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN count(*)=1 THEN min(m.content) END
 FROM memories m JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.relationship_snapshot IS NULL AND r.external_id=m.id::text
 WHERE m.subject_id='household' AND m.capsule='core' AND m.capsule_slot='agent-rules' AND m.status='canonical'
   AND m.hold IS NULL AND (m.valid_until IS NULL OR m.valid_until>now()) AND r.status='current'
   AND (r.authorized_until IS NULL OR r.authorized_until>now()) AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
$$;

-- 7. Suggestions for this slot. A suggestion names its slot: a project's charter (with its project, as before) or the
-- standing rules for agents (no project). One waits per project's charter, and one for the standing rules.
ALTER TABLE charter_suggestions ALTER COLUMN project_id DROP NOT NULL,
 ADD COLUMN slot text NOT NULL DEFAULT 'charter' CONSTRAINT charter_suggestions_slot CHECK(slot IN ('charter','agent-rules')),
 ADD CONSTRAINT charter_suggestions_slot_project CHECK((slot='charter')=(project_id IS NOT NULL));
CREATE UNIQUE INDEX charter_suggestions_rules_waiting ON charter_suggestions(slot) WHERE state='waiting' AND slot='agent-rules';

-- Which slot a suggestion of this op on this memory is for, or null when the call is not one: update and append for a
-- memory in a charter slot or in the agent-rules slot; fill for one in no charter slot, fill_agent_rules for one not in
-- the agent-rules slot.
CREATE FUNCTION suggestion_slot(p_memory uuid,p_op text) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE
   WHEN p_op IN ('update','append') AND memory_in_charter(p_memory) THEN 'charter'
   WHEN p_op IN ('update','append') AND memory_in_agent_rules(p_memory) THEN 'agent-rules'
   WHEN p_op='fill' AND NOT memory_in_charter(p_memory) THEN 'charter'
   WHEN p_op='fill_agent_rules' AND NOT memory_in_agent_rules(p_memory) THEN 'agent-rules' END
$$;

-- 133's suggest_charter, line for line, with the slot carried: a change of the memory in the agent-rules slot, or a Family
-- memory offered for that slot while it is empty (op fill_agent_rules), is stored as a suggestion as a charter's is. The
-- words for that slot start with a heading line. NULL when the call is not one, as before.
CREATE OR REPLACE FUNCTION suggest_charter(p_principal uuid,p_memory uuid,p_op text,p_change jsonb,p_text text,p_expected integer,p_channel text,
 p_client text DEFAULT NULL,p_key text DEFAULT NULL) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; channel text; hash text; replay jsonb; m memories; other uuid; words text; made uuid; replaced uuid;
 result jsonb; boxed text; filling boolean;
BEGIN
 IF p_op IS NULL OR p_op NOT IN ('update','append','fill','fill_agent_rules') THEN
   RAISE EXCEPTION 'A suggestion is update, append, fill or fill_agent_rules' USING ERRCODE='22023'; END IF;
 filling:=p_op IN ('fill','fill_agent_rules');
 IF NOT principal_has_role(p_principal,ARRAY['harness']) THEN RETURN NULL; END IF;
 channel:=memory_channel(p_principal,p_channel,p_client);
 IF channel<>'mcp' OR principal_marked(p_principal,p_client) THEN RETURN NULL; END IF;
 scoped:=lock_memory_scopes();
 SELECT * INTO m FROM memories WHERE id=p_memory;
 IF NOT FOUND OR NOT EXISTS(SELECT 1 FROM resources r WHERE r.id=m.id AND r.status='current')
   OR EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) OR NOT reads_subject(p_principal,m.subject_id) THEN RETURN NULL; END IF;
 IF suggestion_slot(m.id,p_op) IS NULL THEN RETURN NULL; END IF;
 -- Locked as an ordinary change locks it (its resources row, then the memory), and asked again under the lock whether
 -- this login reads it; never whether it may change it, since a suggestion changes nothing. Then asked again which slot
 -- it is for.
 PERFORM 1 FROM resources r WHERE r.id=p_memory AND r.provider='memory' AND r.relationship_snapshot IS NULL FOR UPDATE;
 SELECT * INTO m FROM memories WHERE id=p_memory FOR UPDATE;
 IF NOT FOUND OR NOT EXISTS(SELECT 1 FROM resources r WHERE r.id=m.id AND r.status='current')
   OR EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) OR NOT reads_subject(p_principal,m.subject_id) THEN
   RAISE EXCEPTION 'Unknown memory' USING ERRCODE='P0002';
 END IF;
 boxed:=suggestion_slot(m.id,p_op);
 IF boxed IS NULL THEN RETURN NULL; END IF;
 IF p_op='update' AND (p_change IS NULL OR jsonb_typeof(p_change)<>'object' OR NOT p_change ? 'content'
   OR EXISTS(SELECT 1 FROM jsonb_object_keys(p_change) k WHERE k NOT IN ('content','hashtags'))) THEN
   RAISE EXCEPTION '%',CASE boxed WHEN 'charter'
     THEN 'This memory is a project''s charter, which takes only new words from this login, as a suggestion for its owner: change its content alone'
     ELSE 'This memory holds the standing rules for agents, which take only new words from this login, as a suggestion for the owner: change its content alone' END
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
 IF NOT filling AND words=m.content THEN RETURN NULL; END IF;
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
 IF p_op='fill_agent_rules' THEN
   IF m.subject_id<>'household' THEN
     RAISE EXCEPTION 'The standing rules for agents are Family''s, read by every agent: offer a Family memory for the agent-rules slot, never a private one'
       USING ERRCODE='22023'; END IF;
   SELECT o.id INTO other FROM memories o
   WHERE o.subject_id='household' AND o.id<>m.id AND o.capsule='core' AND o.capsule_slot='agent-rules'
     AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=o.id)
   ORDER BY o.id LIMIT 1;
   IF other IS NOT NULL THEN
     RAISE EXCEPTION 'The standing rules for agents are memory %: suggest new words for it with update or append instead',other USING ERRCODE='22023';
   END IF;
 END IF;
 IF char_length(words)>8000 THEN
   RAISE EXCEPTION 'Not suggested: % fit in 8000 characters, and these words are %',
     CASE boxed WHEN 'charter' THEN 'a charter''s words' ELSE 'the standing rules for agents' END,char_length(words) USING ERRCODE='54000'; END IF;
 IF boxed='agent-rules' AND words !~ '^[[:space:]]*#{1,6}[[:blank:]]+[^[:space:]]' THEN
   RAISE EXCEPTION 'Not suggested: each standing rule for agents starts with a heading line (# Name, then its words), so a review can name the rule it finds broken: start the words with one'
     USING ERRCODE='22023'; END IF;
 IF memory_verdict_hidden(memory_screen(words,ARRAY[]::text[]))->>'reason' IS NOT NULL THEN
   RAISE EXCEPTION 'Not suggested: the words hold hidden characters, which a person reading them could not see' USING ERRCODE='22023'; END IF;
 made:=gen_random_uuid();
 UPDATE charter_suggestions s SET state='replaced',decided_by=p_principal,decided_at=clock_timestamp()
 WHERE s.state='waiting' AND s.slot=boxed AND (boxed<>'charter' OR s.project_id=m.project_id) RETURNING s.id INTO replaced;
 INSERT INTO charter_suggestions(id,project_id,subject_id,kind,memory_id,base_revision,before_words,words,hashtags,principal_id,client,slot)
 VALUES(made,CASE WHEN boxed='charter' THEN m.project_id END,m.subject_id,CASE WHEN filling THEN 'fill' ELSE 'words' END,m.id,m.revision,
   CASE WHEN filling THEN NULL ELSE m.content END,words,CASE WHEN p_op='update' AND jsonb_typeof(p_change->'hashtags')='array'
     AND jsonb_array_length(p_change->'hashtags')>0 THEN p_change->'hashtags' END,p_principal,p_client,boxed);
 result:=memory_reply(m,scoped)||jsonb_build_object('suggestion',made,'kind',CASE WHEN filling THEN 'fill' ELSE 'words' END,
   'replaced',replaced,'slot',boxed)||CASE WHEN boxed='charter' THEN '{}'::jsonb ELSE jsonb_build_object('project',NULL) END;
 IF hash IS NULL THEN RETURN result; END IF;
 RETURN memory_answered(p_principal,p_key,p_op,hash,m.id,result);
END $$;

-- 132's apply_charter_suggestion, line for line, with the slot carried: a suggestion for the standing rules lands only while
-- the memory it read is still at that revision and, for a fill, while the agent-rules slot is still empty; a fill puts
-- that Family memory into it, confirmed and let in. Each step is the ordinary writer's, under the person's own rights.
CREATE OR REPLACE FUNCTION apply_charter_suggestion(p_principal uuid,p_suggestion uuid,p_channel text,p_client text DEFAULT NULL)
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
   OR (s.kind='words')<>(CASE s.slot WHEN 'charter' THEN memory_in_charter(m.id) ELSE memory_in_agent_rules(m.id) END)
   OR s.slot='charter' AND m.project_id IS DISTINCT FROM s.project_id THEN
   RAISE EXCEPTION '%',CASE s.slot WHEN 'charter'
     THEN 'The charter changed since this was suggested, so its words would not land as they were read: dismiss it, and ask for a new one'
     ELSE 'The standing rules for agents changed since this was suggested, so the words would not land as they were read: dismiss it, and ask for a new one' END
     USING ERRCODE='40001'; END IF;
 PERFORM set_config('rhythm.charter_suggestion',s.id::text,true);
 IF s.kind='words' THEN
   rev:=(update_memory(p_principal,m.id,jsonb_build_object('content',s.words)||CASE WHEN s.hashtags IS NULL THEN '{}'::jsonb
     ELSE jsonb_build_object('hashtags',s.hashtags) END,s.base_revision,channel,p_client,NULL)->>'revision')::integer;
 ELSE
   IF s.slot='charter' THEN
     SELECT o.id INTO other FROM memories o
     WHERE o.subject_id=m.subject_id AND o.project_id=m.project_id AND o.id<>m.id AND o.capsule='project' AND o.capsule_slot='charter'
       AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=o.id)
     LIMIT 1;
     IF other IS NOT NULL THEN
       RAISE EXCEPTION 'The project has a charter since this was suggested: dismiss it, and ask for new words for that one' USING ERRCODE='40001'; END IF;
   ELSE
     SELECT o.id INTO other FROM memories o
     WHERE o.subject_id='household' AND o.id<>m.id AND o.capsule='core' AND o.capsule_slot='agent-rules'
       AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=o.id)
     LIMIT 1;
     IF other IS NOT NULL THEN
       RAISE EXCEPTION 'The standing rules for agents were set since this was suggested: dismiss it, and ask for new words for them' USING ERRCODE='40001'; END IF;
   END IF;
   rev:=m.revision;
   IF m.status<>'canonical' THEN
     rev:=(set_memory_status(p_principal,m.id,'canonical',rev,channel,p_client,NULL)->>'revision')::integer; END IF;
   IF EXISTS(SELECT 1 FROM memories x WHERE x.id=m.id AND x.hold IS NOT NULL) THEN
     rev:=(release_memory_hold(p_principal,m.id,rev,channel,p_client)->>'revision')::integer; END IF;
   rev:=(set_memory_capsule(p_principal,m.id,CASE s.slot WHEN 'charter' THEN 'project' ELSE 'core' END,s.slot,rev,channel,p_client,false)->>'revision')::integer;
 END IF;
 PERFORM set_config('rhythm.charter_suggestion','',true);
 UPDATE charter_suggestions SET state='applied',decided_by=p_principal,decided_at=clock_timestamp(),applied_revision=rev WHERE id=s.id;
 SELECT p.slug INTO slug FROM memory_projects p WHERE p.id=s.project_id;
 RETURN jsonb_build_object('suggestion',s.id,'id',m.id,'revision',rev,
   'project',CASE WHEN s.project_id IS NOT NULL THEN jsonb_build_object('id',s.project_id,'slug',slug) END,'kind',s.kind,'slot',s.slot);
END $$;

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION set_memory_capsule(uuid,uuid,text,text,integer,text,text,boolean) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_in_agent_rules(uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_event_agent_rules_guard() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_charter_voice(uuid,text,text,uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION standing_rules() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION suggestion_slot(uuid,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION apply_charter_suggestion(uuid,uuid,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION set_memory_capsule(uuid,uuid,text,text,integer,text,text,boolean),memory_in_agent_rules(uuid),
 memory_event_agent_rules_guard(),memory_charter_voice(uuid,text,text,uuid),standing_rules(),suggestion_slot(uuid,text),
 suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text),apply_charter_suggestion(uuid,uuid,text,text) FROM PUBLIC;

-- What it found, for a rehearsal: no memory is in the new slot, so no agent is given standing rules until the owner
-- applies a suggestion of them (or puts a Family memory there in the app); the charter suggestions kept, each now slot
-- charter.
DO $$ DECLARE slotted bigint; kept bigint; BEGIN
 SELECT count(*) INTO slotted FROM memories WHERE capsule='core' AND capsule_slot='agent-rules';
 SELECT count(*) INTO kept FROM charter_suggestions;
 RAISE NOTICE 'standing rules: % memor(y/ies) in the agent-rules slot; agents are given standing rules once the owner applies a suggestion of them under Needs you; % charter suggestion(s) kept, slot charter',
   slotted,kept;
END $$;
