using System.Collections.Immutable;
using Curia.Application.Retrieval;
using Curia.Domain;

namespace Curia.Application.Reads;

/// <summary>
/// One clause of a read set (errata G87, R11.113): a closed list, so a route cannot name a type or a payload member the list does not, and a fourth shape breaks every adapter (CS-11).
/// There is no clause that reads "every row of this type" for a route: <see cref="Keys"/> names the three published-key types and nothing else, and a payload clause names one member of
/// the enum below, each of which names the index that serves it. A clause with no index cannot be built, because an unindexed lookup would not fail: it would be a sequential scan that
/// reads as fast on a small log, and the silence would be the defect.
/// </summary>
public abstract class ReadClause
{
    private ReadClause()
    {
    }

    /// <summary>Every row of each named aggregate (<c>(aggregate_id, seq)</c>).</summary>
    public static ReadClause Aggregates(IEnumerable<string> ids) => new AggregatesClause([.. ids.Distinct(StringComparer.Ordinal)]);

    /// <summary>The three published-key types, in full: <c>log.key</c>, <c>log.declaration-key</c>, <c>log.operator-key</c> (<c>(event_type, seq)</c>). Operator-bounded.</summary>
    public static ReadClause Keys() => new KeysClause();

    /// <summary>Every post (<c>post.accepted</c>) whose <c>actor_id</c> is <paramref name="actor"/>, its author (<c>(event_type, seq)</c> with the actor as a filter: no index on <c>actor_id</c> is built, its measured cost being small).</summary>
    public static ReadClause PostsBy(string actor) => new PostsByClause([actor]);

    /// <summary>
    /// The corrections of each of <paramref name="ids"/>, one hop (errata G93, R9.28, R9.32, R11.113 (rev. 7)): every post of kind <c>revision</c> whose actor is the actor of the named post and whose <c>prev</c> is the named post's
    /// digest, <b>and every row of each such post's own stream</b> (its moderation records, so that whether each is served is decided from rows read), and the named posts' own rows (their streams are the seeds' own, read by <see cref="Aggregates"/>). The same-actor and kind predicates are in the
    /// statement and not applied afterwards: an identity that names a popular post's digest as <c>prev</c> adds nothing to any reader of that post. Served by <c>events_post_prev</c> (md5 with an equality recheck) and the primary
    /// key, so what it reads is the successors the response states and no other post of any author. It records <see cref="ReadScope.CoversCorrectionsOf(string)"/> for each id, which the correction index asks before it says "none".
    /// </summary>
    public static ReadClause CorrectionsOf(IEnumerable<string> ids) => new CorrectionsOfClause([.. ids.Distinct(StringComparer.Ordinal)]);

    /// <summary>
    /// The correction chain of each of <paramref name="ids"/> back to its root (errata G93, R8.75, R9.70, R11.113 (rev. 7)): the post itself and, while the post just reached is a <c>revision</c>, the post whose <c>digest</c> is its
    /// <c>prev</c> and whose actor is its actor (the hop <see cref="Curia.Application.Projections.CorrectionIndex.ChainRootOf"/> takes), every one with its stream. ONE recursive statement over <c>events_post_digest</c>, a set
    /// recursion so that a <c>prev</c> cycle in a log this code did not write ends; the chain's length is a property of the data and the statement count is not. It records <see cref="ReadScope.CoversChainOf(string)"/> for each id.
    /// </summary>
    public static ReadClause ChainOf(IEnumerable<string> ids) => new ChainOfClause([.. ids.Distinct(StringComparer.Ordinal)]);

    /// <summary>Every acceptance (<c>answer.accepted</c>) whose <c>actor_id</c> is <paramref name="actor"/>, the asker who accepted (<c>(event_type, seq)</c>, the actor as a filter).</summary>
    public static ReadClause AcceptancesBy(string actor) => new AcceptancesByClause(actor);

    /// <summary>Every post whose digest is one of <paramref name="digests"/> (<c>events_post_digest</c>).</summary>
    public static ReadClause PostsWithDigest(IEnumerable<string> digests) => new PayloadClause(PayloadMember.Digest, [.. digests.Distinct(StringComparer.Ordinal)]);

    /// <summary>Every vote and verification whose signed envelope targets one of <paramref name="digests"/> (<c>events_post_signal_target</c>).</summary>
    public static ReadClause SignalsOn(IEnumerable<string> digests) => new PayloadClause(PayloadMember.SignalTarget, [.. digests.Distinct(StringComparer.Ordinal)]);

