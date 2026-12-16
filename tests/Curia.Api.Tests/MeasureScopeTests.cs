using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// MHS4 and MHS5 (stage <c>measures-hold-the-shape</c>, register item 460's RS4 lead): the plans a request read are the plans of that request, and only that one. The counter was the host's (a read counted when any request was in
/// flight on the asking task); it is now the request's.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class MeasureScopeTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DefaultHttpContext Request(string id) => new() { TraceIdentifier = id };

    /// <summary>
    /// MHS4. A begun counter counts the reads of the requests that started after the call and no other: a read inside a request that was already in flight (or that a task of an earlier request made after it ended)
    /// leaves the count unchanged. The inner reader is the Forum's own, so the reads are real plans.
    /// </summary>
    [Fact]
    public async Task MHS4_AReadInsideAnotherRequestIsNotCountedToTheRequestUnderTest()
    {
        var counter = new Counter();
        var accessor = new HttpContextAccessor();
        var reader = new CountingReader(forum.Services.GetRequiredService<IEventStore>(), counter, accessor);
        var plan = ReadPlan.Of(ReadClause.ChildrenOf(["01" + new string('Z', 24)]));
        var mine = Request("mine");
        var early = Request("early");

        counter.Claim(early);
        counter.Begin();
        counter.Claim(mine);
        accessor.HttpContext = early;
        await reader.ReadAsync(plan, Ct);
        accessor.HttpContext = null;
        await reader.ReadAsync(plan, Ct);
        accessor.HttpContext = mine;
        await reader.ReadAsync(plan, Ct);

        Assert.Equal("1 | 1 | 1", $"{counter.Plans} | {counter.Count} | {counter.Names.Count}");
    }

    /// <summary>
    /// MHS5. RS4's exact rows hold when the host's own background reader runs every millisecond through the same counter, 20 times over: a hosted service of the test reads a plan on a 1 ms tick for as long as the sends last.
    /// (The Forum's catch-up ticks once a second on the fixture's manual clock, so this is a harsher reader than it, and it reads on no request.)
    /// </summary>
    [Fact]
    public async Task MHS5_ABackgroundReaderOnAOneMillisecondTickChangesNoRowsCount()
    {
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.CountRequestReads(counter);
            services.AddHostedService(sp => new Ticker(sp.GetRequiredService<IEventReader>()));
        }));
        using var client = host.CreateClient();
        var board = RevisionProbe.Board();
        var asker = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var token = await asker.Dpop.GetTokenAsync(client, "http://localhost/oauth/token", forum.Now, Ct);
        var rows = new List<string>();
        for (var run = 0; run < 20; run++)
        {
            counter.Count = 0;
            counter.Plans = 0;
            counter.Whole = 0;
            counter.Names.Clear();
            counter.Begin();
            var sent = await RevisionProbe.SendViaAsync(forum, client, asker, asker.Agent.SignQuestion(board, RevisionProbe.Unrelated(), "About " + RevisionProbe.Unrelated(), forum.Now), token, Ct);
            rows.Add($"{sent.Status}, {counter.Whole} whole, {counter.Plans} plans");
        }

        RevisionProbe.Said(string.Join(" | ", Enumerable.Repeat("201, 0 whole, 6 plans", 20)), string.Join(" | ", rows));
    }

    private sealed class Ticker(IEventReader reader) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var plan = ReadPlan.Of(ReadClause.ChildrenOf(["01" + new string('Y', 24)]));
            while (!stoppingToken.IsCancellationRequested)
            {
                _ = await reader.ReadAsync(plan, stoppingToken).ConfigureAwait(false);
                await Task.Delay(1, stoppingToken).ConfigureAwait(false);
            }
        }
    }
}
