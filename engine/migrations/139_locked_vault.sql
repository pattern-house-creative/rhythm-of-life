-- Locked things (docs/security.md, Locked things; docs/dev/family-accounts.md sections 4 (b) and (c), and 7).
-- Provisional number: it follows 138. A person locks a Private memory note or a small Private file in place: their own
-- browser (or the launcher's own copy of the same code) encrypts it with their vault key, and the engine keeps only the
-- ciphertext with its owner, kind, size and dates, then removes the plain copy and everything made from it. The engine
-- never holds a passphrase, a vault key in plain form or the recovery kit, so nothing here can decrypt anything. Four
-- tables, each written only through the functions below (checked_tables):
--
-- 1. vault_recovery_keys: the public half of the household's recovery key pair, made in the household admin's browser
--    when the first vault is set up. Its private half is the recovery kit, shown once and never sent here.
-- 2. vault_keys: one vault per person: the passphrase's derivation settings (PBKDF2-SHA-256, its salt and iterations),
--    the vault key wrapped under the passphrase (AES-GCM), the same key wrapped to the recovery public key (ECDH P-256,
--    HKDF-SHA-256, AES-GCM), and a SHA-256 check of the key, which lets a new wrapping be checked against the old one
--    without revealing the key.
-- 3. vault_items: what is locked: the id the thing had, its owner, kind (note or file), size, when it was made, last
--    changed and locked, and the ciphertext (its title inside). Nothing else.
-- 4. vault_recoveries: a recovery waiting for its person: their vault key wrapped to a one-time code (PBKDF2-SHA-256,
--    AES-GCM) by the household admin's browser, for at most 24 hours.
--
-- Only a person's own signed-in session reaches any of it (an enabled app login bound to a current person, not a screen,
-- within its 30 days), with memory scopes on: the household view, a screen, every AI client and every other person are
-- refused, and another person's item answers as one that does not exist. Recovery's steps that open someone's vault are a
-- current Family admin's own session's. The setup audit (admin_events) records the kit, each vault set up, each passphrase
-- change and each recovery, through triggers on the tables; never a key, a code or a word of what is locked. Locking a
-- memory records `locked` in its own trail (memory_events), with no words, as a purge does.
--
-- It changes no existing row and replaces no function.