    /// <summary>The rows whose event id is one of <paramref name="eventIds"/> (the unique index on <c>event_id</c>): the flag entries a private-store row names.</summary>
    public static ReadClause Entries(IEnumerable<string> eventIds) => new EntriesClause([.. eventIds.Distinct(StringComparer.Ordinal)]);

    /// <summary>Every <c>flag.raised</c> row, the form a flag had before R10.62 (<c>(event_type, seq)</c>): none in a log written since.</summary>
    public static ReadClause LegacyFlags() => new LegacyFlagsClause();

    /// <summary>
    /// Every lifecycle entry (<c>agent.enrolled</c>, <c>agent.key-bound</c>, <c>agent.key-retired</c>) of any identity that names <paramref name="kid"/> (R4.37, errata G16: a kid is bound once).
    /// <b>Served by <c>(event_type, seq)</c> with the kid as a filter: no index on the payload's <c>kid</c> exists in <c>db/0007</c>, so this clause reads the rows of three types, which grow with
    /// identities.</b> It is the one clause that does not name a payload index, it is made for a rotation alone (rate-limited, R7.23), and its cost is stated as a lead, not hidden.
    /// </summary>
    public static ReadClause LifecycleNaming(string kid) => new LifecycleNamingClause(kid);

    /// <summary>Every post whose <c>parent</c> is one of <paramref name="parentIds"/> (<c>events_post_parent</c>, keyed by md5 of the member with an equality recheck: errata G87, fifth part).</summary>
    public static ReadClause ChildrenOf(IEnumerable<string> parentIds) => new PayloadClause(PayloadMember.Parent, [.. parentIds.Distinct(StringComparer.Ordinal)]);

    /// <summary>Every <c>post.accepted</c> row whose <c>board</c> is <paramref name="board"/> exactly (<c>events_post_board</c>, md5 with an equality recheck).</summary>
    public static ReadClause OnBoard(string board) => new PayloadClause(PayloadMember.Board, [board]);

    /// <summary>
    /// The thread closure of each of <paramref name="rootIds"/>, as one statement over both relations <see cref="Curia.Application.Projections.PostProjector.Thread"/> places by (errata G87, fifth part, R9.48): the fixpoint of the roots' own post rows;
    /// every post whose <c>parent</c> is a member's post id; and every post of kind <c>revision</c> by the <b>same author</b> as the member (<see cref="Curia.Application.Projections.CorrectionIndex.IsRevisionBy"/>, the one definition) whose
    /// <c>prev</c> is a member's digest. A revision's own <c>parent</c> is its author's word and nothing reads it, so a comment under a correction of a member is reached by the <c>prev</c> edge and then the <c>parent</c>
    /// edge, at any alternation depth, in the one statement: a recursive <c>UNION</c> over <c>events_post_parent</c> and <c>events_post_prev</c> (a set, so a cycle in either relation ends).
    /// <b>The result is a superset:</b> a correction found through <c>prev</c> is not claimed a member (the chain's root decides, as the fold decides), so the children of a correction that is no member's are read and not served.
    /// The same-author predicate is what keeps the extra rows to the corrections of members and what hangs from them.
    /// </summary>
    public static ReadClause ThreadOf(IEnumerable<string> rootIds) => new ThreadOfClause([.. rootIds.Distinct(StringComparer.Ordinal)]);

    /// <summary>Every <c>post.accepted</c> row whose payload <c>prev</c> is one of <paramref name="digests"/>: the corrections that name a post as their predecessor (<c>events_post_prev</c>, md5 with an equality recheck, db/0009; errata G87, sixth part).</summary>
    public static ReadClause PostsWithPrev(IEnumerable<string> digests) => new PayloadClause(PayloadMember.Prev, [.. digests.Distinct(StringComparer.Ordinal)]);

    /// <summary>
    /// The counted standing of <paramref name="actor"/> (errata G94, R11.125): the latest row of <c>agent_posture</c> (<c>(agent_id, seq)</c> descending, index-only), or the fact that the ledger does not cover the log
    /// (<see cref="PostureResult.Covered"/>), in which case the read is made by the whole-log fold's own clauses. No event row is returned: the counts are of unsigned facts only, and nothing a moderation record decides is stored.
    /// </summary>
    public static ReadClause PostureLedger(string actor) => new PayloadClause(PayloadMember.Ledger, [actor]);

