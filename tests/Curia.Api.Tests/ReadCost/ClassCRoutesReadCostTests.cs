using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.OperatorTool;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// Runs a hook once, inside the plan that carries it, just before its <paramref name="beforeStage"/>th stage, for a request to <paramref name="path"/> whose plan has <paramref name="stages"/> stages. The hook runs in the plan's own
/// snapshot's wait, so a writer that commits there is in none of the stages that follow. <see cref="Fired"/> says whether it ran: a probe asserts it, because a hook at a read the route no longer makes does not fire and a probe that
/// cannot fire reads as a pass (trap 309).
/// </summary>
internal sealed class StageHookReader(IEventReader inner, IHttpContextAccessor requests, string path, int stages, int beforeStage, Func<Task> hook) : IEventReader
{
    private int _fired;

    internal bool Fired => Volatile.Read(ref _fired) == 1;

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) =>
        inner.ReadByAggregateAsync(aggregateId, cancellationToken);

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default) =>
        inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken);

    public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var mine = requests.HttpContext is { } context && string.Equals(context.Request.Path.Value, path, StringComparison.Ordinal);
        var views = plan.ViewStages;
        var count = views.IsEmpty ? plan.Stages.Count : views.Length;
        if (!mine || count != stages) return inner.ReadAsync(plan, cancellationToken);

        if (!views.IsEmpty)
        {
            var wrappedViews = views.Select((stage, i) => (Func<StageView, IReadOnlyList<ReadClause>>)(view =>
            {
                if (i == beforeStage && Interlocked.Exchange(ref _fired, 1) == 0) hook().GetAwaiter().GetResult();
                return stage(view);
            })).ToArray();
            return inner.ReadAsync(PlanHooks.Rewrapped(plan, ReadPlan.StagedWithView(wrappedViews)), cancellationToken);
        }

        var wrapped = plan.Stages.Select((stage, i) => (Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>)(rows =>
        {
            if (i == beforeStage && Interlocked.Exchange(ref _fired, 1) == 0) hook().GetAwaiter().GetResult();
            return stage(rows);
        })).ToArray();
        return inner.ReadAsync(PlanHooks.Rewrapped(plan, ReadPlan.Staged(wrapped)), cancellationToken);
    }
}

/// <summary>
/// Runs a hook once on a request to <paramref name="path"/>, just after the plan of <paramref name="stages"/> stages and no view stages has been read and before the next plan is: the point between the inbox's own read set
/// (AgentRead's three stages) and the selection's plan (RL9c). <see cref="Fired"/> says whether it ran, and a probe asserts it (trap 309).
/// </summary>
internal sealed class AfterPlanHookReader(IEventReader inner, IHttpContextAccessor requests, string path, int stages, Func<Task> hook) : IEventReader
{
    private int _fired;

    internal bool Fired => Volatile.Read(ref _fired) == 1;

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) =>
        inner.ReadByAggregateAsync(aggregateId, cancellationToken);

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default) =>
        inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken);

    public async Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var slice = await inner.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        var mine = requests.HttpContext is { } context && string.Equals(context.Request.Path.Value, path, StringComparison.Ordinal);
        if (mine && plan.ViewStages.IsEmpty && plan.Stages.Count == stages && Interlocked.Exchange(ref _fired, 1) == 0) await hook().ConfigureAwait(false);
        return slice;
    }
}