DO $$ BEGIN
 IF to_regprocedure('dispatch_claim_recovery(uuid)') IS NULL OR to_regprocedure('dispatch_recover_claim(uuid,uuid,uuid,uuid,text,uuid,uuid,text)') IS NULL
   OR to_regclass('memories') IS NULL OR to_regclass('admin_events') IS NULL OR to_regprocedure('admin_event_row(text,text,uuid,jsonb)') IS NULL THEN
   RAISE EXCEPTION 'Migration 139 follows 138 (claim recovery): upgrade to it first'; END IF;
 IF to_regclass('vault_keys') IS NOT NULL OR to_regclass('vault_items') IS NOT NULL OR to_regclass('vault_recovery_keys') IS NOT NULL
   OR to_regclass('vault_recoveries') IS NOT NULL OR to_regprocedure('vault_person(uuid)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 139 has run already, or in part: tell the maintainers'; END IF;
END $$;

SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The recovery key's public half. One in use at a time; nothing in this version retires it.
CREATE TABLE vault_recovery_keys(
 id uuid PRIMARY KEY,
 -- A public JWK and nothing more: {kty: EC, crv: P-256, x, y}.
 public_key jsonb NOT NULL CHECK(jsonb_typeof(public_key)='object' AND public_key->>'kty'='EC' AND public_key->>'crv'='P-256'
   AND (public_key->>'x') ~ '^[A-Za-z0-9_-]{43}$' AND (public_key->>'y') ~ '^[A-Za-z0-9_-]{43}$'
   AND public_key-'kty'-'crv'-'x'-'y'='{}'::jsonb),
 made_by text NOT NULL REFERENCES subjects,
 created_at timestamptz NOT NULL DEFAULT now(),
 retired_at timestamptz
);
CREATE UNIQUE INDEX vault_recovery_keys_one ON vault_recovery_keys((true)) WHERE retired_at IS NULL;

-- 2. One vault per person.
CREATE TABLE vault_keys(
 person_id text PRIMARY KEY REFERENCES subjects,
 iterations integer NOT NULL CHECK(iterations BETWEEN 600000 AND 10000000),
 salt bytea NOT NULL CHECK(octet_length(salt)=16),
 -- format 1: version (1), IV (12), AES-GCM of the 32-byte key with its tag (48).
 wrapped bytea NOT NULL CHECK(octet_length(wrapped)=61 AND get_byte(wrapped,0)=1),
 -- SHA-256 of "rhythm-vault/1/check" and the key: the same key gives the same check; it opens nothing.
 key_check bytea NOT NULL CHECK(octet_length(key_check)=32),
 recovery_key uuid NOT NULL REFERENCES vault_recovery_keys,
 -- format 1: version (1), the ephemeral public point (65), IV (12), AES-GCM of the key with its tag (48).
 recovery_wrapped bytea NOT NULL CHECK(octet_length(recovery_wrapped)=126 AND get_byte(recovery_wrapped,0)=1),
 revision integer NOT NULL DEFAULT 1 CHECK(revision>=1),
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now()
);

-- 3. What is locked.
CREATE TABLE vault_items(
 id uuid PRIMARY KEY,
 person_id text NOT NULL REFERENCES vault_keys ON DELETE RESTRICT,
 kind text NOT NULL CHECK(kind IN ('note','file')),
 size integer NOT NULL CHECK(size=octet_length(ciphertext)),
 -- format 1: version (1), IV (12), AES-GCM of the item with its tag.
 ciphertext bytea NOT NULL CHECK(get_byte(ciphertext,0)=1 AND octet_length(ciphertext) BETWEEN 34
   AND CASE kind WHEN 'note' THEN 147456 ELSE 5251072 END),
 created_at timestamptz NOT NULL,
 updated_at timestamptz NOT NULL,
 locked_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX vault_items_person ON vault_items(person_id,updated_at DESC,id);

-- 4. A recovery waiting for its person.
CREATE TABLE vault_recoveries(
 person_id text PRIMARY KEY REFERENCES vault_keys ON DELETE CASCADE,
 iterations integer NOT NULL CHECK(iterations BETWEEN 600000 AND 10000000),
 -- format 1: version (1), salt (16), IV (12), AES-GCM of the key with its tag (48).
 package bytea NOT NULL CHECK(octet_length(package)=77 AND get_byte(package,0)=1),
 made_by uuid NOT NULL REFERENCES principals,
 made_at timestamptz NOT NULL DEFAULT now(),
 expires_at timestamptz NOT NULL,
 CHECK(expires_at>made_at AND expires_at<=made_at+interval '24 hours')
);

REVOKE ALL ON vault_recovery_keys,vault_keys,vault_items,vault_recoveries FROM PUBLIC;

DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['vault_recovery_keys','vault_keys','vault_items','vault_recoveries']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- The setup audit. A function below names its step for its transaction (rhythm.vault_step); a change made any other way
-- is recorded all the same, as unnamed.
CREATE FUNCTION vault_audit() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE step text:=coalesce(nullif(current_setting('rhythm.vault_step',true),''),'unnamed');
BEGIN
 IF TG_OP='TRUNCATE' THEN PERFORM admin_event_row('vault_cleared',NULL,NULL,jsonb_build_object('table',TG_TABLE_NAME)); RETURN NULL; END IF;
 IF TG_TABLE_NAME='vault_recovery_keys' THEN
   IF TG_OP='INSERT' THEN PERFORM admin_event_row('vault_kit_made',NEW.made_by,NULL,jsonb_build_object('key',NEW.id));
   ELSE PERFORM admin_event_row('vault_kit_changed',coalesce(NEW.made_by,OLD.made_by),NULL,jsonb_build_object('key',OLD.id,'step',step)); END IF;
 ELSIF TG_TABLE_NAME='vault_keys' THEN
   IF TG_OP='INSERT' THEN PERFORM admin_event_row('vault_set_up',NEW.person_id,NULL,'{}');
   ELSIF TG_OP='UPDATE' THEN PERFORM admin_event_row('vault_passphrase_set',NEW.person_id,NULL,jsonb_build_object('step',step));
   ELSE PERFORM admin_event_row('vault_removed',OLD.person_id,NULL,jsonb_build_object('step',step)); END IF;
 ELSE
   IF TG_OP='INSERT' THEN PERFORM admin_event_row('vault_recovery_issued',NEW.person_id,NULL,jsonb_build_object('expires',NEW.expires_at));
   ELSIF TG_OP='UPDATE' THEN PERFORM admin_event_row('vault_recovery_issued',NEW.person_id,NULL,jsonb_build_object('expires',NEW.expires_at,'replaced',true));
   ELSE PERFORM admin_event_row('vault_recovery_ended',OLD.person_id,NULL,jsonb_build_object('step',step)); END IF;
 END IF;
 RETURN NULL;
END $$;
CREATE TRIGGER vault_recovery_keys_audit AFTER INSERT OR UPDATE OR DELETE ON vault_recovery_keys FOR EACH ROW EXECUTE FUNCTION vault_audit();
CREATE TRIGGER vault_recovery_keys_audit_truncate AFTER TRUNCATE ON vault_recovery_keys FOR EACH STATEMENT EXECUTE FUNCTION vault_audit();
CREATE TRIGGER vault_keys_audit AFTER INSERT OR UPDATE OF wrapped,salt,iterations,recovery_wrapped OR DELETE ON vault_keys FOR EACH ROW EXECUTE FUNCTION vault_audit();
CREATE TRIGGER vault_keys_audit_truncate AFTER TRUNCATE ON vault_keys FOR EACH STATEMENT EXECUTE FUNCTION vault_audit();
CREATE TRIGGER vault_recoveries_audit AFTER INSERT OR UPDATE OR DELETE ON vault_recoveries FOR EACH ROW EXECUTE FUNCTION vault_audit();
CREATE TRIGGER vault_recoveries_audit_truncate AFTER TRUNCATE ON vault_recoveries FOR EACH STATEMENT EXECUTE FUNCTION vault_audit();

-- Base64 with no line breaks, as the app sends it.
CREATE FUNCTION vault_b64(p bytea) RETURNS text LANGUAGE sql IMMUTABLE AS $$ SELECT translate(encode(p,'base64'),E'\n','') $$;

-- The person whose own session this is, with memory scopes on: an enabled app login bound to a current person, not a
-- screen, within its 30 days. Anything else is refused (42501), before anything is read.
CREATE FUNCTION vault_person(p_principal uuid) RETURNS text LANGUAGE plpgsql AS $$
DECLARE person text;
BEGIN
 SELECT p.person_id INTO person FROM principals p JOIN subjects s ON s.id=p.person_id AND s.kind='person' AND s.status='current'
 WHERE p.id=p_principal AND p.enabled AND p.role='app' AND NOT p.screen AND NOT p.terminal AND p.delegate_of IS NULL
   AND p.created_at>now()-interval '30 days';
 IF person IS NULL THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 IF NOT lock_memory_scopes() THEN
   RAISE EXCEPTION 'Locking needs memory scopes on: with them off nothing is Private' USING ERRCODE='22023';
 END IF;
 RETURN person;
END $$;

-- Whether the person is a current Family admin: the household admin, who makes the recovery kit and runs recoveries.
CREATE FUNCTION vault_admin(p_person text) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM memberships m WHERE m.person_id=p_person AND m.role='admin')
$$;

-- A waiting recovery past its time is ended when it is next looked at.
CREATE FUNCTION vault_expire(p_person text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
 IF EXISTS(SELECT 1 FROM vault_recoveries WHERE person_id=p_person AND expires_at<=now()) THEN
   PERFORM set_config('rhythm.vault_step','expired',true);
   DELETE FROM vault_recoveries WHERE person_id=p_person AND expires_at<=now();
 END IF;
END $$;

-- The checks every key argument meets, before anything is written.
CREATE FUNCTION vault_check_wrap(p_iterations integer,p_salt bytea,p_wrapped bytea,p_check bytea) RETURNS void LANGUAGE plpgsql IMMUTABLE AS $$
BEGIN
 IF p_iterations IS NULL OR p_iterations NOT BETWEEN 600000 AND 10000000 OR octet_length(p_salt) IS DISTINCT FROM 16
   OR octet_length(p_wrapped) IS DISTINCT FROM 61 OR get_byte(p_wrapped,0)<>1 OR octet_length(p_check) IS DISTINCT FROM 32 THEN
   RAISE EXCEPTION 'That passphrase''s key wasn''t made the way this version makes one' USING ERRCODE='22023';
 END IF;
END $$;

-- What a person's vault page needs: their vault's wrapped key and settings (null before it is set up), the recovery
-- public key (null before the kit is made), whether they may make the kit (a Family admin, before there is one) and run
-- recoveries (a Family admin), and when a recovery waiting for them ends. Never another person's anything.
CREATE FUNCTION vault_status(p_principal uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; k vault_keys; r vault_recovery_keys; w vault_recoveries; admin boolean;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 PERFORM vault_expire(person);
 SELECT * INTO k FROM vault_keys WHERE person_id=person;
 SELECT * INTO r FROM vault_recovery_keys WHERE retired_at IS NULL;
 SELECT * INTO w FROM vault_recoveries WHERE person_id=person;
 admin:=vault_admin(person);
 RETURN jsonb_build_object('person',person,
   'vault',CASE WHEN k.person_id IS NULL THEN NULL ELSE jsonb_build_object('iterations',k.iterations,'salt',vault_b64(k.salt),
     'wrapped',vault_b64(k.wrapped),'recoveryKey',k.recovery_key,'revision',k.revision,'since',k.created_at,'changed',k.updated_at) END,
   'recovery',CASE WHEN r.id IS NULL THEN NULL ELSE jsonb_build_object('id',r.id,'publicKey',r.public_key,'since',r.created_at) END,
   'mayMakeKit',admin AND r.id IS NULL,'mayRecover',admin AND r.id IS NOT NULL,
   'waiting',CASE WHEN w.person_id IS NULL THEN NULL ELSE jsonb_build_object('expires',w.expires_at) END,
   'items',(SELECT count(*) FROM vault_items i WHERE i.person_id=person));
END $$;

-- A person's vault, set up once. Before the household has a recovery key only a Family admin may set one up, and their
-- browser sends the new key's public half with it; after, everyone's vault key is wrapped to that key too.
CREATE FUNCTION vault_setup(p_principal uuid,p_iterations integer,p_salt bytea,p_wrapped bytea,p_check bytea,p_recovery_key uuid,
 p_recovery_wrapped bytea,p_public jsonb) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; r vault_recovery_keys;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 PERFORM vault_check_wrap(p_iterations,p_salt,p_wrapped,p_check);
 IF octet_length(p_recovery_wrapped) IS DISTINCT FROM 126 OR get_byte(p_recovery_wrapped,0)<>1 OR p_recovery_key IS NULL THEN
   RAISE EXCEPTION 'The vault key''s recovery wrapping wasn''t made the way this version makes one' USING ERRCODE='22023';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('vault:setup',0));
 IF EXISTS(SELECT 1 FROM vault_keys WHERE person_id=person) THEN
   RAISE EXCEPTION 'Your vault is set up already: change its passphrase instead' USING ERRCODE='23505';
 END IF;
 SELECT * INTO r FROM vault_recovery_keys WHERE retired_at IS NULL;
 IF r.id IS NULL THEN
   IF p_public IS NULL THEN
     RAISE EXCEPTION 'The household admin sets up the first vault, which makes the recovery kit: ask them first' USING ERRCODE='22023';
   END IF;
   IF NOT vault_admin(person) THEN
     RAISE EXCEPTION 'Only a Family admin makes the household''s recovery kit' USING ERRCODE='42501';
   END IF;
   PERFORM set_config('rhythm.vault_step','setup',true);
   INSERT INTO vault_recovery_keys(id,public_key,made_by) VALUES(p_recovery_key,p_public,person) RETURNING * INTO r;
 ELSIF p_public IS NOT NULL OR r.id<>p_recovery_key THEN
   RAISE EXCEPTION 'The household''s recovery key changed meanwhile: open the vault page again' USING ERRCODE='40001';
 END IF;
 PERFORM set_config('rhythm.vault_step','setup',true);
 INSERT INTO vault_keys(person_id,iterations,salt,wrapped,key_check,recovery_key,recovery_wrapped)
 VALUES(person,p_iterations,p_salt,p_wrapped,p_check,r.id,p_recovery_wrapped);
 RETURN vault_status(p_principal);
END $$;

-- A new passphrase for an open vault: the same key, wrapped again. The check proves the browser holds that key.
CREATE FUNCTION vault_passphrase(p_principal uuid,p_revision integer,p_iterations integer,p_salt bytea,p_wrapped bytea,p_check bytea)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; k vault_keys;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 PERFORM vault_check_wrap(p_iterations,p_salt,p_wrapped,p_check);
 SELECT * INTO k FROM vault_keys WHERE person_id=person FOR UPDATE;
 IF k.person_id IS NULL THEN RAISE EXCEPTION 'You have no vault yet' USING ERRCODE='P0002'; END IF;
 IF k.revision IS DISTINCT FROM p_revision THEN
   RAISE EXCEPTION 'Your vault changed meanwhile: open it again' USING ERRCODE='40001';
 END IF;
 IF k.key_check<>p_check THEN
   RAISE EXCEPTION 'That isn''t this vault''s key: open the vault again first' USING ERRCODE='22023';
 END IF;
 PERFORM set_config('rhythm.vault_step','passphrase',true);
 UPDATE vault_keys SET iterations=p_iterations,salt=p_salt,wrapped=p_wrapped,revision=revision+1,updated_at=now() WHERE person_id=person;
 RETURN vault_status(p_principal);
END $$;

-- A person's locked things, newest change first: kind, size and dates only.
CREATE FUNCTION vault_list(p_principal uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('id',i.id,'kind',i.kind,'size',i.size,'created',i.created_at,
   'updated',i.updated_at,'locked',i.locked_at) ORDER BY i.updated_at DESC,i.id) FROM vault_items i WHERE i.person_id=person),'[]'::jsonb);
