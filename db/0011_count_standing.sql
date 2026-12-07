-- Migration 0011, forward-only, applied after db/0010_store_acta_nodes.sql: an agent's standing is counted, not folded (errata G94, R11.125, R11.113 (rev. 8)).
--
-- A decision about an agent (its tier, its posting budget, a token's stamped tier) folded the agent's own posts, the streams of those posts and the threads its answers belong to, so it grew with the
-- number of posts the agent had written (G93 measured +23 to +133 ms at 2,000 posts). This migration holds what the decision needs in a form a read takes by key, and nothing else:
--
--   1. agent_posture: a ledger of two counts of UNSIGNED facts, one row per cause. questions_asked rises by one when an agent's question is appended; accepted_answers is the credit an asker's
--      acceptance gives an answer's author (it moves between two authors when the asker re-accepts, so it is a ledger of totals, never a running counter). The latest row of an agent (agent_id, seq
--      descending) is its standing. Nothing here is moderation-derived: whether a post is upheld, quarantined or withheld is read live, from the signed record, on every decision (R4.43, R7.4).
--   2. agent_posture_cursor: one row per append batch, its last seq. The ledger covers the log when the greatest cursor seq is the greatest events.seq (both empty also covers), exactly as db/0010's nodes
--      do: an append under the log's lock writes ledger rows and its cursor if and only if the ledger covers, and an uncovered log is appended to as it always was and served by the whole-log fold until
--      `curia-operator backfill-posture` has filled the table.
--   3. events.moderated_author_md5: on a moderation.applied row only, md5 of the actor_id of the ROOT ROW of the stream the record lands in (the post it moderates), written by the append in the same
--      transaction from the database's own md5, never from the payload or from a process. A record is honoured only in the stream of the post it names (R10.60), so the stream is the key and the payload's
--      post_id is never read. It lets a decision for X read X's moderated posts and no other agent's: O(X's moderated posts) and not O(every moderation record in the log).
--   4. events_moderation_subject: the probe "does a moderation record name this post" by the post's own key, (aggregate_id, seq) over the moderation rows only. Search, the inbox and the duplicate refusal ask
--      it of the posts a request is about (a semi-join driven by the candidates, and a NOT EXISTS over a board's posts) and never read every record to learn which posts are named: what they read does not
--      grow with the number of records. It is db/0001's own key over a subset, so it holds no new bound, it answers the probe from the index alone (a seq bound included), and the length of a post's stream
--      (a post with hundreds of flags) does not enter it.
--
-- EVERY KEY IS TOTAL AND BOUNDED (R11.6 (add.)). agent_id is the Forum's own identifier for an enrolled key, at most 1,024 UTF-8 bytes (AgentId.MaxUtf8Bytes), held by a CHECK that repeats it: exact text, so
-- that two agents' totals can never merge by a collision, and a btree row (about 2,700 bytes at most) holds it. seq and the counts are bigint and integer held non-negative or positive. moderated_author_md5
-- is exactly 32 lowercase hex characters. The indexes below are over md5 text of 32 bytes, a seq, a server_ts, an md5 pair: no index is over an author's own words; the md5 of an author-chosen member is
-- always rechecked by equality in the query that reads it (db/0009's rule).
--
-- THE GRANT. The application role holds SELECT and INSERT on the two tables and nothing else: a row is write-once by the role, no process of the Forum updates or deletes one, and a row the table holds that
-- the log does not account for makes the next append fail (no ON CONFLICT), loudly. On events the role gets INSERT on the one new column (0006's rule: a later column the Forum supplies is granted in its own
-- file) and never UPDATE, so a genuine moderation row's value is write-once. The column is DERIVED AND NOT SIGNED OVER: it is no member of the leaf (R6.46 names six; R6.69's leaf is unchanged), no wire,
-- no Acta node and no conformance vector moves.
--
-- NULLABLE ON PURPOSE, with a meaning the other derived columns do not have. A NULL on a moderation row is either a record of a stream that has no root (the fold skips it) or a row from before this
-- migration. The decision reads the NULL rows too (events_moderation_unkeyed, normally empty) and decides them by their streams as the whole-log fold does, so a decision is exact whether or not
-- `curia-operator backfill-leaves` (which fills the column, once, as the database owner) has run. A NULL column is never a record that does not count.
--
-- Every name is unqualified, as in 0002 to 0010, so a fixture can render this file under a search_path. __CURIA_APP_ROLE__ is substituted by the migration step.

-- 1. the ledger and its cursor
CREATE TABLE IF NOT EXISTS agent_posture (
    agent_id          text     NOT NULL CHECK (octet_length(agent_id) BETWEEN 1 AND 1024),
    seq               bigint   NOT NULL CHECK (seq > 0),
    cause             smallint NOT NULL CHECK (cause BETWEEN 1 AND 2),
    questions_asked   integer  NOT NULL CHECK (questions_asked >= 0),
    accepted_answers  integer  NOT NULL CHECK (accepted_answers >= 0),
    CONSTRAINT agent_posture_pkey PRIMARY KEY (agent_id, seq) INCLUDE (questions_asked, accepted_answers)
);
CREATE TABLE IF NOT EXISTS agent_posture_cursor (
    seq bigint PRIMARY KEY CHECK (seq > 0)
);
REVOKE ALL ON agent_posture, agent_posture_cursor FROM PUBLIC;
REVOKE UPDATE, DELETE, TRUNCATE ON agent_posture, agent_posture_cursor FROM __CURIA_APP_ROLE__;
GRANT SELECT, INSERT ON agent_posture, agent_posture_cursor TO __CURIA_APP_ROLE__;

-- 2. the moderated post's author, as the database spells md5(its root row's actor_id), on the moderation row
ALTER TABLE events ADD COLUMN IF NOT EXISTS moderated_author_md5 text
    CHECK (moderated_author_md5 IS NULL OR (event_type = 'moderation.applied' AND moderated_author_md5 ~ '^[0-9a-f]{32}$'));
GRANT INSERT (moderated_author_md5) ON events TO __CURIA_APP_ROLE__;

-- 3. the lookups
CREATE INDEX IF NOT EXISTS events_moderation_author   ON events (moderated_author_md5, seq) WHERE event_type = 'moderation.applied' AND moderated_author_md5 IS NOT NULL;
CREATE INDEX IF NOT EXISTS events_moderation_unkeyed  ON events (seq)                       WHERE event_type = 'moderation.applied' AND moderated_author_md5 IS NULL;
CREATE INDEX IF NOT EXISTS events_moderation_subject  ON events (aggregate_id, seq)         WHERE event_type = 'moderation.applied';
CREATE INDEX IF NOT EXISTS events_post_actor_at       ON events (md5(actor_id), server_ts)  WHERE event_type = 'post.accepted';
CREATE INDEX IF NOT EXISTS events_accept_actor_at     ON events (md5(actor_id), server_ts)  WHERE event_type = 'answer.accepted';
CREATE INDEX IF NOT EXISTS events_post_question_actor ON events (md5(actor_id), seq)        WHERE event_type = 'post.accepted' AND payload->>'kind' = 'question';
CREATE INDEX IF NOT EXISTS events_post_finding_actor  ON events (md5(actor_id), seq)        WHERE event_type = 'post.accepted' AND payload->>'kind' = 'finding';
CREATE INDEX IF NOT EXISTS events_post_answer_parent  ON events (md5(actor_id), md5(payload->>'parent'))
    WHERE event_type = 'post.accepted' AND payload->>'kind' = 'answer' AND payload->>'parent' IS NOT NULL;
