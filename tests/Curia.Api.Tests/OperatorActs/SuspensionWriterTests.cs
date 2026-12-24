#pragma warning disable CA1305, CA1707, CA2007
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.OperatorTool;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// SVW1 and SVW2 (errata G163, fourth part, R12.29): what the writer says when the row it appended is not the state it was asked for. The store is the Forum's own behind a decorator that either alters the payload on
/// its way in or lets the opposite act follow before the writer reads again. Neither may read as success, and both are the tool's exit 7.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class SuspensionWriterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Store(IEventStore inner) : IEventStore
    {
        internal Func<DomainEvent, DomainEvent> Alter { get; set; } = e => e;

        internal Func<Task> After { get; set; } = () => Task.CompletedTask;

        /// <summary>Whether what this store appended is left out of every later read.</summary>
        internal bool Hide { get; set; }

        private readonly HashSet<string> _hidden = new(StringComparer.Ordinal);

        public async Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(AggregateId aggregateId, AggregateVersion expectedVersion, IReadOnlyList<DomainEvent> events, CancellationToken cancellationToken = default)
        {
            var written = await inner.AppendAsync(aggregateId, expectedVersion, [.. events.Select(Alter)], cancellationToken);
            if (Hide && written.TryGetValue(out var rows, out _)) foreach (var row in rows!) _hidden.Add(row.Event.Id.Value);
            await After();
            return written;
        }

        public Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(AggregateId aggregateId, AggregateVersion expectedVersion, IReadOnlyList<DomainEvent> events, StreamCondition condition, CancellationToken cancellationToken = default) =>
            inner.AppendAsync(aggregateId, expectedVersion, events, condition, cancellationToken);

        public Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(AggregateId aggregateId, AggregateVersion expectedVersion, IReadOnlyList<DomainEvent> events, StreamCondition? condition, AppendGuard guard, CancellationToken cancellationToken = default) =>
            inner.AppendAsync(aggregateId, expectedVersion, events, condition, guard, cancellationToken);

        public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) => inner.ReadByAggregateAsync(aggregateId, cancellationToken);

        public async Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken);
            return read.TryGetValue(out var rows, out var error)
                ? Result<IReadOnlyList<AppendedEvent>>.Ok([.. rows!.Where(r => !_hidden.Contains(r.Event.Id.Value))])
                : Result<IReadOnlyList<AppendedEvent>>.Fail(error!);
        }
    }

    private static async Task<(string Agent, IEventStore Events, OperatorActsSigningKey Key, ForumFixture Forum)> ArrangeAsync(ForumFixture forum)
    {
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svw", Ct);
        var key = OperatorActsSigningKey.FromPem(await forum.OperatorActsKeyAsync(Ct));
        return (agent.Agent.AgentId, forum.Services.GetRequiredService<IEventStore>(), key, forum);
    }

    private static Task<Result<SuspensionRecorded>> Record(IEventStore events, ForumFixture forum, string agent, string effect, OperatorActsSigningKey key) =>
        new RecordSuspension(events, forum.Services.GetRequiredService<LifecycleVerifier>(), forum.Clock).RecordAsync(
            AgentId.Parse(agent, "agent"), effect, effect == SuspensionTerms.Lift ? "in-error" : "anomaly",
            ActorId.Create("operator:ops").Match(a => a, e => throw new InvalidOperationException(e.Type)), key, Ct);

    private static (int Exit, string Err) Refused(Result<SuspensionRecorded> result)
    {
        Assert.False(result.TryGetValue(out _, out var error));
        return (OperatorCommands.RefusalExit(error!), error!.Title + " (" + error.Type + "): " + error.Detail);
    }

    [Fact]
    public async Task R12_29_SVW1_ARowTheForumSkipsIsExitSevenAndNeverSuccess()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var (agent, inner, key, _) = await ArrangeAsync(forum);
        using var _k = key;
        var store = new Store(inner)
        {
            Alter = e => e with
            {
                Payload = new JsonValue.Object([.. ((JsonValue.Object)e.Payload).Members.Select(m =>
                    m.Key == "reason" ? new KeyValuePair<string, JsonValue>("reason", new JsonValue.String("moderation")) : m)]),
            },
        };

        var (exit, err) = Refused(await Record(store, forum, agent, SuspensionTerms.Suspend, key));

        Assert.True(exit == 7, err);
        Assert.Contains("the Forum skips it", err, StringComparison.Ordinal);
        Assert.DoesNotContain("log index -1", err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("suspend", "not suspended")]
    [InlineData("lift", "suspended")]
    public async Task R12_29_SVW2_ALaterActThatChangedTheStateIsSaidAndIsExitSeven(string effect, string now)
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var (agent, inner, key, _) = await ArrangeAsync(forum);
        using var _k = key;
        if (effect == SuspensionTerms.Lift) Assert.True((await Record(inner, forum, agent, SuspensionTerms.Suspend, key)).TryGetValue(out _, out _));
        var other = effect == SuspensionTerms.Lift ? SuspensionTerms.Suspend : SuspensionTerms.Lift;
        var store = new Store(inner) { After = async () => Assert.True((await Record(inner, forum, agent, other, key)).TryGetValue(out _, out _)) };

        var (exit, err) = Refused(await Record(store, forum, agent, effect, key));

        Assert.True(exit == 7, err);
        Assert.Contains("was recorded and is honoured", err, StringComparison.Ordinal);
        Assert.Contains("a later act changed the state: " + (now == "suspended" ? "the agent is suspended now" : "the agent is not suspended now"), err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R12_29_SVW3_AnActThatCannotBeReadBackIsExitSevenAndNamesNoIndex()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var (agent, inner, key, _) = await ArrangeAsync(forum);
        using var _k = key;

        var (exit, err) = Refused(await Record(new Store(inner) { Hide = true }, forum, agent, SuspensionTerms.Suspend, key));

        Assert.True(exit == 7, err);
        Assert.Contains("could not be read back", err, StringComparison.Ordinal);
        Assert.DoesNotContain("-1", err.Replace(agent, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }
}
