using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Content;

namespace Curia.Application.Reads;

/// <summary>
/// The reference semantics of a <see cref="ReadPlan"/> (errata G87, R11.113): the plan answered over the whole log, a row's index being its position in it (R6.47). It is the answer the Postgres
/// adapter's statements are held to by the tests, the in-memory adapter (R11.4), and the default of <see cref="IPositionedEventReader"/> for a store that has no better. It reads the whole log, so
/// no route may rely on it: the fence says so.
/// </summary>
public static class WholeLogPlanReader
{
    /// <summary>Answers <paramref name="plan"/> over <paramref name="events"/> read whole.</summary>
    public static async Task<LogSlice> RunAsync(IEventReader events, ReadPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);

        var read = await events.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        if (!read.TryGetValue(out var log, out var error))
            throw new LogUnreadableException(error!.Type) { Refusal = error };

        return Answer(log!, plan);
    }

    /// <summary>Answers <paramref name="plan"/> over <paramref name="log"/>, which is the whole log from its start.</summary>
    public static LogSlice Answer(IReadOnlyList<AppendedEvent> log, ReadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(plan);

        // A plan read as of a bound (R11.122) answers over the prefix of the log with seq at most the bound: every clause, the docs and the high-water mark. A row's index is its place in the log, which a prefix leaves as it was.
        var newest = log.Count == 0 ? EventSequence.Zero : log[^1].Seq;
        if (plan.Bound is { } bound) log = [.. log.Where(e => e.Seq.Value <= bound)];

        var chosen = new SortedDictionary<int, PositionedEvent>();
        var scope = new ScopeBuilder();
        var docs = new Dictionary<ReadClause, DocsResult>();
        var postures = new Dictionary<ReadClause, PostureResult>();
        var outside = new Dictionary<ReadClause, OutsideResult>();
        var highWater = log.Count == 0 ? EventSequence.Zero : log[^1].Seq;

        // The closures one clause needs (a thread's members, the posts' streams of some authors), made once per call and dropped with it: nothing here outlives the plan.
        var memo = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        void Take(ReadClause clause)
        {
            scope.Note(clause);
            if (clause.AsDocs() is { } request)
            {
                var result = DocsReference.Run(log, request);
                docs[clause] = result;
                var seqs = new HashSet<long>(result.Unnamed.Concat(result.Named).Select(d => d.Doc.Seq));
                for (var i = 0; i < log.Count; i++)
                    if (seqs.Contains(log[i].Seq.Value)) chosen[i] = new PositionedEvent(i, log[i]);
                return;
            }

            if (clause.AsPayload() is { } payload && ReadClause.IsPostureSide(payload.Member))
            {
                postures[clause] = PostureSideOf(payload.Member, payload.Values, log);
                return;
            }

            string? firstOutside = null;
            for (var i = 0; i < log.Count; i++)
                if (Matches(clause, log[i], log, memo))
                {
                    chosen[i] = new PositionedEvent(i, log[i]);
                    firstOutside ??= log[i].AggregateId.Value;
                }

            if (clause.AsBoardOutside() is not null) outside[clause] = new OutsideResult(firstOutside);
            if (clause.AsPayload() is { Member: ReadClause.PayloadMember.BoardStreams })
                scope.NoteStreams(chosen.Values.Where(r => Matches(clause, r.Event, log, memo)).Select(r => r.Event.AggregateId.Value));
        }

        if (!plan.ViewStages.IsEmpty)
        {
            foreach (var stage in plan.ViewStages)
            {
                var partial = new LogSlice([.. chosen.Values], highWater, scope.Build(chosen.Values.Select(r => r.Event)), null, new Dictionary<ReadClause, DocsResult>(docs), outside: new Dictionary<ReadClause, OutsideResult>(outside));
                foreach (var clause in stage(new StageView(partial)))
                    Take(clause);
            }
        }
        else
        {
            foreach (var stage in plan.Stages)
                foreach (var clause in stage([.. chosen.Values.Select(r => r.Event)]))
                    Take(clause);
        }

        if (plan.WantsActaRoute)
            return AnswerRoute(log, plan, chosen, scope, docs, highWater, newest);

        LeafRead? leaves = null;
        if (plan.WantsActa)
        {
            var built = ImmutableArray.CreateBuilder<ImmutableArray<byte>>(log.Count);
            var recomputed = 0;
            string? unhashable = null;
            foreach (var row in log)
            {
                if (LogEntries.Unprefixed(row.StoredLeafHash) is { } stored) built.Add(stored);
                else
                {
                    if (!LogLeaf.Hash(row).TryGetValue(out var hashed, out var failure))
                    {
                        unhashable = failure!.Type;
                        break;
                    }

                    built.Add(hashed);
                    recomputed++;
                }
            }

            leaves = unhashable is null ? new LeafRead(built.MoveToImmutable(), recomputed) : new LeafRead([], recomputed, unhashable);
        }

        return new LogSlice([.. chosen.Values], highWater, scope.Build(chosen.Values.Select(r => r.Event)), leaves, docs, newest: newest, postures: postures, outside: outside);
    }

    /// <summary>
    /// An Acta route's plan (errata G91, R6.73) answered over the whole log: the reference of what the Postgres reader reads from nodes. The rows of the ranks asked are added to the heads and keys, and the documents the ask
    /// names are the whole-log fold's own (the oracle). Where the fold fails (a row it cannot place) the answer is the abandoned one, as the Postgres reader's is when it cannot answer, and the route runs its whole-log handler.
    /// </summary>
    private static LogSlice AnswerRoute(IReadOnlyList<AppendedEvent> log, ReadPlan plan, SortedDictionary<int, PositionedEvent> chosen, ScopeBuilder scope, Dictionary<ReadClause, DocsResult> docs, EventSequence highWater, EventSequence newest)
    {
        if (!ActaLog.Fold(log).TryGetValue(out var acta, out _))
            return new LogSlice([], highWater, scope.Build(), null, docs, null, new ActaReadReport { NodesFellBack = 1, FallbackReason = "fold-failed" }, newest);

        var asked = plan.ActaRoute!([.. chosen.Values], acta!.TreeSize);
        foreach (var rank in asked.RowRanks.Where(r => r >= 0 && r < log.Count).Distinct())
            chosen[checked((int)rank)] = new PositionedEvent(rank, log[checked((int)rank)]);

        var proofs = ImmutableDictionary.CreateBuilder<(long, long), InclusionProof>();
        foreach (var (index, size) in asked.Inclusions)
            if (acta.Inclusion(index, size) is { } proof) proofs[(index, size)] = proof;

        var consistencies = ImmutableDictionary.CreateBuilder<(long, long), ConsistencyProof>();
        foreach (var (from, to) in asked.Consistencies)
            if (acta.Consistency(from, to) is { } proof) consistencies[(from, to)] = proof;

        var leaves = ImmutableDictionary.CreateBuilder<long, ImmutableArray<byte>>();
        foreach (var index in asked.Leaves.Where(i => i >= 0 && i < acta.TreeSize))
            leaves[index] = acta.Leaves[checked((int)index)];

        var route = new ActaRouteResult(acta.TreeSize, proofs.ToImmutable(), consistencies.ToImmutable(), leaves.ToImmutable());
        return new LogSlice([.. chosen.Values], highWater, scope.Build(chosen.Values.Select(r => r.Event)), null, docs, null, new ActaReadReport { ProofsServed = proofs.Count }, newest, route);
    }

    private static bool Matches(ReadClause clause, AppendedEvent e, IReadOnlyList<AppendedEvent> log, Dictionary<string, HashSet<string>> memo)
    {
        var type = e.Event.Type.Value;
        return clause.Match(
            ids => ids.Contains(e.AggregateId.Value, StringComparer.Ordinal),
            () => type is LogEntries.KeyType or LogEntries.DeclarationKeyType or LogEntries.OperatorKeyType,
            actors => type == PostProjector.PostAcceptedType && e.Event.Actor is { } a && actors.Contains(a.Value, StringComparer.Ordinal),
            actor => type == AcceptanceProjector.AnswerAcceptedType && e.Event.Actor is { } a && a.Value == actor,
            (member, values) => ReadClause.IsPostureSide(member)
                ? false
                : member is ReadClause.PayloadMember.BoardStreams
                    ? InBoardStreams(values[0], log, e, memo)
                    : member is ReadClause.PayloadMember.ModeratedAuthor or ReadClause.PayloadMember.QuestionAuthor or ReadClause.PayloadMember.FindingAuthor
                        ? InPostureRows(member, values, log, e, memo)
                        : member is ReadClause.PayloadMember.OwnPosts
                            ? InOwnPosts(values, log, e, memo)
                        : type == PostProjector.PostAcceptedType && PayloadValue(member, e) is { } v && values.Contains(v, StringComparer.Ordinal),
            ids => ids.Contains(e.Event.Id.Value, StringComparer.Ordinal),
            () => type == FlagProjector.FlagRaisedType,
            kid => type is AgentStandingProjector.EnrolledType or AgentStandingProjector.KeyBoundType or LifecycleAppendGuard.KeyRetiredType
                && e.Event.Payload is JsonValue.Object o
                && o.Members.Any(m => m.Key == AgentStandingProjector.KeyIdField && m.Value is JsonValue.String s && s.Value == kid),
            roots => type == PostProjector.PostAcceptedType && InThreads(roots, log, e, memo),
            () => type == LogEntries.HeadType,
            ids => InCorrectionsOf(ids, log, e, memo),
            ids => InChainOf(ids, log, e, memo),
            (board, limit) => InBoardDiscussion(board, limit, log, e, memo),
            _ => false);
    }

    /// <summary>
    /// Whether <paramref name="e"/> is in the thread closure of any of <paramref name="roots"/>, over <paramref name="log"/>: the reference of <c>ThreadOf</c>, computed from payloads and never from an index. The
    /// closure is the fixpoint of the roots (as ids, and their own post rows), every post whose <c>parent</c> is a member's post id, and every <c>revision</c> by the same actor whose <c>prev</c> is a member's digest. It is a set of rows
    /// (a cycle in either relation ends).
    /// </summary>
    private static bool InThreads(IReadOnlyList<string> roots, IReadOnlyList<AppendedEvent> log, AppendedEvent e, Dictionary<string, HashSet<string>> closure)
    {
        var key = string.Join('\u001f', roots);
        lock (closure)
        {
            if (!closure.TryGetValue(key, out var members))
            {
                var posts = log.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType).ToArray();
                var byParent = new Dictionary<string, List<AppendedEvent>>(StringComparer.Ordinal);
                var byPrev = new Dictionary<string, List<AppendedEvent>>(StringComparer.Ordinal);
                foreach (var row in posts)
                {
                    if (PayloadValue(ReadClause.PayloadMember.Parent, row) is { } parent)
                    {
                        if (!byParent.TryGetValue(parent, out var list)) byParent[parent] = list = [];
                        list.Add(row);
                    }

                    if (PayloadText(row, "prev") is { } prev && PayloadText(row, "kind") == PostKinds.Wire(PostKind.Revision))
                    {
                        if (!byPrev.TryGetValue(prev, out var list)) byPrev[prev] = list = [];
                        list.Add(row);
                    }
                }

                members = new HashSet<string>(StringComparer.Ordinal);
                var queue = new Queue<AppendedEvent>();
                foreach (var row in posts)
                    if (roots.Contains(row.AggregateId.Value, StringComparer.Ordinal) && members.Add(row.Event.Id.Value)) queue.Enqueue(row);

                // A root is a member by its id even where the log holds no post of it: the posts that name it as parent are its thread.
                foreach (var root in roots)
                    if (byParent.TryGetValue(root, out var orphans))
                        foreach (var child in orphans)
                            if (members.Add(child.Event.Id.Value)) queue.Enqueue(child);

                while (queue.Count > 0)
                {
                    var member = queue.Dequeue();
                    if (PayloadText(member, "post_id") is { } id && byParent.TryGetValue(id, out var children))
                        foreach (var child in children)
                            if (members.Add(child.Event.Id.Value)) queue.Enqueue(child);

                    if (PayloadText(member, "digest") is { } digest && byPrev.TryGetValue(digest, out var corrections))
                        foreach (var correction in corrections)
                            if (member.Event.Actor is not null && correction.Event.Actor == member.Event.Actor && members.Add(correction.Event.Id.Value)) queue.Enqueue(correction);
                }

                closure[key] = members;
            }

            return members.Contains(e.Event.Id.Value);
        }
    }


    /// <summary>
    /// Whether <paramref name="e"/> is a row of the stream of one of the corrections of a named post, or the named post's own row (the reference of <c>CorrectionsOf</c>, computed from payload members and never from an index): a correction is a post of kind
    /// <c>revision</c> whose <c>prev</c> is the named post's <c>digest</c> and whose actor is the named post's actor, one hop.
    /// </summary>
    private static bool InCorrectionsOf(IReadOnlyList<string> ids, IReadOnlyList<AppendedEvent> log, AppendedEvent e, Dictionary<string, HashSet<string>> cache)
    {
        var key = "corrections\u001f" + string.Join('\u001f', ids);
        lock (cache)
        {
            if (!cache.TryGetValue(key, out var streams))
            {
                var posts = log.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType).ToArray();
                var named = posts.Where(r => ids.Contains(r.AggregateId.Value, StringComparer.Ordinal)).ToArray();
                streams = new HashSet<string>(StringComparer.Ordinal);
                var asked = new HashSet<(string Digest, string Actor)>();
                foreach (var n in named)
                    if (PayloadText(n, "digest") is { } digest && n.Event.Actor is { } actor) asked.Add((digest, actor.Value));

                foreach (var r in posts)
                    if (PayloadText(r, "kind") == PostKinds.Wire(PostKind.Revision) && PayloadText(r, "prev") is { } prev && r.Event.Actor is { } by && asked.Contains((prev, by.Value)))
                        streams.Add(r.AggregateId.Value);

                cache[key] = streams;
            }

            return streams.Contains(e.AggregateId.Value) || (e.Event.Type.Value == PostProjector.PostAcceptedType && ids.Contains(e.AggregateId.Value, StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// Whether <paramref name="e"/> is a row of the stream of a named post or of a post on its correction chain (the reference of <c>ChainOf</c>): from each named post, while the post reached is a <c>revision</c>, the posts whose
    /// <c>digest</c> is its <c>prev</c> and whose actor is its actor. A set, so a <c>prev</c> cycle ends.
    /// </summary>
    private static bool InChainOf(IReadOnlyList<string> ids, IReadOnlyList<AppendedEvent> log, AppendedEvent e, Dictionary<string, HashSet<string>> cache)
    {
        var key = "chain\u001f" + string.Join('\u001f', ids);
        lock (cache)
        {
            if (!cache.TryGetValue(key, out var streams))
            {
                var posts = log.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType).ToArray();
                var byDigest = posts.Where(r => PayloadText(r, "digest") is not null).ToLookup(r => PayloadText(r, "digest")!, StringComparer.Ordinal);
                streams = new HashSet<string>(StringComparer.Ordinal);
                var queue = new Queue<AppendedEvent>();
                foreach (var r in posts)
                    if (ids.Contains(r.AggregateId.Value, StringComparer.Ordinal) && streams.Add(r.AggregateId.Value)) queue.Enqueue(r);

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    if (PayloadText(current, "kind") != PostKinds.Wire(PostKind.Revision) || PayloadText(current, "prev") is not { } prev || current.Event.Actor is not { } actor) continue;
                    foreach (var original in byDigest[prev])
                        if (original.Event.Actor is { } by && by.Value == actor.Value && streams.Add(original.AggregateId.Value)) queue.Enqueue(original);
                }

                cache[key] = streams;
            }

            return streams.Contains(e.AggregateId.Value);
        }
    }

    /// <summary>The aggregate ids some <c>moderation.applied</c> row of <paramref name="log"/> names (made once per call).</summary>
    private static HashSet<string> Moderated(IReadOnlyList<AppendedEvent> log, Dictionary<string, HashSet<string>> cache)
    {
        lock (cache)
        {
            if (!cache.TryGetValue("moderated", out var ids))
                cache["moderated"] = ids = new HashSet<string>(log.Where(r => r.Event.Type.Value == FlagProjector.ModerationAppliedType).Select(r => r.AggregateId.Value), StringComparer.Ordinal);
            return ids;
        }
    }

    private static bool IsDiscussionPostOf(string board, AppendedEvent row) =>
        row.Event.Type.Value == PostProjector.PostAcceptedType
        && PayloadText(row, "board") == board
        && PayloadText(row, "kind") is { } kind && PostKinds.TryParse(kind, out var parsed) && PostKinds.IsDiscussion(parsed);

    /// <summary>
    /// Whether <paramref name="e"/> is among the first <paramref name="limit"/> posts of <paramref name="board"/> (exactly as written) of a discussion kind that no <c>moderation.applied</c> row names:
    /// the reference of <c>BoardDiscussionOutside</c>, computed from payload members and never from an index.
    /// </summary>
    private static bool InBoardDiscussion(string board, int limit, IReadOnlyList<AppendedEvent> log, AppendedEvent e, Dictionary<string, HashSet<string>> cache)
    {
        var key = "outside\u001f" + limit + "\u001f" + board;
        var moderated = Moderated(log, cache);
        lock (cache)
        {
            if (!cache.TryGetValue(key, out var first))
            {
                first = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in log)
                {
                    if (first.Count >= limit) break;
                    if (!IsDiscussionPostOf(board, row)) continue;
                    if (moderated.Contains(row.AggregateId.Value)) continue;
                    first.Add(row.Event.Id.Value);
                }

                cache[key] = first;
            }

            return first.Contains(e.Event.Id.Value);
        }
    }

    /// <summary>
    /// Whether <paramref name="e"/> is a row of the stream of a discussion post of <paramref name="board"/>, when every discussion post of the board is one a record names (<c>BoardDiscussionStreams</c>): the reference,
    /// computed from payload members. A board with an unmoderated discussion post (or none at all) reads nothing.
    /// </summary>
    private static bool InBoardStreams(string board, IReadOnlyList<AppendedEvent> log, AppendedEvent e, Dictionary<string, HashSet<string>> cache)
    {
        var key = "streams\u001f" + board;
        var moderated = Moderated(log, cache);
        lock (cache)
        {
            if (!cache.TryGetValue(key, out var ids))
            {
                var posts = log.Where(r => IsDiscussionPostOf(board, r)).Select(r => r.AggregateId.Value).ToArray();
                ids = posts.Length > 0 && posts.All(moderated.Contains) ? new HashSet<string>(posts, StringComparer.Ordinal) : [];
                cache[key] = ids;
            }

            return ids.Contains(e.AggregateId.Value);
        }
    }

    /// <summary>
    /// The reference of the counted-standing clauses that return event rows (errata G94): the moderation records keyed to the actor's posts or of a stream with no root, the actor's first <c>limit</c> questions, the actor's findings.
    /// The key of a moderation record is the author of the ROOT ROW of its stream (the stream's first event, when that is a post), never a word of the record's own.
    /// </summary>
    private static bool InPostureRows(ReadClause.PayloadMember member, IReadOnlyList<string> values, IReadOnlyList<AppendedEvent> log, AppendedEvent e, Dictionary<string, HashSet<string>> memo)
    {
        var actor = values[0];
        var type = e.Event.Type.Value;
        switch (member)
        {
            case ReadClause.PayloadMember.ModeratedAuthor:
                if (type != FlagProjector.ModerationAppliedType) return false;
                var root = StreamRoot(log, e.AggregateId.Value, memo);
                return root is null || string.Equals(root.Event.Actor?.Value, actor, StringComparison.Ordinal);
            case ReadClause.PayloadMember.FindingAuthor:
                return type == PostProjector.PostAcceptedType && PayloadText(e, "kind") == PostKinds.Wire(PostKind.Finding) && string.Equals(e.Event.Actor?.Value, actor, StringComparison.Ordinal);
            default:
                if (type != PostProjector.PostAcceptedType || PayloadText(e, "kind") != PostKinds.Wire(PostKind.Question) || !string.Equals(e.Event.Actor?.Value, actor, StringComparison.Ordinal)) return false;
                var limit = int.Parse(values[1], System.Globalization.CultureInfo.InvariantCulture);
                var key = "questions\u001f" + actor + "\u001f" + limit;
                lock (memo)
                {
                    if (!memo.TryGetValue(key, out var first))
                    {
                        first = log.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType && PayloadText(r, "kind") == PostKinds.Wire(PostKind.Question) && string.Equals(r.Event.Actor?.Value, actor, StringComparison.Ordinal))
                            .Take(limit).Select(r => r.Event.Id.Value).ToHashSet(StringComparer.Ordinal);
                        memo[key] = first;
                    }

                    return first.Contains(e.Event.Id.Value);
                }
        }
    }

    /// <summary>
    /// The reference of <see cref="ReadClause.OwnPosts"/> (errata G108): from the whole log, by payloads and never by an index, the actor's post rows with <c>seq</c> below the position and at most the bound, of the kinds and
    /// board asked, newest first, the first <c>limit</c> of them. The window is memoised once per clause so that each row is decided by one pass, as the question window is.
    /// </summary>
    private static bool InOwnPosts(IReadOnlyList<string> values, IReadOnlyList<AppendedEvent> log, AppendedEvent e, Dictionary<string, HashSet<string>> memo)
    {
        if (e.Event.Type.Value != PostProjector.PostAcceptedType) return false;
        var key = "own\u001f" + string.Join('\u001f', values);
        lock (memo)
        {
            if (!memo.TryGetValue(key, out var window))
            {
                var actor = values[0];
                var before = long.Parse(values[1], System.Globalization.CultureInfo.InvariantCulture);
                var bound = long.Parse(values[2], System.Globalization.CultureInfo.InvariantCulture);
                var limit = int.Parse(values[3], System.Globalization.CultureInfo.InvariantCulture);
                var kinds = values[4].Split(',', StringSplitOptions.RemoveEmptyEntries);
                var board = values[5].Length == 0 ? null : values[5];
                window = log
                    .Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType && r.Seq.Value > 0 && r.Seq.Value < before && r.Seq.Value <= bound
                        && string.Equals(r.Event.Actor?.Value, actor, StringComparison.Ordinal)
                        && kinds.Contains(PayloadText(r, "kind") ?? string.Empty, StringComparer.Ordinal)
                        && (board is null || string.Equals(PayloadText(r, "board"), board, StringComparison.Ordinal)))
                    .OrderByDescending(r => r.Seq.Value)
                    .Take(limit)
                    .Select(r => r.Event.Id.Value)
                    .ToHashSet(StringComparer.Ordinal);
                memo[key] = window;
            }

            return window.Contains(e.Event.Id.Value);
        }
    }

    /// <summary>The first event of stream <paramref name="aggregate"/> when it is a post row (the stream's root), or null: a stream whose first event is not a post has no root (R10.60).</summary>
    private static AppendedEvent? StreamRoot(IReadOnlyList<AppendedEvent> log, string aggregate, Dictionary<string, HashSet<string>> memo)
    {
        _ = memo;
        var first = log.FirstOrDefault(r => r.AggregateId.Value == aggregate);
        return first is not null && first.Event.Type.Value == PostProjector.PostAcceptedType ? first : null;
    }

    /// <summary>
    /// The reference of the ledger and the two windows (errata G94, R11.125): counted over the whole log by a shape that shares nothing with the append's rule. The ledger is the agent's questions asked (rows with payload author, kind and post id
    /// as <see cref="AgentStandingProjector"/> reads them) and the posts of the agent whose id stands as an acceptance's answer (<see cref="AcceptanceProjector.Fold"/>); a window is the stored instants of the actor's rows after the bound.
    /// </summary>
    private static PostureResult PostureSideOf(ReadClause.PayloadMember member, IReadOnlyList<string> values, IReadOnlyList<AppendedEvent> log)
    {
        var actor = values[0];
        switch (member)
        {
            case ReadClause.PayloadMember.PostWindow:
            {
                var since = ReadClause.SinceOf(values);
                return new PostureResult(true, Instants: [.. log.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType && string.Equals(r.Event.Actor?.Value, actor, StringComparison.Ordinal) && r.ServerTimestamp.Value > since).Select(r => r.ServerTimestamp.Value)]);
            }

            case ReadClause.PayloadMember.AcceptWindow:
            {
                var since = ReadClause.SinceOf(values);
                return new PostureResult(true, Instants: [.. log.Where(r => r.Event.Type.Value == AcceptanceProjector.AnswerAcceptedType && string.Equals(r.Event.Actor?.Value, actor, StringComparison.Ordinal) && r.ServerTimestamp.Value > since).Select(r => r.ServerTimestamp.Value)]);
            }

            default:
            {
                var accepted = AcceptanceProjector.Fold(log).Values.ToHashSet(StringComparer.Ordinal);
                var questions = 0;
                var credited = 0;
                foreach (var row in log)
                {
                    if (row.Event.Type.Value != PostProjector.PostAcceptedType) continue;
                    if (PayloadText(row, "author") is not { } author || PayloadText(row, "kind") is not { } kind || PayloadText(row, "post_id") is not { } postId) continue;
                    if (!string.Equals(author, actor, StringComparison.Ordinal)) continue;
                    if (accepted.Contains(postId)) credited++;
                    if (kind == PostKinds.Wire(PostKind.Question)) questions++;
                }

                return new PostureResult(true, questions, credited);
            }
        }
    }

    internal static string? PayloadText(AppendedEvent e, string name) =>
        e.Event.Payload is JsonValue.Object o && o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;

    /// <summary>What a payload clause compares: the post's <c>digest</c>, or the <c>target</c> of a vote's or verification's signed envelope (null for a post of another kind).</summary>
    private static string? PayloadValue(ReadClause.PayloadMember member, AppendedEvent e)
    {
        if (e.Event.Payload is not JsonValue.Object payload) return null;

        string? Text(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;

        switch (member)
        {
            case ReadClause.PayloadMember.Digest:
                return Text(payload, "digest");
            case ReadClause.PayloadMember.Parent:
                return Text(payload, "parent");
            case ReadClause.PayloadMember.Board:
                return Text(payload, "board");
            case ReadClause.PayloadMember.Prev:
                return Text(payload, "prev");
            case ReadClause.PayloadMember.SignalTarget:
                if (Text(payload, "kind") is not ("vote" or "verification")) return null;
                if (Text(payload, "canonical") is not { } canonical) return null;
                return JsonReader.ParseUnrestricted(System.Text.Encoding.UTF8.GetBytes(canonical)).TryGetValue(out var root, out _)
                    && root is JsonValue.Object o ? Text(o, "target") : null;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a payload member");
        }
    }
}

