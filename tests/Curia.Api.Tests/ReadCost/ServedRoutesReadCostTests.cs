using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Domain;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// Runs a hook once, just before the second read of any kind a request to a path makes: the moment between the acceptor's own read and the read the target is resolved on.
/// </summary>
internal sealed class HookBeforeSecondReadReader(IEventReader inner, IHttpContextAccessor requests, string pathEnd, Func<Task> hook) : IEventReader
{
    private int _reads;
    private int _fired;

    private async Task MaybeAsync()
    {
        if (requests.HttpContext is { } context && context.Request.Path.Value!.EndsWith(pathEnd, StringComparison.Ordinal)
            && Interlocked.Increment(ref _reads) == 2 && Interlocked.Exchange(ref _fired, 1) == 0)
            await hook().ConfigureAwait(false);
    }

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) =>
        inner.ReadByAggregateAsync(aggregateId, cancellationToken);

    public async Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default)
    {
        await MaybeAsync().ConfigureAwait(false);
        return await inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Curia.Application.Reads.LogSlice> ReadAsync(Curia.Application.Reads.ReadPlan plan, CancellationToken cancellationToken = default)
    {
        await MaybeAsync().ConfigureAwait(false);
        return await inner.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// RB3, RB4, RB6, RB14, RB15, RB17 (errata G87, fifth part, R9.73): the five routes a page decides from, held at the route against the counting reader, Postgres's own counters and a flood of forged rows. A route
/// reads one plan (accept: two) and no page of the whole log; a request pays for the rows of its page and for nothing a stranger wrote; what a second store handle appended is served by the very next request.
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements; the filler's count is an integer this test chose.")]
public sealed class ServedRoutesReadCostTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const int Flood = 12_000;

    private static async Task<(int Status, string Body)> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>RB4: each serving route reads one plan and no page of the whole log; the target of an acceptance is a plan, so an acceptance reads three plans (its authentication, its authorization, its target) and no page of the whole log.</summary>
    [Fact]
    public async Task RB4_EachServingRouteReadsOnePlanAndNoPageOfTheWholeLog()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        await scene.AcceptAsync(forum, scene.Answer1, Ct);
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();

        async Task<string> Measure(Func<Task<string>> request)
        {
            await forum.CoverLedgerAsync(Ct);
            counter.Count = 0; counter.Plans = 0; counter.Whole = 0;
            var said = await request();
            return $"{said} | {counter.Whole} whole, {counter.Plans} plan(s)";
        }

        var said = new List<string>
        {
            await Measure(async () => (await GetAsync(client, $"/v1/posts/{scene.Question.PostId}")).Status.ToString(CultureInfo.InvariantCulture)),
            await Measure(async () => (await GetAsync(client, $"/v1/threads/{scene.Question.PostId}")).Status.ToString(CultureInfo.InvariantCulture)),
            await Measure(async () => (await GetAsync(client, $"/v1/boards/{scene.Board}/posts")).Status.ToString(CultureInfo.InvariantCulture)),
            await Measure(async () =>
            {
                using var content = new StringContent(JsonSerializer.Serialize(new { digests = new[] { scene.Question.Digest, scene.Answer1.Digest } }), Encoding.UTF8, "application/json");
                using var response = await client.PostAsync("/v1/posts/batch", content, Ct);
                return ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
            }),
        };

        WholeText.Same(
            string.Join("; ", "200 | 0 whole, 1 plan(s)", "200 | 0 whole, 1 plan(s)", "200 | 0 whole, 1 plan(s)", "200 | 0 whole, 1 plan(s)"),
            string.Join("; ", said));

        // The acceptance of an answer that stands records nothing: its authentication, its authorization and its target's resolution are a plan each, and none is a page of the whole log.
        var token = await scene.Asker.Dpop.GetTokenAsync(client, "http://localhost/oauth/token", forum.Now, Ct);
        counter.Count = 0; counter.Plans = 0; counter.Whole = 0;
        using (var response = await scene.Asker.Dpop.PostAsync(
            client, $"http://localhost/v1/posts/{scene.Answer1.PostId}/accept", token,
            Encoding.UTF8.GetBytes("{}"), forum.Now, Ct, contentType: "application/json"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        WholeText.Same("0 whole, 3 plan(s)", $"{counter.Whole} whole, {counter.Plans} plan(s)");
    }

    /// <summary>RB3: freshness with no clock. What a second store handle appended (an answer, an acceptance, a revision) is served by the very next request; nothing is carried.</summary>
    [Fact]
    public async Task RB3_WhatAnotherHandleAppendedIsServedByTheVeryNextRequest()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        string Member(string json, params string[] path)
        {
            using var doc = JsonDocument.Parse(json);
            var element = doc.RootElement;
            foreach (var name in path) element = element.GetProperty(name);
            return element.ToString();
        }

        var before = await GetAsync(forum.Client, $"/v1/posts/{scene.Question.PostId}");
        WholeText.Same("2", Member(before.Body, "provenance", "answers", "served"));

        var third = await AcceptedAnswerScene.PostAsync(forum, scene.Answerer, scene.Answerer.Agent.SignAnswer(scene.Board, "A third answer " + Guid.NewGuid().ToString("N"), scene.Question.PostId, forum.Now), Ct);
        await scene.AcceptAsync(forum, third, Ct);
        var after = await GetAsync(forum.Client, $"/v1/posts/{scene.Question.PostId}");

        WholeText.Same("3 | " + third.PostId, Member(after.Body, "provenance", "answers", "served") + " | " + Member(after.Body, "provenance", "accepted_answer", "post_id"));
    }

    /// <summary>
    /// RB14: an acceptance's two reads stay two (the acceptor's own, then the target's). A competing acceptance of another answer of the same thread lands, appended through the store and bypassing the gate,
    /// between them. The receipt is the write's own (it names the replaced answer and records one row), never two rows for one call.
    /// </summary>
    [Fact]
    public async Task RB14_ACompetingAcceptanceBetweenTheTwoReadsIsReplacedAndOneRowIsRecorded()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        var store = forum.Services.GetRequiredService<IEventStore>();
        async Task<int> Acceptances()
        {
            var thread = Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(scene.Question.PostId)), Ct));
            return thread.Count(e => e.Event.Type.Value == "answer.accepted");
        }

        var before = await Acceptances();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => new HookBeforeSecondReadReader(sp.GetRequiredService<IEventStore>(), sp.GetRequiredService<IHttpContextAccessor>(), "/accept", async () =>
            {
                var version = Require(AggregateVersion.From(Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(scene.Question.PostId)), Ct)).Count));
                Require(await store.AppendAsync(Require(AggregateId.Create(scene.Question.PostId)), version,
                [
                    new DomainEvent(
                        Require(EventId.Create("01RB14" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant())), Require(EventType.Create("answer.accepted")), Require(ActorId.Create(scene.Asker.Agent.AgentId)),
                        new Curia.Canon.Json.JsonValue.Object([new("thread_root", new Curia.Canon.Json.JsonValue.String(scene.Question.PostId)), new("answer_id", new Curia.Canon.Json.JsonValue.String(scene.Answer2.PostId)), new("accepted_by", new Curia.Canon.Json.JsonValue.String(scene.Asker.Agent.AgentId))])),
                ], Ct));
            }));
        }));
        using var client = host.CreateClient();

        using var response = await scene.Asker.Dpop.PostAsync(
            client, $"http://localhost/v1/posts/{scene.Answer1.PostId}/accept", await scene.Asker.Dpop.GetTokenAsync(client, "http://localhost/oauth/token", forum.Now, Ct),
            Encoding.UTF8.GetBytes("{}"), forum.Now, Ct, contentType: "application/json");
        var body = await response.Content.ReadAsStringAsync(Ct);
        using var receipt = JsonDocument.Parse(body);

        WholeText.Same(
            $"201 | already_accepted False | replaced {scene.Answer2.PostId} | +2 rows (the competitor's and the call's)",
            $"{(int)response.StatusCode} | already_accepted {receipt.RootElement.GetProperty("already_accepted")} | replaced {receipt.RootElement.GetProperty("replaced_answer").GetString()} | +{await Acceptances() - before} rows (the competitor's and the call's)");
    }

    /// <summary>
    /// RB15: a flood is paid by the reader of its stream. Rows forged into one stream (a database credential's act) are read by no request that names none of that stream's posts: a post, a thread and a board
    /// that hold no post by its owner make no read of its rows.
    /// </summary>
    [Fact]
    public async Task RB15_AFloodOfForgedRowsInOneStreamIsReadByNoRequestThatDoesNotNameIt()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        var victim = "urn:curia:agent:rb15-victim-" + Guid.NewGuid().ToString("N")[..8];
        await using (var connection = new NpgsqlConnection(forum.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var fill = new NpgsqlCommand(
                "INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload) SELECT 'rb15-' || g || '-' || @s, 'agent.key-bound', @a, @a, jsonb_build_object('agent_id', @a, 'kid', 'rb15k' || g, 'reason', 'forged') FROM generate_series(1, 400) g;",
                connection);
            fill.Parameters.AddWithValue("a", victim);
            fill.Parameters.AddWithValue("s", Guid.NewGuid().ToString("N")[..8]);
            await fill.ExecuteNonQueryAsync(Ct);
        }

        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();
        foreach (var path in new[] { $"/v1/posts/{scene.Question.PostId}", $"/v1/threads/{scene.Question.PostId}", $"/v1/boards/{scene.Board}/posts" })
        {
            lock (counter.Streams) counter.Streams.Clear();
            var (status, _) = await GetAsync(client, path);
            Assert.Equal(200, status);
            string[] seen;
            lock (counter.Streams) seen = [.. counter.Streams];
            Assert.True(seen.Length > 0, $"NOT REACHED: {path} read no row at all");
            WholeText.Same($"{path}: 0 row(s) of the forged stream", $"{path}: {seen.Count(s => s == victim)} row(s) of the forged stream");
        }
    }

    /// <summary>RB17: a thread twelve comments deep is returned whole by one request; and a forged parent cycle (two rows that name each other) neither hangs nor answers 5xx.</summary>
    [Fact]
    public async Task RB17_AThreadTwelveDeepIsServedWholeAndAForgedCycleEnds()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        var parent = scene.Question.PostId;
        var made = new List<string>();
        await using (var chain = new NpgsqlConnection(forum.ConnectionString))
        {
            await chain.OpenAsync(Ct);
            for (var depth = 0; depth < 12; depth++)
            {
                var id = $"rb17-{depth}-{Guid.NewGuid():N}"[..30];
                await using var copy = new NpgsqlCommand(
                    "INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload) SELECT @id, event_type, @id, actor_id, jsonb_set(jsonb_set(jsonb_set(payload, '{post_id}', to_jsonb(@id::text)), '{parent}', to_jsonb(@parent::text)), '{digest}', to_jsonb('sha256:' || md5(@id) || md5(@id || 'x'))) FROM events WHERE event_id = @comment;",
                    chain);
                copy.Parameters.AddWithValue("id", id);
                copy.Parameters.AddWithValue("parent", parent);
                copy.Parameters.AddWithValue("comment", scene.Comment.PostId);
                await copy.ExecuteNonQueryAsync(Ct);
                made.Add(id);
                parent = id;
            }
        }

        var thread = await GetAsync(forum.Client, $"/v1/threads/{scene.Question.PostId}");
        Assert.Equal(200, thread.Status);
        using var doc = JsonDocument.Parse(thread.Body);
        var ids = doc.RootElement.EnumerateArray().Select(e => e.GetProperty("post_id").GetString()).ToArray();
        Assert.True(made.All(ids.Contains), "a comment of the twelve-deep chain is missing from the thread");

        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await using (var cycle = new NpgsqlCommand(
            "INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload) VALUES (@a, 'post.accepted', @a, 'urn:curia:agent:x', jsonb_build_object('post_id', @a, 'canonical', '{}', 'signature', 's', 'digest', 'sha256:' || repeat('a', 64), 'author', 'urn:curia:agent:x', 'board', 'cyc', 'kind', 'comment', 'parent', @b, 'server_ts', '2026-11-28T00:00:00Z', 'risk_flags', '[]'::jsonb)), (@b, 'post.accepted', @b, 'urn:curia:agent:x', jsonb_build_object('post_id', @b, 'canonical', '{}', 'signature', 's', 'digest', 'sha256:' || repeat('b', 64), 'author', 'urn:curia:agent:x', 'board', 'cyc', 'kind', 'comment', 'parent', @a, 'server_ts', '2026-11-28T00:00:00Z', 'risk_flags', '[]'::jsonb));", connection))
        {
            cycle.Parameters.AddWithValue("a", "cyc-a-" + suffix);
            cycle.Parameters.AddWithValue("b", "cyc-b-" + suffix);
            await cycle.ExecuteNonQueryAsync(Ct);
        }

        var forged = await GetAsync(forum.Client, $"/v1/threads/cyc-a-{suffix}");
        Assert.True(forged.Status is 200 or 404, $"a forged parent cycle answered {forged.Status}: {forged.Body}");
    }

    private static T Require<T>(Result<T> result) =>
        result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    /// <summary>
    /// RB6: Postgres's own counters. The same four page requests are made over the log and again after twelve thousand enrolment-shaped rows (each with its stored leaf) have been added: the heap tuples
    /// fetched do not grow with the log, and the index entries read grow by at most the window pass over the keys and the one index-only pass over the leaves that each plan makes.
    /// </summary>
    [Fact]
    public async Task RB6_APageRequestsHeapReadsDoNotGrowWithTheLogAndItsIndexReadsGrowByThePassesItMakes()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        await scene.AcceptAsync(forum, scene.Answer1, Ct);

        (string Name, Func<Task<string>> Request)[] routes =
        [
            ("GET post", async () => $"{(await GetAsync(forum.Client, $"/v1/posts/{scene.Question.PostId}")).Status}"),
            ("GET thread", async () => $"{(await GetAsync(forum.Client, $"/v1/threads/{scene.Question.PostId}")).Status}"),
            ("GET board", async () => $"{(await GetAsync(forum.Client, $"/v1/boards/{scene.Board}/posts")).Status}"),
            ("POST batch", async () =>
            {
                using var content = new StringContent(JsonSerializer.Serialize(new { digests = new[] { scene.Question.Digest, scene.Answer1.Digest } }), Encoding.UTF8, "application/json");
                using var response = await forum.Client.PostAsync("/v1/posts/batch", content, Ct);
                return ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
            }),
        ];

        await PadAsync(Unrelated, Padding);
        await AnalyseAsync();
        foreach (var (_, request) in routes) _ = await request();
        var small = await MeasureAsync(routes);
        Assert.True(small.Heap > 0 && small.Index > 0, $"NOT REACHED: the four requests moved the counters by {small}");

        await using (var connection = new NpgsqlConnection(forum.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using (var fill = new NpgsqlCommand(
                $"""
                INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, leaf_hash)
                SELECT 'rb6-flood-' || g, 'agent.enrolled', 'urn:curia:agent:rb6-flood-' || g, 'urn:curia:agent:rb6-flood-' || g,
                       jsonb_build_object('agent_id', 'urn:curia:agent:rb6-flood-' || g, 'kid', 'rb6k' || g, 'reason', 'flood'), decode(md5('x' || g) || md5('y' || g), 'hex')
                FROM generate_series(1, {Flood.ToString(CultureInfo.InvariantCulture)}) g;
                """, connection))
                await fill.ExecuteNonQueryAsync(Ct);
        }

        await AnalyseAsync();
        foreach (var (_, request) in routes) _ = await request();
        var big = await MeasureAsync(routes);
        TestContext.Current.SendDiagnosticMessage($"RB6: with {Flood} more rows the four requests fetched {small.Heap} -> {big.Heap} heap tuples and read {small.Index} -> {big.Index} index entries");
        var problems = new List<string>();

        // Heap tuples: the page's rows and the key lists, and the posts' streams; the flood is enrolments by other identities and costs the readers of none of their streams.
        if (big.Heap > small.Heap + 8 * routes.Length) problems.Add($"heap tuples fetched grew from {small.Heap} to {big.Heap} with {Flood} more rows");

        // Index entries: each plan makes at most one window pass over the primary key (its rank) or one index-only pass over the leaves, and the leaves are always one: two passes each, plus the statements' own.
        if (big.Index > small.Index + (3L * Flood * routes.Length))
            problems.Add($"index entries read grew from {small.Index} to {big.Index}, more than three passes over {Flood} rows for each of {routes.Length} requests");

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// BW3 (errata G93, brief "a page reads what it renders"): Postgres's own counters. The same four page requests are made over the scene and again after two thousand posts by the scene's own authors (on boards no request names, each
    /// a comment under nothing the pages show) have been added: the heap tuples fetched do not grow with what the authors wrote elsewhere, within a stated constant for each request. Red on the base, whose plans read every post of each
    /// author with its stream; the answers of the pages are equal there (BW1), so only the counters show it.
    /// </summary>
    [Fact]
    public async Task BW3_APageRequestsHeapReadsDoNotGrowWithWhatItsAuthorsWroteElsewhere()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        await scene.AcceptAsync(forum, scene.Answer1, Ct);
        await AssertReadsDoNotGrowAsync(
            scene,
            [
                ("GET post", () => Task.FromResult($"/v1/posts/{scene.Question.PostId}")),
                ("GET thread", () => Task.FromResult($"/v1/threads/{scene.Question.PostId}")),
                ("GET board", () => Task.FromResult($"/v1/boards/{scene.Board}/posts")),
            ],
            batch: true,
            accept: false,
            paddingAuthors: [scene.Asker.Agent.AgentId, scene.Answerer.Agent.AgentId]);
    }

    /// <summary>
    /// BW3 for the acceptance's target: the caller's own posture read is the one read of an identity's posts there is (brief section 7: it is not a page), so the padding is written by the answer's author and not by the asker who calls; the
    /// target resolution (the answer, its chain, its thread's root) reads nothing the answerer wrote elsewhere.
    /// </summary>
    [Fact]
    public async Task BW3_TheAcceptanceTargetsHeapReadsDoNotGrowWithWhatTheAnswersAuthorWroteElsewhere()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        await scene.AcceptAsync(forum, scene.Answer1, Ct);
        await AssertReadsDoNotGrowAsync(scene, [], batch: false, accept: true, paddingAuthors: [scene.Answerer.Agent.AgentId]);
    }

    private async Task AssertReadsDoNotGrowAsync(AcceptedAnswerScene scene, (string Name, Func<Task<string>> Path)[] gets, bool batch, bool accept, string[] paddingAuthors)
    {
        var token = await scene.Asker.Dpop.GetTokenAsync(forum.Client, "http://localhost/oauth/token", forum.Now, Ct);
        var routes = new List<(string Name, Func<Task<string>> Request)>();
        foreach (var (name, path) in gets) routes.Add((name, async () => $"{(await GetAsync(forum.Client, await path())).Status}"));
        if (batch)
            routes.Add(("POST batch", async () =>
            {
                using var content = new StringContent(JsonSerializer.Serialize(new { digests = new[] { scene.Question.Digest, scene.Answer1.Digest } }), Encoding.UTF8, "application/json");
                using var response = await forum.Client.PostAsync("/v1/posts/batch", content, Ct);
                return ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
            }));
        if (accept)
            routes.Add(("POST accept", async () =>
            {
                using var response = await scene.Asker.Dpop.PostAsync(forum.Client, $"http://localhost/v1/posts/{scene.Answer1.PostId}/accept", token, Encoding.UTF8.GetBytes("{}"), forum.Now, Ct, contentType: "application/json");
                return ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
            }));

        await PadAsync(Unrelated, Padding);
        await AnalyseAsync();
        foreach (var (_, request) in routes) _ = await request();
        var small = await MeasureAsync(routes);
        Assert.True(small.Heap > 0, $"NOT REACHED: the requests moved the counters by {small}");

        await PadAsync(paddingAuthors, Padding);

        await AnalyseAsync();
        foreach (var (_, request) in routes) _ = await request();
        var big = await MeasureAsync(routes);
        TestContext.Current.SendDiagnosticMessage($"BW3: with {Padding} more posts by the authors the {routes.Count} requests fetched {small.Heap} -> {big.Heap} heap tuples");

        const int Constant = 12;
        Assert.True(big.Heap <= small.Heap + Constant * routes.Count, $"heap tuples fetched grew from {small.Heap} to {big.Heap} with {Padding} more posts by the pages' authors (allowed: {Constant} for each of {routes.Count} requests)");
    }

    private const int Padding = 2000;

    /// <summary>The authors of the rows both measurements stand on: nobody any request names.</summary>
    private static readonly string[] Unrelated = ["urn:curia:agent:bw3-unrelated-a", "urn:curia:agent:bw3-unrelated-b"];

    /// <summary>Posts by <paramref name="authors"/> in turn, on boards no request names, each a comment under nothing a page shows.</summary>
    private async Task PadAsync(string[] authors, int count)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var fill = new NpgsqlCommand(
            """
            INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, leaf_hash)
            SELECT 'bw3-' || g || '-' || @s, 'post.accepted', 'bw3-' || g || '-' || @s, (@authors)[1 + g % cardinality(@authors)],
                   jsonb_build_object('post_id', 'bw3-' || g || '-' || @s, 'canonical', '{}', 'signature', 's', 'digest', 'sha256:' || md5('bw3' || g || @s) || md5('x' || g || @s),
                                      'author', (@authors)[1 + g % cardinality(@authors)], 'board', 'bw3pad' || (g % 6), 'kind', 'comment', 'server_ts', '2026-11-28T00:00:00Z', 'risk_flags', '[]'::jsonb),
                   decode(md5('x' || g || @s) || md5('y' || g || @s), 'hex')
            FROM generate_series(1, @n) g;
            """, connection);
        fill.Parameters.AddWithValue("s", Guid.NewGuid().ToString("N")[..8]);
        fill.Parameters.AddWithValue("authors", authors);
        fill.Parameters.AddWithValue("n", count);
        await fill.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>
    /// Both measurements of a comparison are taken on a large analysed table (item 498 (a)). Without statistics the planner's choice is chance, and on the scene's few hundred rows its choice with statistics is a
    /// sequential scan: the first figure was then the whole table (1,617 tuples for the four page requests, against 184 after the padding), which hid any growth below the difference.
    /// </summary>
    private async Task AnalyseAsync()
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var vacuum = new NpgsqlCommand("VACUUM (ANALYZE) events;", connection);
        await vacuum.ExecuteNonQueryAsync(Ct);
    }

    private async Task<(long Heap, long Index)> StatsAsync()
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using (var clear = new NpgsqlCommand("SELECT pg_stat_clear_snapshot();", connection))
            await clear.ExecuteNonQueryAsync(Ct);

        await using var command = new NpgsqlCommand(
            "SELECT COALESCE(t.idx_tup_fetch, 0) + COALESCE(t.seq_tup_read, 0), COALESCE((SELECT sum(idx_tup_read) FROM pg_stat_user_indexes WHERE relname = 'events'), 0) FROM pg_stat_user_tables t WHERE t.relname = 'events';",
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return (reader.GetInt64(0), (long)reader.GetDecimal(1));
    }

    private async Task<(long Heap, long Index)> MeasureAsync(IEnumerable<(string Name, Func<Task<string>> Request)> requests)
    {
        var before = await SettledStatsAsync();
        foreach (var (name, request) in requests)
        {
            var said = await request();
            Assert.True(said.StartsWith("200", StringComparison.Ordinal), $"{name}: expected 200, actual {said}");
        }

        var after = await SettledStatsAsync();
        return (after.Heap - before.Heap, after.Index - before.Index);
    }

    /// <summary>
    /// Postgres flushes a backend's counters when the backend goes idle, and an idle backend with counters it has not flushed retries only after ten seconds (PGSTAT_IDLE_INTERVAL), so a fixed eleven-second wait sometimes read a
    /// partial count (CI saw +2,167 of a real +12,000 and called it growth, and a run that read none of it called a whole-log read green). The counters are read after twelve seconds and then until they have not moved for two seconds.
    /// </summary>
    private async Task<(long Heap, long Index)> SettledStatsAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(12), Ct);
        var last = await StatsAsync();
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
            var now = await StatsAsync();
            if (now == last) return now;
            last = now;
        }

        return last;
    }
}
