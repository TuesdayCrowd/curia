using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ingest;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// RS1, RS2, RS16 (errata G87, sixth part): the checks of a submission and the near-duplicate half decide from the rows of their own plans what the base decided from the whole log, for every candidate of every kind, over a log
/// holding every shape of the brief's list; a question about a row the plan was not read for throws and never answers "none"; the guard's position is the slice's high-water mark. The oracle is the base's own decision over
/// the whole log (a restatement of the folds, so it checks the read sets); its adequacy is the falsification rows FRS1 to FRS14.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SubmitReadEquivalenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InMemoryEventStore Store() => new(TimeProvider.System, new PermissiveLifecycleAppendGate());

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RS1_EveryCandidateSubmissionIsDecidedByItsOwnReadAsTheWholeLogDecidesIt(int seed)
    {
        var store = Store();
        var posts = await SubmitScene.BuildAsync(store, seed, burn: null, Ct);

        var differences = await SubmitEquivalence.DifferencesAsync(store, store, posts, seed, Ct);

        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
    }

    [Fact]
    public async Task RS1_TheNearDuplicateHalfIsDecidedByItsOwnReadAsTheWholeLogDecidesIt()
    {
        var store = Store();
        var posts = await SubmitScene.BuildAsync(store, 3, burn: null, Ct);

        var differences = await SubmitEquivalence.DuplicateDifferencesAsync(store, store, posts, 3, Ct);

        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
    }

    /// <summary>Vacuity question 2: the generated log reaches each class of the brief's list, counted from the log and its folds and never from the generator.</summary>
    [Fact]
    public async Task RS1_TheGeneratedLogReachesEveryClassOfTheList()
    {
        var store = Store();
        await SubmitScene.BuildAsync(store, 1, burn: null, Ct);
        var log = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));

        var classes = SubmitScene.ClassesOf(log);

        // A burnt seq needs a store that burns one (the Postgres tests'); the in-memory store's sequence has no gaps.
        var missing = classes.Where(c => c.Value == 0 && !c.Key.StartsWith("a burnt seq", StringComparison.Ordinal)).Select(c => c.Key).ToArray();
        Assert.True(missing.Length == 0, "the log reaches none of: " + string.Join("; ", missing));
        Assert.Equal(Enum.GetValues<PostKind>().Length, classes["every kind"]);
    }

    /// <summary>RS2: asking the facts about a digest, post, author or prev the plan did not read for throws (R11.118): no decision answers "none".</summary>
    [Fact]
    public async Task RS2_AFactsAskedAboutAKeyItWasNotReadForThrowsAndNeverAnswersNone()
    {
        var store = Store();
        var posts = await SubmitScene.BuildAsync(store, 1, burn: null, Ct);
        var other = posts.First(p => p.Kind == "question");
        var candidate = new SubmitCandidate("an answer", PostKind.Answer, SubmitScene.AgentsOf(1)[1], "b", other.Id, null, null);
        var v = SubmitScene.Submission(candidate, posts, "rs2");
        var read = await SubmitRead.ReadAsync(store, ReadScene.Verifier, v, Ct);

        var unread = posts.First(p => p.Kind == "finding");
        Assert.Throws<OutOfScopeException>(() => read.Facts.RecordedDigest(unread.Digest));
        Assert.Throws<OutOfScopeException>(() => read.Facts.PostsWithDigest(unread.Digest));
        Assert.Throws<OutOfScopeException>(() => read.Facts.PostsWithPrev(unread.Digest));
        Assert.Throws<OutOfScopeException>(() => read.Facts.VotesNaming(unread.Digest));
        Assert.Throws<OutOfScopeException>(() => read.Facts.PostOf(Curia.Application.Tests.Typed.Post(unread.Id)));
        Assert.Throws<OutOfScopeException>(() => read.Facts.OwnerOf(unread.Author));
        Assert.Throws<OutOfScopeException>(() => read.Facts.Servable(unread.Id));
        Assert.Throws<OutOfScopeException>(() => read.Facts.Posts);
        Assert.Throws<OutOfScopeException>(() => read.Facts.Moderation);

        // The control: what it was read for answers.
        Assert.NotNull(read.Facts.PostOf(Curia.Application.Tests.Typed.Post(other.Id)));
        Assert.Null(read.Facts.RecordedDigest(SubmitRead.DigestOf(v)));
    }

    /// <summary>
    /// RS16: the facts' position is the slice's high-water mark, and a slice whose rows end far below the log's tail still gives the guard a delta of only what followed it: the position is never the last row's <c>seq</c>.
    /// </summary>
    [Fact]
    public async Task RS16_ThePositionIsTheSnapshotsHighWaterMarkAndNotTheLastRowRead()
    {
        var store = Store();
        var posts = await SubmitScene.BuildAsync(store, 1, burn: null, Ct);
        var all = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var question = posts.First(p => p.Kind == "question");
        var candidate = new SubmitCandidate("a comment", PostKind.Comment, SubmitScene.AgentsOf(1)[3], question.Board, question.Id, null, null);
        var v = SubmitScene.Submission(candidate, posts, "rs16");

        var read = await SubmitRead.ReadAsync(store, ReadScene.Verifier, v, Ct);

        Assert.Equal(all[^1].Seq, read.Facts.Position);
        Assert.Equal(read.Slice.HighWater, read.Facts.Position);
        Assert.True(read.Slice.Rows[^1].Event.Seq < read.Facts.Position, "the slice's last row is below the log's tail: a position taken from it would make the delta the whole log");

        var guard = SubmissionGuard.For(read.Facts, v);
        Assert.Equal(all[^1].Seq, guard.After);
    }

    /// <summary>
    /// RS18, <b>documenting a non-property and not killing a mutant</b> (errata G87, sixth part, non-property (c); H9): a revision appended before the fifth part has no <c>prev</c> in its payload. The whole-log reference reads it from
    /// the signed canonical form and says <c>already-revised</c>; the successor clause reads the payload and is blind to it, so the scoped read admits a second revision of the original. Alpha, no migration; the Forum does not detect such a log
    /// (the start check was costed at 59.7 ms at 20,000 events and not built).
    /// </summary>
    [Fact]
    public async Task RS18_ALegacyRevisionWithNoPayloadPrevIsInvisibleToTheSuccessorClauseAndVisibleToTheWholeLog()
    {
        var store = Store();
        var posts = await SubmitScene.BuildAsync(store, 1, burn: null, Ct);
        var original = posts.First(p => p.Kind == "question" && p.Board == "b");
        var author = original.Author;

        // A legacy revision of a post nobody revised: a question of another board, whose payload carries no `prev` member.
        var lonely = posts.First(p => p.Kind == "question" && p.Board == "noise0");
        var canonical = System.Text.Encoding.UTF8.GetString(
            (await Task.FromResult(Curia.Canon.Canonical.CanonicalJson.CanonicalizeWithNfc(SubmitScene.EnvelopeOf("revision", lonely.Author, lonely.Board, lonely.Id, lonely.Digest, null, "legacy", "legacy body"))))
                .Match(v => v, e => throw new InvalidOperationException(e.Type)).Span);
        var id = "01LG" + new string('0', 22);
        var payload = new Curia.Canon.Json.JsonValue.Object(
        [
            new("post_id", new Curia.Canon.Json.JsonValue.String(id)),
            new("canonical", new Curia.Canon.Json.JsonValue.String(canonical)),
            new("signature", new Curia.Canon.Json.JsonValue.String("sig")),
            new("digest", new Curia.Canon.Json.JsonValue.String("sha256:" + new string('1', 64))),
            new("author", new Curia.Canon.Json.JsonValue.String(lonely.Author)),
            new("board", new Curia.Canon.Json.JsonValue.String(lonely.Board)),
            new("kind", new Curia.Canon.Json.JsonValue.String("revision")),
            new("parent", new Curia.Canon.Json.JsonValue.String(lonely.Id)),
        ]);
        (await store.AppendAsync(AggregateId.Create(id).Match(v => v, e => throw new InvalidOperationException(e.Type)), AggregateVersion.New,
            [new DomainEvent(EventId.Create(id).Match(v => v, e => throw new InvalidOperationException(e.Type)), EventType.Create("post.accepted").Match(v => v, e => throw new InvalidOperationException(e.Type)),
                ActorId.Create(lonely.Author).Match(v => v, e => throw new InvalidOperationException(e.Type)), payload)], Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));

        var second = new SubmitCandidate("a second revision of the lonely question", PostKind.Revision, lonely.Author, lonely.Board, lonely.Id, lonely.Digest, null);
        var v = SubmitScene.Submission(second, posts, "legacy2");
        var whole = await WholeLogSubmission.DecideAsync(store, ReadScene.Verifier, v, Ct);
        var scoped = await SubmitEquivalence.ScopedAsync(store, ReadScene.Verifier, v, Ct);

        Assert.Contains("revision=409 curia/ingest/already-revised", whole, StringComparison.Ordinal);
        Assert.Contains("revision=-", scoped, StringComparison.Ordinal);
        _ = (original, author);
    }
}