END $$;

-- One of them with its ciphertext; null for anything that is not the caller's own.
CREATE FUNCTION vault_item(p_principal uuid,p_id uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 RETURN (SELECT jsonb_build_object('id',i.id,'kind',i.kind,'size',i.size,'created',i.created_at,'updated',i.updated_at,
   'locked',i.locked_at,'ciphertext',vault_b64(i.ciphertext)) FROM vault_items i WHERE i.id=p_id AND i.person_id=person);
END $$;

CREATE FUNCTION vault_check_item(p_kind text,p_cipher bytea) RETURNS void LANGUAGE plpgsql IMMUTABLE AS $$
BEGIN
 IF p_cipher IS NULL OR octet_length(p_cipher)<34 OR get_byte(p_cipher,0)<>1 THEN
   RAISE EXCEPTION 'That locked copy wasn''t made the way this version makes one' USING ERRCODE='22023';
 END IF;
 IF octet_length(p_cipher)>(CASE p_kind WHEN 'note' THEN 147456 ELSE 5251072 END) THEN
   RAISE EXCEPTION 'That is too large to lock' USING ERRCODE='22023';
 END IF;
END $$;

-- Why a note of the person's own can't be locked, in their words, or null when it can: held for review, in the trash, a
-- ticket, in a capsule slot (which AI clients read), or kept in step by a connected source (067's mirror: the
-- connection's next sync would save its words again as a new memory, a plain copy back on the NAS). An import can't
-- bring one back: the origin map (043, 059) keeps each record it added by id, with no word and no key on the memory,
-- so the same record imported again adds nothing.
CREATE FUNCTION vault_lock_refusal(m memories) RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE
   WHEN m.hold IS NOT NULL THEN 'It is held for review: release it first'
   WHEN EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) THEN 'It is in the trash: bring it back first'
   WHEN EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id) THEN 'A ticket can''t be locked'
   WHEN m.capsule IS NOT NULL THEN 'It is in a capsule slot, which AI clients read: take it out of the capsule first'
   WHEN EXISTS(SELECT 1 FROM memory_mirrors x WHERE x.memory_id=m.id)
     THEN 'It is kept in step with a connected source, which would bring it back: lock a note of your own instead'
 END
