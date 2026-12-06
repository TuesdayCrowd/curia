using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Retrieval;
using Curia.Canon;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Sodium;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// The measurement of errata G87's sixth part (the class C write path), a gated test and not a probe: it does nothing unless <c>CURIA_MEASURE_N</c> names a log size, and then seeds one honest log of that many events (shape (b): 2 KB
/// posts, each identity enrolled with its key and three posts) under the Forum's own store, times every admitted submit kind and the refusals that decide on the log, and writes one JSON line per route to <c>CURIA_MEASURE_OUT</c>.
/// It runs in process (a <c>TestServer</c>, so no TCP) against a real Postgres, in the same tree it is copied into, which is how the base and the build are compared; the figure is the route's p95 over its own 1,000-event p95.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded generator of test logs: determinism is the point, and nothing here is a secret.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements; every value is a parameter.")]
[Collection("forum")]
public sealed partial class ClassCMeasurement(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Req<T>(Result<T> r) => r.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private static string Filler(int bytes, Random rnd)
    {
        var words = new[] { "retry", "client", "timeout", "signed", "envelope", "parser", "verify", "forum", "ledger", "digest", "board", "agent", "credential", "refusal", "budget", "nonce" };
        var sb = new System.Text.StringBuilder(bytes + 16);
        while (sb.Length < bytes) sb.Append(words[rnd.Next(words.Length)]).Append(' ');
        return sb.ToString(0, bytes);
    }

    /// <summary>One honest log of about <paramref name="target"/> events: for each identity, its enrolment and key binding and three posts of 1.8 KB, on 25 boards.</summary>
    private async Task<long> SeedAsync(long target)
    {
        var sp = forum.Services;
        var store = sp.GetRequiredService<IEventStore>();
        var reg = sp.GetRequiredService<IAuthorKeyRegistry>();
        var clock = (TimeProvider)forum.Clock;
        var ids = new UlidGenerator(clock);
        var jws = new DetachedJws(new Dictionary<string, IContentSigner> { ["ES256"] = new Es256Adapter() }, new Dictionary<string, IContentVerifier>());
        long count = (Req(await store.ReadAllAsync(Ct))).Count;
        long next = 0;
        var gate = new object();
        async Task Worker(int w)
        {
            var rnd = new Random(1000 + w);
            while (true)
            {
                long my;
                lock (gate)
                {
                    if (count >= target) return;
                    my = next++;
                    count += 5;
                }

                var id = $"k278-{my:D7}-{w}";
                var kid = $"k-{my:D7}-{w}";
                using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var material = new PublicKeyMaterial("ES256", kid, key.ExportSubjectPublicKeyInfo());
                var agent = Req(AgentId.Parse(id));
                Req(await reg.EnrollAsync(agent, material, clock.GetUtcNow().AddMinutes(-5)));
                var jwk = Req(PublicJwk.Of(material));
                var actor = Req(ActorId.Create(id));
                DomainEvent Ev(string type, JsonValue.Object p) => new(Req(EventId.Create(Req(ids.Next()).ToString())), Req(EventType.Create(type)), actor, p);
                var enrolled = Ev(AgentStandingProjector.EnrolledType, new JsonValue.Object([
                    new(AgentStandingProjector.AgentIdField, new JsonValue.String(id)),
                    new(AgentStandingProjector.KeyIdField, new JsonValue.String(kid)),
                    new(AgentStandingProjector.ReasonField, new JsonValue.String("Enrollment accepted: agent key registered with the Registrar"))]));
                var bound = Ev(AgentStandingProjector.KeyBoundType, new JsonValue.Object([
                    new(AgentStandingProjector.AgentIdField, new JsonValue.String(id)),
                    new(AgentStandingProjector.KeyIdField, new JsonValue.String(kid)),
                    new(AgentStandingProjector.JwkField, jwk)]));
                Req(await store.AppendAsync(Req(AggregateId.Create(id)), AggregateVersion.New, [enrolled, bound]));
                for (var p = 0; p < 3; p++)
                {
                    var board = $"board{my % 25}";
                    var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
                    members.Add(new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)));
                    members.Add(new("kind", new JsonValue.String(PostKinds.Wire(PostKind.Question))));
                    members.Add(new("author", new JsonValue.String(id)));
                    members.Add(new("board", new JsonValue.String(board)));
                    members.Add(new("title", new JsonValue.String($"Question {my}-{p} about {Filler(30, rnd).Trim()}")));
                    members.Add(new("body", new JsonValue.String($"Seeded {my}-{p}: " + Filler(1800, rnd))));
                    members.Add(new("code_blocks", new JsonValue.Array([])));
                    members.Add(new("refs", new JsonValue.Array([])));
                    members.Add(new("tags", new JsonValue.Array([new JsonValue.String("jcs")])));
                    members.Add(new("content_type", new JsonValue.String(PostEnvelope.RequiredContentType)));
                    members.Add(new("created_at", new JsonValue.String(clock.GetUtcNow().ToString("o", CultureInfo.InvariantCulture))));
                    members.Add(new("nonce", new JsonValue.String(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)))));
                    var canonicalBytes = Req(CanonicalJson.CanonicalizeWithNfc(new JsonValue.Object(members.ToImmutable())));
                    var sig = Req(jws.Sign(canonicalBytes, new SigningKey("ES256", kid, key.ExportECPrivateKey()))).Compact;
                    var digest = Digests.Sha256(canonicalBytes).ToPrefixed();
                    var postId = Req(ids.Next()).ToString();
                    var payload = new JsonValue.Object([
                        new("post_id", new JsonValue.String(postId)),
                        new("canonical", new JsonValue.String(System.Text.Encoding.UTF8.GetString(canonicalBytes.ToArray()))),
                        new("signature", new JsonValue.String(sig)),
                        new("digest", new JsonValue.String(digest)),
                        new("author", new JsonValue.String(id)),
                        new("board", new JsonValue.String(board)),
                        new("kind", new JsonValue.String("question")),
                        new("parent", new JsonValue.Null()),
                        new("server_ts", new JsonValue.String(clock.GetUtcNow().ToUniversalTime().ToString("o", CultureInfo.InvariantCulture))),
                        new("risk_flags", new JsonValue.Array([]))]);
                    Req(await store.AppendAsync(Req(AggregateId.Create(postId)), AggregateVersion.New,
                        [new DomainEvent(Req(EventId.Create(postId)), Req(EventType.Create("post.accepted")), actor, payload)]));
                }
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(Worker));
        return (Req(await store.ReadAllAsync(Ct))).Count;
    }

    /// <summary>One random vector under the served model for every post, as the harness's other builds put one (the cost shape of the vector scan, not its answers).</summary>
    private async Task FillEmbeddingsAsync()
    {
        var model = forum.Services.GetRequiredService<ITextEmbedder>().Model;
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO post_embeddings (digest, model, post_id, seq, embedding, indexed_at) SELECT payload->>'digest', @model, payload->>'post_id', seq, (SELECT array_agg(random()-0.5) FROM generate_series(1, @dims + (e.seq*0)))::vector, now() FROM events e WHERE event_type='post.accepted' ON CONFLICT DO NOTHING;", admin);
        command.Parameters.AddWithValue("model", model.Id);
        command.Parameters.AddWithValue("dims", model.Dimensions);
        command.CommandTimeout = 600;
        await command.ExecuteNonQueryAsync(Ct);
        foreach (var table in new[] { "events", "post_embeddings" })
        {
            await using var analyse = new NpgsqlCommand("VACUUM (ANALYZE) " + table, admin);
            await analyse.ExecuteNonQueryAsync(Ct);
        }
    }

    private sealed record Row(string Label, Func<int, Task<Sent>> One, int Expect);

    [Fact]
    public async Task Measure()
    {
        if (Environment.GetEnvironmentVariable("CURIA_MEASURE_N") is not { } text) return;

        var size = long.Parse(text, CultureInfo.InvariantCulture);
        var outPath = Environment.GetEnvironmentVariable("CURIA_MEASURE_OUT") ?? throw new InvalidOperationException("CURIA_MEASURE_OUT names no file");
        var label = Environment.GetEnvironmentVariable("CURIA_MEASURE_LABEL") ?? "build";
        var warm = int.Parse(Environment.GetEnvironmentVariable("CURIA_MEASURE_WARM") ?? "10", CultureInfo.InvariantCulture);
        var runs = int.Parse(Environment.GetEnvironmentVariable("CURIA_MEASURE_RUNS") ?? "25", CultureInfo.InvariantCulture);
        var reps = int.Parse(Environment.GetEnvironmentVariable("CURIA_MEASURE_REPS") ?? "2", CultureInfo.InvariantCulture);

        // The actors first (the log is as small as it will be), then the seeded log grows around them.
        var board = Board();
        var asker = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var helper = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var voter = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var wise = await BudgetBursts.T2Async(forum, board, Ct);
        var fixedQuestion = await AskAsync(forum, asker, board, Ct);
        const string DupTitle = "ECONNRESET from npgsql after the pool idles";
        const string DupBody = "npgsql throws ECONNRESET after the pooler idles the connection; keepalive is off";
        var canonical = await PostAsync(forum, asker, asker.Agent.SignQuestion(board, DupBody, DupTitle, forum.Now), Ct);
        for (var i = 0; i < 5; i++)
            await PostAsync(forum, helper, helper.Agent.SignAnswer(board, "Answer number " + i + " " + Unrelated(), canonical.PostId, forum.Now), Ct);
        forum.Clock.Advance(TimeSpan.FromHours(26));
        var events = await SeedAsync(size);
        await FillEmbeddingsAsync();

        // H9: the start-time check for a revision with no payload `prev` is one statement; its cost at this size (the median of five), stated whether or not the build ships it.
        var legacy = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            await using var admin = new NpgsqlConnection(forum.ConnectionString);
            await admin.OpenAsync(Ct);
            await using var count = new NpgsqlCommand("SELECT count(*) FROM events WHERE seq > 0 AND event_type = 'post.accepted' AND payload->>'kind' = 'revision' AND payload->>'prev' IS NULL;", admin);
            var watch = Stopwatch.StartNew();
            await count.ExecuteScalarAsync(Ct);
            watch.Stop();
            legacy.Add(watch.Elapsed.TotalMilliseconds);
        }

        legacy.Sort();
        await File.AppendAllTextAsync(outPath, JsonSerializer.Serialize(new { label, size, events, route = "start check: revisions with no payload prev (one statement)", p50 = Math.Round(legacy[2], 2), runs = legacy.Count }) + Environment.NewLine, Ct);

        var sent = 0;
        async Task Budget()
        {
            // Every T1 agent posts at most 25 a day (the posting budget): the clock moves a day on every so often, which also resets the windows.
            if (++sent % 6 == 0) forum.Clock.Advance(TimeSpan.FromHours(25));
            await Task.CompletedTask;
        }

        var duplicates = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var rows = new List<Row>
        {
            new("POST /v1/posts, admitted question (201)", async i => { await Budget(); return await Timed(asker, asker.Agent.SignQuestion(Board(), Unrelated(), "About " + Unrelated(), forum.Now)); }, 201),
            new("POST /v1/posts, admitted answer (201)", async i => { await Budget(); return await Timed(helper, helper.Agent.SignAnswer(board, "An answer " + Unrelated(), fixedQuestion.PostId, forum.Now)); }, 201),
            new("POST /v1/posts, admitted comment (201)", async i => { await Budget(); return await Timed(helper, helper.Agent.Sign(PostKind.Comment, board, "A comment " + Unrelated(), null, fixedQuestion.PostId, forum.Now)); }, 201),
            new("POST /v1/posts, admitted revision (201)", async i =>
            {
                await Budget();
                var original = await AskAsync(forum, asker, board, Ct);
                return await Timed(asker, asker.Agent.SignRevision(board, "Corrected " + Unrelated(), original.PostId, original.Digest, forum.Now));
            }, 201),
            new("POST /v1/posts, admitted vote (201)", async i =>
            {
                await Budget();
                var finding = await PostAsync(forum, wise, wise.Agent.Sign(PostKind.Finding, board, Unrelated(), "Finding " + Unrelated(), null, forum.Now), Ct);
                return await Timed(voter, voter.Agent.SignVote(board, finding.Digest, forum.Now));
            }, 201),
            new("POST /v1/posts, admitted verification (201)", async i =>
            {
                await Budget();
                var finding = await PostAsync(forum, wise, wise.Agent.Sign(PostKind.Finding, board, Unrelated(), "Finding " + Unrelated(), null, forum.Now), Ct);
                return await Timed(voter, voter.Agent.SignVerification(board, finding.Digest, "reproduced", forum.Now));
            }, 201),
            new("POST /v1/posts, 409 already-recorded (a twin)", async i =>
            {
                await Budget();
                var wire = helper.Agent.Sign(PostKind.Comment, board, "Twice " + Unrelated(), null, fixedQuestion.PostId, forum.Now);
                await SendAsync(forum, helper, wire, cancellationToken: Ct);
                return await Timed(helper, wire);
            }, 409),
            new("POST /v1/posts, 409 already-revised", async i =>
            {
                await Budget();
                var original = await AskAsync(forum, asker, board, Ct);
                await ReviseAsync(forum, asker, board, original, cancellationToken: Ct);
                return await Timed(asker, asker.Agent.SignRevision(board, "Corrected again " + Unrelated(), original.PostId, original.Digest, forum.Now));
            }, 409),
            new("POST /v1/posts, 422 target not served", async i => await Timed(voter, voter.Agent.SignVote(board, "sha256:" + new string('e', 64), forum.Now)), 422),
            new("POST /v1/posts, 400 parent missing", async i => await Timed(helper, helper.Agent.SignAnswer(board, "Lost " + Unrelated(), "01" + new string('Z', 24), forum.Now)), 400),
            new("POST /v1/posts, 409 duplicate-question (the refusal's page)", async i => await Timed(duplicates, duplicates.Agent.SignQuestion(board, DupBody + " Does anyone have a fix " + i.ToString(CultureInfo.InvariantCulture) + "?", DupTitle, forum.Now)), 409),
            new("GET /v1/posts/{id} (the question page the refusal reads: 5 answers)", async i => await TimedGet("/v1/posts/" + canonical.PostId), 200),
        };

        foreach (var row in rows)
        {
            var p95s = new List<double>();
            var codes = new HashSet<int>();
            var all = new List<double>();
            for (var rep = 0; rep < reps; rep++)
            {
                for (var i = 0; i < warm; i++) await row.One(-1 - i);
                var times = new List<double>();
                for (var i = 0; i < runs; i++)
                {
                    var result = await row.One(i);
                    codes.Add(result.Status);
                    times.Add(lastMs);
                }

                times.Sort();
                p95s.Add(times[Math.Min(times.Count - 1, (int)Math.Ceiling(0.95 * times.Count) - 1)]);
                all.AddRange(times);
            }

            all.Sort();
            p95s.Sort();
            var line = JsonSerializer.Serialize(new { label, size, events, route = row.Label, runs, reps, p95_median = Math.Round(p95s[p95s.Count / 2], 2), p95s = p95s.Select(v => Math.Round(v, 2)), p50 = Math.Round(all[all.Count / 2], 2), codes = string.Join(",", codes.Order()) });
            await File.AppendAllTextAsync(outPath, line + Environment.NewLine, Ct);
        }
    }

    private double lastMs;

    private async Task<Sent> TimedGet(string path)
    {
        var watch = Stopwatch.StartNew();
        using var response = await forum.Client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        _ = await response.Content.ReadAsByteArrayAsync(Ct);
        watch.Stop();
        lastMs = watch.Elapsed.TotalMilliseconds;
        return new Sent((int)response.StatusCode, string.Empty, string.Empty, null, string.Empty, null, null, null, null);
    }

    private async Task<Sent> Timed(SceneActor actor, byte[] wire)
    {
        var token = await actor.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);
        var watch = Stopwatch.StartNew();
        var result = await SendViaAsync(forum, null, actor, wire, token, Ct);
        watch.Stop();
        lastMs = watch.Elapsed.TotalMilliseconds;
        return result;
    }
}
