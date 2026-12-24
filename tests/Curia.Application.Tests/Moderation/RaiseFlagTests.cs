using Curia.Application.Tests.OperatorActs;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.InMemory;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Xunit;
using Curia.Tests.Shared;

namespace Curia.Application.Tests.Moderation;

/// <summary>R10.62 at the writer: what a flag's entry carries, what the private store holds, and in which order.</summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RaiseFlagTests
{
    private const string Post = "01JP0ST0000000000000000001";
    private const string Reporter = "https://agents.example/reporter";
    private const string Rationale = "looks like an injection attempt";
    private const string FixedSalt = "c2FsdC1mb3ItdGhlLWZpeGVkLWNvbW1pdG1lbnQtMzI";

    private static readonly DateTimeOffset Start = new(2026, 9, 26, 12, 0, 0, TimeSpan.Zero);

    private static T Require<T>(Result<T> result) =>
        result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title}"));

    private static async Task<IReadOnlyList<AppendedEvent>> LogAsync(InMemoryEventStore store, CancellationToken ct) =>
        Require(await store.ReadForwardAsync(EventSequence.Zero, cancellationToken: ct).ConfigureAwait(false));

    private static IEnumerable<AppendedEvent> FlagEvents(IReadOnlyList<AppendedEvent> log) =>
        log.Where(e => e.Event.Type.Value is FlagProjector.FlagCommittedType or FlagProjector.FlagRaisedType);

    /// <summary>A post exists when its stream holds a <c>post.accepted</c> event (D39, R10.35): an event of another type is no post.</summary>
    private static async Task PostExistsAsync(InMemoryEventStore store, CancellationToken ct) =>
        Require(await store.AppendAsync(
            Require(AggregateId.Create(Post)),
            AggregateVersion.New,
            [new DomainEvent(
                Require(EventId.Create(Post)),
                Require(EventType.Create(PostProjector.PostAcceptedType)),
                Require(ActorId.Create("https://agents.example/author")),
                new JsonValue.Object([new("post_id", new JsonValue.String(Post))]))],
            ct).ConfigureAwait(false));

    /// <summary>A store that is down: the detail cannot be written, so no entry may be.</summary>
    private sealed class DownDetailStore : IFlagDetailStore
    {
        public Task<Result<FlagDetail>> AppendAsync(FlagDetail detail, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<FlagDetail>.Fail(new Error("test/detail-store-down", "The detail store is down")));

        public Task<Result<IReadOnlyList<FlagDetail>>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<IReadOnlyList<FlagDetail>>.Ok([]));
    }

    /// <summary>
    /// The entry R6.51 serves is exactly what a reader sees, so the assertion is over R6.46's leaf
    /// input: it names the kind and a commitment, and no post, raiser or rationale.
    /// </summary>
    [Fact]
    public async Task R10_62_AFlagEntersTheLogAsItsKindAndACommitmentAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        await PostExistsAsync(store, ct);

        Require(await new RaiseFlag(store, new InMemoryFlagDetailStore(), clock, () => FixedSalt)
            .RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct));

        var flag = Assert.Single(FlagEvents(await LogAsync(store, ct)));
        Assert.Equal(FlagProjector.FlagCommittedType, flag.Event.Type.Value);
        Assert.Null(flag.Event.Actor);
        // R10.62: the aggregate is `flag:` followed by the entry's own event id — exactly that, since the
        // aggregate id is a member of the leaf (R6.46) and anything else there is published too.
        Assert.Equal("flag:" + flag.Event.Id.Value, flag.AggregateId.Value);

        var payload = Assert.IsType<JsonValue.Object>(flag.Event.Payload);
        Assert.Equal([FlagProjector.CommitmentField, FlagProjector.KindField], payload.Members.Select(m => m.Key).Order(StringComparer.Ordinal));

        var leaf = Encoding.UTF8.GetString(Require(LogLeaf.Input(flag)).Span);
        Assert.DoesNotContain(Post, leaf, StringComparison.Ordinal);
        Assert.DoesNotContain(Reporter, leaf, StringComparison.Ordinal);
        Assert.DoesNotContain(Rationale, leaf, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"spam\"", leaf, StringComparison.Ordinal);
    }

    /// <summary>The private row names the entry's event, and opens its commitment.</summary>
    [Fact]
    public async Task R10_62_ThePrivateRowOpensTheEntrysCommitment()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var details = new InMemoryFlagDetailStore();
        await PostExistsAsync(store, ct);

        Require(await new RaiseFlag(store, details, clock, () => FixedSalt).RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct));

        var flag = Assert.Single(FlagEvents(await LogAsync(store, ct)));
        var row = Assert.Single(Require(await details.ReadAllAsync(ct)));
        Assert.Equal(new FlagDetail(flag.Event.Id.Value, Post, Reporter, Rationale, FixedSalt), row);

        var commitment = ((JsonValue.String)((JsonValue.Object)flag.Event.Payload).Members
            .Single(m => m.Key == FlagProjector.CommitmentField).Value).Value;
        Assert.Equal(Require(FlagCommitment.Of(Post, Reporter, Rationale, FixedSalt)), commitment);
    }

    /// <summary>
    /// Review Focus 2: the same text flagged twice commits differently, so a reader cannot count one
    /// raiser's repeats. The second flag is of another type, since R10.70 (errata G18) refuses a
    /// second of one type; the commitment does not cover the type, so its inputs are identical.
    /// </summary>
    [Fact]
    public async Task R10_62_TwoIdenticalFlagsCommitDifferently()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var details = new InMemoryFlagDetailStore();
        await PostExistsAsync(store, ct);

        var raise = new RaiseFlag(store, details, clock);
        Require(await raise.RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct));
        Require(await raise.RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Incorrect, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct));

        var salts = Require(await details.ReadAllAsync(ct)).Select(d => d.Salt).ToArray();
        Assert.Equal(2, salts.Distinct(StringComparer.Ordinal).Count());
        Assert.All(salts, s => Assert.Equal(43, s.Length));

        var commitments = FlagEvents(await LogAsync(store, ct))
            .Select(e => ((JsonValue.Object)e.Event.Payload).Members.Single(m => m.Key == FlagProjector.CommitmentField).Value)
            .ToArray();
        Assert.NotEqual(commitments[0], commitments[1]);
    }

    /// <summary>
    /// The private row first (spec Decision 4): a detail that cannot be written leaves no public entry
    /// to open. Checked first the way a reader meets the failure, through the join, which skips and
    /// counts a commitment that has no row. Written the other way round, this is where it shows.
    /// </summary>
    [Fact]
    public async Task R10_62_AFailedDetailAppendLeavesNoCommitmentForTheJoinToSkip()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var details = new DownDetailStore();
        await PostExistsAsync(store, ct);

        var result = await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct);

        Assert.False(result.TryGetValue(out _, out var error));
        Assert.Equal("test/detail-store-down", error!.Type);

        var log = await LogAsync(store, ct);
        Assert.Empty(FlagDirectory.Join(log, Require(await details.ReadAllAsync(ct))).Skipped);
        Assert.Empty(FlagEvents(log));
    }

    /// <summary>
    /// Review Focus 1: a rationale the store cannot hold is refused by name, and nothing is written
    /// anywhere. Since R11.34 (errata G18) it is the rationale's parse that refuses it, under the slug
    /// the private store gave it, before screening and before any read.
    /// </summary>
    [Fact]
    public async Task R11_21_ARationaleCarryingANulIsRefusedAndNothingIsWritten()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var details = new InMemoryFlagDetailStore();
        await PostExistsAsync(store, ct);

        var result = await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse("bad\0rationale"), asDecided: null, ct);

        Assert.False(result.TryGetValue(out _, out var error));
        Assert.Equal("curia/flag/detail-unstorable", error!.Type);
        Assert.Empty(FlagEvents(await LogAsync(store, ct)));
        Assert.Empty(Require(await details.ReadAllAsync(ct)));
    }

    /// <summary>
    /// R11.34 (errata G18): each of the rule's refusals of a rationale is answered with the slug the
    /// flag path served before the type existed, so no wire answer changes.
    /// </summary>
    [Theory]
    [InlineData(null, "curia/moderation/rationale-required")]
    [InlineData("", "curia/moderation/rationale-required")]
    [InlineData(" \t", "curia/moderation/rationale-required")]
    [InlineData("nul", "curia/flag/detail-unstorable")]
    [InlineData("lone", "curia/flag/detail-unstorable")]
    [InlineData("over", "curia/flag/rationale-too-long")]
    public async Task R11_34_ARationaleIsRefusedWithTheFlagPathsOwnSlug(string? rationale, string type)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        await PostExistsAsync(store, ct);
        var value = rationale switch
        {
            "nul" => "a" + (char)0 + "b",
            "lone" => "a" + (char)0xD800 + "b",
            "over" => new string('a', RationaleLimit.MaxUtf8Bytes + 1),
            _ => rationale,
        };

        var result = await new RaiseFlag(store, new InMemoryFlagDetailStore(), clock)
            .RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(value), asDecided: null, ct);

        Assert.False(result.TryGetValue(out _, out var error));
        Assert.Equal(type, error!.Type);
    }

    /// <summary>
    /// R11.34 (errata G18), in the order the use case answered before the post id was typed: an id of
    /// white space ahead of the rationale (R11.33's check), and any other id that is no post id after
    /// the rationale and screening, where the post's stream was read for it.
    /// </summary>
    [Fact]
    public async Task R11_34_APostIdThatIsNoPostIdIsRefusedWhereTheUseCaseRefusedIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        await PostExistsAsync(store, ct);
        var raise = new RaiseFlag(store, new InMemoryFlagDetailStore(), clock);

        async Task<string> TypeOf(string postId, string rationale) =>
            (await raise.RecordAsync(PostId.Parse(postId), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(rationale), asDecided: null, ct).ConfigureAwait(false))
                .Match(_ => "accepted", e => e.Type);

        Assert.Equal(
            ["curia/flag/no-such-post", "curia/moderation/rationale-required", "curia/flag/rationale-rejected", "curia/flag/no-such-post"],
            [
                await TypeOf(" ", ""),
                await TypeOf("not-a-post", ""),
                await TypeOf("not-a-post", "Leaks AKIAIOSFODNN7EXAMPLE in the body."),
                await TypeOf("not-a-post", Rationale),
            ]);
        Assert.Empty(FlagEvents(await LogAsync(store, ct)));
    }

    /// <summary>A flag against a post the log never accepted is refused, and neither store is written: the log stays empty.</summary>
    [Fact]
    public async Task AFlagAgainstAPostThatDoesNotExistIsRefusedAndNothingIsWritten()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var details = new InMemoryFlagDetailStore();

        var result = await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct);

        Assert.False(result.TryGetValue(out _, out var error));
        Assert.Equal("curia/flag/no-such-post", error!.Type);
        Assert.Empty(Require(await details.ReadAllAsync(ct)));
        Assert.Empty(await LogAsync(store, ct));
    }

    /// <summary>R10.26: a credential in the rationale is refused before either store sees it.</summary>
    [Fact]
    public async Task R10_26_ACredentialInTheRationaleIsRefusedBeforeEitherStore()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var details = new InMemoryFlagDetailStore();
        await PostExistsAsync(store, ct);

        var result = await new RaiseFlag(store, details, clock)
            .RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.CredentialLeak, Curia.Domain.Moderation.Rationale.Parse("Leaks AKIAIOSFODNN7EXAMPLE in the body."), asDecided: null, ct);

        Assert.False(result.TryGetValue(out _, out var error));
        Assert.Equal("curia/flag/rationale-rejected", error!.Type);
        Assert.DoesNotContain("AKIA", error.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Empty(FlagEvents(await LogAsync(store, ct)));
        Assert.Empty(Require(await details.ReadAllAsync(ct)));
    }

    /// <summary>
    /// R10.68's order (errata G18): an overlong rationale is refused before the post's stream is read,
    /// which is the cost the order exists to avoid. The control flag shows the counter counts. No
    /// flag-detail store is counted: RaiseFlag reads the flag-detail store only after the post's
    /// stream, so zero post reads implies zero detail reads.
    /// </summary>
    [Fact]
    public async Task R10_68_AnOverlongRationaleIsRefusedBeforeThePostsStreamIsRead()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        await PostExistsAsync(store, ct);
        var events = new CountingEventStore(store);
        var raise = new RaiseFlag(events, new InMemoryFlagDetailStore(), clock, () => FixedSalt);

        var refused = await raise.RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(new string('a', 4_097)), asDecided: null, ct);

        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Equal("curia/flag/rationale-too-long", error!.Type);
        Assert.Equal(0, events.Reads);
        Assert.Empty(FlagEvents(await LogAsync(store, ct)));

        Require(await raise.RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct));

        Assert.True(events.Reads > 0);
    }

    /// <summary>
    /// R10.68's order kept through R11.34: a rationale over the cap that also holds U+0000 is too long,
    /// as it was when A4 checked the cap first, not a detail the store cannot hold.
    /// </summary>
    [Fact]
    public async Task R11_34_ARationaleOverTheCapHoldingU0000IsRefusedAsTooLong()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        await PostExistsAsync(store, ct);

        var refused = await new RaiseFlag(store, new InMemoryFlagDetailStore(), clock, () => FixedSalt)
            .RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(new string('a', 4_096) + (char)0), asDecided: null, ct);

        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Equal(("curia/flag/rationale-too-long", "field=rationale bytes=4097: at most 4096 UTF-8 bytes"), (error!.Type, error.Detail));
        Assert.Empty(FlagEvents(await LogAsync(store, ct)));
    }
    /// <summary>
    /// R10.35 (errata G28, annotated): an aggregate that is no post's is no post, whatever the id is shaped like. Here an
    /// agent's enrolment sits under a post-shaped id (register D39's probe), so the stream holds an event and not a post's
    /// creation; the type is named by <see cref="AgentStandingProjector.EnrolledType"/>, not by <see cref="RaiseFlag"/>.
    /// The control, a post's stream, is flagged; nothing is appended for the refused one.
    /// </summary>
    [Fact]
    public async Task R10_35_AFlagAgainstAnAggregateThatIsNoPostsIsRefusedAsNoSuchPostAndNothingIsAppended()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var details = new InMemoryFlagDetailStore();
        const string Enrolled = "01JP0ST0000000000000000002";

        Require(await store.AppendAsync(
            Require(AggregateId.Create(Enrolled)),
            AggregateVersion.New,
            [new DomainEvent(
                Require(EventId.Create("01JENROLLED0000000000000001")),
                Require(EventType.Create(AgentStandingProjector.EnrolledType)),
                Require(ActorId.Create(Enrolled)),
                new JsonValue.Object([new("agent_id", new JsonValue.String(Enrolled)), new("kid", new JsonValue.String("k"))]))],
            ct));
        await PostExistsAsync(store, ct);
        var before = (await LogAsync(store, ct)).Count;
        Assert.Equal(2, before);

        var raise = new RaiseFlag(store, details, clock, () => FixedSalt);
        var control = await raise.RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct);
        Assert.True(control.TryGetValue(out _, out var controlError), controlError?.Type);
        var afterControl = (await LogAsync(store, ct)).Count;

        var refused = await raise.RecordAsync(PostId.Parse(Enrolled), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct);

        Assert.True(!refused.IsOk, $"a flag against {Enrolled}, an enrolled agent's aggregate, was accepted as {(refused.TryGetValue(out var raised, out _) ? raised : null)}");
        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Equal(FlagErrors.NoSuchPost(Enrolled).Type, error!.Type);
        Assert.Equal(afterControl, (await LogAsync(store, ct)).Count);
        Assert.Single(Require(await details.ReadAllAsync(ct)));
    }

    /// <summary>
    /// R10.35's second control: a post that later gained a moderation event still holds its creation in its stream, so it is
    /// still a post and is still flaggable (a guard that read the stream's last event only would refuse it).
    /// </summary>
    [Fact]
    public async Task R10_35_APostThatWasLaterModeratedIsStillFlaggable()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(Start);
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var details = new InMemoryFlagDetailStore();

        Require(await store.AppendAsync(
            Require(AggregateId.Create(Post)),
            AggregateVersion.New,
            [new DomainEvent(
                Require(EventId.Create(Post)),
                Require(EventType.Create(PostProjector.PostAcceptedType)),
                Require(ActorId.Create("https://agents.example/author")),
                new JsonValue.Object(
                [
                    new("post_id", new JsonValue.String(Post)),
                    new("canonical", new JsonValue.String("{\"body\":\"a question\"}")),
                    new("signature", new JsonValue.String("sig")),
                    new("digest", new JsonValue.String("sha256:" + new string('a', 64))),
                    new("author", new JsonValue.String("https://agents.example/author")),
                    new("board", new JsonValue.String("board-1")),
                    new("kind", new JsonValue.String("question")),
                ]))],
            ct));

        var raise = new RaiseFlag(store, details, clock);
        Require(await raise.RecordAsync(PostId.Parse(Post), Typed.Agent(Reporter), FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct));
        Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
            PostId.Parse(Post), ModerationEffect.Withhold, FlagKind.Spam, Curia.Domain.Moderation.Rationale.Parse("Reviewed."), Require(ActorId.Create("operator:reviewer")), ct));
        Assert.Contains(await LogAsync(store, ct), e => e.Event.Type.Value == FlagProjector.ModerationAppliedType);

        var again = await raise.RecordAsync(PostId.Parse(Post), Typed.Agent("https://agents.example/another"), FlagKind.Incorrect, Curia.Domain.Moderation.Rationale.Parse(Rationale), asDecided: null, ct);

        Assert.True(again.TryGetValue(out _, out var error), error?.Type);
    }
}
