-- Learn at a goal's close (docs/dev/goals.md, Learn; docs/dev/dispatch.md, Closing a goal). Provisional number: it follows
-- 136. When the owner closes a goal (a milestone with done-lines, 134) in a project that has a charter, beside the one
-- line on what it delivered they are asked one more question: "Did this move you toward the vision?", answered yes,
-- partly or no, or "too soon to tell" (later), with an optional line. A no or a partly becomes a suggested change of the
-- project's charter (132's charter_suggestions), which the owner applies with the one tap piece 2 built, under Needs you;
-- "too soon to tell" asks again on a later date, as a decision's look-back does. The engine judges nothing: the change it
-- suggests is the owner's own answer written down as one dated line at the end of the charter's Vision section, and the
-- owner decides whether it goes in.
--
-- 1. goal_learnings: each answer the owner gave, newest last: the goal, its project, yes, partly, no or later, the
--    optional line, for later how often it asked again and when it asks next (none once it has asked twice more), and
--    for a no or a partly the suggestion it made or why none was made (no charter now, words too long for one, or a
--    charter held for review). A checked table, written only by goal_learn.
-- 2. goal_learn(principal, goal, answer, line, channel): only the app's login, on the app's channel: the owner's own
--    answer counts, and an AI client's login is refused whatever it sends. The goal must be Done, in a project with a
--    charter, and not answered yet with yes, partly or no (goal_learn_refusal says why not). Called alone on a Done goal,
--    or in the same transaction as the owner's Close (111's work_owner_close), which moves the goal to Done first.
-- 3. goal_learn_state(goal): what the pages show: whether its project has a charter (so Close asks the question at
--    all), whether the question waits now (Done, never answered, or "too soon to tell" whose day has come), and the
--    newest answer with its suggestion's state. Null for a goal whose project has no charter and that has no answer.
-- 4. charter_with_learned(words, line): the charter's words with the line put after the last line of its Vision section
--    (by the headings charter_hard_rules_of reads), or before its first section when it has no Vision, or at its end when
--    it has no section at all; so a Learned line never lands in Hard rules or Ask me when, which Rhythm reads by section.
--
-- It follows migration 136 (from the ideas inbox) and changes no existing row: a goal closed before it asks its question
-- under Needs you from now on, and no suggestion is made until the owner answers.

DO $$ BEGIN
 IF to_regclass('grill_verdicts') IS NULL OR to_regprocedure('idea_grill_refusal(uuid)') IS NULL
   OR to_regclass('charter_suggestions') IS NULL OR to_regprocedure('work_goal(text,text[],text)') IS NULL THEN
   RAISE EXCEPTION 'Migration 137 follows 136 (from the ideas inbox): upgrade to it first'; END IF;
 IF to_regclass('goal_learnings') IS NOT NULL OR to_regprocedure('goal_learn(uuid,uuid,text,text,text)') IS NOT NULL
   OR to_regprocedure('charter_with_learned(text,text)') IS NOT NULL THEN
   RAISE EXCEPTION 'Migration 137 has run already, or in part: tell the maintainers'; END IF;
END $$;

-- An earlier migration in the same run may leave deferred checks pending, and a table with pending checks cannot be altered:
-- run them now.
SET CONSTRAINTS ALL IMMEDIATE;

-- 1. The answers.
CREATE TABLE goal_learnings(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 goal uuid NOT NULL REFERENCES memories ON DELETE CASCADE,
 project_id uuid NOT NULL REFERENCES memory_projects ON DELETE CASCADE,
 subject_id text NOT NULL,
 answer text NOT NULL CHECK(answer IN ('yes','partly','no','later')),
 line text CHECK(line IS NULL OR char_length(line) BETWEEN 1 AND 280 AND line=btrim(line) AND line !~ '[[:cntrl:]]'),
 -- later: how often it has asked again (at most twice), and when it asks next (none after the third later: it stops).
 asks smallint NOT NULL DEFAULT 0 CHECK(asks BETWEEN 0 AND 2),
 ask_at timestamptz,
 -- no or partly: the charter it suggested a change of, and the suggestion; or why none was made.
 charter uuid REFERENCES memories ON DELETE SET NULL,
 suggestion uuid REFERENCES charter_suggestions ON DELETE SET NULL,
 unsuggested text CHECK(unsuggested IS NULL OR unsuggested IN ('no_charter','too_long','held')),
 principal_id uuid NOT NULL REFERENCES principals,
 answered_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 CHECK(answer='later' OR asks=0 AND ask_at IS NULL),
 CHECK(answer<>'later' OR asks>=1 AND (ask_at IS NOT NULL OR asks=2)),
 CHECK(answer IN ('no','partly') OR charter IS NULL AND suggestion IS NULL AND unsuggested IS NULL),
 CHECK(suggestion IS NULL OR unsuggested IS NULL)
);
CREATE INDEX goal_learnings_goal ON goal_learnings(goal,answered_at DESC,id DESC);
CREATE INDEX goal_learnings_suggestion ON goal_learnings(suggestion) WHERE suggestion IS NOT NULL;
REVOKE ALL ON goal_learnings FROM PUBLIC;