/// <summary>Accumulates what the clauses of a plan name into the <see cref="ReadScope"/> its slice carries; both adapters use it, so the scope is one rule.</summary>
public sealed class ScopeBuilder
{
    private readonly HashSet<string> _aggregates = new(StringComparer.Ordinal);
    private readonly HashSet<string> _postActors = new(StringComparer.Ordinal);
    private readonly HashSet<string> _acceptanceActors = new(StringComparer.Ordinal);
    private readonly HashSet<string> _digests = new(StringComparer.Ordinal);
    private readonly HashSet<string> _signalTargets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _flagEvents = new(StringComparer.Ordinal);
    private readonly HashSet<string> _parents = new(StringComparer.Ordinal);
    private readonly HashSet<string> _boards = new(StringComparer.Ordinal);
    private readonly HashSet<string> _threads = new(StringComparer.Ordinal);
    private bool _keys;
    private bool _legacyFlags;
    private bool _heads;
    private readonly HashSet<string> _correctionsOf = new(StringComparer.Ordinal);
    private readonly HashSet<string> _chainOf = new(StringComparer.Ordinal);
    private readonly HashSet<string> _prevs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _boardDiscussion = new(StringComparer.Ordinal);
    private readonly HashSet<string> _posture = new(StringComparer.Ordinal);

