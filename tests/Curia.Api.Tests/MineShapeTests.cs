using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// MHS1 and MHS2 (stage <c>measures-hold-the-shape</c>, register item 461 (c)): the shape of <c>GET /v1/mine</c>'s answers count, held by counted work and never by time. The planted callers are
/// <see cref="ClassCMeasurement"/>'s: 25 answers, each to a question that carries 150 served answers, and 25 answers, each to a question with no other answer.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class MineShapeTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed record Work(int Plans, int Whole, int Rows, int Count);

    internal static async Task<Work> MineWorkAsync(ForumFixture forum, SceneActor actor, CancellationToken ct)
    {
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();
        var token = await actor.Dpop.GetTokenAsync(client, "http://localhost/oauth/token", forum.Now, ct);
        counter.Count = 0;
        counter.Plans = 0;
        counter.Whole = 0;
        counter.Streams.Clear();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/mine?limit=25");
        request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", token);
        request.Headers.Add("DPoP", actor.Dpop.Proof("GET", "http://localhost/v1/mine", forum.Now, token, nonce: null));
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.IsSuccessStatusCode, body);
        return new Work(counter.Plans, counter.Whole, counter.Streams.Count, counter.Count);
    }

    internal static async Task<(SceneActor Fanned, SceneActor Alone)> PlantAsync(ForumFixture forum, CancellationToken ct)
    {
        var board = "mhs-" + Guid.NewGuid().ToString("N")[..8];
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "mhs-asker" + board, ct);
        var fillers = new List<SceneActor>();
        for (var f = 0; f < 3; f++) fillers.Add(await AcceptedAnswerScene.EnrolAsync(forum, $"mhs-filler{f}{board}", ct));
        var fanned = await AcceptedAnswerScene.EnrolAsync(forum, "mhs-fanned" + board, ct);
        var alone = await AcceptedAnswerScene.EnrolAsync(forum, "mhs-alone" + board, ct);
        for (var q = 0; q < 25; q++)
        {
            var question = await forum.AppendStoredPostAsync(asker.Agent.SignQuestion(board, $"A fanned question {q} {Guid.NewGuid():N}", $"Fanned {q} {Guid.NewGuid():N}", forum.Now), ct);
            for (var a = 0; a < 149; a++)
                await forum.AppendStoredPostAsync(fillers[a % 3].Agent.SignAnswer(board, $"Filler answer {a} to {q} {Guid.NewGuid():N}", question.PostId, forum.Now), ct);
            await forum.AppendStoredPostAsync(fanned.Agent.SignAnswer(board, $"The caller's answer to {q} {Guid.NewGuid():N}", question.PostId, forum.Now), ct);
            var lone = await forum.AppendStoredPostAsync(asker.Agent.SignQuestion(board, $"A lone question {q} {Guid.NewGuid():N}", $"Lone {q} {Guid.NewGuid():N}", forum.Now), ct);
            await forum.AppendStoredPostAsync(alone.Agent.SignAnswer(board, $"The only answer to {q} {Guid.NewGuid():N}", lone.PostId, forum.Now), ct);
        }

        return (fanned, alone);
    }

    /// <summary>The most plan reads <c>GET /v1/mine</c> makes: the published read set (errata G87, "Published read sets") names the authentication read and the caller's posture, then one plan for each window, at most four.</summary>
    private const int MostPlans = 2 + 4;

    private const int ThreadRows = 25 * (1 + 150);

    private static void Print(string label, Work work, TimeSpan time) =>
        TestContext.Current.SendDiagnosticMessage($"{label}: {work}, {time.TotalMilliseconds:F1} ms (printed, never asserted)");

    private async Task<(Work Fanned, Work Alone)> MeasureAsync()
    {
        var (fanned, alone) = await PlantAsync(forum, Ct);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var big = await MineWorkAsync(forum, fanned, Ct);
        var bigTime = watch.Elapsed;
        watch.Restart();
        var small = await MineWorkAsync(forum, alone, Ct);
        Print("25 answers, each to a question of 150 answers", big, bigTime);
        Print("25 answers, each to a question with no other answer", small, watch.Elapsed);
        return (big, small);
    }

    /// <summary>
    /// MHS1. The caller whose 25 answers each sit on a question of 150 answers: the request reads a number of plans that does not depend on the data (the published read set's bound, whatever the shape of the window), no
    /// whole-log page, and no row beyond the rows of the 25 threads and what the small caller's request reads in any case. The answers are read once for the window, never once for each answer. A per-row read (FMHS1) makes
    /// the plans 28.
    /// </summary>
    [Fact]
    public async Task MHS1_TheFannedCallerIsReadInAConstantNumberOfPlansAndNoRowsBeyondItsThreads()
    {
        var (big, small) = await MeasureAsync();

        Assert.True(big.Whole == 0 && big.Plans <= MostPlans, $"the fanned caller's request read {big}; the published read set allows {MostPlans} plans and no whole-log page");
        Assert.True(big.Rows <= ThreadRows + small.Rows, $"the fanned caller's request read {big.Rows} rows; its threads hold {ThreadRows} and the small caller's request reads {small.Rows} in any case");
    }

    /// <summary>MHS2, the control. The same bound applied to the small caller is met with its own numbers: the counters are not constants, and a caller with no fan reads no more than the constant.</summary>
    [Fact]
    public async Task MHS2_TheCallerWithNoFanIsHeldToTheSamePlanBoundAndReadsFarFewerRows()
    {
        var (big, small) = await MeasureAsync();

        Assert.True(small.Whole == 0 && small.Plans <= MostPlans, $"the small caller's request read {small}");
        Assert.True(small.Rows * 10 < big.Rows, $"the counter is a constant: small {small.Rows} rows, fanned {big.Rows}");
        Assert.Equal(big.Plans, small.Plans);
    }
}