$$;

-- Whether each of these notes could be locked now, and why not, so the app and the launcher draw Lock only where it
-- works: at most 100 ids; one that is not the caller's own Private note answers as unknown, as a lock of it would.
CREATE FUNCTION vault_lockable(p_principal uuid,p_ids uuid[]) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 IF p_ids IS NULL OR cardinality(p_ids) NOT BETWEEN 1 AND 100 THEN
   RAISE EXCEPTION 'Ask about 1 to 100 notes at a time' USING ERRCODE='22023';
 END IF;
 RETURN (SELECT jsonb_agg(jsonb_build_object('id',x.id,'lockable',m.id IS NOT NULL AND vault_lock_refusal(m) IS NULL,
     'reason',CASE WHEN m.id IS NULL THEN 'No memory of yours has that id' ELSE vault_lock_refusal(m) END) ORDER BY x.o)
   FROM unnest(p_ids) WITH ORDINALITY x(id,o)
   LEFT JOIN memories m ON m.id=x.id AND m.subject_id=person AND m.scope='private');
END $$;

-- Locks a Private memory note in place: the person's own (their Private, which they wrote), when vault_lock_refusal has
-- nothing against it, at the revision the browser encrypted. Its ciphertext takes the memory's id; the memory goes as a
-- purge removes it (its versions, passages, vectors, stars and links, and the rows that cascade from it), and its trail
-- records `locked` with how many versions and links went, never a word.
CREATE FUNCTION vault_lock_memory(p_principal uuid,p_memory uuid,p_expected integer,p_cipher bytea) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; m memories; links integer; versions integer; i vault_items; why text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 PERFORM vault_check_item('note',p_cipher);
 IF NOT EXISTS(SELECT 1 FROM vault_keys WHERE person_id=person) THEN
   RAISE EXCEPTION 'Set up your vault first' USING ERRCODE='22023';
 END IF;
 PERFORM 1 FROM resources r WHERE r.id=p_memory AND r.provider='memory' AND r.relationship_snapshot IS NULL FOR UPDATE;
 SELECT * INTO m FROM memories WHERE id=p_memory FOR UPDATE;
 IF m.id IS NULL OR m.subject_id<>person OR m.scope<>'private' THEN
   RAISE EXCEPTION 'No memory of yours has that id' USING ERRCODE='P0002';
 END IF;
 why:=vault_lock_refusal(m);
 IF why IS NOT NULL THEN RAISE EXCEPTION '%',why USING ERRCODE='22023'; END IF;
 IF m.revision IS DISTINCT FROM p_expected THEN
   RAISE EXCEPTION 'It changed meanwhile: open it again before locking it' USING ERRCODE='40001';
 END IF;
 INSERT INTO vault_items(id,person_id,kind,size,ciphertext,created_at,updated_at)
 VALUES(m.id,person,'note',octet_length(p_cipher),p_cipher,m.created_at,m.updated_at) RETURNING * INTO i;
 DELETE FROM made_links WHERE source_id=m.id OR target_id=m.id;
 GET DIAGNOSTICS links=ROW_COUNT;
 SELECT count(*) INTO versions FROM memory_versions WHERE memory_id=m.id;
 DELETE FROM resources WHERE provider='memory' AND relationship_snapshot IS NOT NULL AND id<>m.id AND external_id=memory_star_external(m.id);
 DELETE FROM memories WHERE id=m.id;
 DELETE FROM resources WHERE id=m.id AND provider='memory';
 INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,detail)
 VALUES(m.id,m.subject_id,m.revision,'locked',p_principal,'app',jsonb_build_object('links',links,'versions',versions));
 RETURN jsonb_build_object('id',i.id,'kind',i.kind,'size',i.size,'created',i.created_at,'updated',i.updated_at,'locked',i.locked_at);
