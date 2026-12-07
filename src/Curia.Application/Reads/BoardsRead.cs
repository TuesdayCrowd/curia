using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Retrieval;
using Curia.Domain;
using Curia.Domain.Primitives;

namespace Curia.Application.Reads;

/// <summary>
/// What the list of boards decides from, read for one request (errata G87, seventh part, R9.83, R11.122): the discussion docs of each board counted by the index, and the moderation records and streams that decide which of the docs
/// they name are served, in <b>one</b> read plan of two stages and one snapshot, as of the cursor's bound. The ordering, the counting rule and the serving filter are the whole-log fold's own functions
/// (<see cref="NamedFilters.Ordered"/>, <see cref="SearchRead.ServableOf"/>): no second implementation of any of them.
///
/// <para><b>As of the bound.</b> A first page fixes the newest event it can see and a continuation reads the log as of that event, moderation, key lifecycle and the operator-acts key included, so a withhold appended after
/// the first page does not reach the second (R9.58). The plan says so itself (<see cref="ReadPlan.AsOf"/>): every clause and the docs answer over the rows with <c>seq</c> at most the bound.</para>
///
/// <para><b>It decides from what was read and says so when it cannot.</b> A moderation stream the plan did not read, or an event row of a doc it named that is not in the slice, is an
/// <see cref="OutOfScopeException"/> (a <c>500</c>, the Forum's fault), never a board counted or left out on a guess. Nothing is carried to the next request: no field of this class is static.</para>
/// </summary>
public sealed class BoardsRead
{
    private BoardsRead(LogSlice slice, ImmutableArray<BoardRow> rows, bool countsStated, ImmutableArray<string> names, bool more)
    {
        Slice = slice;
        Rows = rows;
        CountsStated = countsStated;
        Names = names;
        More = more;
    }

    /// <summary>
    /// Errata G94, fourth part (R9.90): whether the list states its counts. When the discussion docs under the filter that a moderation record names number more than <see cref="CountedReads.NamedDocCountCeiling"/> it does not: the list is
    /// then <see cref="Names"/>, in code-point order, and <see cref="Rows"/> is empty.
    /// </summary>
    public bool CountsStated { get; }

    /// <summary>The not-stated mode: the page of boards (at most the limit), by name in code-point order, each a board a served discussion post is on.</summary>
    public ImmutableArray<string> Names { get; }

    /// <summary>The not-stated mode: whether a board follows the page.</summary>
    public bool More { get; }

    /// <summary>The rows read, with their log indices, and what they were read for.</summary>
    public LogSlice Slice { get; }

    /// <summary>The snapshot's own end of the log, or the bound where that is lower: R9.58's <c>corpus_bound</c> of a first page, and what a cursor's bound is checked against.</summary>
    public long HighWater => Slice.HighWater.Value;

    /// <summary>The boards a served discussion post is on (under the board filter, if one was named), most posts first and then by name, as <see cref="NamedFilters.ServedBoards"/> orders them.</summary>
    public ImmutableArray<BoardRow> Rows { get; }

    /// <summary>
    /// Reads the boards in one plan. <paramref name="bound"/> is the cursor's corpus bound (null for a first page: the log as it stands); <paramref name="board"/> restricts the list to the board named, exactly as written.
    /// </summary>
    public static async Task<BoardsRead> ReadAsync(
        IPositionedEventReader reader, LifecycleVerifier verifier, SearchIndexRules rules, long? bound, string? board, string? nameAfter, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(rules);

        var tally = ReadClause.BoardTally(rules, board, nameAfter, limit);

        // Stage 1: the published keys (the operator-acts key a moderation record is verified under) and the index's counts with the docs a record names (the statement asks the log which docs those are, amendment 3: no list of every
        // record is read). Stage 2: the streams of the named docs, whose rows are the only post rows stage 1 returned (the unnamed docs are counted, never returned): what decides each.
        var plan = ReadPlan.Staged(
            _ => [ReadClause.Keys(), tally],
            rows => [ReadClause.Aggregates(rows.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType).Select(r => r.AggregateId.Value))]);
        if (bound is { } asOf) plan = plan.AsOf(asOf);

        var slice = await reader.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        var result = slice.DocsOf(tally).Aggregate as BoardTallyResult ?? throw new InvalidOperationException("The docs clause of the list of boards did not answer a tally.");

        var verified = verifier.OfSlice(slice);
        var servable = SearchRead.ServableOf(verified, slice);
        if (!result.CountsStated)
        {
            // Not stated: the boards with an unnamed doc are listed (served by construction), and a wholly-named board is listed when a doc of the window is served; the page is the first limit by name.
            var listed = new HashSet<string>(result.UnnamedBoardNames, StringComparer.Ordinal);
            foreach (var scored in slice.DocsOf(tally).Named)
            {
                if (servable(scored.Doc.PostId)) listed.Add(scored.Doc.Board);
            }

            var ordered = listed.OrderBy(b => b, Comparer<string>.Create(CountedReads.CompareCodePoints)).ToImmutableArray();
            return new BoardsRead(slice, [], false, [.. ordered.Take(limit)], ordered.Length > limit);
        }

        var instants = slice.Rows.ToDictionary(r => r.Event.Seq.Value, r => r.Event.ServerTimestamp);

        var byBoard = new Dictionary<string, (int Posts, int Authors, ServerTimestamp Latest)>(StringComparer.Ordinal);
        foreach (var counted in result.Unnamed)
            byBoard[counted.Board] = (counted.Posts, counted.Authors, ServerTimestamp.At(counted.Latest));

        // A named doc that moderation serves is a post of its board like any other; its author is a new author of the board unless an unnamed doc of the same board already named it, or an earlier named one did.
        var namedAuthors = new HashSet<(string Board, string Author)>();
        foreach (var scored in slice.DocsOf(tally).Named)
        {
            var doc = scored.Doc;
            if (!servable(doc.PostId)) continue;
            if (!instants.TryGetValue(doc.Seq, out var instant)) throw new OutOfScopeException("the event row of a doc the index named");

            var newAuthor = !result.AuthorSeen.Contains(doc.Seq) && namedAuthors.Add((doc.Board, doc.Author));
            byBoard[doc.Board] = byBoard.TryGetValue(doc.Board, out var seen)
                ? (seen.Posts + 1, seen.Authors + (newAuthor ? 1 : 0), instant > seen.Latest ? instant : seen.Latest)
                : (1, 1, instant);
        }

        return new BoardsRead(slice, NamedFilters.Ordered(byBoard.Select(b => new BoardRow(b.Key, b.Value.Posts, b.Value.Authors, b.Value.Latest))), true, [], false);
    }
}
