-- Each map star's record without its vectors, kept beside it (docs/dev/performance.md, What a dashboard read asks the
-- map). resources.relationship_snapshot holds a star's whole record: its key, title, groups, references and when it was
-- seen, and two 384-number vectors (Embedding, MapEmbedding) that only a rebuild reads. Every other read of the map (a
-- reader's stars or a rebuild without vectors) can read the precomputed projection directly.
--
-- 1. resources.relationship_record: the same record without Embedding, MapEmbedding and MapEmbeddingModel, a stored
--    generated column, null for a row with no snapshot. PostgreSQL computes it from relationship_snapshot at every insert
--    and update, after the BEFORE triggers (009's sets a record's title to Unavailable when its row stops being current),
--    so no writer can leave it out of step. It is the very expression the reads computed, so each read answers exactly
--    as before. Most records are small enough to stay in the row itself.
-- 2. guard_memory_resources, replaced: 047's body line for line, with relationship_record left out of the whole-row
--    comparison as search_english is (in a BEFORE trigger a stored generated column is still null in NEW). It is derived
--    from relationship_snapshot, which the comparison still holds.
--
-- Adding the column rewrites the resources table once under its lock, each snapshot row unpacked once: well under a
-- second at a few thousand rows. An engine from before this migration still answers on this schema, as it did. Nothing
-- needs dispatch paused.

DO $$ BEGIN
 IF NOT EXISTS(SELECT FROM pg_attribute WHERE attrelid='resources'::regclass AND attname='search_english' AND NOT attisdropped)
   OR to_regprocedure('guard_memory_resources()') IS NULL THEN
   RAISE EXCEPTION 'The star record migration follows 047 (search vector): upgrade to it first'; END IF;
 IF EXISTS(SELECT FROM pg_attribute WHERE attrelid='resources'::regclass AND attname='relationship_record' AND NOT attisdropped) THEN
   RAISE EXCEPTION 'The star record migration has run already: tell the maintainers'; END IF;
END $$;

ALTER TABLE resources ADD COLUMN relationship_record jsonb
 GENERATED ALWAYS AS (relationship_snapshot - '{Embedding,MapEmbedding,MapEmbeddingModel}'::text[]) STORED;

-- 047's guard, with the star record out of the whole-row comparison too; otherwise as it was.
CREATE OR REPLACE FUNCTION guard_memory_resources() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
 old_star boolean := TG_OP<>'INSERT' AND OLD.provider='memory' AND starts_with(OLD.external_id,'relationship-engine:')
   AND OLD.relationship_snapshot IS NOT NULL AND NOT EXISTS(SELECT 1 FROM memories WHERE id=OLD.id);
 new_star boolean := TG_OP<>'DELETE' AND NEW.provider='memory' AND starts_with(NEW.external_id,'relationship-engine:')
   AND NEW.relationship_snapshot IS NOT NULL AND NOT EXISTS(SELECT 1 FROM memories WHERE id=NEW.id);
 -- The login may write a star row, and on a memory's own row change when it was last indexed; nothing else.
 allowed boolean := CASE TG_OP WHEN 'INSERT' THEN new_star WHEN 'DELETE' THEN old_star
   ELSE old_star AND new_star OR OLD.provider='memory' AND NOT old_star
     AND to_jsonb(NEW)-'indexed_at'-'search_english'-'relationship_record'
       IS NOT DISTINCT FROM to_jsonb(OLD)-'indexed_at'-'search_english'-'relationship_record' END;
BEGIN
 IF current_user<>(SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid=TG_RELID) AND NOT allowed THEN
   RAISE EXCEPTION 'A memory''s resources row changes only through its functions' USING ERRCODE='42501';
 END IF;
 RETURN CASE TG_OP WHEN 'DELETE' THEN OLD ELSE NEW END;
END $$;
DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION guard_memory_resources() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION guard_memory_resources() FROM PUBLIC;