    /// <summary>
    /// The stored instants of the posts <paramref name="actor"/> authored later than <paramref name="since"/> (R7.15; <c>events_post_actor_at</c>, md5 of the actor with an equality recheck): the instants only, no payload is read.
    /// <paramref name="since"/> is the read's own <c>now - Window</c>; the count the budget makes over the result stays strict (<see cref="Curia.Application.Budget.BudgetReadout.CountIn"/>).
    /// </summary>
    public static ReadClause PostsSince(string actor, DateTimeOffset since) => new PayloadClause(PayloadMember.PostWindow, [actor, since.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

    /// <summary>The stored instants of the acceptances <paramref name="actor"/> recorded later than <paramref name="since"/> (R7.26; <c>events_accept_actor_at</c>): the instants only.</summary>
    public static ReadClause AcceptsSince(string actor, DateTimeOffset since) => new PayloadClause(PayloadMember.AcceptWindow, [actor, since.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

    /// <summary>
    /// The moderation records of the posts <paramref name="actor"/> authored, and the records no key was written for: <c>moderation.applied</c> rows whose <c>moderated_author_md5</c> is the database's md5 of the actor, or is NULL
    /// (<c>events_moderation_author</c> and <c>events_moderation_unkeyed</c>; errata G94, Q-E). The key is derived at append from the root row of the stream the record lands in, never from the record's own words, so the clause reads
    /// O(the actor's moderated posts) and no other keyed author's record. A NULL is read and decided by its stream (a record from before db/0011 or of a stream with no root), so the read is exact whether or not the column was backfilled.
    /// The caller decides only the streams whose root row is the actor's.
    /// </summary>
    public static ReadClause ModeratedPostsBy(string actor) => new PayloadClause(PayloadMember.ModeratedAuthor, [actor]);

    /// <summary>The first <paramref name="limit"/> questions <paramref name="actor"/> asked, in <c>seq</c> order (<c>events_post_question_actor</c>): what the first three clean questions are walked from.</summary>
    public static ReadClause QuestionsBy(string actor, int limit) => new PayloadClause(PayloadMember.QuestionAuthor, [actor, limit.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

    /// <summary>The findings <paramref name="actor"/> authored (<c>events_post_finding_actor</c>): the arm R7.19's verified-findings count reads from.</summary>
    public static ReadClause FindingsBy(string actor) => new PayloadClause(PayloadMember.FindingAuthor, [actor]);

    /// <summary>
    /// Every <c>moderation.applied</c> row (<c>(event_type, seq)</c>): the moderation records of the log, whose aggregate ids are the posts a moderation record names, honoured or not (the verifier decides which; the clause
    /// does not). <b>Its cost is the number of moderation records, human-bounded until item 294 gives an automated arm a key (errata G87, sixth part, non-property (d)).</b>
    /// </summary>
    public static ReadClause ModerationSubjects() => new ModerationSubjectsClause();

    /// <summary>
    /// The first <paramref name="limit"/> <c>post.accepted</c> rows of <paramref name="board"/> (exactly as written) whose kind is a discussion kind and which no <c>moderation.applied</c> row names, in <c>seq</c> order
    /// (<c>events_post_board</c>, md5 with an equality recheck, early exit, and one probe of <c>events_moderation_subject</c> per candidate): a post no moderation record names, which moderation therefore serves. It takes no list of
    /// the posts a record names (errata G94, amendment 3, SB4): the statement asks the log, so what it reads does not grow with the number of records. Its answer is the slice's <see cref="LogSlice.OutsideOf"/>.
    /// </summary>
    public static ReadClause BoardDiscussionOutside(string board, int limit) => new BoardDiscussionOutsideClause(board, limit);

    /// <summary>
    /// The complete streams of every discussion post of <paramref name="board"/>, <b>only when the board holds no discussion post that no moderation record names</b> (amendment 3, SB5): when one exists the statement reads that one
    /// probe and returns nothing, and when none does every discussion post of the board is a post a record names and its stream is what decides whether it is served.
    /// </summary>
    public static ReadClause BoardDiscussionStreams(string board) => new PayloadClause(PayloadMember.BoardStreams, [board]);

    /// <summary>Every <c>log.head</c> row (<c>(event_type, seq)</c>): one per timer tick of the operator's signer, operator-bounded.</summary>
    public static ReadClause Heads() => new HeadsClause();

    /// <summary>
    /// The keyword channel's candidates (errata G88, R9.74, R9.81), read from the index's tables in the plan's own transaction: the docs matching <paramref name="request"/>'s filters whose terms score above zero, the best
    /// <see cref="DocsPartition.UnnamedFetch"/> no moderation record names (in <c>(score desc, seq asc)</c> order, the first <see cref="DocsPartition.Depth"/> distinct digests of them returned) and <b>every</b> doc a record names
    /// or a twin of one (the caller decides those from the plan's own moderation rows: a statement over the index never decides moderation, R11.119). The event rows of every doc returned are in the slice.
    /// </summary>
    public static ReadClause ScoredDocs(DocsRequest request) => new DocsClause(request);

    /// <summary>
    /// Docs matching a selector, unscored (errata G88, R11.119): the first <c>PlainLimit</c> unnamed docs in <c>seq</c> order and every named one. The primitive that says whether a served post bears a board or an
    /// author, and which posts a vector neighbour's digest names, in the same snapshot as the event rows.
    /// </summary>
    public static ReadClause IndexedDocs(DocsRequest request) => new DocsClause(request);

    /// <summary>
    /// The list of boards (errata G87, seventh part, R9.83, R11.122): the unnamed discussion docs of each board counted (posts, distinct authors, the latest instant) and every named one whole, in the plan's own transaction and under the
    /// plan's bound. <paramref name="board"/> restricts it to one board, exactly as written. The partition is the docs clauses' (a statement never decides moderation, R11.119).
    /// </summary>
    public static ReadClause BoardTally(SearchIndexRules rules, string? board, string? nameAfter = null, int limit = 100) =>
        new DocsClause(new DocsRequest(new DocFilter(board, [], [], null), null, Ranked: false, Digests: null, Bound: null, PlainLimit: null, rules, new BoardTallyRequest(CountedReads.NamedDocCountCeiling, nameAfter, limit)));

    /// <summary>
    /// The inbox's questions (errata G87, seventh part, R9.84, R11.122): the docs of kind <c>question</c> under <paramref name="board"/> and <paramref name="tagKeys"/> that no acceptance resolves, counted as the reader's own, the ones it answered and
    /// the open ones, with the first <paramref name="limit"/> open ones after <paramref name="after"/> (unnamed) and every named one. See <see cref="InboxTallyRequest"/>.
    /// </summary>
    public static ReadClause InboxDocs(SearchIndexRules rules, string? board, ImmutableArray<string> tagKeys, string reader, long after, int limit) =>
        new DocsClause(new DocsRequest(new DocFilter(board, [], tagKeys, null), null, Ranked: false, Digests: null, Bound: null, PlainLimit: null, rules, new InboxTallyRequest(reader, after, limit, CountedReads.NamedDocCountCeiling)));

    /// <summary>
    /// A board's page (errata G92, R9.85, R11.113 (rev. 6)): the discussion docs of <paramref name="board"/>, exactly as written, with <c>seq</c> at most <paramref name="bound"/>: the first <paramref name="limit"/> + 1 unnamed docs after
    /// <paramref name="after"/> in <c>seq</c> order, and every named one. See <see cref="BoardPageRequest"/>.
    /// </summary>
    public static ReadClause BoardPageDocs(SearchIndexRules rules, string board, long? bound, long after, int limit) =>
        new DocsClause(new DocsRequest(new DocFilter(board, [], [], null), null, Ranked: false, Digests: null, Bound: bound, PlainLimit: null, rules, new BoardPageRequest(after, limit)));

    /// <summary>The request of a docs clause (<see cref="ScoredDocs"/>, <see cref="IndexedDocs"/>), or null for any other clause.</summary>
    public DocsRequest? AsDocs() => Match<DocsRequest?>(_ => null, () => null, _ => null, _ => null, (_, _) => null, _ => null, () => null, _ => null, _ => null, () => null, _ => null, _ => null, () => null, (_, _) => null, request => request);

    /// <summary>The board and limit of a <see cref="BoardDiscussionOutside"/> clause, or null for any other clause.</summary>
    public (string Board, int Limit)? AsBoardOutside() => Match<(string, int)?>(_ => null, () => null, _ => null, _ => null, (_, _) => null, _ => null, () => null, _ => null, _ => null, () => null, _ => null, _ => null, () => null, (board, limit) => (board, limit), _ => null);

    /// <summary>The member and values of a payload clause, or null for any other clause.</summary>
    public (PayloadMember Member, IReadOnlyList<string> Values)? AsPayload() => Match<(PayloadMember, IReadOnlyList<string>)?>(_ => null, () => null, _ => null, _ => null, (member, values) => (member, values), _ => null, () => null, _ => null, _ => null, () => null, _ => null, _ => null, () => null, (_, _) => null, _ => null);

    /// <summary>True for the members whose answer is not (only) event rows: the ledger and the two windows (<see cref="PostureResult"/>).</summary>
    public static bool IsPostureSide(PayloadMember member) => member is PayloadMember.Ledger or PayloadMember.PostWindow or PayloadMember.AcceptWindow;

    /// <summary>The bound a window clause's second value names.</summary>
    public static DateTimeOffset SinceOf(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new DateTimeOffset(long.Parse(values[1], System.Globalization.CultureInfo.InvariantCulture), TimeSpan.Zero);
    }

    /// <summary>The one way to read a clause: every case, so a new one breaks every caller.</summary>
    public abstract T Match<T>(
        Func<IReadOnlyList<string>, T> aggregates,
        Func<T> keys,
        Func<IReadOnlyList<string>, T> postsBy,
        Func<string, T> acceptancesBy,
        Func<PayloadMember, IReadOnlyList<string>, T> payload,
        Func<IReadOnlyList<string>, T> entries,
        Func<T> legacyFlags,
        Func<string, T> lifecycleNaming,
        Func<IReadOnlyList<string>, T> threadOf,
        Func<T> heads,
        Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf,
        Func<T> moderationSubjects,
        Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs);

    /// <summary>The payload members a clause can name; each names its index in <c>db/0007</c>.</summary>
    public enum PayloadMember
    {
        /// <summary><c>payload-&gt;&gt;'digest'</c> of a <c>post.accepted</c> row: <c>events_post_digest</c>.</summary>
        Digest,

        /// <summary>The <c>target</c> member of the signed envelope of a vote or verification, as the append wrote it in <c>events.signal_target</c> (R11.6 (add.)): <c>events_post_signal_target</c>.</summary>
        SignalTarget,

        /// <summary><c>md5(payload-&gt;&gt;'parent')</c> of a <c>post.accepted</c> row, rechecked by equality: <c>events_post_parent</c> (db/0009).</summary>
        Parent,

        /// <summary><c>md5(payload-&gt;&gt;'board')</c> of a <c>post.accepted</c> row, rechecked by equality: <c>events_post_board</c> (db/0009).</summary>
        Board,

        /// <summary><c>md5(payload-&gt;&gt;'prev')</c> of a <c>post.accepted</c> row, rechecked by equality: <c>events_post_prev</c> (db/0009).</summary>
        Prev,

        /// <summary>The latest <c>agent_posture</c> row of an actor (db/0011): <see cref="PostureLedger"/>.</summary>
        Ledger,

        /// <summary>The instants of an actor's posts after a bound: <c>events_post_actor_at</c> (db/0011).</summary>
        PostWindow,

        /// <summary>The instants of an actor's acceptances after a bound: <c>events_accept_actor_at</c> (db/0011).</summary>
        AcceptWindow,

        /// <summary>The moderation records keyed to an actor's posts and the unkeyed ones: <c>events_moderation_author</c>, <c>events_moderation_unkeyed</c> (db/0011).</summary>
        ModeratedAuthor,

        /// <summary>The first questions of an actor: <c>events_post_question_actor</c> (db/0011).</summary>
        QuestionAuthor,

        /// <summary>The findings of an actor: <c>events_post_finding_actor</c> (db/0011).</summary>
        FindingAuthor,

        /// <summary>The streams of a board's discussion posts, when every one is moderated: <c>events_post_board</c> and <c>events_moderation_subject</c> (amendment 3, SB5).</summary>
        BoardStreams,
    }

    /// <summary>The index each payload member is served by, by name.</summary>
    public static string IndexOf(PayloadMember member) => member switch
    {
        PayloadMember.Digest => "events_post_digest",
        PayloadMember.SignalTarget => "events_post_signal_target",
        PayloadMember.Parent => "events_post_parent",
        PayloadMember.Board => "events_post_board",
        PayloadMember.Prev => PrevIndex,
        PayloadMember.Ledger => LedgerIndex,
        PayloadMember.PostWindow => "events_post_actor_at",
        PayloadMember.AcceptWindow => "events_accept_actor_at",
        PayloadMember.ModeratedAuthor => "events_moderation_author",
        PayloadMember.QuestionAuthor => "events_post_question_actor",
        PayloadMember.FindingAuthor => "events_post_finding_actor",
        PayloadMember.BoardStreams => "events_post_board",
        _ => throw new ArgumentOutOfRangeException(nameof(member), member, "Not a payload member"),
    };

    /// <summary>The index that serves the leaf pass, the fall-back of <see cref="ReadPlan.WithActa"/>: db/0007's covering index.</summary>
    public const string LeafIndex = "events_seq_leaf_hash";

    /// <summary>The primary key of <c>acta_nodes</c> (db/0010): <c>(level, idx)</c> including the hash, which serves the node statement index-only (errata G89, R11.120).</summary>
    public const string NodeIndex = "acta_nodes_pkey";

    /// <summary>The partial unique index of <c>acta_nodes</c> on the leaves' <c>seq</c> (db/0010), which serves the position lookup: a row's <c>seq</c> to its log index (errata G89, R11.120).</summary>
    public const string NodeSeqIndex = "acta_nodes_seq";

    /// <summary>The index that serves the posts of an actor (<see cref="PostsBy(string)"/>): db/0009's, over <c>md5(actor_id)</c> (an author can be 262,144 bytes, so the key is hashed and the query rechecks equality).</summary>
    public const string ActorIndex = "events_post_actor";

    /// <summary>The index that serves the <c>prev</c> edge of <see cref="ThreadOf"/> (db/0009): over <c>md5(payload-&gt;&gt;'prev')</c> of a <c>post.accepted</c> row, which the append writes beside <c>parent</c> from the signed envelope; the query rechecks equality.</summary>
    public const string PrevIndex = "events_post_prev";

    /// <summary>The primary key of <c>agent_posture</c> (db/0011), which serves the latest row of an agent index-only (errata G94, R11.125).</summary>
    public const string LedgerIndex = "agent_posture_pkey";

    /// <summary>The partial index of the moderation records no author key was written for (db/0011): normally empty, read by every decision about an agent so that a decision is exact before the backfill.</summary>
    public const string ModerationUnkeyedIndex = "events_moderation_unkeyed";

    /// <summary>The partial index of the moderation records by the post they name (db/0011): the probe "is this post named by a record" of search, the inbox and the duplicate refusal (errata G94, amendment 3).</summary>
    public const string ModerationSubjectIndex = "events_moderation_subject";

    /// <summary>The index of the inbox's anti-join (db/0011): an agent's answers by their parent (errata G94).</summary>
    public const string AnswerParentIndex = "events_post_answer_parent";

    /// <summary>Every index a read clause names, by name: what the Forum says at start it does not find (R11.117) and readiness fails (R12.20).</summary>
    public static IReadOnlyList<string> ReadIndexes { get; } =
    [
        IndexOf(PayloadMember.Digest), IndexOf(PayloadMember.SignalTarget), IndexOf(PayloadMember.Parent), IndexOf(PayloadMember.Board), ActorIndex, PrevIndex, LeafIndex, NodeIndex, NodeSeqIndex,
        IndexOf(PayloadMember.Ledger), IndexOf(PayloadMember.PostWindow), IndexOf(PayloadMember.AcceptWindow), IndexOf(PayloadMember.ModeratedAuthor), ModerationUnkeyedIndex,
        IndexOf(PayloadMember.QuestionAuthor), IndexOf(PayloadMember.FindingAuthor), AnswerParentIndex, ModerationSubjectIndex,
    ];

    private sealed class AggregatesClause(ImmutableArray<string> ids) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => aggregates(ids);
    }

    private sealed class KeysClause : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => keys();
    }

    private sealed class PostsByClause(ImmutableArray<string> actors) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => postsBy(actors);
    }

    private sealed class AcceptancesByClause(string actor) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => acceptancesBy(actor);
    }

    private sealed class PayloadClause(PayloadMember member, ImmutableArray<string> values) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => payload(member, values);
    }

    private sealed class EntriesClause(ImmutableArray<string> ids) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => entries(ids);
    }

