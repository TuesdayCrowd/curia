-- Migration 0009, forward-only, applied after db/0008_create_search_index.sql: the two lookups a served page makes by what a post says about another post, indexed
-- (errata G87, fifth part, R11.113 (rev.)): the posts whose parent is a given post, the discussion posts of a board, the posts of an author, and the corrections that name a given digest as their predecessor.
--
-- Every name below is unqualified on purpose, as in 0002 to 0008: a test fixture renders this file under a search_path to put it in an isolated schema beside that schema's own events table.
-- It grants nothing, so __CURIA_APP_ROLE__ is not needed.
--
-- WHY md5 (R11.6 (add.), second paragraph), for the keys that are an author's own words. A parent, a board and a prev are an author's own words: R6.39 admits a 256 KiB string, a btree entry is limited to about 2,700 bytes, and an index over
-- the text itself would refuse a valid post with a 503. Each key here is md5() of the member: IMMUTABLE, total over every text a jsonb can hold, and 32 bytes whatever the input. A reader asks
-- `md5(payload->>'parent') = md5(@v) AND payload->>'parent' = @v`; the second term is the recheck, so a hash collision costs a wrong entry fetched and discarded, never a wrong answer.
--
-- An index nothing reads costs every append. Each is read by a clause of the closed list (ReadClause.ChildrenOf, ReadClause.OnBoard, ReadClause.PostsBy and PostStreamsBy, and ThreadOf through the parent and prev indexes), and a Forum without
-- them starts, answers correctly and reads slowly: it says which is absent at every start (R11.117) and readiness fails it (R12.20).
CREATE INDEX IF NOT EXISTS events_post_parent ON events (md5(payload->>'parent'), seq)
    WHERE event_type = 'post.accepted' AND payload->>'parent' IS NOT NULL;
CREATE INDEX IF NOT EXISTS events_post_board ON events (md5(payload->>'board'), seq)
    WHERE event_type = 'post.accepted';

-- RULE PB (the stage's conditional rule): the posts of one author (a served page reads the author's posts, each with its own stream) were a sequential scan of every post row,
-- measured at 10 to 12 ms for one author at 20,000 events, more than the 10 ms the rule allows. actor_id is TEXT with no cap of its own (a post's author can be 262,144 bytes: SIF5 holds it),
-- so it is keyed by md5 like the other two and the query rechecks equality.
CREATE INDEX IF NOT EXISTS events_post_actor ON events (md5(actor_id), seq) WHERE event_type = 'post.accepted';

-- The thread's second edge (errata G87, fifth part, the thread closure): a correction is placed by the root of its chain, found by the signed `prev` (the digest of the post it supersedes), and its own `parent` is read by nothing.
-- A comment under a correction of a member is therefore a member, and the one recursive statement that reads a thread follows both edges. `prev` is not a member of the payload for a log written before this migration and
-- the ingest now writes it beside `parent` (null for every kind but a revision), so a revision appended earlier is not found through this edge: alpha, no migration (the owner's, as the leaf column was). The key is md5 of
-- the member and the query rechecks equality, as for the parent.
CREATE INDEX IF NOT EXISTS events_post_prev ON events (md5(payload->>'prev'), seq)
    WHERE event_type = 'post.accepted' AND payload->>'prev' IS NOT NULL;
