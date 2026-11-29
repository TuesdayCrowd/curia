using System.Collections.Immutable;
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
    /// Every post whose <c>actor_id</c> is one of <paramref name="actors"/>, <b>and every row of each such post's own stream</b> (its moderation records, and for a question its acceptances): the posts a page's
    /// authors wrote with what decides whether each is served, in one clause, so a page does not need a stage to read the streams of posts it found (errata G87, fifth part). It reads the posts as
    /// <see cref="PostsBy(string)"/> does (the type index with the actor as a filter: O(all post rows) heap fetches, <c>db/0009</c>'s register lead) and then each stream by <c>(aggregate_id, seq)</c>.
    /// </summary>
    public static ReadClause PostStreamsBy(IEnumerable<string> actors) => new PostStreamsByClause([.. actors.Distinct(StringComparer.Ordinal)]);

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
    /// Every <c>moderation.applied</c> row (<c>(event_type, seq)</c>): the moderation records of the log, whose aggregate ids are the posts a moderation record names, honoured or not (the verifier decides which; the clause
    /// does not). <b>Its cost is the number of moderation records, human-bounded until item 294 gives an automated arm a key (errata G87, sixth part, non-property (d)).</b>
    /// </summary>
    public static ReadClause ModerationSubjects() => new ModerationSubjectsClause();

    /// <summary>
    /// The first <paramref name="limit"/> <c>post.accepted</c> rows of <paramref name="board"/> (exactly as written) whose kind is a discussion kind and whose aggregate id is not one of <paramref name="subjects"/>, in <c>seq</c> order
    /// (<c>events_post_board</c>, md5 with an equality recheck, early exit): a post no moderation record names, which moderation therefore serves.
    /// </summary>
    public static ReadClause BoardDiscussionOutside(string board, IEnumerable<string> subjects, int limit) => new BoardDiscussionOutsideClause(board, [.. subjects.Distinct(StringComparer.Ordinal)], limit);

    /// <summary>Every <c>log.head</c> row (<c>(event_type, seq)</c>): one per timer tick of the operator's signer, operator-bounded.</summary>
    public static ReadClause Heads() => new HeadsClause();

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
        Func<IReadOnlyList<string>, T> postStreamsBy,
        Func<T> moderationSubjects,
        Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside);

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
    }

    /// <summary>The index each payload member is served by, by name.</summary>
    public static string IndexOf(PayloadMember member) => member switch
    {
        PayloadMember.Digest => "events_post_digest",
        PayloadMember.SignalTarget => "events_post_signal_target",
        PayloadMember.Parent => "events_post_parent",
        PayloadMember.Board => "events_post_board",
        PayloadMember.Prev => PrevIndex,
        _ => throw new ArgumentOutOfRangeException(nameof(member), member, "Not a payload member"),
    };

    /// <summary>The index that serves the leaves a plan asks for (<see cref="ReadPlan.WithLeaves"/>): db/0007's covering index.</summary>
    public const string LeafIndex = "events_seq_leaf_hash";

    /// <summary>The index that serves the posts of an actor (<see cref="PostsBy(string)"/>, <see cref="PostStreamsBy"/>): db/0009's, over <c>md5(actor_id)</c> (an author can be 262,144 bytes, so the key is hashed and the query rechecks equality).</summary>
    public const string ActorIndex = "events_post_actor";

    /// <summary>The index that serves the <c>prev</c> edge of <see cref="ThreadOf"/> (db/0009): over <c>md5(payload-&gt;&gt;'prev')</c> of a <c>post.accepted</c> row, which the append writes beside <c>parent</c> from the signed envelope; the query rechecks equality.</summary>
    public const string PrevIndex = "events_post_prev";

    /// <summary>Every index a read clause names, by name: what the Forum says at start it does not find (R11.117) and readiness fails (R12.20).</summary>
    public static IReadOnlyList<string> ReadIndexes { get; } =
    [
        IndexOf(PayloadMember.Digest), IndexOf(PayloadMember.SignalTarget), IndexOf(PayloadMember.Parent), IndexOf(PayloadMember.Board), ActorIndex, PrevIndex, LeafIndex,
    ];

    private sealed class AggregatesClause(ImmutableArray<string> ids) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => aggregates(ids);
    }

    private sealed class KeysClause : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => keys();
    }

    private sealed class PostsByClause(ImmutableArray<string> actors) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => postsBy(actors);
    }

    private sealed class AcceptancesByClause(string actor) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => acceptancesBy(actor);
    }

    private sealed class PayloadClause(PayloadMember member, ImmutableArray<string> values) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => payload(member, values);
    }

    private sealed class EntriesClause(ImmutableArray<string> ids) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => entries(ids);
    }

    private sealed class LegacyFlagsClause : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => legacyFlags();
    }

    private sealed class LifecycleNamingClause(string kid) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => lifecycleNaming(kid);
    }

    private sealed class ThreadOfClause(ImmutableArray<string> roots) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => threadOf(roots);
    }

    private sealed class PostStreamsByClause(ImmutableArray<string> actors) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => postStreamsBy(actors);
    }

    private sealed class HeadsClause : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => heads();
    }

    private sealed class ModerationSubjectsClause : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => moderationSubjects();
    }

    private sealed class BoardDiscussionOutsideClause(string board, ImmutableArray<string> subjects, int limit) : ReadClause
    {
        public override T Match<T>(Func<IReadOnlyList<string>, T> aggregates, Func<T> keys, Func<IReadOnlyList<string>, T> postsBy, Func<string, T> acceptancesBy, Func<PayloadMember, IReadOnlyList<string>, T> payload, Func<IReadOnlyList<string>, T> entries, Func<T> legacyFlags, Func<string, T> lifecycleNaming, Func<IReadOnlyList<string>, T> threadOf, Func<T> heads, Func<IReadOnlyList<string>, T> postStreamsBy, Func<T> moderationSubjects, Func<string, IReadOnlyList<string>, int, T> boardDiscussionOutside) => boardDiscussionOutside(board, subjects, limit);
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

    private readonly ImmutableArray<Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>> _stages;

    private ReadPlan(ImmutableArray<Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>> stages, bool leaves = false)
    {
        _stages = stages;
        Leaves = leaves;
    }

    /// <summary>
    /// True when the plan asks for the stored leaf hash of every row of the log in its snapshot (errata G87, fifth part, R6.69 (rev.)): not a clause, because it returns hashes and not rows, and
    /// read index-only from <c>events_seq_leaf_hash</c>. A row with no stored leaf, or one that is not the 32-byte wire form, is hashed from its own row.
    /// </summary>
    public bool Leaves { get; }

    /// <summary>This plan, asking also for the stored leaves of the log (<see cref="Leaves"/>).</summary>
    public ReadPlan WithLeaves() => new(_stages, leaves: true);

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

    /// <summary>The stages, in order.</summary>
    public IReadOnlyList<Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>> Stages => _stages;
}
