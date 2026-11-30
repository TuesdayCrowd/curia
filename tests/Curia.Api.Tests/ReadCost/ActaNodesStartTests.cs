using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AN9 (errata G89, R11.120): the start check of the Acta's stored subtrees. A Forum whose database lacks the table, or whose role cannot read and insert it, does not start and says why (7030); one whose role also holds UPDATE,
/// DELETE or TRUNCATE says it at Error and starts (7031); one that finds a node that differs, or one the tree does not have, says so at Error (7023); one whose table lacks nodes says so at Warning and names the verb that fills
/// them (7024); one that cannot ask says so (7025); and a database that is as written says nothing.
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaNodesStartTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeNodes(IReadOnlyList<StoredNodeRow>? rows, Error? failure = null) : IActaNodeStore
    {
        public Task<Result<IReadOnlyList<StoredNodeRow>>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(failure is null ? Result<IReadOnlyList<StoredNodeRow>>.Ok(rows ?? []) : Result<IReadOnlyList<StoredNodeRow>>.Fail(failure));
    }

    private async Task<(LogCapture Log, Exception? Refused)> StartAsync(Result<ActaNodesGrant>? grant, IActaNodeStore nodes)
    {
        forum.CreateClient().Dispose();
        var log = new LogCapture();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(log);
            services.AddSingleton<IEventsPositionGrant>(new InMemoryEventsPositionGrant(Result<bool>.Ok(false), null, grant));
            services.AddSingleton(nodes);
        }));
        try
        {
            using var client = host.CreateClient();
            using var health = await client.GetAsync(new Uri("/health", UriKind.Relative), Ct);
            return (log, null);
        }
        catch (InvalidOperationException e)
        {
            return (log, e);
        }
    }

    private static Result<ActaNodesGrant> Grant(bool exists = true, bool readWrite = true, params string[] extra) => Result<ActaNodesGrant>.Ok(new ActaNodesGrant(exists, readWrite, extra));

    [Fact]
    public async Task AN9_ADatabaseAsWrittenSaysNothing()
    {
        // The fixture's database is shared with the other tests of this class, and AN9_ATableThatLacksNodes appends a row, so the log may hold events: the table is the one the appends wrote, not an empty fake.
        var (log, refused) = await StartAsync(Grant(), forum.Services.GetRequiredService<IActaNodeStore>());
        Assert.Null(refused);
        Assert.DoesNotContain(log.All, e => e.EventId is >= 7023 and <= 7031);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task AN9_ATableThatIsAbsentOrCannotBeWrittenIsNoStart(bool exists, bool readWrite)
    {
        var (log, refused) = await StartAsync(Grant(exists, readWrite), new FakeNodes(null));
        Assert.NotNull(refused);
        Assert.Contains("db/0010", refused.ToString(), StringComparison.Ordinal);
        Assert.Contains(log.All, e => e.EventId == 7030 && e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AN9_ARoleThatCanUpdateOrDeleteIsSaidAtErrorAndTheForumStarts()
    {
        var (log, refused) = await StartAsync(Grant(extra: ["UPDATE", "DELETE"]), new FakeNodes(null));
        Assert.Null(refused);
        var said = Assert.Single(log.All, e => e.EventId == 7031);
        Assert.Equal(LogLevel.Error, said.Level);
        Assert.Equal("UPDATE, DELETE", said.Value("Privileges"));
    }

    [Fact]
    public async Task AN9_ANodeTheTreeDoesNotHaveIsSaidAtErrorWithItsKeyAndNoHash()
    {
        var planted = new StoredNodeRow(5, 3, [.. new byte[32]], null);
        var (log, refused) = await StartAsync(Grant(), new FakeNodes([planted]));
        Assert.Null(refused);
        var said = Assert.Single(log.All, e => e.EventId == 7023);
        Assert.Equal(LogLevel.Error, said.Level);
        Assert.Equal("5", said.Value("Level"));
        Assert.Equal("3", said.Value("Index"));
        Assert.DoesNotContain("0000000000000000", said.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AN9_ATableThatLacksNodesIsSaidAtWarningAndNamesTheBackfill()
    {
        // One row in the log, no node: the table lacks the leaf.
        var events = forum.Services.GetRequiredService<IEventStore>();
        var one = new DomainEvent(Require(Curia.Domain.EventId.Create("an9-lag-" + Guid.NewGuid().ToString("N"))), Require(EventType.Create("test.event")), Actor: null, new JsonValue.Object([new("n", new JsonValue.Number(1))]));
        _ = Require(await events.AppendAsync(Require(AggregateId.Create("an9-lag-" + Guid.NewGuid().ToString("N"))), AggregateVersion.New, [one], Ct));

        var (log, refused) = await StartAsync(Grant(), new FakeNodes(null));
        Assert.Null(refused);
        var said = Assert.Single(log.All, e => e.EventId == 7024);
        Assert.Equal(LogLevel.Warning, said.Level);
        Assert.Contains("backfill-nodes", said.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AN9_AStoreThatCannotBeAskedIsSaidAtWarningAndTheForumStarts()
    {
        var (log, refused) = await StartAsync(Result<ActaNodesGrant>.Fail(new Error("curia/store/unavailable", "The store could not be asked", "x")), new FakeNodes(null));
        Assert.Null(refused);
        Assert.Equal(LogLevel.Warning, Assert.Single(log.All, e => e.EventId == 7025).Level);
    }

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException(e.Type));
}
