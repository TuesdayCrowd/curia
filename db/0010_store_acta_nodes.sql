-- Migration 0010, forward-only, applied after db/0009_index_posts_by_parent_and_board.sql: the Acta's complete subtrees, stored (errata G89, R6.70, R11.120).
--
-- A page that serves a proof read the stored leaf of every row of the log and hashed about n interior nodes per request. A perfect subtree of RFC 9162's tree never changes once it is complete (its hash depends only on its
-- leaves), so the append writes each one, in its own transaction and under the log's lock, and a page reads O(log n) of them. Only complete subtrees are stored: (level, idx) exists exactly when (idx + 1) * 2^level <= n,
-- n the length of the log (the rows with seq > 0), so a table of n rows holds sum over L of floor(n / 2^L) nodes. The incomplete right edge is combined from stored peaks, per request, and never stored.
--
-- WHAT A ROW IS. (level, idx) names the perfect subtree of 2^level leaves that covers the log indices idx * 2^level to (idx + 1) * 2^level - 1, where a log index is R6.47's: the RANK of a row among the rows of the
-- log, never its seq (a rolled-back append burns identity values, so seq has gaps and a rank does not). Level 0 is the leaf and carries the row's seq: log index to seq and back, each by one btree lookup. A node of
-- level 1 or more has seq NULL.
--
-- EVERY KEY IS TOTAL AND BOUNDED (R11.6 (add.)): level is a smallint held to 0..62, idx a bigint held to be non-negative, seq a bigint held to be positive, and the hash 32 bytes. No key is an author's string.
-- Nothing is parsed out of canonical text by SQL: the append computes every value and writes it, and a stored derived value is detected and reported, never healed (curia-operator lifecycle-audit, backfill-nodes).
--
-- THE GRANT. The application role holds SELECT and INSERT and nothing else: a node is write-once by the role, and no process of the Forum updates or deletes one. A row the table holds that the log does not account for
-- makes the next append fail (no ON CONFLICT), loudly, which is the point: a swallowed conflict is a node nobody checked.
--
-- A log from before this migration is served from its leaves until `curia-operator backfill-nodes` has filled the table (the operator's ordinary role: INSERT and SELECT, no owner needed), and its appends write no node
-- until then. Every name is unqualified, as in 0002 to 0009, so a fixture can render this file under a search_path. __CURIA_APP_ROLE__ is substituted by the migration step.
CREATE TABLE IF NOT EXISTS acta_nodes (
    level smallint NOT NULL CHECK (level BETWEEN 0 AND 62),
    idx   bigint   NOT NULL CHECK (idx >= 0),
    hash  bytea    NOT NULL CHECK (octet_length(hash) = 32),
    seq   bigint   CHECK ((level = 0) = (seq IS NOT NULL) AND (seq IS NULL OR seq > 0)),
    CONSTRAINT acta_nodes_pkey PRIMARY KEY (level, idx) INCLUDE (hash)
);

-- The rank-to-row map: the position of a row (its seq) to its log index, and back by the primary key. Partial on level 0, where seq is not NULL.
CREATE UNIQUE INDEX IF NOT EXISTS acta_nodes_seq ON acta_nodes (seq) INCLUDE (idx) WHERE level = 0;

REVOKE ALL ON acta_nodes FROM PUBLIC;
REVOKE UPDATE, DELETE, TRUNCATE ON acta_nodes FROM __CURIA_APP_ROLE__;
GRANT SELECT, INSERT ON acta_nodes TO __CURIA_APP_ROLE__;