END $$;

-- Locks a small Private file in place: an upload of the person's own Private (provider documents, an upload's key, not
-- a folder's file or one of its pages), current, of at most 5 MiB. Its ciphertext takes the document's id; the document
-- goes with its pages, versions, passages, vectors, stars and links. Answers the archived originals it named, for the
-- engine to remove once no record names them (Vault.cs): the archive is files, not rows.
CREATE FUNCTION vault_lock_document(p_principal uuid,p_document uuid,p_cipher bytea) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; d resources; ids uuid[]; stars uuid[]; paths text[]; i vault_items;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 PERFORM vault_check_item('file',p_cipher);
 IF NOT EXISTS(SELECT 1 FROM vault_keys WHERE person_id=person) THEN
   RAISE EXCEPTION 'Set up your vault first' USING ERRCODE='22023';
 END IF;
 SELECT * INTO d FROM resources WHERE id=p_document FOR UPDATE;
 IF d.id IS NULL OR d.provider<>'documents' OR d.subject_id<>person OR d.scope<>'private' OR d.status<>'current'
   OR d.relationship_snapshot IS NOT NULL OR left(d.external_id,7)<>'upload:' OR position('#part:' IN d.external_id)>0 THEN
   RAISE EXCEPTION 'No file of yours that can be locked has that id' USING ERRCODE='P0002';
 END IF;
 IF coalesce((d.metadata->>'bytes')::bigint,0) NOT BETWEEN 1 AND 5242880 THEN
   RAISE EXCEPTION 'Only files up to 5 MiB can be locked' USING ERRCODE='22023';
 END IF;
 SELECT array_agg(r.id) INTO ids FROM resources r WHERE r.subject_id=d.subject_id AND r.provider='documents'
   AND (r.id=d.id OR left(r.external_id,length(d.external_id)+6)=d.external_id||'#part:');
 SELECT array_agg(DISTINCT p) INTO paths FROM (SELECT r.raw_path AS p FROM resources r WHERE r.id=ANY(ids) AND r.raw_path IS NOT NULL
   UNION SELECT v.raw_path FROM resource_versions v WHERE v.resource_id=ANY(ids)) x;
 INSERT INTO vault_items(id,person_id,kind,size,ciphertext,created_at,updated_at)
 VALUES(d.id,person,'file',octet_length(p_cipher),p_cipher,coalesce((d.metadata->>'receivedAt')::timestamptz,d.indexed_at,now()),
   coalesce(d.source_updated_at,d.indexed_at,now())) RETURNING * INTO i;
 -- Its stars: rows of the map's snapshot keyed by this document or one of its pages. They go with it, and so does every
 -- link a person or a client made to any of them.
 SELECT array_agg(s.id) INTO stars FROM resources s WHERE s.relationship_snapshot IS NOT NULL AND s.subject_id=d.subject_id
   AND s.relationship_snapshot->'Key'->>'Account'='documents'
   AND (s.relationship_snapshot->'Key'->>'ExternalId'=d.subject_id||':'||d.external_id
     OR left(s.relationship_snapshot->'Key'->>'ExternalId',length(d.subject_id||':'||d.external_id)+6)=d.subject_id||':'||d.external_id||'#part:');
 ids:=ids||coalesce(stars,'{}');
 DELETE FROM made_links WHERE source_id=ANY(ids) OR target_id=ANY(ids);
 DELETE FROM resource_dependencies WHERE child_id=ANY(ids) OR parent_id=ANY(ids);
 DELETE FROM resources WHERE id=ANY(ids);
 RETURN jsonb_build_object('item',jsonb_build_object('id',i.id,'kind',i.kind,'size',i.size,'created',i.created_at,'updated',i.updated_at,
   'locked',i.locked_at),'paths',to_jsonb(coalesce(paths,'{}')));
