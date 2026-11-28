using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// RB7 (the start Error) (errata G87, fifth part, R11.117): a Forum whose database lacks an index a read clause names starts and says, at Error and once for each, which; one that cannot ask says so at Warning; one
/// whose database holds them all says nothing. A read whose index is absent still answers correctly (RB7's own half, with the index dropped, is in the Infrastructure tests).
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReadIndexStartTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(LogCapture Log, int Status)> StartAsync(Result<bool> answer, IReadOnlyList<string>? missing)
    {
        forum.CreateClient().Dispose();
        var log = new LogCapture();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(log);
            services.AddSingleton<IEventsPositionGrant>(new InMemoryEventsPositionGrant(answer, missing));
        }));
        using var client = host.CreateClient();
        using var health = await client.GetAsync(new Uri("/health", UriKind.Relative), Ct);
        return (log, (int)health.StatusCode);
    }

    [Fact]
    public async Task RB7_AForumWithoutTheIndexesNamesEachAtErrorAndStarts()
    {
        var (log, status) = await StartAsync(Result<bool>.Ok(false), ["events_post_board", "events_post_parent"]);

        var errors = log.All.Where(e => e.EventId == 7020).ToArray();
        WholeText.Same(
            "200 | 2 Error line(s) | events_post_board,events_post_parent",
            $"{status} | {errors.Count(e => e.Level == LogLevel.Error)} Error line(s) | {string.Join(",", errors.Select(e => e.Value("Index")))}");
    }

    /// <summary>RB19 (probe 5): the thread's prev index is one the start names when the database lacks it, and the Forum starts.</summary>
    [Fact]
    public async Task RB19_AForumWithoutThePrevIndexNamesItAtErrorAndStarts()
    {
        var (log, status) = await StartAsync(Result<bool>.Ok(false), ["events_post_prev"]);

        var errors = log.All.Where(e => e.EventId == 7020).ToArray();
        WholeText.Same(
            "200 | 1 Error line(s) | events_post_prev",
            $"{status} | {errors.Count(e => e.Level == LogLevel.Error)} Error line(s) | {string.Join(",", errors.Select(e => e.Value("Index")))}");
        Assert.Contains("events_post_prev", ReadClause.ReadIndexes);
    }

    [Fact]
    public async Task RB7_AForumThatCannotAskSaysSoAtWarningAndStarts()
    {
        var (log, status) = await StartAsync(Result<bool>.Fail(new Error("curia/store/unavailable", "The store could not be asked", "NpgsqlException")), null);

        WholeText.Same("200 | 1 Warning | 0 Error", $"{status} | {log.All.Count(e => e.EventId == 7021 && e.Level == LogLevel.Warning)} Warning | {log.All.Count(e => e.EventId == 7020)} Error");
    }

    [Fact]
    public async Task RB7_AForumWhoseDatabaseHoldsEveryIndexSaysNothing()
    {
        var (log, status) = await StartAsync(Result<bool>.Ok(false), null);

        Assert.Equal(200, status);
        Assert.DoesNotContain(log.All, e => e.EventId is 7020 or 7021);
        Assert.Contains("events_seq_leaf_hash", ReadClause.ReadIndexes);
    }
}