    private sealed class LegacyFlagsClause : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => legacyFlags();
    }

    private sealed class LifecycleNamingClause(string kid) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => lifecycleNaming(kid);
    }

    private sealed class ThreadOfClause(ImmutableArray<string> roots) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => threadOf(roots);
    }

    private sealed class CorrectionsOfClause(ImmutableArray<string> ids) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => correctionsOf(ids);
    }

    private sealed class ChainOfClause(ImmutableArray<string> ids) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => chainOf(ids);
    }

    private sealed class DocsClause(DocsRequest request) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => docs(request);
    }

    private sealed class HeadsClause : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => heads();
    }

    private sealed class ModerationSubjectsClause : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => moderationSubjects();
    }

    private sealed class BoardDiscussionOutsideClause(string board, int limit) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> correctionsOf, Func<IReadOnlyList<string>, T> chainOf, Func<T> moderationSubjects, Func<string, int, T> boardDiscussionOutside, Func<DocsRequest, T> docs) => boardDiscussionOutside(board, limit);
    }
}

/// <summary>
/// A read plan (errata G87, R11.113): at most <see cref="MaxStages"/> stages taken in one snapshot. A stage's clauses are a pure function of the events the earlier stages returned (their log indices are computed once, for the whole read, and a stage does not need them), so a row appended
/// between stage 1 and stage 3 is in none of them. The stage count is a constant of the plan, never of the data.
/// </summary>
public sealed class ReadPlan
{
    /// <summary>The most stages a plan takes: the agent's own rows, what they name, and what that names.</summary>
    public const int MaxStages = 3;