/// <summary>
/// RL3, RL4, RL9, RL10, RL12 (errata G87, seventh part, R9.83, R9.84, R11.122): the two class C read routes held at the route. <c>GET /v1/boards</c> and <c>GET /v1/inbox</c> read plans and no page of the whole log; what a second
/// store handle appended is served by the very next request; a write that commits between two stages of a plan is in none of them; the published read sets name no whole read; and the second page of the board list is the log as of
/// its cursor's bound, a withhold appended after the first page not reaching it.
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements; the filler's count is an integer this test chose.")]
public sealed partial class ClassCRoutesReadCostTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(int Status, string Body)> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<(int Status, string Body)> InboxAsync(HttpClient client, SceneActor reader, string query)
    {
        var token = await reader.Dpop.GetTokenAsync(client, "http://localhost/oauth/token", forum.Now, Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/inbox" + query);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("DPoP", token);
        request.Headers.Add("DPoP", reader.Dpop.Proof("GET", "http://localhost/v1/inbox", forum.Now, token, nonce: null));
        using var response = await client.SendAsync(request, Ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>A question on <paramref name="board"/> by a fresh agent, through the route.</summary>
    private async Task<ScenePost> AskAsync(string board, string? stem = null)
    {
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "rl-asker", Ct);
        var nonce = Suffix();
        return await AcceptedAnswerScene.PostAsync(forum, asker, asker.Agent.SignQuestion(board, $"{stem ?? "A question"} {nonce}", $"Body {nonce}", forum.Now), Ct);
    }

    private static string[] BoardNames(string body)
    {
        using var doc = JsonDocument.Parse(body);
        return [.. doc.RootElement.GetProperty("boards").EnumerateArray().Select(b => b.GetProperty("board").GetString()!)];
    }

    private static JsonElement Row(string body, string board)
    {
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("boards").EnumerateArray().Single(b => b.GetProperty("board").GetString() == board).Clone();
    }

    /// <summary>RL4: the board list reads one plan and no page of the whole log, on a first page and on a continuation.</summary>
    [Fact]
    public async Task RL4_TheBoardListReadsOnePlanAndNoPageOfTheWholeLog()
    {
        var stem = Suffix();
        await AskAsync($"rl4a-{stem}");
        await AskAsync($"rl4b-{stem}");
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();

        await forum.CoverLedgerAsync(Ct);
        counter.Count = 0; counter.Plans = 0; counter.Whole = 0;
        var first = await GetAsync(client, "/v1/boards?limit=1");
        var firstSaid = $"{first.Status} | {counter.Whole} whole, {counter.Plans} plan(s)";
        using var parsed = JsonDocument.Parse(first.Body);
        var cursor = parsed.RootElement.GetProperty("next_cursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor), "NOT REACHED: the first page of one row names no continuation, so no second page can be read");

        await forum.CoverLedgerAsync(Ct);
        counter.Count = 0; counter.Plans = 0; counter.Whole = 0;
        var second = await GetAsync(client, "/v1/boards?limit=1&cursor=" + Uri.EscapeDataString(cursor!));
        var secondSaid = $"{second.Status} | {counter.Whole} whole, {counter.Plans} plan(s)";

        WholeText.Same("200 | 0 whole, 1 plan(s); 200 | 0 whole, 1 plan(s)", firstSaid + "; " + secondSaid);
    }

    /// <summary>RL4: the inbox makes no page of the whole log: its authorization is the agent's own read set and its selection one plan of the index.</summary>
    [Fact]
    public async Task RL4_TheInboxReadsNoPageOfTheWholeLog()
    {
        var board = $"rl4i-{Suffix()}";
        await AskAsync(board);
        var reader = await AcceptedAnswerScene.EnrolAsync(forum, "rl-reader", Ct);
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();

        await forum.CoverLedgerAsync(Ct);
        counter.Count = 0; counter.Plans = 0; counter.Whole = 0;
        var said = await InboxAsync(client, reader, $"?board={board}");

        Assert.True(said.Status == 200, said.Body);
        // Four plans and no page of the whole log: authentication's reads, the reader's own read set (R5.28) and the selection (R9.84); a second read of the reader would be a fifth (FRL11).
        WholeText.Same("0 whole, 4 plan(s)", $"{counter.Whole} whole, {counter.Plans} plan(s)");
    }

    /// <summary>RL3: freshness with no clock. What a second store handle appended (a question on a new board, a withhold and its restoration) is served by the very next request, by both routes.</summary>
    [Fact]
    public async Task RL3_WhatAnotherHandleAppendedIsServedByTheVeryNextRequest()
    {
        var board = $"rl3-{Suffix()}";
        var reader = await AcceptedAnswerScene.EnrolAsync(forum, "rl3-reader", Ct);

        var absent = await GetAsync(forum.Client, "/v1/boards?board=" + board);
        WholeText.Same("0", JsonDocument.Parse(absent.Body).RootElement.GetProperty("total").ToString());

        var question = await AskAsync(board);
        var listed = await GetAsync(forum.Client, "/v1/boards?board=" + board);
        WholeText.Same("1 | 1 | 1", string.Join(" | ", Row(listed.Body, board).GetProperty("posts").ToString(), Row(listed.Body, board).GetProperty("authors").ToString(), JsonDocument.Parse(listed.Body).RootElement.GetProperty("total").ToString()));

        var inbox = await InboxAsync(forum.Client, reader, "?board=" + board);
        WholeText.Same(question.PostId, JsonDocument.Parse(inbox.Body).RootElement.GetProperty("results")[0].GetProperty("post_id").GetString()!);

        await forum.WithholdAsync(question.PostId, Ct);
        var withheld = await GetAsync(forum.Client, "/v1/boards?board=" + board);
        var withheldInbox = await InboxAsync(forum.Client, reader, "?board=" + board);
        WholeText.Same("0 | 0 | board", JsonDocument.Parse(withheld.Body).RootElement.GetProperty("total").ToString() + " | " + JsonDocument.Parse(withheldInbox.Body).RootElement.GetProperty("results").GetArrayLength() + " | " + string.Join(",", JsonDocument.Parse(withheldInbox.Body).RootElement.GetProperty("unmatched_filters").EnumerateArray().Select(e => e.GetString())));

        await forum.RestoreAsync(question.PostId, Ct);
        var restored = await GetAsync(forum.Client, "/v1/boards?board=" + board);
        WholeText.Same("1", JsonDocument.Parse(restored.Body).RootElement.GetProperty("total").ToString());
    }

    /// <summary>
    /// RL9a (R14.15's shape): the board list's two stages are one snapshot. A restoration that commits between stage 1 (the index's tally, the moderation records) and stage 2 (the moderation streams the first named) is in
    /// neither: the board is listed as the snapshot had it (its withheld post not counted), and the very next request lists it as the log then was. A stage 2 that read in a snapshot of its own would count both.
    /// </summary>
    [Fact]
    public async Task RL9a_ARestorationBetweenTheTwoStagesOfTheBoardListIsInNeitherAndTheNextRequestSeesIt()
    {
        var board = $"rl9a-{Suffix()}";
        await AskAsync(board);
        var other = await AskAsync(board);
        await forum.WithholdAsync(other.PostId, Ct);

        StageHookReader? hook = null;
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => hook = new StageHookReader(sp.GetRequiredService<IEventStore>(), sp.GetRequiredService<IHttpContextAccessor>(), "/v1/boards", 2, 1, () => forum.RestoreAsync(other.PostId, Ct)));
        }));
        using var client = host.CreateClient();

        var during = await GetAsync(client, "/v1/boards?board=" + board);
        Assert.True(hook is not null && hook.Fired, "NOT REACHED: the hook did not fire (the route reads no plan of two stages)");
        WholeText.Same("1", Row(during.Body, board).GetProperty("posts").ToString());

        var after = await GetAsync(client, "/v1/boards?board=" + board);
        WholeText.Same("2", Row(after.Body, board).GetProperty("posts").ToString());
    }

    /// <summary>
    /// RL9b: the inbox's selection is one snapshot: a restoration that commits between the first and the second stage of its plan is in none of them, so the question is not served, and the next request serves it.
    /// </summary>
    [Fact]
    public async Task RL9b_ARestorationBetweenTheStagesOfTheInboxSelectionIsInNoneOfThemAndTheNextRequestSeesIt()
    {
        var board = $"rl9b-{Suffix()}";
        var question = await AskAsync(board);
        await forum.WithholdAsync(question.PostId, Ct);
        var reader = await AcceptedAnswerScene.EnrolAsync(forum, "rl9b-reader", Ct);

        StageHookReader? hook = null;
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => hook = new StageHookReader(sp.GetRequiredService<IEventStore>(), sp.GetRequiredService<IHttpContextAccessor>(), "/v1/inbox", ReadPlan.SearchPlanStages, 1, () => forum.RestoreAsync(question.PostId, Ct)));
        }));
        using var client = host.CreateClient();

        var during = await InboxAsync(client, reader, "?board=" + board);
        Assert.True(hook is not null && hook.Fired, "NOT REACHED: the hook did not fire (the route reads no plan of five stages)");
        WholeText.Same("0", JsonDocument.Parse(during.Body).RootElement.GetProperty("results").GetArrayLength().ToString(CultureInfo.InvariantCulture));

        var after = await InboxAsync(client, reader, "?board=" + board);
        WholeText.Same("1", JsonDocument.Parse(after.Body).RootElement.GetProperty("results").GetArrayLength().ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// RL9c (errata G87, seventh part, non-property (i)): the inbox's two reads, the reader's own read set and then the selection's plan, are two snapshots, and this pins the order. The hook fires before the plan's first stage,
    /// after the reader's own read: (i) the reader answers a question, which is not in `answered` (read before), so the question is listed and counted open and its hit states the answer, and the next request excludes it;
    /// (ii) another open question is withheld and (iii) a question is accepted by its asker, both in the plan's snapshot, so the first is not served and the second is not open on this request. No scene helper declares a key
    /// compromised (the one that does is private to the browse probes), so (iv), a declaration of the reader's key, is not held here. Pins the order; moving the reads together changes it on purpose.
    /// </summary>
    [Fact]
    public async Task RL9c_AnAnswerTheReaderMakesBetweenTheInboxsTwoReadsIsListedOpenAndStatedAndTheNextRequestExcludesIt()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        var board = scene.Board;
        var reader = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var answered = await AskAsync(board);
        var withheld = await AskAsync(board);

        AfterPlanHookReader? hook = null;
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => hook = new AfterPlanHookReader(sp.GetRequiredService<IEventStore>(), sp.GetRequiredService<IHttpContextAccessor>(), "/v1/inbox", 3, async () =>
            {
                await AcceptedAnswerScene.PostAsync(forum, reader, reader.Agent.SignAnswer(board, "The reader's own answer, made between the two reads.", answered.PostId, forum.Now), Ct);
                await forum.WithholdAsync(withheld.PostId, Ct);
                await scene.AcceptAsync(forum, scene.Answer1, Ct);
            }));
        }));
        using var client = host.CreateClient();

        var during = await InboxAsync(client, reader, "?board=" + board);
        Assert.True(hook is not null && hook.Fired, "NOT REACHED: the hook did not fire (the route reads no own plan of three stages)");
        Assert.True(during.Status == 200, during.Body);
        var listedDuring = JsonDocument.Parse(during.Body).RootElement.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("post_id").GetString()!).ToArray();

        // Errata G94 (B5.3): the questions the reader has answered are the selection's own anti-join, in the selection's snapshot, so the answer made between the two reads is already excluded.
        Assert.DoesNotContain(answered.PostId, listedDuring);
        Assert.DoesNotContain(withheld.PostId, listedDuring);
        Assert.DoesNotContain(scene.Question.PostId, listedDuring);

        var after = await InboxAsync(client, reader, "?board=" + board);
        var listedAfter = JsonDocument.Parse(after.Body).RootElement.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("post_id").GetString()!).ToArray();
        Assert.DoesNotContain(answered.PostId, listedAfter);
    }

    /// <summary>
    /// RL12 / RL1 (the cursor's bound): the second page of the board list is the log as of its cursor's bound, moderation included. A board whose only post is withheld after the first page is still listed on the
    /// second, and the page that follows a fresh query does not list it.
    /// </summary>
    [Fact]
    public async Task RL12_ThePageAfterACursorIsTheLogAsOfItsBoundAndAWithholdAfterTheFirstPageDoesNotReachIt()
    {
        var stem = Suffix();
        var alone = await AskAsync($"rl12a-{stem}");
        await AskAsync($"rl12b-{stem}");
        await AskAsync($"rl12b-{stem}");   // two posts: the board with the most posts sorts first
        var first = await GetAsync(forum.Client, "/v1/boards?limit=1&board=rl12a-" + stem);
        var firstTotal = JsonDocument.Parse(first.Body).RootElement.GetProperty("total").GetInt32();
        Assert.Equal(1, firstTotal);

        // A cursor from the unfiltered list at limit 1, taken now; then the withhold; then the cursor is used.
        var listed = await GetAsync(forum.Client, "/v1/boards?limit=1");
        var cursor = JsonDocument.Parse(listed.Body).RootElement.GetProperty("next_cursor").GetString()!;
        var total = JsonDocument.Parse(listed.Body).RootElement.GetProperty("total").GetInt32();
        await forum.WithholdAsync(alone.PostId, Ct);

        var continued = await GetAsync(forum.Client, "/v1/boards?limit=1&cursor=" + Uri.EscapeDataString(cursor));
        Assert.Equal(200, continued.Status);
        Assert.Equal(total, JsonDocument.Parse(continued.Body).RootElement.GetProperty("total").GetInt32());

        var fresh = await GetAsync(forum.Client, "/v1/boards?limit=1");
        Assert.Equal(total - 1, JsonDocument.Parse(fresh.Body).RootElement.GetProperty("total").GetInt32());
        await forum.RestoreAsync(alone.PostId, Ct);
    }

    private const int Flood = 12_000;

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

    /// <summary>The counters the requests moved, together: a backend publishes what it counted when it has been idle for ten seconds, so a phase makes all its requests and waits once.</summary>
    private async Task<(long Heap, long Index)> MeasureAsync(IEnumerable<Func<Task<(int Status, string Body)>>> requests)
    {
        var before = await StatsAsync();
        foreach (var request in requests)
        {
            var said = await request();
            Assert.True(said.Status == 200, said.Body);
        }

        await Task.Delay(TimeSpan.FromSeconds(11), Ct);
        var after = await StatsAsync();
        return (after.Heap - before.Heap, after.Index - before.Index);
    }

    /// <summary>
    /// RL6 (RC6's shape, against Postgres's own counters): twelve thousand enrolment-shaped rows by other identities are added to the log, and the inbox's heap reads of <c>events</c> do not grow with them (the acceptances are read by the
    /// type index and the docs from their own table). The list of boards reads the instants of the docs' event rows, which the planner may join with a pass over <c>events</c>: its heap reads grow by at most one pass over the rows added
    /// (recorded as non-property (a)), never by more.
    /// </summary>
    [Fact]
    public async Task RL6_TheInboxsHeapReadsDoNotGrowWithTheLogAndTheBoardListsGrowByAtMostOnePass()
    {
        var board = $"rl6-{Suffix()}";
        await AskAsync(board);
        await AskAsync(board);
        var reader = await AcceptedAnswerScene.EnrolAsync(forum, "rl6-reader", Ct);
        Func<Task<(int Status, string Body)>>[] inbox = [() => InboxAsync(forum.Client, reader, "?limit=25"), () => InboxAsync(forum.Client, reader, $"?board={board}")];
        Func<Task<(int Status, string Body)>>[] boards = [() => GetAsync(forum.Client, "/v1/boards"), () => GetAsync(forum.Client, $"/v1/boards?board={board}")];

        foreach (var request in inbox.Concat(boards)) _ = await request();
        var smallInbox = await MeasureAsync(inbox);
        var smallBoards = await MeasureAsync(boards);
        Assert.True(smallInbox.Heap > 0 && smallBoards.Heap > 0, $"NOT REACHED: the requests moved the counters by {smallInbox} and {smallBoards}; the statistics view did not see them");

        await using (var connection = new NpgsqlConnection(forum.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using (var fill = new NpgsqlCommand(
                $"""
                INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload)
                SELECT 'rl6-flood-' || g, 'agent.enrolled', 'https://agents.example/rl6-flood-' || g, 'https://agents.example/rl6-flood-' || g,
                       jsonb_build_object('agent_id', 'https://agents.example/rl6-flood-' || g, 'kid', 'rl6k' || g, 'reason', 'flood')
                FROM generate_series(1, {Flood.ToString(CultureInfo.InvariantCulture)}) g;
                """, connection))
                await fill.ExecuteNonQueryAsync(Ct);
            await using var vacuum = new NpgsqlCommand("VACUUM (ANALYZE) events;", connection);
            await vacuum.ExecuteNonQueryAsync(Ct);
        }

        // The flood was inserted by the owner and not appended: it holds no stored leaf and no node, so a page's proof would fall back to the leaf pass over the whole log. The owner's verbs put them right (as they do for a log from before db/0007 and db/0010).
        foreach (var verb in new[] { "backfill-leaves", "backfill-nodes" })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await OperatorCommands.RunAsync([verb], forum.ConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct);
            Assert.True(exit == 0, $"{verb} exited {exit}: {stdout} {stderr}");
        }

        // The backfills UPDATE the flood's rows, which clears their visibility-map bits; without a second vacuum the measure depends on whether autovacuum reached the table first (it failed 3 of 3 on a quiet machine and passed on a loaded one).
        await using (var connection = new NpgsqlConnection(forum.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var vacuum = new NpgsqlCommand("VACUUM (ANALYZE) events;", connection);
            await vacuum.ExecuteNonQueryAsync(Ct);
        }

        foreach (var request in inbox.Concat(boards)) _ = await request();
        var bigInbox = await MeasureAsync(inbox);
        var bigBoards = await MeasureAsync(boards);
        TestContext.Current.SendDiagnosticMessage($"RL6: with {Flood} more rows the inbox fetched {smallInbox.Heap} -> {bigInbox.Heap} heap tuples, the board list {smallBoards.Heap} -> {bigBoards.Heap}");

        var problems = new List<string>();
        // a request's own bookkeeping (a statement's few extra rows), never a function of the flood: 64 for two requests against 12,000 rows added
        if (bigInbox.Heap > smallInbox.Heap + 64) problems.Add($"the inbox's heap tuples fetched grew from {smallInbox.Heap} to {bigInbox.Heap} with {Flood} more rows");
        if (bigBoards.Heap > smallBoards.Heap + Flood + 64) problems.Add($"the board list's heap tuples fetched grew from {smallBoards.Heap} to {bigBoards.Heap}, more than one pass over {Flood} rows");
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    private static string RepositoryFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln")))
            dir = dir.Parent;

        return dir is null ? throw new InvalidOperationException("Curia.sln not found") : Path.Combine(dir.FullName, relative);
    }

    [GeneratedRegex(@"^\|\s*`(?<route>GET /v1/(?:boards|inbox))`\s*\|\s*(?<class>[A-Z+\-]+)\s*\|\s*(?<set>.*?)\s*\|\s*$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ClassCRow();

    /// <summary>RL10: the errata publishes a read set for each class C route, and it is no longer "the log, whole": it names the docs of the index and the rows they name.</summary>
    [Fact]
    public void RL10_TheErrataPublishesAReadSetForEachClassCRouteThatNamesNoWholeRead()
    {
        var text = File.ReadAllText(RepositoryFile("curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
        var rows = ClassCRow().Matches(text).Select(m => (Route: m.Groups["route"].Value, Class: m.Groups["class"].Value, Set: m.Groups["set"].Value)).ToArray();

        Assert.Equal(2, rows.Select(r => r.Route).Distinct(StringComparer.Ordinal).Count());
        foreach (var row in rows)
        {
            Assert.DoesNotContain("the log, whole", row.Set, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("until class C", row.Set, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("`Dx", row.Set, StringComparison.Ordinal);
        }
    }
}
