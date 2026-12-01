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
        actors => $"PostStreamsBy:{actors.Count}",
        () => "ModerationSubjects",
        (board, subjects, limit) => $"BoardDiscussionOutside:{subjects.Count}:{limit}",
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

    [Fact]
    public async Task SA5_TheFiveServingRoutesPlansHaveTheBasesClauseLists()
    {
        Assert.Equal(Expected.TrimEnd(), (await RecordAsync()).TrimEnd());
    }

    private const string Expected =
        """
        post
          stage 1: Aggregates:1, Keys, Heads
          stage 2: Aggregates:0, PostStreamsBy:1, SignalTarget:1, Parent:1
          stage 3: Aggregates:16, PostStreamsBy:2
        batch
          stage 1: Digest:2, Keys, Heads
          stage 2: Aggregates:1, PostStreamsBy:2, SignalTarget:2, Parent:1
          stage 3: Aggregates:14, PostStreamsBy:1
        thread
          stage 1: Aggregates:1, Keys, ThreadOf:1, Heads
          stage 2: Aggregates:1, PostStreamsBy:15, SignalTarget:41, Parent:1
          stage 3: Aggregates:25, PostStreamsBy:0
        board
          stage 1: Docs, Keys, Heads
          stage 2: Aggregates:1, PostStreamsBy:5, SignalTarget:6, Parent:1
          stage 3: Aggregates:13, PostStreamsBy:0
        accept
          stage 1: Aggregates:1, Keys
          stage 2: Aggregates:1, PostStreamsBy:1, SignalTarget:1, Parent:0
          stage 3: Aggregates:5, PostStreamsBy:1
        """;
}
