using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// G94_SC1 to G94_SC5 (errata G94, R11.126): the start check of the counted standing. A Forum whose database lacks the ledger's tables, or whose role cannot read and insert them, does not start and says why (7032); one whose role also holds
/// UPDATE, DELETE or TRUNCATE (or UPDATE on the key column) says it at Error and starts (7033); one whose ledger lags the log, or whose records on a rooted stream hold no key, says so at Warning, names the verbs and starts (7034); one that
/// cannot ask says so (7035); and a database that is as written says nothing.
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class PostureStartTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(LogCapture Log, Exception? Refused)> StartAsync(Result<PostureStanding>? standing)
    {
        forum.CreateClient().Dispose();
        var log = new LogCapture();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(log);
            services.AddSingleton<IEventsPositionGrant>(new InMemoryEventsPositionGrant(Result<bool>.Ok(false), null, null, standing));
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

    private static Result<PostureStanding> Standing(bool exists = true, bool readWrite = true, long behind = 0, long unkeyed = 0, params string[] extra) =>
        Result<PostureStanding>.Ok(new PostureStanding(exists, readWrite, extra, behind, unkeyed));

    [Fact]
    public async Task G94_SC1_ADatabaseAsWrittenSaysNothing()
    {
        var (log, refused) = await StartAsync(Standing());
        Assert.Null(refused);
        Assert.DoesNotContain(log.All, e => e.EventId is >= 7032 and <= 7035);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task G94_SC2_ATableThatIsAbsentOrCannotBeWrittenIsNoStart(bool exists, bool readWrite)
    {
        var (log, refused) = await StartAsync(Standing(exists, readWrite));
        Assert.NotNull(refused);
        Assert.Contains("db/0011", refused.ToString(), StringComparison.Ordinal);
        Assert.Contains(log.All, e => e.EventId == 7032 && e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task G94_SC3_ARoleThatCanUpdateIsSaidAtErrorAndTheForumStarts()
    {
        var (log, refused) = await StartAsync(Standing(extra: ["UPDATE", "UPDATE on events.moderated_author_md5"]));
        Assert.Null(refused);
        var said = Assert.Single(log.All, e => e.EventId == 7033);
        Assert.Equal(LogLevel.Error, said.Level);
        Assert.Equal("UPDATE, UPDATE on events.moderated_author_md5", said.Value("Privileges"));
    }

    [Fact]
    public async Task G94_SC4_ALedgerThatLagsAndRecordsWithNoKeyAreSaidAtWarningWithTheirCountsAndVerbs()
    {
        var (log, refused) = await StartAsync(Standing(behind: 42, unkeyed: 3));
        Assert.Null(refused);
        var said = Assert.Single(log.All, e => e.EventId == 7034);
        Assert.Equal(LogLevel.Warning, said.Level);
        Assert.Equal("42", said.Value("Behind"));
        Assert.Equal("3", said.Value("Unkeyed"));
        Assert.Contains("backfill-posture", said.Message, StringComparison.Ordinal);
        Assert.Contains("backfill-leaves", said.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task G94_SC5_AStoreThatCannotBeAskedIsSaidAtWarningAndTheForumStarts()
    {
        var (log, refused) = await StartAsync(Result<PostureStanding>.Fail(new Error("curia/store/unavailable", "The store could not be asked", "x")));
        Assert.Null(refused);
        Assert.Equal(LogLevel.Warning, Assert.Single(log.All, e => e.EventId == 7035).Level);
    }
}
