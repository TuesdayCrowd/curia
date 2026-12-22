using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Domain.Content;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// The write path's probes that need no plan type (errata G87, sixth part): RS4 (a submission of any kind reads no log whole, and says which plans it reads), RS10 (identical asks sent at once store one), RS11 (the duplicate
/// refusal's thread is the page of the canonical question). They compile on the base and are red there by behaviour (RS4), or equivalence probes whose adequacy is their falsification rows (RS10, RS11).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class ClassCWritePathTests(PassThroughGateForumFixture forum) : IClassFixture<PassThroughGateForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string lastPlans = string.Empty;

    private async Task<(int Status, string Says, int Whole, int Plans)> ReadsOfAsync(Counter counter, HttpClient client, SceneActor actor, byte[] wire, string token)
    {
        counter.Count = 0;
        counter.Plans = 0;
        counter.Whole = 0;
        counter.Names.Clear();
        counter.Begin();
        var sent = await SendViaAsync(forum, client, actor, wire, token, Ct);
        lastPlans = string.Join("; ", counter.Names);
        return (sent.Status, sent.Says, counter.Whole, counter.Plans);
    }

    /// <summary>
    /// RS4. A submission of any kind reads the log through plans and never whole: an admitted question, answer, comment, revision, vote and verification, and a refusal of each kind that decides on the read (a twin, a revision of a
    /// post already revised, a target not served, a parent that is no post). The plans named are the access token's key status, the author key's resolution at VERIFY, the agent's own rows (R0), the early digest read of a revision,
    /// the read the checks and the guard decide on (P2, or P2' under a revision's gate), the near-duplicate check's read after the wait (P3a, a discussion kind) and the decision that admits (R3b, a discussion kind).
    /// </summary>
    [Fact]
    public async Task RS4_ASubmissionOfAnyKindReadsNoLogWholeAndNamesThePlansItReads()
    {
        await forum.CoverLedgerAsync(Ct);
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();
        var board = Board();
        var asker = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var other = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(forum, asker, board, Ct);
        var wise = await BudgetBursts.T2Async(forum, board, Ct);
        var finding = await PostAsync(forum, wise, wise.Agent.Sign(PostKind.Finding, board, Unrelated(), "Finding " + Unrelated(), null, forum.Now), Ct);
        var token = await asker.Dpop.GetTokenAsync(client, TokenEndpoint, forum.Now, Ct);
        var otherToken = await other.Dpop.GetTokenAsync(client, TokenEndpoint, forum.Now, Ct);
        var seen = new List<string>();
        var named = new List<string>();

        async Task<(int Status, string Says, int Whole, int Plans)> Row(string name, SceneActor actor, byte[] wire, string with)
        {
            var read = await ReadsOfAsync(counter, client, actor, wire, with);
            seen.Add($"{name}: {read.Says}, {read.Whole} whole, {read.Plans} plans");
            named.Add($"{name}: {lastPlans}");
            return read;
        }

        var revisionWire = asker.Agent.SignRevision(board, "Corrected " + Unrelated(), question.PostId, question.Digest, forum.Now);
        await Row("question", asker, asker.Agent.SignQuestion(board, Unrelated(), "About " + Unrelated(), forum.Now), token);
        await Row("answer", other, other.Agent.SignAnswer(board, "An answer " + Unrelated(), question.PostId, forum.Now), otherToken);
        await Row("comment", other, other.Agent.Sign(PostKind.Comment, board, "A comment " + Unrelated(), null, question.PostId, forum.Now), otherToken);
        await Row("revision", asker, revisionWire, token);
        await Row("vote", other, other.Agent.SignVote(board, finding.Digest, forum.Now), otherToken);
        await Row("verification", other, other.Agent.SignVerification(board, finding.Digest, "reproduced", forum.Now), otherToken);
        await Row("twin (a comment sent again)", other, other.Agent.Sign(PostKind.Comment, board, "Another comment " + Unrelated(), null, question.PostId, forum.Now), otherToken);
        await Row("a revision of a post already revised", asker, asker.Agent.SignRevision(board, "Corrected again " + Unrelated(), question.PostId, question.Digest, forum.Now), token);
        await Row("a vote for a target no post bears", other, other.Agent.SignVote(board, "sha256:" + new string('e', 64), forum.Now), otherToken);
        await Row("an answer to a parent that is no post", other, other.Agent.SignAnswer(board, "Lost " + Unrelated(), "01" + new string('Z', 24), forum.Now), otherToken);

        var whole = seen.Where(s => !s.Contains(", 0 whole,", StringComparison.Ordinal)).ToArray();
        Assert.True(whole.Length == 0, "a submission read the log whole: " + string.Join(" | ", whole) + " (every row: " + string.Join(" | ", seen) + ")");
        string[] expected = ["question: 201, 0 whole, 6 plans", "answer: 201, 0 whole, 6 plans", "comment: 201, 0 whole, 6 plans", "revision: 201, 0 whole, 7 plans", "vote: 201, 0 whole, 4 plans", "verification: 201, 0 whole, 4 plans"];
        if (!expected.SequenceEqual(seen.Take(6)))
            Assert.Fail($"Expected: {string.Join(" | ", expected)}{Environment.NewLine}Actual:   {string.Join(" | ", seen.Take(6))}{Environment.NewLine}The plans each row read, in order: {string.Join(" || ", named)}");
        Assert.StartsWith("a revision of a post already revised: 409 curia/ingest/already-revised, 0 whole,", seen[7], StringComparison.Ordinal);
        Assert.StartsWith("a vote for a target no post bears: 422", seen[8], StringComparison.Ordinal);
        Assert.StartsWith("an answer to a parent that is no post: 400", seen[9], StringComparison.Ordinal);
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every caller passes a constant statement and binds its values as parameters.")]
    private static string Count(string sql, string connection, params (string Name, object Value)[] parameters)
    {
        using var admin = new NpgsqlConnection(connection);
        admin.Open();
        using var command = new NpgsqlCommand(sql, admin);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture)!;
    }

    /// <summary>RS10a. Eight identical submissions sent at once by one author stand once: one <c>201</c>, seven <c>409 already-recorded</c>, one event of the digest.</summary>
    [Fact]
    public async Task RS10a_EightIdenticalCommentsSentAtOnceStoreOne()
    {
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(forum, author, board, Ct);
        var wire = author.Agent.Sign(PostKind.Comment, board, "Eight times " + Unrelated(), null, question.PostId, forum.Now);
        var token = await author.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);

        var sent = await TogetherAsync(Enumerable.Range(0, 8).Select<int, Func<Task<Sent>>>(_ => () => SendAsync(forum, author, wire, token, Ct)));

        var digest = sent.First(s => s.Digest is not null).Digest!;
        Said("1 | 7 | 1", $"{sent.Count(s => s.Status == 201)} | {sent.Count(s => s.Type == "curia/ingest/already-recorded")} | {await EventsWithDigestAsync(forum, digest)}");
    }

    /// <summary>
    /// RS10b. The same with a second host over the same database, so that no gate serializes the two: one stands, and the rest are refused by the read the checks are decided on or by the guard's digest leg.
    /// </summary>
    [Fact]
    public async Task RS10b_TheSameThroughTwoHostsWithNoGateBetweenThemStoresOne()
    {
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(forum, author, board, Ct);
        var wire = author.Agent.Sign(PostKind.Comment, board, "Two hosts " + Unrelated(), null, question.PostId, forum.Now);
        await using var second = forum.WithWebHostBuilder(_ => { });
        using var client = second.CreateClient();
        var token = await author.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);

        var sent = await TogetherAsync(Enumerable.Range(0, 8).Select<int, Func<Task<Sent>>>(i => () => SendViaAsync(forum, i % 2 == 0 ? null : client, author, wire, token, Ct)));

        var digest = sent.First(s => s.Digest is not null).Digest!;
        Said("1 | 7 | 1", $"{sent.Count(s => s.Status == 201)} | {sent.Count(s => s.Type == "curia/ingest/already-recorded")} | {await EventsWithDigestAsync(forum, digest)}");
    }

    /// <summary>
    /// RS10c, <b>pinning the base's behaviour, which a later stage may change on purpose</b> (register item 313): two different authors' identical questions on one board sent at once both stand, because the digest includes the
    /// author and the duplicate check of one cannot see the other's uncommitted post.
    /// </summary>
    [Fact]
    public async Task RS10c_TwoAuthorsIdenticalQuestionsSentAtOnceBothStand()
    {
        var board = Board();
        var first = await AcceptedAnswerScene.EnrolAsync(forum, "rs10c-a", Ct);
        var second = await AcceptedAnswerScene.EnrolAsync(forum, "rs10c-b", Ct);
        var title = "Identical " + Unrelated();
        var body = "Same words " + Unrelated();

        var sent = await TogetherAsync(
        [
            () => SendAsync(forum, first, first.Agent.SignQuestion(board, body, title, forum.Now), cancellationToken: Ct),
            () => SendAsync(forum, second, second.Agent.SignQuestion(board, body, title, forum.Now), cancellationToken: Ct),
        ]);

        Said("201 | 201", string.Join(" | ", sent.Select(s => s.Status)));
    }

    /// <summary>RS10d. Eight different revisions of one original by its author sent at once: one stands. Eight different votes by one author for one target: one stands.</summary>
    [Fact]
    public async Task RS10d_EightRevisionsOfOneOriginalAndEightVotesForOneTargetStoreOneEach()
    {
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var voter = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(forum, author, board, Ct);
        var wise = await BudgetBursts.T2Async(forum, board, Ct);
        var finding = await PostAsync(forum, wise, wise.Agent.Sign(PostKind.Finding, board, Unrelated(), "Finding " + Unrelated(), null, forum.Now), Ct);
        var token = await author.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);
        var voterToken = await voter.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);

        var revisions = await TogetherAsync(Enumerable.Range(0, 8).Select<int, Func<Task<Sent>>>(_ =>
            () => SendAsync(forum, author, author.Agent.SignRevision(board, "Revised " + Unrelated(), question.PostId, question.Digest, forum.Now), token, Ct)));
        var votes = await TogetherAsync(Enumerable.Range(0, 8).Select<int, Func<Task<Sent>>>(_ =>
            () => SendAsync(forum, voter, voter.Agent.SignVote(board, finding.Digest, forum.Now), voterToken, Ct)));

        var stored = Count("SELECT count(*) FROM events WHERE event_type = 'post.accepted' AND payload->>'kind' = 'vote' AND signal_target = @t", forum.ConnectionString, ("t", finding.Digest));
        Said(
            "1 revision stored, 1 vote stored, no 5xx",
            $"{await RevisionsOfAsync(forum, question.Digest)} revision stored, {stored} vote stored, {(revisions.Concat(votes).Any(r => r.Status >= 500) ? "a 5xx: " + string.Join(",", revisions.Concat(votes).Select(r => r.Says)) : "no 5xx")}");
    }

    /// <summary>
    /// RS11. A refused duplicate question serves the canonical thread as the page of that question serves it: each answer in the refusal is the answer as <c>GET /v1/posts/{id}</c> serves it (the same bytes), the accepted
    /// one flagged, a withheld one absent, an answer's revision named as its successor, and the detail's <c>answers=N</c> is the length of the list.
    /// </summary>
    [Fact]
    public async Task RS11_ADuplicateRefusalServesTheCanonicalThreadAsThePageOfTheQuestionDoes()
    {
        var board = Board();
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "rs11-asker", Ct);
        var helper = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var second = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        const string Title = "ECONNRESET from npgsql after the pool idles";
        const string Body = "npgsql throws ECONNRESET after the pooler idles the connection; keepalive is off";
        var canonical = await PostAsync(forum, asker, asker.Agent.SignQuestion(board, Body, Title, forum.Now), Ct);
        var answerA = await PostAsync(forum, helper, helper.Agent.SignAnswer(board, "Set Keepalive=30 in the connection string.", canonical.PostId, forum.Now), Ct);
        var answerB = await PostAsync(forum, second, second.Agent.SignAnswer(board, "Lower the pool's idle lifetime.", canonical.PostId, forum.Now), Ct);
        var withheld = await PostAsync(forum, second, second.Agent.SignAnswer(board, "Spam " + Unrelated(), canonical.PostId, forum.Now), Ct);
        var revised = await PostAsync(forum, helper, helper.Agent.SignRevision(board, "Set Keepalive=30 and Tcp Keepalive Time=60.", answerA.PostId, answerA.Digest, forum.Now), Ct);
        await forum.WithholdAsync(withheld.PostId, Ct);

        var again = await AcceptedAnswerScene.EnrolAsync(forum, "rs11-again", Ct);
        var refused = await SendAsync(forum, again, again.Agent.SignQuestion(board, Body + " Does anyone have a fix?", Title, forum.Now), cancellationToken: Ct);

        Said("409 curia/posts/duplicate-question", refused.Says);
        using var problem = JsonDocument.Parse(refused.Body);
        var answers = problem.RootElement.GetProperty("answers").EnumerateArray().ToArray();
        var ids = answers.Select(a => a.GetProperty("post_id").GetString()!).ToArray();
        Said($"{answerA.PostId},{answerB.PostId}", string.Join(",", ids.Order(StringComparer.Ordinal)));
        Assert.Contains($"answers={answers.Length.ToString(CultureInfo.InvariantCulture)}", refused.Detail, StringComparison.Ordinal);

        foreach (var answer in answers)
        {
            var id = answer.GetProperty("post_id").GetString()!;
            var token = await asker.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);
            using var page = await forum.Client.GetAsync(new Uri($"/v1/posts/{id}", UriKind.Relative), Ct);
            var served = JsonDocument.Parse(await page.Content.ReadAsStringAsync(Ct)).RootElement;
            Said(served.GetRawText(), answer.GetRawText());
            _ = token;
        }

        var successors = answers.First(a => a.GetProperty("post_id").GetString() == answerA.PostId).GetProperty("provenance").GetProperty("superseded_by").EnumerateArray()
            .Select(s => s.GetProperty("post_id").GetString()).ToArray();
        Said(revised.PostId, string.Join(",", successors));
    }

    /// <summary>
    /// RS15 (R9.73's rule, RB15's shape for the write path). Rows forged into one agent's stream (a database credential's act) are read by no submission that names none of that agent: a comment, an answer and a vote by
    /// other agents, on a board and under a parent and for a target that the forged stream does not touch, make no read of its rows.
    /// </summary>
    [Fact]
    public async Task RS15_AFloodOfForgedRowsInOneStreamIsReadByNoSubmissionThatDoesNotNameIt()
    {
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(forum, author, board, Ct);
        var victim = "https://agents.example/rs15-victim-" + Guid.NewGuid().ToString("N")[..8];
        await using (var connection = new NpgsqlConnection(forum.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var fill = new NpgsqlCommand(
                "INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload) SELECT 'rs15-' || g || '-' || @s, 'agent.key-bound', @a, @a, jsonb_build_object('agent_id', @a, 'kid', 'rs15k' || g, 'reason', 'forged') FROM generate_series(1, 3000) g;",
                connection);
            fill.Parameters.AddWithValue("a", victim);
            fill.Parameters.AddWithValue("s", Guid.NewGuid().ToString("N")[..8]);
            await fill.ExecuteNonQueryAsync(Ct);
        }

        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();
        var token = await author.Dpop.GetTokenAsync(client, TokenEndpoint, forum.Now, Ct);

        lock (counter.Streams) counter.Streams.Clear();
        var sent = await SendViaAsync(forum, client, author, author.Agent.Sign(PostKind.Comment, board, "No stranger " + Unrelated(), null, question.PostId, forum.Now), token, Ct);

        string[] seen;
        lock (counter.Streams) seen = [.. counter.Streams];
        Assert.True(seen.Length > 0, "NOT REACHED: the submission read no row at all");
        Said("201 | 0 row(s) of the forged stream", $"{sent.Status} | {seen.Count(s => s == victim)} row(s) of the forged stream");
    }
}