    /// <summary>
    /// Notes that every row of each of <paramref name="aggregates"/> was read, because a clause returned their complete streams and said so (amendment 3, SB5: the clause returns streams only when its guard holds, so the scope
    /// is the streams it actually returned and never a guess from the rows the slice happens to hold).
    /// </summary>
    public void NoteStreams(IEnumerable<string> aggregates)
    {
        ArgumentNullException.ThrowIfNull(aggregates);
        _aggregates.UnionWith(aggregates);
    }

    /// <summary>Notes what <paramref name="clause"/> reads.</summary>
    public void Note(ReadClause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);

        clause.Match(
            ids => { _aggregates.UnionWith(ids); return 0; },
            () => { _keys = true; return 0; },
            actors => { _postActors.UnionWith(actors); return 0; },
            actor => { _acceptanceActors.Add(actor); return 0; },
            (member, values) =>
            {
                switch (member)
                {
                    case ReadClause.PayloadMember.Digest: _digests.UnionWith(values); break;
                    case ReadClause.PayloadMember.SignalTarget: _signalTargets.UnionWith(values); break;
                    case ReadClause.PayloadMember.Parent: _parents.UnionWith(values); break;
                    case ReadClause.PayloadMember.Board: _boards.UnionWith(values); break;
                    case ReadClause.PayloadMember.Prev: _prevs.UnionWith(values); break;
                    case ReadClause.PayloadMember.BoardStreams: break;
                    case ReadClause.PayloadMember.Ledger:
                    case ReadClause.PayloadMember.PostWindow:
                    case ReadClause.PayloadMember.AcceptWindow:
                    case ReadClause.PayloadMember.ModeratedAuthor:
                    case ReadClause.PayloadMember.QuestionAuthor:
                    case ReadClause.PayloadMember.FindingAuthor:
                    case ReadClause.PayloadMember.OwnPosts:
                        _posture.Add(ReadScope.PostureKey(member, values[0]));
                        break;
                    default: throw new ArgumentOutOfRangeException(nameof(member), member, "Not a payload member");
                }

                return 0;
            },
            ids => { _flagEvents.UnionWith(ids); return 0; },
            () => { _legacyFlags = true; return 0; },
            _ => 0,
            roots => { _threads.UnionWith(roots); _parents.UnionWith(roots); return 0; },
            () => { _heads = true; return 0; },
            ids => { _correctionsOf.UnionWith(ids); return 0; },
            ids => { _chainOf.UnionWith(ids); return 0; },
            (board, _) => { _boardDiscussion.Add(board); return 0; },
            _ => 0);
    }

    /// <summary>
    /// The scope of what was noted, once the rows are known: the stream of every correction a <see cref="ReadClause.CorrectionsOf"/> id has, and of every post on the chain of a <see cref="ReadClause.ChainOf"/> id, was read whole,
    /// so each such post's id is an aggregate the read covers. It is derived from the rows the read returned with the clause's own rule, so both adapters share it.
    /// </summary>
    public ReadScope Build(IEnumerable<AppendedEvent> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        if (_correctionsOf.Count > 0 || _chainOf.Count > 0)
        {
            var posts = rows.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType).ToArray();
            if (_correctionsOf.Count > 0)
            {
                var asked = new HashSet<(string Digest, string Actor)>();
                foreach (var named in posts.Where(r => _correctionsOf.Contains(r.AggregateId.Value)))
                {
                    if (WholeLogPlanReader.PayloadText(named, "digest") is { } digest && named.Event.Actor is { } actor) asked.Add((digest, actor.Value));
                }

                foreach (var r in posts)
                    if (WholeLogPlanReader.PayloadText(r, "kind") == PostKinds.Wire(PostKind.Revision) && WholeLogPlanReader.PayloadText(r, "prev") is { } prev && r.Event.Actor is { } by && asked.Contains((prev, by.Value)))
                        _aggregates.Add(r.AggregateId.Value);
            }

            if (_chainOf.Count > 0)
            {
                var byDigest = posts.Where(r => WholeLogPlanReader.PayloadText(r, "digest") is not null).ToLookup(r => WholeLogPlanReader.PayloadText(r, "digest")!, StringComparer.Ordinal);
                var queue = new Queue<AppendedEvent>();
                var reached = new HashSet<string>(StringComparer.Ordinal);
                foreach (var r in posts)
                    if (_chainOf.Contains(r.AggregateId.Value) && reached.Add(r.AggregateId.Value)) queue.Enqueue(r);

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    _aggregates.Add(current.AggregateId.Value);
                    _chainOf.Add(current.AggregateId.Value);
                    if (WholeLogPlanReader.PayloadText(current, "kind") != PostKinds.Wire(PostKind.Revision) || WholeLogPlanReader.PayloadText(current, "prev") is not { } prev || current.Event.Actor is not { } actor) continue;
                    foreach (var original in byDigest[prev])
                        if (original.Event.Actor is { } by && by.Value == actor.Value && reached.Add(original.AggregateId.Value)) queue.Enqueue(original);
                }
            }
        }

        return Build();
    }

    /// <summary>The scope of what was noted.</summary>
    public ReadScope Build() => new(_aggregates, _keys, _postActors, _acceptanceActors, _digests, _signalTargets, _flagEvents, _legacyFlags, _parents, _boards, _threads, _heads, _prevs, _boardDiscussion, _correctionsOf, _chainOf, _posture);
}