END $$;

-- Whether an archived original is still named by any record, so the engine removes only one nothing names.
CREATE FUNCTION vault_original_named(p_path text) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER AS $$
 SELECT EXISTS(SELECT 1 FROM resources WHERE raw_path=p_path) OR EXISTS(SELECT 1 FROM resource_versions WHERE raw_path=p_path)
$$;

-- A locked thing taken out of the vault: after Unlock saved it back as a new Private thing, or deleted for good, which
-- the person confirms with its id.
CREATE FUNCTION vault_remove(p_principal uuid,p_id uuid,p_confirm text) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; gone vault_items;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 IF p_confirm IS DISTINCT FROM p_id::text THEN
   RAISE EXCEPTION 'To take it out of the vault, confirm with its id' USING ERRCODE='22023';
 END IF;
 DELETE FROM vault_items WHERE id=p_id AND person_id=person RETURNING * INTO gone;
 IF gone.id IS NULL THEN RAISE EXCEPTION 'Nothing of yours is locked with that id' USING ERRCODE='P0002'; END IF;
 RETURN jsonb_build_object('id',gone.id,'kind',gone.kind,'removed',true);
END $$;

-- Recovery, the household admin's side: who has a vault (and whether a recovery waits for them).
CREATE FUNCTION vault_recover_people(p_principal uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 IF NOT vault_admin(person) THEN RAISE EXCEPTION 'Only a Family admin recovers a vault' USING ERRCODE='42501'; END IF;
 PERFORM vault_expire(k.person_id) FROM vault_keys k;
 RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('person',k.person_id,'since',k.created_at,
   'waiting',(SELECT w.expires_at FROM vault_recoveries w WHERE w.person_id=k.person_id)) ORDER BY k.person_id)
   FROM vault_keys k JOIN subjects s ON s.id=k.person_id AND s.status='current'),'[]'::jsonb);
