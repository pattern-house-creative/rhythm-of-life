-- Questions under Needs you (docs/dev/agent-team.md#questions-in-a-thread). An agent asks in its own T3 thread and T3
-- holds the question; Rhythm keeps no question or answer of its own. What it keeps is the action it sends: agent_actions
-- takes the verb answer, recorded before it is sent like every other action, with the T3 request it answers (question,
-- T3's id) and never the answer's words (the fingerprint only). One answer per question: while one is requested,
-- queued, unknown or confirmed, another for the same question is refused here, whoever asks.

ALTER TABLE agent_actions DROP CONSTRAINT agent_actions_verb_check;
ALTER TABLE agent_actions ADD CONSTRAINT agent_actions_verb_check CHECK(verb IN ('steer','interrupt','launch','model','answer'));

ALTER TABLE agent_actions ADD COLUMN question text
  CONSTRAINT agent_actions_question_check CHECK(question IS NULL OR char_length(question) BETWEEN 1 AND 400 AND question !~ '[[:cntrl:]]');
ALTER TABLE agent_actions ADD CONSTRAINT agent_actions_answer_names_question CHECK((verb='answer')=(question IS NOT NULL));

CREATE UNIQUE INDEX agent_actions_answer_once ON agent_actions(connection_id,target,question)
  WHERE verb='answer' AND state IN ('requested','queued','unknown','confirmed');
