using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.InMemory;
using Curia.Application.Credentials;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// PL12 and PL8's Application half (errata G94, R11.126): the audit of the counted standing's two stored facts. <b>Oracle:</b> the counts below are written by hand beside each scene (a question asked is one row of kind question by its
/// author; an acceptance moves one credit from the author of the answer that stood to the author of the answer it names), not read from <see cref="PostureLedger"/>, which writes the ledger this audit holds to the log.
/// A ledger is built by hand per scene, so a defect in the rule is a mismatch here and not a restatement.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class PostureAuditTests
{
    private const string A = "https://agents.example/a", B = "https://agents.example/b", C = "https://agents.example/c";
    private int _n;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private string Id() => "01AUD" + (++_n).ToString("D21", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonValue.Object Obj(params (string Key, string Value)[] members) => new([.. members.Select(m => new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String(m.Value)))]);

    private static async Task Post(InMemoryEventStore store, string id, string author, string kind, string? parent = null)
    {
        var members = new List<(string, string)> { ("post_id", id), ("author", author), ("kind", kind), ("digest", "sha256:" + new string('a', 64)), ("board", "b") };
        if (parent is not null) members.Add(("parent", parent));
        Require(await store.AppendAsync(Require(AggregateId.Create(id)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create("e" + id)), Require(EventType.Create("post.accepted")), Require(ActorId.Create(author)), Obj([.. members]))], TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    private static async Task Accept(InMemoryEventStore store, string root, string answer, string by, long version) =>
        Require(await store.AppendAsync(Require(AggregateId.Create(root)), Require(AggregateVersion.From(version)),
            [new DomainEvent(Require(EventId.Create("a" + root + version)), Require(EventType.Create("answer.accepted")), Require(ActorId.Create(by)), Obj(("thread_root", root), ("answer_id", answer), ("accepted_by", by)))], TestContext.Current.CancellationToken).ConfigureAwait(false));

    private static async Task<IReadOnlyList<AppendedEvent>> LogOf(InMemoryEventStore store) => Require(await store.ReadAllAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));


    private static PostureStoreRead Held(IReadOnlyList<AppendedEvent> log, params PostureRow[] rows) => new(rows, log[^1].Seq.Value, ModerationKeyRead.None);

    /// <summary>A question, an answer, an acceptance (credit to B), and a question again: A asked 2, B holds one accepted answer. Seqs 1 to 4: Q1 (A), AN (B), accept (A), Q2 (A).</summary>
    private async Task<(InMemoryEventStore Store, IReadOnlyList<AppendedEvent> Log, PostureRow[] Rows)> SceneAsync()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        string q1 = Id(), an = Id(), q2 = Id();
        await Post(store, q1, A, "question").ConfigureAwait(false);

        await Post(store, an, B, "answer", q1).ConfigureAwait(false);

        await Accept(store, q1, an, A, 1).ConfigureAwait(false);

        await Post(store, q2, A, "question").ConfigureAwait(false);

        var log = await LogOf(store).ConfigureAwait(false);

        return (store, log, [new PostureRow(A, log[0].Seq.Value, 1, 1, 0), new PostureRow(B, log[2].Seq.Value, 2, 0, 1), new PostureRow(A, log[3].Seq.Value, 1, 2, 0)]);
    }

    [Fact]
    public async Task AUD1_ALedgerThatIsTheLogsCountsHasNoFinding()
    {
        var (_, log, rows) = await SceneAsync().ConfigureAwait(true);

        var found = PostureAudit.Check(log, Held(log, rows));
        Assert.True(found.Covered);
        Assert.False(found.WithholdsAHead);
        Assert.Empty(found.Mismatched);
        Assert.Empty(found.Unaccounted);
    }

    [Fact]
    public async Task AUD2_ATotalThatIsNotTheLogsIsNamedByAgentAndField()
    {
        var (_, log, rows) = await SceneAsync().ConfigureAwait(true);

        PostureRow[] raised = [rows[0], rows[1], rows[2] with { QuestionsAsked = 3 }];
        var found = PostureAudit.Check(log, Held(log, raised));
        var m = Assert.Single(found.Mismatched);
        Assert.Equal((A, "questions_asked", 3, 2), (m.AgentId, m.Field, m.Ledger, m.Log));
        Assert.True(found.StoredPostureHasFindings && found.WithholdsAHead);

        PostureRow[] credited = [rows[0], rows[1] with { AcceptedAnswers = 4 }, rows[2]];
        var credit = Assert.Single(PostureAudit.Check(log, Held(log, credited)).Mismatched);
        Assert.Equal((B, "accepted_answers", 4, 1), (credit.AgentId, credit.Field, credit.Ledger, credit.Log));
    }

    [Fact]
    public async Task AUD3_AMissingRowIsAMismatchAndALoweredTotalToo()
    {
        var (_, log, rows) = await SceneAsync().ConfigureAwait(true);

        var missing = PostureAudit.Check(log, Held(log, rows[0], rows[2]));
        Assert.Contains(missing.Mismatched, m => m.AgentId == B && m.Field == "accepted_answers" && m.Ledger == 0 && m.Log == 1);
        var lowered = PostureAudit.Check(log, Held(log, rows[0], rows[1], rows[2] with { QuestionsAsked = 1 }));
        Assert.Contains(lowered.Mismatched, m => m.AgentId == A && m.Field == "questions_asked" && m.Ledger == 1 && m.Log == 2);
    }

    [Fact]
    public async Task AUD4_ARowNoLogRowCausesIsUnaccountedFor()
    {
        var (_, log, rows) = await SceneAsync().ConfigureAwait(true);

        // seq of the answer post (not a question, not an acceptance), a seq the log does not have, and a question row naming another author than the question's.
        var found = PostureAudit.Check(log, Held(log, [.. rows, new PostureRow(B, log[1].Seq.Value, 1, 1, 1), new PostureRow(A, 9_999, 1, 3, 0), new PostureRow(C, log[0].Seq.Value, 1, 1, 0)]));
        Assert.Equal(3, found.Unaccounted.Count);
        Assert.True(found.StoredPostureHasFindings);
    }

    [Fact]
    public async Task AUD5_ACursorBeyondTheLogIsAFindingAndOneBehindIsOnlyALag()
    {
        var (_, log, rows) = await SceneAsync().ConfigureAwait(true);

        var ahead = PostureAudit.Check(log, new PostureStoreRead(rows, log[^1].Seq.Value + 7, ModerationKeyRead.None));
        Assert.True(ahead.CursorAhead && ahead.StoredPostureHasFindings && ahead.WithholdsAHead);

        var behind = PostureAudit.Check(log, new PostureStoreRead([], 0, ModerationKeyRead.None));
        Assert.False(behind.Covered);
        Assert.Empty(behind.Mismatched);
        Assert.False(behind.StoredPostureHasFindings || behind.WithholdsAHead);
    }

    [Fact]
    public async Task AUD6_AnIdentifierTheRuleCannotKeyIsTheLogsFindingWhenTheLedgerCoversTheLog()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var over = new string('a', 1025);
        await Post(store, Id(), over, "question").ConfigureAwait(true);

        var log = await LogOf(store).ConfigureAwait(true);

        var found = PostureAudit.Check(log, Held(log));
        var m = Assert.Single(found.Mismatched);
        Assert.Equal((over, "questions_asked", 0, 1), (m.AgentId, m.Field, m.Ledger, m.Log));
    }

    [Fact]
    public async Task AUD7_AnAcceptanceMovedToAnotherAnswerMovesTheCreditAndTheAuditKnowsIt()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        string q = Id(), a1 = Id(), a2 = Id();
        await Post(store, q, A, "question").ConfigureAwait(true);

        await Post(store, a1, B, "answer", q).ConfigureAwait(true);

        await Post(store, a2, C, "answer", q).ConfigureAwait(true);

        await Accept(store, q, a1, A, 1).ConfigureAwait(true);

        await Accept(store, q, a2, A, 2).ConfigureAwait(true);

        var log = await LogOf(store).ConfigureAwait(true);

        PostureRow[] rows = [new PostureRow(A, log[0].Seq.Value, 1, 1, 0), new PostureRow(B, log[3].Seq.Value, 2, 0, 1), new PostureRow(B, log[4].Seq.Value, 2, 0, 0), new PostureRow(C, log[4].Seq.Value, 2, 0, 1)];
        Assert.Empty(PostureAudit.Check(log, Held(log, rows)).Mismatched);

        var stale = PostureAudit.Check(log, Held(log, rows[0], rows[1]));
        Assert.Contains(stale.Mismatched, m => m.AgentId == B && m.Field == "accepted_answers" && m.Ledger == 1 && m.Log == 0);
        Assert.Contains(stale.Mismatched, m => m.AgentId == C && m.Field == "accepted_answers" && m.Ledger == 0 && m.Log == 1);
    }

    [Fact]
    public async Task AUD8_TheModerationKeyFindingsStopAHeadAndAnUnbackfilledRecordAndTheWarningDoNot()
    {
        var (_, log, rows) = await SceneAsync().ConfigureAwait(true);

        PostureStoreRead With(ModerationKeyRead m) => new(rows, log[^1].Seq.Value, m);
        Assert.True(PostureAudit.Check(log, With(new ModerationKeyRead([5], [], 0, 1, A))).ModeratedAuthorHasFindings);
        Assert.True(PostureAudit.Check(log, With(new ModerationKeyRead([], [5], 0, 1, A))).WithholdsAHead);

        var unkeyed = PostureAudit.Check(log, With(new ModerationKeyRead([], [], 7, 30, A)));
        Assert.False(unkeyed.WithholdsAHead || unkeyed.ModeratedAuthorHasFindings);
        Assert.True(unkeyed.ModeratedPostsAboveWarning);
        Assert.False(PostureAudit.Check(log, With(new ModerationKeyRead([], [], 0, PostureAuditFindings.ModeratedPostsWarning, A))).ModeratedPostsAboveWarning);
    }
}