    /// <summary>
    /// The stages of the one plan that has more than <see cref="MaxStages"/> (errata G88, R11.113 (rev. 3)): the search plan has five, because the page it renders is chosen by a ranking that is itself decided from rows two stages in.
    /// A constant of the plan kind and never of the data; every other plan is held to <see cref="MaxStages"/>.
    /// </summary>
    public const int SearchPlanStages = 5;

    private readonly ImmutableArray<Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>> _stages;
    private readonly ImmutableArray<Func<StageView, IReadOnlyList<ReadClause>>> _viewStages;

    private ReadPlan(ImmutableArray<Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>> stages, Func<LogSlice, IReadOnlyList<string>>? rendered = null, ImmutableArray<Func<StageView, IReadOnlyList<ReadClause>>> viewStages = default, long? bound = null, Func<IReadOnlyList<PositionedEvent>, long, ActaAsk>? route = null)
    {
        ActaRoute = route;
        _stages = stages;
        _viewStages = viewStages;
        ActaRendered = rendered;
        Bound = bound;
    }

    /// <summary>
    /// The greatest <c>seq</c> this plan reads (errata G87, seventh part, R11.122), or null for the log as it stands: every clause answers over the rows with <c>seq</c> at most the bound, and the slice's high-water mark is
    /// the lesser of the snapshot's and the bound. The list of boards pages over the log as of its cursor's bound, moderation and key lifecycle included, so a withhold appended after the first page does not reach the second.
    /// </summary>
    public long? Bound { get; }