END $$;

-- The person's vault key as wrapped to the recovery key: useless without the kit, which stays in the admin's browser.
CREATE FUNCTION vault_recover_start(p_principal uuid,p_person text) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; k vault_keys; r vault_recovery_keys;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 IF NOT vault_admin(person) THEN RAISE EXCEPTION 'Only a Family admin recovers a vault' USING ERRCODE='42501'; END IF;
 SELECT k2.* INTO k FROM vault_keys k2 JOIN subjects s ON s.id=k2.person_id AND s.status='current' WHERE k2.person_id=p_person;
 IF k.person_id IS NULL THEN RAISE EXCEPTION 'That person has no vault' USING ERRCODE='P0002'; END IF;
 SELECT * INTO r FROM vault_recovery_keys WHERE id=k.recovery_key;
 RETURN jsonb_build_object('person',k.person_id,'recoveryKey',r.id,'publicKey',r.public_key,'wrapped',vault_b64(k.recovery_wrapped));
END $$;

-- The admin's browser hands the person's key back wrapped to a one-time code, which it shows the admin and never sends.
-- It waits for the person at most 24 hours; a new one replaces one that waits.
CREATE FUNCTION vault_recover_issue(p_principal uuid,p_person text,p_iterations integer,p_package bytea,p_minutes integer)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; w vault_recoveries;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 IF NOT vault_admin(person) THEN RAISE EXCEPTION 'Only a Family admin recovers a vault' USING ERRCODE='42501'; END IF;
 IF p_iterations IS NULL OR p_iterations NOT BETWEEN 600000 AND 10000000 OR octet_length(p_package) IS DISTINCT FROM 77
   OR get_byte(p_package,0)<>1 OR p_minutes IS NULL OR p_minutes NOT BETWEEN 5 AND 1440 THEN
   RAISE EXCEPTION 'That recovery wasn''t made the way this version makes one' USING ERRCODE='22023';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM vault_keys k JOIN subjects s ON s.id=k.person_id AND s.status='current' WHERE k.person_id=p_person) THEN
   RAISE EXCEPTION 'That person has no vault' USING ERRCODE='P0002';
 END IF;
 PERFORM set_config('rhythm.vault_step','recovery',true);
 INSERT INTO vault_recoveries(person_id,iterations,package,made_by,expires_at)
 VALUES(p_person,p_iterations,p_package,p_principal,now()+make_interval(mins=>p_minutes))
 ON CONFLICT(person_id) DO UPDATE SET iterations=excluded.iterations,package=excluded.package,made_by=excluded.made_by,
   made_at=excluded.made_at,expires_at=excluded.expires_at
 RETURNING * INTO w;
 RETURN jsonb_build_object('person',w.person_id,'expires',w.expires_at);
