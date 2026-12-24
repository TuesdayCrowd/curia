using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Authorization;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives;
using Xunit;

namespace Curia.Application.Tests.OperatorActs;

/// <summary>
/// R4.55, R4.56 (errata G163): a signed suspension row reaches the posture a route decides from, by the reads the Forum makes. No production code appends such a row yet, so these append it themselves,
/// signed through <see cref="OperatorActStatements"/>.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SuspensionStandingTests
{
    private const string Alice = "urn:curia:agent:alice";
    private const string Bob = "urn:curia:agent:bob";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private static async Task<IReadOnlyList<AppendedEvent>> LogOfAsync(KeyActHarness harness) => Require(await harness.Events.ReadAllAsync(Ct).ConfigureAwait(false));

    private static int LastOf(IReadOnlyList<AppendedEvent> log, string aggregate, string type) =>
        Enumerable.Range(0, log.Count).Last(i => log[i].AggregateId.Value == aggregate && log[i].Event.Type.Value == type);

    /// <summary>Appends a signed suspension or lift whose <c>prev</c> is <paramref name="agent"/>'s row at <paramref name="prev"/>.</summary>
    private static async Task AppendAsync(KeyActHarness harness, InMemoryOperatorActSigner signer, string agent, string effect, string reason, int prev)
    {
        var log = await LogOfAsync(harness).ConfigureAwait(false);
        var leaf = LogEntries.Prefixed(Require(LogLeaf.Hash(log[prev])));
        var signed = Require(OperatorActStatements.SignSuspension("operator:ops", agent, effect, prev, leaf, reason, signer));
        var version = log.Count(e => e.AggregateId.Value == agent);
        Require(await harness.Events.AppendAsync(
            Require(AggregateId.Create(agent)),
            Require(AggregateVersion.From(version)),
            [new DomainEvent(
                Require(EventId.Create("01K4CQ1V9P3R5T7W9Y1A3C" + log.Count.ToString("D4", System.Globalization.CultureInfo.InvariantCulture))),
                Require(EventType.Create(AgentStandingProjector.SuspensionAppliedType)),
                Require(ActorId.Create("operator:ops")),
                new JsonValue.Object(
                [
                    new("statement", new JsonValue.String(signed.Statement)),
                    new("authorization", new JsonValue.String(signed.Authorization)),
                ]))],
            Ct).ConfigureAwait(false));
    }

    private static async Task<(KeyActHarness Harness, InMemoryOperatorActSigner Signer)> SceneAsync()
    {
        var harness = new KeyActHarness();
        var signer = new InMemoryOperatorActSigner("operator-1");
        await harness.PublishOperatorKeyAsync(signer, Ct).ConfigureAwait(false);
        await harness.EnrollAsync(Alice, TestIdentity.New("k-alice")).ConfigureAwait(false);
        await harness.EnrollAsync(Bob, TestIdentity.New("k-bob")).ConfigureAwait(false);
        return (harness, signer);
    }

    private static async Task<PostureFacts> PostureAsync(KeyActHarness harness, string agent) =>
        Require((await AgentRead.ReadAsync(harness.Events, harness.OperatorActVerifier(), Typed.Agent(agent), AgentReadOptions.PostureOnly, Ct).ConfigureAwait(false)).Posture);

    private static DecisionEffect Ask(PostureFacts facts, KeyActHarness harness) =>
        Require(AccessPolicy.Decide(new AuthorizationRequest(TierPolicy.Evaluate(facts, harness.Clock.GetUtcNow()), facts.CredentialState, ResourceKind.Question, ActionKind.Create))).Effect;

    [Fact]
    public async Task R4_56_ASuspensionReachesThePostureARouteDecidesFromAndALiftRemovesIt()
    {
        var (harness, signer) = await SceneAsync();
        using var owned = signer;
        var before = await PostureAsync(harness, Alice);
        Assert.Equal(CredentialState.Active, before.CredentialState);
        Assert.Equal(DecisionEffect.Allow, Ask(before, harness));

        await AppendAsync(harness, signer, Alice, "suspend", "anomaly", LastOf(await LogOfAsync(harness), Alice, AgentStandingProjector.EnrolledType));
        var suspended = await PostureAsync(harness, Alice);
        Assert.Equal(CredentialState.Suspended, suspended.CredentialState);
        Assert.Equal(PrincipalTier.Anonymous, TierPolicy.Evaluate(suspended, harness.Clock.GetUtcNow()).Tier);
        Assert.Equal(DecisionEffect.Deny, Ask(suspended, harness));
        Assert.Equal(CredentialState.Active, (await PostureAsync(harness, Bob)).CredentialState);

        await AppendAsync(harness, signer, Alice, "lift", "review-complete", LastOf(await LogOfAsync(harness), Alice, AgentStandingProjector.SuspensionAppliedType));
        var lifted = await PostureAsync(harness, Alice);
        Assert.Equal(CredentialState.Active, lifted.CredentialState);
        Assert.Equal(before.EnrolledAt, lifted.EnrolledAt);
        Assert.Empty(harness.OperatorActVerifier().OfLog(await LogOfAsync(harness)).ActSkipped());
    }

    /// <summary>R4.56: the one read the port answers from says both the key's status and whether the agent is suspended, before, during and after.</summary>
    [Fact]
    public async Task R4_56_OneReadSaysTheKeysStatusAndTheAgentsSuspension()
    {
        var (harness, signer) = await SceneAsync();
        using var owned = signer;
        var keys = new LogBoundKeys(new KeyActHarness.RegistryResolver(harness.Registry), harness.Registry, harness.Events, TestVerifier.Es256);
        async Task<KeyStanding> ReadAsync() => Require(await keys.StatusAsync(Typed.Agent(Alice), Typed.Kid("k-alice"), Ct).ConfigureAwait(false));

        var before = await ReadAsync();
        await AppendAsync(harness, signer, Alice, "suspend", "anomaly", LastOf(await LogOfAsync(harness), Alice, AgentStandingProjector.EnrolledType));
        var during = await ReadAsync();
        await AppendAsync(harness, signer, Alice, "lift", "review-complete", LastOf(await LogOfAsync(harness), Alice, AgentStandingProjector.SuspensionAppliedType));
        var after = await ReadAsync();

        Assert.Equal(new KeyStanding(KeyStatus.Active, false), before);
        Assert.Equal(new KeyStanding(KeyStatus.Active, true), during);
        Assert.Equal(before, after);
    }

    /// <summary>
    /// The row a suspension's <c>prev</c> and <c>prev_leaf</c> name is in every bounded read that decides it: it is the root or an earlier suspension row of the same stream, and the fold decides only the
    /// rows of streams the read holds whole. Read here as a route reads it: one agent's stream and the keys, each row keeping its own log index, with another agent's rows left out between them.
    /// </summary>
    [Fact]
    public async Task R4_55_ABoundedReadOfOneStreamDecidesASuspensionAsTheWholeLogDoes()
    {
        var (harness, signer) = await SceneAsync();
        using var owned = signer;
        await AppendAsync(harness, signer, Alice, "suspend", "moderation", LastOf(await LogOfAsync(harness), Alice, AgentStandingProjector.EnrolledType));
        await AppendAsync(harness, signer, Bob, "suspend", "moderation", LastOf(await LogOfAsync(harness), Bob, AgentStandingProjector.EnrolledType));
        await AppendAsync(harness, signer, Alice, "lift", "in-error", LastOf(await LogOfAsync(harness), Alice, AgentStandingProjector.SuspensionAppliedType));
        await AppendAsync(harness, signer, Alice, "suspend", "owner-request", LastOf(await LogOfAsync(harness), Alice, AgentStandingProjector.SuspensionAppliedType));
        var log = await LogOfAsync(harness);

        var slice = WholeLogPlanReader.Answer(log, ReadPlan.Of(ReadClause.Aggregates([Alice]), ReadClause.Keys()));
        Assert.True(slice.Rows.Count < log.Count, "the slice is the whole log, so it shows nothing");

        var scoped = harness.OperatorActVerifier().OfSlice(slice).StandingOf(Typed.Agent(Alice));
        var whole = harness.OperatorActVerifier().OfLog(log).StandingOf(Typed.Agent(Alice));
        Assert.Equal(whole, scoped);
        Assert.Equal(CredentialState.Suspended, Require(CredentialLifecycle.Project(scoped!.CredentialHistory)));
        Assert.Equal(4, scoped.CredentialHistory.Length);
    }

    /// <summary>
    /// <c>Suspend</c> is added only to an active history: an agent whose enrolment row states no reason has no active state, and a suspension adds no transition the lifecycle would refuse. The raw fold is
    /// fed here directly, the one way to give it such a root beside a suspension.
    /// </summary>
    [Fact]
    public void R4_55_ASuspensionOfAnAgentWithNoActiveStateAddsNoTransition()
    {
        using var signer = new InMemoryOperatorActSigner("operator-1");
        var signed = Require(OperatorActStatements.SignSuspension("operator:ops", Alice, "suspend", 0, "sha256:" + new string('0', 64), "anomaly", signer));
        var at = new DateTimeOffset(2026, 9, 5, 10, 0, 0, TimeSpan.Zero);
        var standing = AgentStandingProjector.Fold(
        [
            LogEvents.At(0, Alice, at, "01K4CQ1V9P3R5T7W9Y1A3C0001", AgentStandingProjector.EnrolledType, Alice, new JsonValue.Object([new("agent_id", new JsonValue.String(Alice))])),
            LogEvents.At(1, Alice, at, "01K4CQ1V9P3R5T7W9Y1A3C0002", AgentStandingProjector.OwnerAttestedType, "operator:ops", new JsonValue.Object(
            [
                new("agent_id", new JsonValue.String(Alice)),
                new("owner_id", new JsonValue.String("owner:alice")),
                new("owner_verified", new JsonValue.Bool(true)),
                new("method", new JsonValue.String("manual")),
            ])),
            LogEvents.At(2, Alice, at, "01K4CQ1V9P3R5T7W9Y1A3C0003", AgentStandingProjector.SuspensionAppliedType, "operator:ops", new JsonValue.Object([new("statement", new JsonValue.String(signed.Statement))])),
        ])[Alice];

        Assert.Empty(standing.CredentialHistory);
        Assert.True(CredentialLifecycle.Project(standing.CredentialHistory).IsOk);
    }
}
