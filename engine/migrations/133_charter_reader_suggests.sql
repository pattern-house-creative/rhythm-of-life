-- A reader suggests (docs/security.md, A project's charter). Provisional number: it follows 132. 132's suggest_charter
-- locked a charter as an ordinary change does through memory_for_change, which also refuses a login that may not change
-- the memory. With per-person scopes on, a charter a person wrote in Family changes only by its author or a Family admin,
-- so an AI client's login with no person (a dispatched agent's) was refused outright, where a suggestion was meant: a
-- suggestion changes nothing. Here storing one needs only that the login reads the charter, as 132 already asked before
-- the lock; the right to change it is asked of the person who applies it (apply_charter_suggestion, unchanged, runs the
-- ordinary writers under that person's own rights).
--
-- suggest_charter is replaced in place: 132's body line for line, with memory_for_change's lock written out (its resources
-- row, then the memory, both FOR UPDATE, and the same re-check under the lock, answering an unknown memory as it did) and
-- its may-change refusal left out. Same arguments, so every caller is answered as before; SECURITY DEFINER, its search
-- path pinned again, and no one's to call. Nothing else changes: no table, no row, no other function.

DO $$ BEGIN
 IF to_regprocedure('suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text)') IS NULL OR to_regclass('charter_suggestions') IS NULL THEN
   RAISE EXCEPTION 'Migration 133 follows 132 (the protected charter): upgrade to it first'; END IF;
 IF regexp_count(pg_get_functiondef('suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text)'::regprocedure),'m:=memory_for_change\(')<>1 THEN
   RAISE EXCEPTION 'Migration 133 has run already, or suggest_charter is no longer 132''s: tell the maintainers'; END IF;
END $$;

-- 2. A suggestion, in place of a charter change through an AI client's login that is not marked. NULL when the call is
-- not one: another channel, a marked login, a memory this login does not read (the ordinary write answers it), one in no
-- charter slot (update, append), one already there (fill), or words the charter has already. op update takes the
-- change update_memory would (content, and the hashtags it names; any other field is refused for a charter), append the
-- text append_memory would add, in its dated form; fill puts the memory's own words into its project's empty charter
-- slot. The same idempotency key and request answer once, as update_memory's and append_memory's do. A login that reads
-- the memory may suggest (133): whether it may change it is asked when a person applies the suggestion.
CREATE OR REPLACE FUNCTION suggest_charter(p_principal uuid,p_memory uuid,p_op text,p_change jsonb,p_text text,p_expected integer,p_channel text,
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
 -- Locked as an ordinary change locks it (its resources row, then the memory), and asked again under the lock whether
 -- this login reads it; never whether it may change it, since a suggestion changes nothing. Then asked again whether it
 -- is a charter's.
 PERFORM 1 FROM resources r WHERE r.id=p_memory AND r.provider='memory' AND r.relationship_snapshot IS NULL FOR UPDATE;
 SELECT * INTO m FROM memories WHERE id=p_memory FOR UPDATE;
 IF NOT FOUND OR NOT EXISTS(SELECT 1 FROM resources r WHERE r.id=m.id AND r.status='current')
   OR EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) OR NOT reads_subject(p_principal,m.subject_id) THEN
   RAISE EXCEPTION 'Unknown memory' USING ERRCODE='P0002';
 END IF;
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

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION suggest_charter(uuid,uuid,text,jsonb,text,integer,text,text,text) FROM PUBLIC;