END $$;

-- The person's side: the package waiting for them, which their one-time code opens in their browser.
CREATE FUNCTION vault_recover_take(p_principal uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; w vault_recoveries;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 PERFORM vault_expire(person);
 SELECT * INTO w FROM vault_recoveries WHERE person_id=person;
 IF w.person_id IS NULL THEN RETURN NULL; END IF;
 RETURN jsonb_build_object('iterations',w.iterations,'package',vault_b64(w.package),'expires',w.expires_at);
END $$;

-- The person sets a new passphrase on the key the code gave back: checked against the vault's own check, so only that
-- key is accepted. The waiting recovery ends with it.
CREATE FUNCTION vault_recover_finish(p_principal uuid,p_iterations integer,p_salt bytea,p_wrapped bytea,p_check bytea)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE person text; k vault_keys;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Locked things open only in a person''s own signed-in session' USING ERRCODE='42501';
 END IF;
 person:=vault_person(p_principal);
 PERFORM vault_check_wrap(p_iterations,p_salt,p_wrapped,p_check);
 PERFORM vault_expire(person);
 SELECT * INTO k FROM vault_keys WHERE person_id=person FOR UPDATE;
 IF k.person_id IS NULL OR NOT EXISTS(SELECT 1 FROM vault_recoveries WHERE person_id=person) THEN
   RAISE EXCEPTION 'No recovery waits for you: ask the household admin for a new code' USING ERRCODE='P0002';
 END IF;
 IF k.key_check<>p_check THEN
   RAISE EXCEPTION 'That code didn''t give back this vault''s key' USING ERRCODE='22023';
 END IF;
 PERFORM set_config('rhythm.vault_step','recovery',true);
 UPDATE vault_keys SET iterations=p_iterations,salt=p_salt,wrapped=p_wrapped,revision=revision+1,updated_at=now() WHERE person_id=person;
 PERFORM set_config('rhythm.vault_step','recovered',true);
 DELETE FROM vault_recoveries WHERE person_id=person;
 RETURN vault_status(p_principal);
END $$;

DO $$ DECLARE fn regprocedure;
BEGIN
 FOREACH fn IN ARRAY ARRAY['vault_audit()'::regprocedure,'vault_b64(bytea)'::regprocedure,'vault_person(uuid)'::regprocedure,
   'vault_admin(text)'::regprocedure,'vault_expire(text)'::regprocedure,'vault_check_wrap(integer,bytea,bytea,bytea)'::regprocedure,
   'vault_status(uuid)'::regprocedure,'vault_setup(uuid,integer,bytea,bytea,bytea,uuid,bytea,jsonb)'::regprocedure,
   'vault_passphrase(uuid,integer,integer,bytea,bytea,bytea)'::regprocedure,'vault_list(uuid)'::regprocedure,
   'vault_item(uuid,uuid)'::regprocedure,'vault_check_item(text,bytea)'::regprocedure,
   'vault_lock_refusal(memories)'::regprocedure,'vault_lockable(uuid,uuid[])'::regprocedure,
   'vault_lock_memory(uuid,uuid,integer,bytea)'::regprocedure,'vault_lock_document(uuid,uuid,bytea)'::regprocedure,
   'vault_original_named(text)'::regprocedure,'vault_remove(uuid,uuid,text)'::regprocedure,'vault_recover_people(uuid)'::regprocedure,
   'vault_recover_start(uuid,text)'::regprocedure,'vault_recover_issue(uuid,text,integer,bytea,integer)'::regprocedure,
   'vault_recover_take(uuid)'::regprocedure,'vault_recover_finish(uuid,integer,bytea,bytea,bytea)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

DO $$ BEGIN
 RAISE NOTICE 'locked vault: tables for locked things added, empty; nothing is locked until a person locks something from their own session.';
END $$;