DO $$ DECLARE tables regclass[]:=checked_tables()||ARRAY['goal_learnings']::regclass[];
BEGIN
 EXECUTE format('CREATE OR REPLACE FUNCTION checked_tables() RETURNS regclass[] LANGUAGE sql STABLE AS %L',
   format('SELECT %L::regclass[]',tables::text));
 EXECUTE format('ALTER FUNCTION checked_tables() SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;

-- 4. Where a Learned line goes in a charter's words. A section heading is read as charter_hard_rules_of (134) reads one.
CREATE FUNCTION charter_with_learned(p_words text,p_line text) RETURNS text LANGUAGE plpgsql IMMUTABLE AS $$
DECLARE lines text[]; line text; h text[]; n integer; vision integer; last integer; first integer;
 names constant text:='(vision|goals?|non-goals?|hard rules?|tie-breakers?|ask me when)';
BEGIN
 lines:=regexp_split_to_array(replace(coalesce(p_words,''),E'\r',''),E'\n');
 n:=coalesce(array_length(lines,1),0);
 FOR i IN 1..n LOOP
   line:=lines[i];
   h:=coalesce(regexp_match(line,'^\s*#{1,6}\s*(?:\*\*|__)?\s*'||names||'\s*(?:\*\*|__)?\s*:?\s*(?:\*\*|__)?\s*()$','i'),
     regexp_match(line,'^\s*(?:[-*+]\s+)?(?:\*\*|__)\s*'||names||'\s*:?\s*(?:\*\*|__)\s*:?\s*(.*)$','i'),
     regexp_match(line,'^\s*(?:[-*+]\s+)?'||names||'\s*:\s*(.*)$','i'));
   IF h IS NOT NULL THEN
     EXIT WHEN vision IS NOT NULL;
     first:=coalesce(first,i);
     IF lower(h[1])='vision' THEN vision:=i; last:=i; END IF;
     CONTINUE;
   END IF;
   CONTINUE WHEN vision IS NULL;
   EXIT WHEN line ~ '^\s*#{1,6}\s';
   IF line !~ '^\s*$' THEN last:=i; END IF;
 END LOOP;
 IF vision IS NULL THEN
   IF first IS NULL THEN RETURN rtrim(p_words,E' \t\r\n')||E'\n\n'||p_line; END IF;
   last:=first-1;
   WHILE last>=1 AND lines[last] ~ '^\s*$' LOOP last:=last-1; END LOOP;
   IF last=0 THEN RETURN array_to_string(ARRAY[p_line,'']||lines,E'\n'); END IF;
   RETURN array_to_string(lines[1:last]||ARRAY['',p_line,'']||lines[first:n],E'\n');
 END IF;
 RETURN array_to_string(lines[1:last]||ARRAY['',p_line]||lines[last+1:n],E'\n');
END $$;

-- A goal's name in a Learned line: its first line, without a heading's #s or the word Milestone, at most 120 characters.
CREATE FUNCTION goal_learn_title(p_words text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
 SELECT CASE WHEN char_length(t)>120 THEN left(t,119)||'…' ELSE t END
 FROM (SELECT btrim(regexp_replace(regexp_replace(btrim(split_part(btrim(replace(coalesce(p_words,''),E'\r',''),E' \t\n'),E'\n',1)),
   '^#{1,6}\s*',''),'^milestone\s*:\s*','','i')) AS t) x
$$;

-- The charter of a goal's project as Projects shows it: the memory in its charter slot changed last, not in the trash.
CREATE FUNCTION goal_learn_charter(p_project uuid) RETURNS uuid LANGUAGE sql STABLE AS $$
 SELECT m.id FROM memories m WHERE m.project_id=p_project AND m.capsule='project' AND m.capsule_slot='charter'
   AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
 ORDER BY m.updated_at DESC,m.id LIMIT 1
$$;

-- Why the Learn question may not be answered on this goal now, in the words the page shows, or null.
CREATE FUNCTION goal_learn_refusal(p_goal uuid) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE m memories; w memory_work; settled text;
BEGIN
 SELECT * INTO m FROM memories WHERE id=p_goal;
 SELECT * INTO w FROM memory_work WHERE memory_id=p_goal;
 IF m.id IS NULL OR w.memory_id IS NULL OR NOT work_goal(w.work_type,m.tags,m.content) THEN
   RETURN 'Only a goal (a milestone with two to five done-lines) asks whether it moved you toward the vision.'; END IF;
 IF w.state<>'done' THEN RETURN 'The question is asked when you close the goal.'; END IF;
 IF m.project_id IS NULL OR goal_learn_charter(m.project_id) IS NULL THEN
   RETURN 'This project has no charter, so there is no vision to ask about. Grill the project to give it one.'; END IF;
 SELECT l.answer INTO settled FROM goal_learnings l WHERE l.goal=p_goal ORDER BY l.answered_at DESC,l.id DESC LIMIT 1;
 IF settled IN ('yes','partly','no') THEN
   RETURN format('You answered it already: %s.',CASE settled WHEN 'yes' THEN 'yes' WHEN 'partly' THEN 'partly' ELSE 'no' END); END IF;
 RETURN NULL;
END $$;

-- 2. The owner's answer.
CREATE FUNCTION goal_learn(p_principal uuid,p_goal uuid,p_answer text,p_line text,p_channel text) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE channel text; said text; m memories; c memories; prev goal_learnings; why text; v_asks smallint:=0; v_at timestamptz;
 words text; learned text; made uuid; replaced uuid; skipped text; slug text; kept uuid;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['app']) THEN
   RAISE EXCEPTION 'Only the owner answers whether a goal moved them toward the vision, on the app: an AI client may not answer it for them'
     USING ERRCODE='42501'; END IF;
 channel:=memory_channel(p_principal,p_channel,NULL);
 IF p_answer IS NULL OR p_answer NOT IN ('yes','partly','no','later') THEN
   RAISE EXCEPTION 'answer is yes, partly, no or later (too soon to tell)' USING ERRCODE='22023'; END IF;
 said:=nullif(btrim(coalesce(p_line,''),E' \t\r\n'),'');
 IF said IS NOT NULL AND (char_length(said)>280 OR said ~ '[[:cntrl:]]') THEN
   RAISE EXCEPTION 'The line is one line of at most 280 characters' USING ERRCODE='22023'; END IF;
 IF said IS NOT NULL AND memory_verdict_hidden(memory_screen(said,ARRAY[]::text[]))->>'reason' IS NOT NULL THEN
   RAISE EXCEPTION 'The line holds hidden characters, which a person reading it could not see' USING ERRCODE='22023'; END IF;
 -- Locked as a change of the goal locks it, and refused to a login that may not change it.
 m:=memory_for_change(p_principal,p_goal,NULL,lock_memory_scopes());
 why:=goal_learn_refusal(m.id);
 IF why IS NOT NULL THEN RAISE EXCEPTION '%',why USING ERRCODE='22023'; END IF;
 SELECT * INTO prev FROM goal_learnings WHERE goal=m.id ORDER BY answered_at DESC,id DESC LIMIT 1;
 IF p_answer='later' THEN
   v_asks:=CASE WHEN prev.answer='later' THEN prev.asks ELSE 0 END;
   IF v_asks<2 THEN v_asks:=v_asks+1; v_at:=memory_review_default(memory_decision_review_days()); ELSE v_at:=NULL; END IF;
   IF prev.answer='later' AND prev.ask_at IS NULL AND v_at IS NULL THEN
     RETURN jsonb_build_object('goal',m.id,'answer','later','asks',prev.asks,'askAt',NULL,'unchanged',true); END IF;
 END IF;
 SELECT p.slug INTO slug FROM memory_projects p WHERE p.id=m.project_id;
 IF p_answer IN ('no','partly') THEN
   SELECT * INTO c FROM memories WHERE id=goal_learn_charter(m.project_id) FOR UPDATE;
   IF c.id IS NULL OR NOT reads_subject(p_principal,c.subject_id) THEN skipped:='no_charter';
   ELSIF c.hold IS NOT NULL THEN skipped:='held';
   ELSE
     learned:=format('Learned on %s, closing the goal “%s”: %s',to_char(install_today(),'YYYY-MM-DD'),goal_learn_title(m.content),
       CASE p_answer WHEN 'no' THEN 'it did not move this project toward its vision.' ELSE 'it moved this project only partly toward its vision.' END)
       ||coalesce(' '||said,'');
     words:=charter_with_learned(c.content,learned);
     IF char_length(words)>8000 THEN skipped:='too_long';
     ELSE
       made:=gen_random_uuid();
       UPDATE charter_suggestions SET state='replaced',decided_by=p_principal,decided_at=clock_timestamp()
       WHERE project_id=c.project_id AND state='waiting' RETURNING id INTO replaced;
       INSERT INTO charter_suggestions(id,project_id,subject_id,kind,memory_id,base_revision,before_words,words,hashtags,principal_id,client)
       VALUES(made,c.project_id,c.subject_id,'words',c.id,c.revision,c.content,words,NULL,p_principal,NULL);
     END IF;
   END IF;
 END IF;
 INSERT INTO goal_learnings(goal,project_id,subject_id,answer,line,asks,ask_at,charter,suggestion,unsuggested,principal_id)
 VALUES(m.id,m.project_id,m.subject_id,p_answer,said,v_asks,v_at,CASE WHEN p_answer IN ('no','partly') THEN c.id END,made,skipped,p_principal)
 RETURNING id INTO kept;
 RETURN jsonb_strip_nulls(jsonb_build_object('goal',m.id,'learning',kept,'answer',p_answer,'line',said,'asks',v_asks,'askAt',v_at,
   'project',jsonb_build_object('id',m.project_id,'slug',slug),'charter',c.id,'suggestion',made,'replaced',replaced,'unsuggested',skipped));
END $$;

-- 3. What Projects shows of a goal's Learn question.
CREATE FUNCTION goal_learn_state(p_goal uuid) RETURNS jsonb LANGUAGE sql STABLE AS $$
 SELECT CASE WHEN x.charter IS NULL AND l.id IS NULL THEN NULL ELSE jsonb_build_object(
   'charter',x.charter IS NOT NULL,
   'waits',x.state='done' AND x.charter IS NOT NULL AND (l.id IS NULL OR l.answer='later' AND l.ask_at IS NOT NULL AND l.ask_at<=now()),
   'answer',l.answer,'line',l.line,'at',l.answered_at,'asks',coalesce(l.asks,0),'askAt',l.ask_at,
   'suggestion',CASE WHEN s.id IS NOT NULL THEN jsonb_build_object('id',s.id,'state',s.state) END,
   'unsuggested',l.unsuggested) END
 FROM (SELECT w.state,CASE WHEN m.project_id IS NOT NULL THEN goal_learn_charter(m.project_id) END AS charter
       FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=p_goal AND work_goal(w.work_type,m.tags,m.content)) x
 LEFT JOIN LATERAL (SELECT * FROM goal_learnings g WHERE g.goal=p_goal ORDER BY g.answered_at DESC,g.id DESC LIMIT 1) l ON true
 LEFT JOIN charter_suggestions s ON s.id=l.suggestion
$$;

DO $$ DECLARE fn regprocedure; BEGIN
 FOREACH fn IN ARRAY ARRAY[
  'charter_with_learned(text,text)'::regprocedure,'goal_learn_title(text)'::regprocedure,'goal_learn_charter(uuid)'::regprocedure,
  'goal_learn_refusal(uuid)'::regprocedure,'goal_learn(uuid,uuid,text,text,text)'::regprocedure,'goal_learn_state(uuid)'::regprocedure] LOOP
   EXECUTE format('ALTER FUNCTION %s SET search_path TO pg_catalog,%I,pg_temp',fn,current_schema());
   EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',fn);
 END LOOP;
END $$;

-- What it found, so a rehearsal can be checked by eye: the goals Done in a project with a charter, whose question waits on
-- Projects from now on, and the charter suggestions waiting (none is made or changed by this migration).
DO $$ DECLARE asking bigint; goals bigint; waiting bigint; BEGIN
 SELECT count(*),count(*) FILTER (WHERE w.state='done' AND m.project_id IS NOT NULL AND goal_learn_charter(m.project_id) IS NOT NULL)
 INTO goals,asking FROM memories m JOIN memory_work w ON w.memory_id=m.id
 WHERE work_goal(w.work_type,m.tags,m.content) AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id);
 SELECT count(*) INTO waiting FROM charter_suggestions WHERE state='waiting';
 RAISE NOTICE 'learn: % goal(s), % of them Done in a project with a charter, whose question waits under Needs you from now on; % charter suggestion(s) waiting, left as they are',
   goals,asking,waiting;
END $$;