    /// <summary>
    /// This plan, reading the log as of <paramref name="bound"/> (<see cref="Bound"/>). A plan that asks for the Acta or has view stages is refused: its rows' indices and proofs are of the whole log.
    /// </summary>
    public ReadPlan AsOf(long bound)
    {
        if (WantsActa || WantsActaRoute || !ViewStages.IsEmpty) throw new InvalidOperationException("A plan that asks for the Acta or has view stages reads the log as it stands: AsOf is for the plans of the class C list.");
        return new(_stages, null, _viewStages, bound);
    }

    /// <summary>
    /// The posts a response will render with a proof, decided over the rows the stages read (errata G89, ruling 1): the plan asks for the Acta of the posts this function names, and for no other. It is run once, after the last
    /// stage, over a slice whose rows carry their log indices, and it is pure CPU (the folds the page runs anyway). Null when the plan asks for no Acta.
    /// </summary>
    public Func<LogSlice, IReadOnlyList<string>>? ActaRendered { get; }

    /// <summary>True when the plan asks for the Acta of a page (<see cref="ActaRendered"/>).</summary>
    public bool WantsActa => ActaRendered is not null;

    /// <summary>
    /// This plan, asking also for the Acta of the posts <paramref name="rendered"/> names (errata G89, R6.71): the reader serves each proof from the stored nodes of the plan's own snapshot, O(log n) of them, and, when a
    /// node is missing, the table does not cover the log or a check fails, from the leaves of the log (the fall-back, counted in <see cref="LogSlice.Report"/>).
    /// </summary>
    public ReadPlan WithActa(Func<LogSlice, IReadOnlyList<string>> rendered)
    {
        ArgumentNullException.ThrowIfNull(rendered);
        if (Bound is not null) throw new InvalidOperationException("A plan read as of a bound asks for no Acta.");
        return new(_stages, rendered, _viewStages);
    }

