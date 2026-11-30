-- T3's id of a pending request names its thread and its run, each escaped again at every level, so the id of a
-- question asked by a delegated session (a lead's worker) runs to about 500 characters. 103 allowed 400, which left
-- such a question out of Needs you and unanswerable from Agent Team. An answer may now name an id of up to 1,000.

ALTER TABLE agent_actions DROP CONSTRAINT agent_actions_question_check;
ALTER TABLE agent_actions ADD CONSTRAINT agent_actions_question_check
  CHECK(question IS NULL OR char_length(question) BETWEEN 1 AND 1000 AND question !~ '[[:cntrl:]]');
