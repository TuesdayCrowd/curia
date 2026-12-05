using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Tests.InMemory;
using Curia.Application.Tests.Credentials;
using Curia.Tests.Shared;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// SA5 (S2, amendment 1): the clause lists of the five serving routes' plans are the base's, stage by stage, so the seed filter <see cref="ServedPageRead"/> grew for the search route moved nothing for them. The lists
/// are recorded as kind and count per clause over the page scene of seed 1 (the counts are what a route's reads are made of; the equivalence suites of PR-5 hold the rows themselves) and the expected text was recorded on
/// the base, the tip of <c>class-c-write-path</c>, before the filter was written.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedPageClauseListsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Recorder(InMemoryEventStore inner) : IPositionedEventReader
    {
        public List<string> Lines { get; } = [];

        public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
        {
            var wrapped = plan.Stages.Select((stage, i) => (Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>)(rows =>
            {
                var clauses = stage(rows);
                Lines.Add($"stage {i + 1}: " + string.Join(", ", clauses.Select(Describe)));
                return clauses;
            })).ToArray();
            var rewritten = ReadPlan.Staged(wrapped);
            return ((IPositionedEventReader)inner).ReadAsync(plan.WantsActa ? rewritten.WithActa(plan.ActaRendered!) : rewritten, cancellationToken);
        }
    }

    private static string Describe(ReadClause clause) => clause.Match(
        ids => $"Aggregates:{ids.Count}",
        () => "Keys",
        actors => $"PostsBy:{actors.Count}",
        _ => "AcceptancesBy",
        (member, values) => $"{member}:{values.Count}",
        ids => $"Entries:{ids.Count}",
        () => "LegacyFlags",
        _ => "LifecycleNaming",
        roots => $"ThreadOf:{roots.Count}",
        () => "Heads",
        ids => $"CorrectionsOf:{ids.Count}",
        ids => $"ChainOf:{ids.Count}",
        (board, limit) => $"BoardDiscussionOutside:{limit}",
        _ => "Docs");

    /// <summary>Every route's plan over the scene, as the text it recorded.</summary>
    internal static async Task<string> RecordAsync()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var built = await ServedPageScene.BuildAsync(store, 1, burn: null, Ct).ConfigureAwait(false);
        var verifier = ReadScene.Verifier;
        var answer = built.Posts.First(p => p.Kind == "answer");
        var question = built.Posts.First(p => p.Id == built.Question);
        var recorder = new Recorder(store);
        var text = new List<string>();

        async Task Route(string name, Func<Task> run)
        {
            recorder.Lines.Clear();
            await run().ConfigureAwait(false);
            text.Add(name);
            text.AddRange(recorder.Lines.Select(l => "  " + l));
        }

        await Route("post", () => ServedPageRead.OfPostAsync(recorder, verifier, Require(PostId.Parse(built.Question, "post_id")), withActa: true, Ct)).ConfigureAwait(false);
        await Route("batch", () => ServedPageRead.OfDigestsAsync(recorder, verifier, [question.Digest, answer.Digest], Ct)).ConfigureAwait(false);
        await Route("thread", () => ServedPageRead.OfThreadAsync(recorder, verifier, Require(PostId.Parse(built.Question, "root")), Ct)).ConfigureAwait(false);
        await Route("board", () => ServedPageRead.OfBoardPageAsync(recorder, verifier, SearchEquivalence.Rules, Require(BoardName.Parse("b")), null, 0, 5, Ct)).ConfigureAwait(false);
        await Route("accept", () => ServedPageRead.OfAnswerAsync(recorder, verifier, Require(PostId.Parse(answer.Id, "answer")), Ct)).ConfigureAwait(false);
        return string.Join('\n', text);
    }

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException(e.Type));

    /// <summary>
    /// MOD2 (errata G103, vacuity question 3): the closed list of clause kinds is the arity of <c>ReadClause.Match</c>, and each kind has one row of <see cref="Describe"/>. One sample clause per kind is built through the public
    /// factories; the count of samples must equal the arity (a kind added to or removed from <c>Match</c> without a sample fails here, in either direction) and each sample must land on its own row (a row shared by two samples, or a kind
    /// described as nothing, fails). The dead clause had a row, so a list held by rows alone stayed green with it present; this one is red on a tree where the arity is not the fourteen kinds the samples name.
    /// </summary>
    [Fact]
    public void MOD2_EveryClauseKindHasOneSampleAndOneDescribeRowAndTheArityIsTheirCount()
    {
        ReadClause[] samples =
        [
            ReadClause.Aggregates(["a"]),
            ReadClause.Keys(),
            ReadClause.PostsBy("a"),
            ReadClause.AcceptancesBy("a"),
            ReadClause.PostsWithDigest(["d"]),
            ReadClause.Entries(["e"]),
            ReadClause.LegacyFlags(),
            ReadClause.LifecycleNaming("k"),
            ReadClause.ThreadOf(["r"]),
            ReadClause.Heads(),
            ReadClause.CorrectionsOf(["c"]),
            ReadClause.ChainOf(["c"]),
            ReadClause.BoardDiscussionOutside("b", 1),
            ReadClause.BoardTally(SearchEquivalence.Rules, null),
        ];

        var arity = typeof(ReadClause).GetMethod("Match")!.GetParameters().Length;
        Assert.Equal(arity, samples.Length);

        var rows = samples.Select(Describe).ToArray();
        Assert.All(rows, row => Assert.False(string.IsNullOrWhiteSpace(row)));
        Assert.Equal(rows.Length, rows.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task SA5_TheFiveServingRoutesPlansHaveTheClauseListsTheBriefDerivesFromWhatEachMemberNeeds()
    {
        // Each expected line carries the reason it is what it is, after " # ": the text compared is the recorded list, so a reason is a claim about a line and not a restatement of it (vacuity question 4).
        var expected = string.Join('\n', Expected.TrimEnd().Split('\n').Select(l => l.Contains(" # ", StringComparison.Ordinal) ? l[..l.IndexOf(" # ", StringComparison.Ordinal)] : l));
        Assert.Equal(expected, (await RecordAsync()).TrimEnd());
    }

    /// <summary>
    /// The lists of errata G93 (brief "a page reads what it renders", section 1.3), recorded on the tree that has them and then justified line by line from the table of what each served member needs (1.1).
    /// Stage 2 is the same shape for every route: the seeds' own streams; the thread roots of the answers among them; the signals on their digests; the answers to their questions; the corrections of the seeds and of the
    /// questions the answers are attached to; the chain of each revision among them. Stage 3 reads what those named. The counts are those of the page scene of seed 1 (the rows themselves are held by the equivalence suites).
    /// </summary>
    private const string Expected =
        """
        post
          stage 1: Aggregates:1, Keys, Heads # an id names the post; the published keys decide each author's key status; the heads decide the page's proofs
          stage 2: Aggregates:1, Aggregates:0, SignalTarget:1, Parent:1, CorrectionsOf:1, ChainOf:0 # the seed's stream (moderation, acceptances); no answer, so no thread root; its signals (R8.57); its answers (R9.69); its corrections (superseded_by); it is no revision, so no chain
          stage 3: Aggregates:15, CorrectionsOf:1, ChainOf:1 # the streams of the answers and signal posts (not of the corrections and chain stage 2 read whole), the authors' lifecycles, the accepted answer; the accepted answer's corrections (R9.41); the accepted answer's chain (it is a revision)
        batch
          stage 1: Digest:2, Keys, Heads # the digests name the posts, whether served or not
          stage 2: Aggregates:2, Aggregates:1, SignalTarget:2, Parent:1, CorrectionsOf:2, ChainOf:0 # every seed's stream and corrections, served or not, because successors are decided before the serving checks (R9.10)
          stage 3: Aggregates:13, CorrectionsOf:1, ChainOf:1 # as the post route; no seed is a revision, so no original whose successors decide a fork
        thread
          stage 1: Aggregates:1, Keys, ThreadOf:1, Heads # the root and its closure by parent and by correction (R9.48)
          stage 2: Aggregates:41, Aggregates:1, SignalTarget:41, Parent:1, CorrectionsOf:41, ChainOf:14 # a stream, a signal lookup and a corrections lookup for each of the 41 members; the chain of each of the 14 revisions among them (placement, R8.75)
          stage 3: Aggregates:19, CorrectionsOf:1, ChainOf:1 # the accepted answer's corrections and chain; no member's original lies outside the closure
        board
          stage 1: Docs, Keys, Heads # the docs index chooses the candidates
          stage 2: Aggregates:6, Aggregates:1, SignalTarget:6, Parent:1, CorrectionsOf:6, ChainOf:0 # the six candidates of the page, and no other post of any author
          stage 3: Aggregates:12, CorrectionsOf:1, ChainOf:1 # the context authors' lifecycles (errata G92), the accepted answer's corrections and chain
        accept
          stage 1: Aggregates:1, Keys # the answer's stream and the keys; no proofs are served
          stage 2: Aggregates:1, Aggregates:1, SignalTarget:1, Parent:0, CorrectionsOf:2, ChainOf:0 # the answer and the question it is attached to, with their corrections (R9.71's order of the question's first revision)
          stage 3: Aggregates:4, CorrectionsOf:1, ChainOf:1 # the thread root's acceptance, the accepted answer's corrections and chain
        """;
}