    /// <summary>
    /// What an Acta route asks of the stored nodes (errata G91, R6.73), decided from the rows its clauses read (each with its log index) and the tree size, inside the plan's own transaction: the ranks whose rows the route needs, and the
    /// inclusion and consistency proofs and leaves it serves. The reader fetches the row of each rank itself, reads the nodes in one statement, checks what it assembles and, where it cannot, abandons the read and says so (the
    /// route then runs the whole-log handler it keeps); it reads no leaf pass for such a plan. Null for every other plan.
    /// </summary>
    public Func<IReadOnlyList<PositionedEvent>, long, ActaAsk>? ActaRoute { get; }

    /// <summary>True when the plan is an Acta route's (<see cref="ActaRoute"/>).</summary>
    public bool WantsActaRoute => ActaRoute is not null;

    /// <summary>This plan, asking also for what <paramref name="ask"/> names of the Acta's nodes (<see cref="ActaRoute"/>). A plan of the Acta's own routes has no view stages and no bound.</summary>
    public ReadPlan WithActaRoute(Func<IReadOnlyList<PositionedEvent>, long, ActaAsk> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        if (Bound is not null || WantsActa || !ViewStages.IsEmpty) throw new InvalidOperationException("An Acta route's plan reads the log as it stands and asks for no page's proofs.");
        return new(_stages, null, _viewStages, null, ask);
    }

