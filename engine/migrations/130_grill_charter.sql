-- The grill and the charter's own box (docs/dev/grill.md; docs/dev/memory.md section 7.1): a project's capsule gains a
-- fourth slot, charter, beside current-state, decisions and open-questions, and the install keeps the grill's
-- instructions as stored words its owner edits. Three objects:
--
-- 1. memories' project-slot check (025's, unnamed) dropped and made again with charter among a project's slots, under a
--    name of its own. The charter is a slot like the other three: one canonical memory fills it, a person or (with
--    memory.capsuleWrites on) an AI client puts a memory into it, and the capsule serves it in a box with its own size
--    limit (Capsules.cs), so the other three keep their whole budget. A project whose charter slot nothing fills reads
--    exactly as before. Nothing about what a charter says is checked here: its six sections are words.
-- 2. set_memory_capsule, replaced: 078's body line for line, with charter among a project's slots in its check and in
--    its refusal's words. Same arguments, so it is replaced in place and every caller is answered as before.
-- 3. grill_instructions: the words a grill follows, one row per change, the newest in force. words null means the
--    shipped default is in force again (the engine's own text, Grill.cs). Changed only by a person: the operator at the
--    terminal (rhythm grill), never through an AI client's tool, so no chat can rewrite what every later grill asks.
--    The engine reads the newest row at each grill, so a change applies to the next grill with no release. At most
--    20 000 characters of text: line ends and tabs, no other control character.
--
-- It needs only migration 078 (set_memory_capsule with p_clients). Nothing needs dispatch paused.

DO $$ BEGIN
 IF to_regprocedure('set_memory_capsule(uuid,uuid,text,text,integer,text,text,boolean)') IS NULL THEN
   RAISE EXCEPTION 'Migration 130 follows 078 (capsule slots set by AI clients): upgrade to it first'; END IF;
 IF to_regclass('grill_instructions') IS NOT NULL
   OR EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='memories'::regclass AND conname='memories_project_slot') THEN
   RAISE EXCEPTION 'Migration 130 has run in part: tell the maintainers'; END IF;
END $$;

-- 1. A project's slots, charter among them.
DO $$
DECLARE c record; dropped integer:=0;
BEGIN
 FOR c IN SELECT conname FROM pg_constraint WHERE conrelid='memories'::regclass AND contype='c'
   AND pg_get_constraintdef(oid) LIKE '%open-questions%'
 LOOP
  EXECUTE format('ALTER TABLE memories DROP CONSTRAINT %I',c.conname);
  dropped:=dropped+1;
 END LOOP;
 IF dropped<>1 THEN RAISE EXCEPTION 'Migration 130 found % checks of a project''s slots on memories, not one: tell the maintainers',dropped; END IF;
END $$;
ALTER TABLE memories ADD CONSTRAINT memories_project_slot CHECK(capsule IS DISTINCT FROM 'project'
 OR project_id IS NOT NULL AND capsule_slot IN ('current-state','decisions','open-questions','charter'));

-- 2. 078's writer, with charter among a project's slots.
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
   OR p_capsule IS NOT NULL AND NOT (p_capsule='core' AND p_slot IN ('identity','preferences','constraints','principles')
     OR p_capsule='project' AND p_slot IN ('current-state','decisions','open-questions','charter')) THEN
   RAISE EXCEPTION 'A capsule slot is core identity, preferences, constraints or principles, or project current-state, decisions, open-questions or charter; or none to take the memory out of its slot'
     USING ERRCODE='22023';
 END IF;
 m:=memory_for_change(p_principal,p_memory,p_expected,scoped);
 IF m.capsule IS NOT DISTINCT FROM p_capsule AND m.capsule_slot IS NOT DISTINCT FROM p_slot THEN
   RETURN memory_reply(m,scoped)||jsonb_build_object('capsule',m.capsule,'slot',m.capsule_slot,'unchanged',true);
 END IF;
 IF p_capsule='project' AND m.project_id IS NULL THEN
   RAISE EXCEPTION 'A project slot is in its project''s capsule: give the memory a project first' USING ERRCODE='22023';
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

DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION set_memory_capsule(uuid,uuid,text,text,integer,text,text,boolean) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION set_memory_capsule(uuid,uuid,text,text,integer,text,text,boolean) FROM PUBLIC;

-- 3. The grill's instructions, one row per change; the newest is in force, and words null puts the shipped default back.
CREATE TABLE grill_instructions(
 revision integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
 words text CHECK(words IS NULL OR char_length(words) BETWEEN 1 AND 20000 AND words=btrim(words)
   AND translate(words,E'\n\t','') !~ '[[:cntrl:]]'),
 changed_by uuid NOT NULL REFERENCES principals,
 changed_at timestamptz NOT NULL DEFAULT now(),
 reason text CHECK(reason IS NULL OR char_length(reason) BETWEEN 1 AND 300 AND reason !~ '[[:cntrl:]]')
);
REVOKE ALL ON grill_instructions FROM PUBLIC;

-- What it found, so a rehearsal can be checked by eye: the projects whose capsule has a slot filled (none has a charter
-- yet), and that no grill instructions are stored, so the shipped default is in force.
DO $$ DECLARE projects bigint; BEGIN
 SELECT count(DISTINCT project_id) INTO projects FROM memories WHERE capsule='project';
 RAISE NOTICE 'grill and charter: % project capsule(s) with a slot filled, none with a charter yet; no grill instructions stored, so the shipped default is in force',
   projects;
END $$;
