using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Search;
using Curia.Domain.Verification;

namespace Curia.Application.Tests.Reads;

/// <summary>One list of boards the equivalence runs: the cursor's bound (null for a first page) and the board filter.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record BoardsSpec(string Name, long? Bound, string? Board, string? NameAfter = null, int Limit = 100);

/// <summary>One inbox the equivalence runs: the reader and the request as the route builds it; <see cref="BetweenPages"/> runs once after the first page.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record InboxSpec(string Name, string Reader, string? Board = null, IReadOnlyList<string>? Tags = null, int Limit = 25, Func<Task>? BetweenPages = null);

/// <summary>What an equivalence run compared, so a green run that compared nothing is not read as a pass.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed class ClassCTally
{
    public int Reads { get; set; }

    public int Boards { get; set; }

    public int Bounded { get; set; }

    public int Pages { get; set; }

    public int Hits { get; set; }

    public int Cursors { get; set; }

    public int Unmatched { get; set; }

    public int Disputed { get; set; }

    public int Counted { get; set; }

    /// <summary>Reads the not-stated mode answered (errata G94, fourth part): a green run that never left the stated mode proves nothing about the cut.</summary>
    public int NotStated { get; set; }
}

/// <summary>
/// RL1 (errata G87, seventh part, H8(d)): the list of boards and the inbox of the plan equal the base's, for a generated log whose every class is counted from its own rows. The oracle is the base's own code over the whole log,
/// moved into the test project when the routes stopped reading it: <see cref="NamedFilters.ServedBoards"/> over <c>PostProjector.Fold(corpus)</c> and <see cref="InboxSelector.SelectHonoured"/> with <see cref="LexicalSearch"/> over
/// <see cref="VerifiedLog"/>. The read is held to it for every cursor bound and board, and for every reader, board and tag set through every page, over whichever reader is passed (the reference reader or the database).
/// What this holds the plan to is the read sets and the SQL; the folds both sides call are held by their own tests.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class ClassCEquivalence
{
    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    /// <summary>The boards the base's route listed over the log as of <paramref name="bound"/> (null: as it stands), under the filter, with the bound it fixed.</summary>
    public static (ImmutableArray<BoardRow> Rows, long Bound, long Newest) BoardsOracle(IReadOnlyList<AppendedEvent> all, LifecycleVerifier verifier, long? bound, string? board)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(verifier);

        var newest = all.Count == 0 ? 0L : all[^1].Seq.Value;
        var fixedBound = bound ?? newest;
        var corpus = fixedBound == newest ? all : [.. all.Where(e => e.Seq.Value <= fixedBound)];
        var moderation = verifier.OfLog(corpus).Moderation();
        bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
        var served = NamedFilters.ServedBoards(PostProjector.Fold(corpus), Servable);
        return (board is null ? served : [.. served.Where(r => string.Equals(r.Board, board, StringComparison.Ordinal))], fixedBound, newest);
    }

    /// <summary>
    /// How many discussion posts under the filter carry a digest some moderation record's subject carries (errata G94, fourth part: the figure R9.90 compares with the ceiling), from the log's own rows and no statement: a record names its subject
    /// by the stream it appended to, and a twin is a post of the same digest.
    /// </summary>
    public static int NamedDiscussionDocs(IReadOnlyList<AppendedEvent> all, long bound, string? board)
    {
        var corpus = all.Where(e => e.Seq.Value <= bound).ToArray();
        var views = PostProjector.Fold(corpus);
        var subjects = corpus.Where(e => e.Event.Type.Value == "moderation.applied").Select(e => e.AggregateId.Value).ToHashSet(StringComparer.Ordinal);
        var digests = views.Where(v => subjects.Contains(v.PostId)).Select(v => v.Digest).ToHashSet(StringComparer.Ordinal);
        return views.Count(v => PostKinds.TryParse(v.Kind, out var kind) && PostKinds.IsDiscussion(kind) && digests.Contains(v.Digest) && (board is null || string.Equals(v.Board, board, StringComparison.Ordinal)));
    }

    private static string DescribeNames(IEnumerable<string> names, bool more) => string.Join("\n", names) + $"\nmore={more}";

    private static string Describe(IEnumerable<BoardRow> rows) =>
        string.Join("\n", rows.Select(r => $"{r.Board}|{r.Posts}|{r.Authors}|{r.LatestPostAt}"));

    /// <summary>Every difference between the oracle and the plan over <paramref name="reader"/> for each spec. Empty means equal.</summary>
    public static async Task<IReadOnlyList<string>> BoardDifferencesAsync(IPositionedEventReader reader, IEventReader wholeReader, IReadOnlyList<BoardsSpec> specs, CancellationToken ct, string label = "", ClassCTally? tally = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(wholeReader);
        ArgumentNullException.ThrowIfNull(specs);

        var verifier = ReadScene.Verifier;
        var all = Require(await wholeReader.ReadAllAsync(ct).ConfigureAwait(false));
        var found = new List<string>();
        foreach (var spec in specs)
        {
            var (rows, bound, newest) = BoardsOracle(all, verifier, spec.Bound, spec.Board);
            var read = await BoardsRead.ReadAsync(reader, verifier, SearchEquivalence.Rules, spec.Bound, spec.Board, spec.NameAfter, spec.Limit, ct).ConfigureAwait(false);
            var expectedHighWater = all.Where(e => e.Seq.Value <= bound).Select(e => e.Seq.Value).DefaultIfEmpty(0).Max();

            // The mode is the oracle's own count of the named docs against the one published figure: stated, the counts and the order are the base's; not stated, the names (code-point order, after the name cursor, at most the limit) and whether more follow.
            var oracleStated = NamedDiscussionDocs(all, bound, spec.Board) <= CountedReads.NamedDocCountCeiling;
            string oracleBody, readBody;
            if (oracleStated)
            {
                oracleBody = Describe(rows);
                readBody = read.CountsStated ? Describe(read.Rows) : "NOT STATED (the read did not state its counts)";
            }
            else
            {
                var names = rows.Select(r => r.Board).Where(b => spec.NameAfter is null || CountedReads.CompareCodePoints(b, spec.NameAfter) > 0)
                    .OrderBy(b => b, Comparer<string>.Create(CountedReads.CompareCodePoints)).ToArray();
                oracleBody = "NOT STATED\n" + DescribeNames(names.Take(spec.Limit), names.Length > spec.Limit);
                readBody = read.CountsStated ? "STATED (the read stated its counts)" : "NOT STATED\n" + DescribeNames(read.Names, read.More);
            }

            var oracleText = $"bound={bound} high={expectedHighWater} newest={newest}\n" + oracleBody;
            var readText = $"bound={spec.Bound ?? read.HighWater} high={read.HighWater} newest={read.Slice.Newest.Value}\n" + readBody;
            if (!string.Equals(oracleText, readText, StringComparison.Ordinal))
            {
                found.Add($"{label}{spec.Name}:\n--- oracle\n{oracleText}\n--- read\n{readText}");
                continue;
            }

            if (tally is not null)
            {
                tally.Reads++;
                tally.Boards += rows.Length;
                if (!oracleStated) tally.NotStated++;
                if (spec.Bound is { } b && b < newest) tally.Bounded++;
            }
        }

        return found;
    }

    private sealed record Whole(
        VerifiedLog Verified, ImmutableArray<PostView> Views, Dictionary<string, PostView> ById, Func<string, bool> Servable, ImmutableDictionary<string, AgentStanding> Standings, DisputedPosts Disputed,
        VerificationFold Verification, CorrectionIndex Corrections, AcceptedAnswerIndex Accepted, ActaLog? Acta);

    private static Whole TakeWhole(IReadOnlyList<AppendedEvent> all, LifecycleVerifier verifier)
    {
        var whole = verifier.OfLog(all);
        var views = PostProjector.Fold(all);
        var moderation = whole.Moderation();
        bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
        var standings = whole.Standings();
        var disputed = DisputedPosts.Fold(whole, views);
        var verification = VerificationProjector.Fold(views, standings, Servable, disputed);
        return new Whole(whole, views, views.ToDictionary(p => p.PostId, StringComparer.Ordinal), Servable, standings, disputed, verification, CorrectionIndex.Fold(views, Servable), AcceptedAnswerIndex.Fold(all, views, Servable), ActaLog.Fold(all).Match<ActaLog?>(a => a, _ => null));
    }

    private static string DescribePage(IEnumerable<string> hits, string? next, int? matching, int? mine, int? answered, IEnumerable<string> unmatched) =>
        $"next={next ?? "-"} matching={matching?.ToString(CultureInfo.InvariantCulture) ?? "NOT STATED"} mine={mine?.ToString(CultureInfo.InvariantCulture) ?? "NOT STATED"} answered={answered?.ToString(CultureInfo.InvariantCulture) ?? "NOT STATED"} unmatched={string.Join(",", unmatched)}" + string.Concat(hits.Select(h => "\n  " + h));

    /// <summary>
    /// How many unresolved question docs the filters select carry a digest some moderation record's subject carries (the figure R9.89 compares with the ceiling), from the log's own rows: own and answered ones included, a restored one included,
    /// and a withheld one counted as any other (it is the named docs the request would have to decide).
    /// </summary>
    public static int NamedQuestionDocs(IReadOnlyList<AppendedEvent> all, string? board, ImmutableArray<string> tags)
    {
        var query = new LexicalQuery(Board: board, Tags: tags);
        var resolved = AcceptanceProjector.Fold(all).Keys.ToHashSet(StringComparer.Ordinal);
        var posts = all.Select(SearchProjector.TryRead).OfType<SearchablePost>().ToArray();
        var subjects = all.Where(e => e.Event.Type.Value == "moderation.applied").Select(e => e.AggregateId.Value).ToHashSet(StringComparer.Ordinal);
        var digests = posts.Where(p => subjects.Contains(p.PostId)).Select(p => p.Digest).ToHashSet(StringComparer.Ordinal);
        return posts.Count(p => p.Kind == PostKind.Question && !resolved.Contains(p.PostId) && digests.Contains(p.Digest) && LexicalSearch.Matches(p, query));
    }

    /// <summary>Every difference between the oracle and the plan over <paramref name="reader"/> for each spec, through every page. Empty means equal.</summary>
    public static async Task<IReadOnlyList<string>> InboxDifferencesAsync(IPositionedEventReader reader, IEventReader wholeReader, IReadOnlyList<InboxSpec> specs, CancellationToken ct, string label = "", ClassCTally? tally = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(wholeReader);
        ArgumentNullException.ThrowIfNull(specs);

        var verifier = ReadScene.Verifier;
        var found = new List<string>();
        foreach (var spec in specs)
        {
            var agent = Require(AgentId.Parse(spec.Reader));
            var tags = spec.Tags is null ? ImmutableArray<string>.Empty : [.. spec.Tags];
            SearchCursor? oracleCursor = null;
            SearchCursor? readCursor = null;
            for (var pageNumber = 0; pageNumber < 40; pageNumber++)
            {
                var all = Require(await wholeReader.ReadAllAsync(ct).ConfigureAwait(false));
                var w = TakeWhole(all, verifier);

                // The base's route over the whole log.
                var inbox = InboxSelector.SelectHonoured(w.Verified, agent);
                var oracleQuery = new LexicalQuery(Board: spec.Board, Tags: tags, Cursor: oracleCursor, Limit: spec.Limit);
                var matching = inbox.Matching.Where(p => LexicalSearch.Matches(p, oracleQuery)).ToArray();
                var oracleMine = matching.Count(p => string.Equals(p.Author, spec.Reader, StringComparison.Ordinal));
                var oracleAnswered = inbox.Answered.Count(p => LexicalSearch.Matches(p, oracleQuery));
                var oracleHits = LexicalSearch.Search(inbox.Open, oracleQuery);
                var oracleStated = NamedQuestionDocs(all, spec.Board, tags) <= CountedReads.NamedDocCountCeiling;
                var oracleText = DescribePage(
                    oracleHits.Select(h => ServedPageScene.Describe(w.ById[h.Post.PostId], w.Servable, w.Standings, w.Disputed, w.Verification, w.Corrections, w.Accepted, w.Acta, null)),
                    LexicalSearch.NextCursor(oracleHits, spec.Limit)?.Encode(), oracleStated ? matching.Length : null, oracleStated ? oracleMine : null, oracleStated ? oracleAnswered : null, NamedFilters.Unmatched(w.Views, w.Servable, spec.Board, null));

                // The plan: the reader's own read set first (class A), then the selection.
                var read = await InboxRead.ReadAsync(reader, verifier, SearchEquivalence.Rules, agent, spec.Board, tags, readCursor, spec.Limit, ct).ConfigureAwait(false);
                var readText = DescribePage(
                    read.Hits.Select(h => ServedPageScene.Describe(read.ViewOf(h.Post.PostId), read.Servable, read.Standings, read.Disputed, read.Verification, read.Corrections, read.Accepted, read.Acta, null)),
                    read.Next?.Encode(), read.Matching, read.Mine, read.AnsweredCount, read.Unmatched());

                if (!string.Equals(oracleText, readText, StringComparison.Ordinal))
                {
                    found.Add($"{label}{spec.Name} page {pageNumber}:\n--- oracle\n{oracleText}\n--- read\n{readText}");
                    break;
                }

                if (tally is not null)
                {
                    tally.Pages++;
                    tally.Hits += read.Hits.Length;
                    tally.Unmatched += read.Unmatched().Length;
                    tally.Cursors += read.Next is null ? 0 : 1;
                    tally.Counted += read.Matching ?? 0;
                    if (!read.CountsStated) tally.NotStated++;
                    tally.Disputed += read.Hits.Count(h => read.Disputed.IsDisputed(read.ViewOf(h.Post.PostId)));
                }

                if (pageNumber == 0 && spec.BetweenPages is { } between) await between().ConfigureAwait(false);
                oracleCursor = LexicalSearch.NextCursor(oracleHits, spec.Limit);
                readCursor = read.Next;
                if (oracleCursor is null) break;
            }
        }

        return found;
    }

    /// <summary>The cursor bounds of a log: its newest event, every row of a kind that moves a decision (a moderation record, an acceptance, a key act) and the rows either side of it, a gap in <c>seq</c>, and evenly spaced rows besides.</summary>
    public static IReadOnlyList<long?> BoundsOf(IReadOnlyList<AppendedEvent> all)
    {
        ArgumentNullException.ThrowIfNull(all);

        var seqs = new SortedSet<long>();
        for (var i = 0; i < all.Count; i += Math.Max(1, all.Count / 25)) seqs.Add(all[i].Seq.Value);
        for (var i = 0; i < all.Count; i++)
        {
            var type = all[i].Event.Type.Value;
            var gap = i > 0 && all[i].Seq.Value > all[i - 1].Seq.Value + 1;
            if (type is "moderation.applied" or "agent.key-compromised" or "log.declaration-key" or "answer.accepted" || gap)
            {
                seqs.Add(all[i].Seq.Value - 1);
                seqs.Add(all[i].Seq.Value);
                seqs.Add(all[i].Seq.Value + 1);
            }
        }

        seqs.Add(0);
        seqs.Add(all.Count == 0 ? 0 : all[^1].Seq.Value);
        var picked = seqs.Where(s => s >= 0).ToList();

        // Thin the list to a number a run can afford while keeping every row that moves a decision.
        return [null, .. picked.Where((_, i) => i % Math.Max(1, picked.Count / 160) == 0).Select(s => (long?)s)];
    }

    /// <summary>The string a test prints for a cursor bound.</summary>
    public static string BoundText(long? bound) => bound?.ToString(CultureInfo.InvariantCulture) ?? "now";

    internal static string Hits(IEnumerable<string> ids) => new StringBuilder().AppendJoin(",", ids).ToString();
}
