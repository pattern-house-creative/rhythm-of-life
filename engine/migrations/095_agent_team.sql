-- Agent Team (docs/dev/agent-team.md): one drill-down page where a person answers a ticket's decisions, pauses and
-- resumes native pickup, steers a session or switches its model, and continues a hand-off.
--
-- handoff_pickups: a hand-off's pickup state, one row per note of agent-handoffs that someone took: picked up (by which
-- session, or by the person who copied it for another app, and until when), or done. A note with no row, or whose
-- pickup has run out, is open. Each write names the note's revision it read, and a pickup is refused while another one
-- is live, so a hand-off is never continued twice.
-- agent_actions: a session's model switch (model), recorded before it is sent like the other actions.
-- pickup_receipts: a person's answer to a ticket's decision (answered), which wakes the item's lead once.

CREATE TABLE handoff_pickups(
 memory_id uuid PRIMARY KEY REFERENCES memories ON DELETE CASCADE,
 state text NOT NULL CHECK(state IN ('picked_up','done')),
 how text NOT NULL CHECK(how IN ('t3','copy','done')),
 -- The note's revision the write read.
 revision integer NOT NULL CHECK(revision>=1),
 by_label text NOT NULL CHECK(char_length(by_label) BETWEEN 1 AND 120 AND by_label !~ '[[:cntrl:]]'),
 principal_id uuid REFERENCES principals ON DELETE SET NULL,
 -- A T3 session continuing it: the launch's request id (agent_actions) and, once T3 answered, its thread.
 connection_id uuid REFERENCES connector_connections ON DELETE SET NULL,
 request_id uuid,
 thread_id text CHECK(thread_id IS NULL OR char_length(thread_id) BETWEEN 1 AND 400 AND thread_id !~ '[[:cntrl:]]'),
 until timestamptz,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CHECK((state='picked_up')=(until IS NOT NULL))
);
REVOKE ALL ON handoff_pickups FROM PUBLIC;

ALTER TABLE agent_actions DROP CONSTRAINT agent_actions_verb_check;
ALTER TABLE agent_actions ADD CONSTRAINT agent_actions_verb_check CHECK(verb IN ('steer','interrupt','launch','model'));

ALTER TABLE pickup_receipts DROP CONSTRAINT pickup_receipts_kind_check;
ALTER TABLE pickup_receipts ADD CONSTRAINT pickup_receipts_kind_check CHECK(kind IN ('verified','rework','decision','help','interrupted','review',
  'withdrawn','followup','mode_capped','resume','limited','answered'));
ALTER TABLE pickup_receipts DROP CONSTRAINT pickup_receipts_source_check;
ALTER TABLE pickup_receipts ADD CONSTRAINT pickup_receipts_source_check CHECK(source IN ('worker','observed','import','person'));

-- A dashboard that reads Agent Team names no star, like one that reads sessions (092).
ALTER TABLE dashboard_versions DROP CONSTRAINT dashboard_versions_stars_check;
ALTER TABLE dashboard_versions ADD CONSTRAINT dashboard_versions_stars_check CHECK(jsonb_typeof(stars)='array'
 AND jsonb_array_length(stars)<=12 AND (jsonb_array_length(stars)>=1
 OR feeds @> '[{"kind":"memories"}]'::jsonb OR feeds @> '[{"kind":"projects"}]'::jsonb OR feeds @> '[{"kind":"sessions"}]'::jsonb
 OR feeds @> '[{"kind":"team"}]'::jsonb));