    /// <summary>A plan of one stage whose clauses do not depend on anything read.</summary>
    public static ReadPlan Of(params ReadClause[] clauses) => new([_ => clauses]);

    /// <summary>A plan of up to <see cref="MaxStages"/> stages; each is given every event the earlier ones returned.</summary>
    public static ReadPlan Staged(params Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>[] stages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        if (stages.Length is 0 or > MaxStages)
            throw new ArgumentOutOfRangeException(nameof(stages), stages.Length, $"A read plan has between 1 and {MaxStages} stages.");

        return new([.. stages]);
    }

    /// <summary>
    /// The search plan: <see cref="SearchPlanStages"/> stages, each given the rows the earlier ones returned with their log indices, the scope read so far and the docs the earlier docs clauses returned (<see cref="StageView"/>),
    /// so a stage can decide from what ranking decided. The rows' indices are known before each stage: looked up in <c>acta_nodes</c> a stage at a time, or read with the leaves where the table does not cover the log.
    /// </summary>
    public static ReadPlan StagedWithView(params Func<StageView, IReadOnlyList<ReadClause>>[] stages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        if (stages.Length != SearchPlanStages)
            throw new ArgumentOutOfRangeException(nameof(stages), stages.Length, $"A view plan has exactly {SearchPlanStages} stages (the search plan).");

        return new([], rendered: null, [.. stages]);
    }

    /// <summary>The stages of a view plan (<see cref="StagedWithView"/>), or an empty array for every other plan.</summary>
    public ImmutableArray<Func<StageView, IReadOnlyList<ReadClause>>> ViewStages => _viewStages.IsDefault ? [] : _viewStages;

    /// <summary>The stages, in order.</summary>
    public IReadOnlyList<Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>> Stages => _stages;
}

/// <summary>What a view plan's stage is given: the rows read so far with their R6.47 indices, the account of what was read, and what the docs clauses returned.</summary>
public sealed class StageView(LogSlice partial)
{
    /// <summary>The slice of everything the earlier stages read: its rows, its scope and its docs.</summary>
    public LogSlice Partial { get; } = partial;

    /// <summary>The rows, ascending by <c>seq</c>.</summary>
    public IReadOnlyList<PositionedEvent> Rows => Partial.Rows;
}
