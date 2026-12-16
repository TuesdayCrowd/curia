using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// The route-level measurement of <c>GET /v1/mine</c> (errata G108), a gated test and not a probe, in <see cref="ClassCMeasurement"/>'s own harness and shape (b): it does nothing unless <c>CURIA_MEASURE_N</c> names a log size,
/// then makes two callers (one with the three posts of a T1 agent, one with a thousand stored posts) before the seeded log grows around them, and times the first page (<c>limit=25</c>) of each, in process over a real Postgres.
/// One JSON line per caller is appended to <c>CURIA_MEASURE_OUT</c>. The figure is the p95 over the same caller's p95 at the smallest log, which a separate run at the floor size supplies.
/// <b>It measures growth with the log, in time, and not the shape of the answers count:</b> the shape is held by <see cref="MineShapeTests"/> in counted work (plans and rows read), never by time.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class ClassCMeasurement
{
    [Fact]
    public async Task MeasureMine()
    {
        if (Environment.GetEnvironmentVariable("CURIA_MEASURE_N") is not { } text) return;

        var size = long.Parse(text, CultureInfo.InvariantCulture);
        var outPath = Environment.GetEnvironmentVariable("CURIA_MEASURE_OUT") ?? throw new InvalidOperationException("CURIA_MEASURE_OUT names no file");
        var label = Environment.GetEnvironmentVariable("CURIA_MEASURE_LABEL") ?? "build";
        var warm = int.Parse(Environment.GetEnvironmentVariable("CURIA_MEASURE_WARM") ?? "100", CultureInfo.InvariantCulture);
        var runs = int.Parse(Environment.GetEnvironmentVariable("CURIA_MEASURE_RUNS") ?? "30", CultureInfo.InvariantCulture);
        var reps = int.Parse(Environment.GetEnvironmentVariable("CURIA_MEASURE_REPS") ?? "3", CultureInfo.InvariantCulture);

        var board = "mine-measure";
        var small = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var big = await AcceptedAnswerScene.EnrolAsync(forum, "prolific", Ct);
        await forum.AttestOwnerAsync(big.Agent.AgentId, Ct, owner: "owner:prolific-measure");
        await BudgetBursts.SeedPostsAsync(forum, big.Agent, board + "-big", 1000, Ct);

        // Item 458, ruling A (amended): the answers-count reads every served answer to the question of each answer in a window, uncapped, as the board and the inbox count read them. The planted shape is the worst a window holds: the
        // caller's 25 newest posts are answers (one limit=25 page), each to its own question, each question carrying 150 served answers (the caller's own and 149 of three other identities'), appended as the other seeds are.
        var fanned = await AcceptedAnswerScene.EnrolAsync(forum, "fanned", Ct);
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "fan-asker", Ct);
        var fillers = new List<SceneActor>();
        for (var f = 0; f < 3; f++) fillers.Add(await AcceptedAnswerScene.EnrolAsync(forum, "filler" + f, Ct));
        for (var q = 0; q < 25; q++)
        {
            var question = await forum.AppendStoredPostAsync(asker.Agent.SignQuestion(board + "-fan", $"A fanned question {q} {Guid.NewGuid():N}", $"Fanned {q} {Guid.NewGuid():N}", forum.Now), Ct);
            for (var a = 0; a < 149; a++)
                await forum.AppendStoredPostAsync(fillers[a % 3].Agent.SignAnswer(board + "-fan", $"Filler answer {a} to {q} {Guid.NewGuid():N}", question.PostId, forum.Now), Ct);
            await forum.AppendStoredPostAsync(fanned.Agent.SignAnswer(board + "-fan", $"The caller's answer to {q} {Guid.NewGuid():N}", question.PostId, forum.Now), Ct);
        }

        forum.Clock.Advance(TimeSpan.FromHours(26));
        var events = await SeedAsync(size);
        await FillEmbeddingsAsync();

        foreach (var (name, actor) in new[] { ("3 posts", small), ("1000 posts", big), ("25 answers, each to a question of 150 answers", fanned) })
        {
            var p95s = new List<double>();
            var codes = new HashSet<int>();
            for (var rep = 0; rep < reps; rep++)
            {
                var token = await actor.Dpop.GetTokenAsync(forum.Client, "http://localhost/oauth/token", forum.Now, Ct);
                async Task<double> One()
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/mine?limit=25");
                    request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", token);
                    request.Headers.Add("DPoP", actor.Dpop.Proof("GET", "http://localhost/v1/mine", forum.Now, token, nonce: null));
                    var watch = Stopwatch.StartNew();
                    using var response = await forum.Client.SendAsync(request, Ct);
                    var body = await response.Content.ReadAsStringAsync(Ct);
                    watch.Stop();
                    codes.Add((int)response.StatusCode);
                    if (rep == 0 && codes.Count == 1 && p95s.Count == 0) rendered = JsonDocument.Parse(body).RootElement.GetProperty("posts").GetArrayLength();
                    return watch.Elapsed.TotalMilliseconds;
                }

                for (var i = 0; i < warm; i++) await One();
                var times = new List<double>();
                for (var i = 0; i < runs; i++) times.Add(await One());
                times.Sort();
                p95s.Add(times[Math.Min(times.Count - 1, (int)Math.Ceiling(0.95 * times.Count) - 1)]);
            }

            p95s.Sort();
            await File.AppendAllTextAsync(
                outPath,
                JsonSerializer.Serialize(new { label, size, events, route = "GET /v1/mine?limit=25", caller = name, rendered, runs, reps, p95_median = Math.Round(p95s[p95s.Count / 2], 2), p95s = p95s.Select(v => Math.Round(v, 2)), codes = codes.Order() }) + Environment.NewLine,
                Ct);
        }
    }

    private int rendered;
}
