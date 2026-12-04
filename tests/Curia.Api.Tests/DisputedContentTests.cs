using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Curia.Domain.Authorization;
using Curia.OperatorTool;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// What a key's compromise does to the content signed under it, served (R6.57, R6.30 rev.): a post inside
/// the declaration's window is served marked and omitted from search, which counts it; a vote or report
/// from such a post carries no weight; and the declaration withholds nothing (R6.28). The declaration is
/// seeded through the operator tool itself, behind the permissive gate the fixture composes.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class DisputedContentTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string PostsUrl = "http://localhost/v1/posts";

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A verb with the one key it signs with in its environment: <c>compromise</c> the declaration key, <c>sign-head</c> the log key (R12.18: never both).</summary>
    private async Task<int> OperatorAsync(string pem, string declarationPem, CancellationToken ct, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var declares = args[0] == "compromise";
        return await OperatorCommands.RunAsync(
            args, forum.ConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, ct,
            readLogSigningKeyPem: () => declares ? null : pem,
            readDeclarationSigningKeyPem: () => declares ? declarationPem : null);
    }

    /// <summary>Publishes the log key, then declares <paramref name="kid"/> compromised from <paramref name="fromIndex"/>; returns the declaration's log index.</summary>
    private async Task<long> DeclareAsync(string agent, string kid, long fromIndex, CancellationToken ct)
    {
        var pem = LogSigningKey.GeneratePem();
        var declarationPem = await DeclarationKeyHost.PemAsync(forum, ct);
        Assert.Equal(0, await OperatorAsync(pem, declarationPem, ct, "sign-head", "--by", "ops"));

        // The declaration is the next entry of the log, so its log index is the count of entries before it.
        var declarationIndex = await CompromiseDeclarationTests.EventCountAsync(forum.ConnectionString, ct);
        Assert.Equal(0, await OperatorAsync(pem, declarationPem, ct, "compromise", "--agent", agent, "--kid", kid, "--from-index", Number(fromIndex),
            "--reason", "owner-reported", "--operator", "ops"));
        return declarationIndex;
    }

    private async Task<(string PostId, long LogIndex)> AskAsync(
        ForumAgent agent, DpopClient dpop, string token, string board, string title, string body, CancellationToken ct)
    {
        using var response = await dpop.PostAsync(forum.Client, PostsUrl, token, agent.SignQuestion(board, body, title, forum.Now), forum.Now, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var accepted = JsonDocument.Parse(text);
        var postId = accepted.RootElement.GetProperty("post_id").GetString()!;
        var served = await forum.Client.GetFromJsonAsync<JsonElement>($"/v1/posts/{postId}", ct);
        return (postId, served.GetProperty("log_index").GetInt64());
    }

    private async Task<JsonElement> ReadAsync(string postId, CancellationToken ct) =>
        await forum.Client.GetFromJsonAsync<JsonElement>($"/v1/posts/{postId}", ct);

    private async Task<JsonDocument> SearchAsync(string board, string term, CancellationToken ct)
    {
        using var response = await forum.Client.GetAsync(new Uri($"/v1/search?q={term}&board={board}", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<JsonDocument> SearchPageAsync(string board, string term, int limit, string? cursor, CancellationToken ct)
    {
        var url = $"/v1/search?q={term}&board={board}&limit={Number(limit)}" +
            (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
        using var response = await forum.Client.GetAsync(new Uri(url, UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private static string? NextCursor(JsonDocument page) =>
        page.RootElement.TryGetProperty("next_cursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;

    private static string[] Ids(JsonDocument search) =>
        [.. search.RootElement.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("post").GetProperty("post_id").GetString()!)];

    private static string Describe(JsonElement provenance) =>
        $"{provenance.GetProperty("key_status").GetString()}; " +
        (provenance.TryGetProperty("disputed_by_log_index", out var by) ? by.GetInt64().ToString(CultureInfo.InvariantCulture) : "none");

    [Fact]
    public async Task R6_57_ADisputedPostIsServedMarked()
    {
        var ct = TestContext.Current.CancellationToken;
        var board = "board-" + Suffix();
        var term = "zdisp" + Suffix();
        var thief = ForumAgent.Create($"https://agents.example/disputed-{Suffix()}", "only-" + Suffix());
        var (dpop, token) = await thief.AuthenticateAsync(forum.Client, KeyActRequests.TokenEndpoint, forum.Now, ct);
        var before = await AskAsync(thief, dpop, token, board, $"Before the window {term}", $"the first post mentions {term}", ct);
        var inside = await AskAsync(thief, dpop, token, board, $"Inside the window {term}", $"the second, different post mentions {term}", ct);

        var control = ForumAgent.Create($"https://agents.example/untouched-{Suffix()}", "only-" + Suffix());
        var (controlDpop, controlToken) = await control.AuthenticateAsync(forum.Client, KeyActRequests.TokenEndpoint, forum.Now, ct);
        var untouched = await AskAsync(control, controlDpop, controlToken, board, $"Another author {term}", $"a third, distinct post mentions {term}", ct);

        var servedBefore = Describe((await ReadAsync(inside.PostId, ct)).GetProperty("provenance"));
        var declaredAt = await DeclareAsync(thief.AgentId, thief.Kid, inside.LogIndex, ct);

        // `before` lies below from_index, `inside` at it; both are signed under the compromised key.
        Assert.Equal(
            $"active; none | compromised; none | compromised; {declaredAt} | active; none",
            string.Join(" | ",
                servedBefore,
                Describe((await ReadAsync(before.PostId, ct)).GetProperty("provenance")),
                Describe((await ReadAsync(inside.PostId, ct)).GetProperty("provenance")),
                Describe((await ReadAsync(untouched.PostId, ct)).GetProperty("provenance"))));
    }

    [Fact]
    public async Task R6_57_SearchOmitsADisputedPostAndCountsIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var board = "board-" + Suffix();
        var term = "zsrch" + Suffix();
        var thief = ForumAgent.Create($"https://agents.example/searched-{Suffix()}", "only-" + Suffix());
        var (dpop, token) = await thief.AuthenticateAsync(forum.Client, KeyActRequests.TokenEndpoint, forum.Now, ct);
        var disputed = await AskAsync(thief, dpop, token, board, $"Signed by the thief {term}", $"this post mentions {term}", ct);

        var control = ForumAgent.Create($"https://agents.example/kept-{Suffix()}", "only-" + Suffix());
        var (controlDpop, controlToken) = await control.AuthenticateAsync(forum.Client, KeyActRequests.TokenEndpoint, forum.Now, ct);
        var kept = await AskAsync(control, controlDpop, controlToken, board, $"Signed by its owner {term}", $"another, different post mentions {term}", ct);

        string[] beforeIds;
        int beforeExcluded;
        using (var before = await SearchAsync(board, term, ct))
        {
            beforeIds = Ids(before);
            beforeExcluded = before.RootElement.GetProperty("floor").GetProperty("excluded_disputed").GetInt32();
        }

        await DeclareAsync(thief.AgentId, thief.Kid, disputed.LogIndex, ct);

        using var after = await SearchAsync(board, term, ct);
        var afterExcluded = after.RootElement.GetProperty("floor").GetProperty("excluded_disputed").GetInt32();

        // The disputed post is served by id, marked; search omits it and says how many it omitted.
        Assert.Equal(
            $"{string.Join(",", new[] { disputed.PostId, kept.PostId }.Order(StringComparer.Ordinal))}; 0 | {kept.PostId}; 1",
            $"{string.Join(",", beforeIds.Order(StringComparer.Ordinal))}; {beforeExcluded} | {string.Join(",", Ids(after))}; {afterExcluded}");
    }

    // Distinct enough that the duplicate-question refusal (§8.5) admits all three on one board.
    private static readonly string[] Titles = ["Kept one", "Signed by the thief", "Kept two"];
    private static readonly string[] Bodies =
    [
        "the first kept post mentions",
        "the thief's post mentions",
        "the second kept post mentions",
    ];

    /// <summary>Three matching posts, each by its own agent, so a declaration disputes exactly one of them.</summary>
    private async Task<(string Term, string Board, ForumAgent[] Agents, (string PostId, long LogIndex)[] Posts)> ThreeAuthorsAsync(string label, CancellationToken ct)
    {
        var board = "board-" + Suffix();
        var term = "zcurs" + Suffix();
        var agents = new ForumAgent[3];
        var posts = new (string PostId, long LogIndex)[3];
        for (var i = 0; i < 3; i++)
        {
            agents[i] = ForumAgent.Create($"https://agents.example/{label}-{Number(i)}-{Suffix()}", "only-" + Suffix());
            var (dpop, token) = await agents[i].AuthenticateAsync(forum.Client, KeyActRequests.TokenEndpoint, forum.Now, ct);
            posts[i] = await AskAsync(agents[i], dpop, token, board, Titles[i] + " " + term, Bodies[i] + " " + term, ct);
        }

        return (term, board, agents, posts);
    }

    private static int ExcludedDisputed(JsonDocument page) =>
        page.RootElement.GetProperty("floor").GetProperty("excluded_disputed").GetInt32();

    /// <summary>Follows <paramref name="start"/> to its end, one result per page: each page's ids, its excluded count and whether it carried a cursor.</summary>
    private async Task<List<(string[] Ids, int Excluded, bool HasNext)>> WalkAsync(string board, string term, string? start, CancellationToken ct)
    {
        var pages = new List<(string[] Ids, int Excluded, bool HasNext)>();
        var next = start;
        for (var guard = 0; guard < 10; guard++)
        {
            using var page = await SearchPageAsync(board, term, 1, next, ct);
            next = NextCursor(page);
            pages.Add((Ids(page), ExcludedDisputed(page), next is not null));
            if (next is null)
                break;
        }

        return pages;
    }

    [Fact]
    public async Task R6_57_SearchOmitsADisputedPostOnACursorPageCutBeforeTheDeclaration()
    {
        var ct = TestContext.Current.CancellationToken;
        var (term, board, agents, posts) = await ThreeAuthorsAsync("cursor", ct);

        // Page 1 is cut before any declaration, with a limit under the post count so a cursor exists;
        // the post it serves, X, is the one whose author is then declared compromised.
        string cursor;
        string x;
        using (var first = await SearchPageAsync(board, term, 1, cursor: null, ct))
        {
            cursor = NextCursor(first) ?? throw new Xunit.Sdk.XunitException("page 1 carries no next_cursor, so the fact would be vacuous");
            x = Ids(first).Single();
        }

        var xIndex = Array.FindIndex(posts, p => p.PostId == x);
        Assert.True(xIndex >= 0, "page 1 served a post this fact did not create");

        // The precondition: before the declaration a fresh query serves X.
        using (var fresh = await SearchPageAsync(board, term, 10, cursor: null, ct))
            Assert.Contains(x, Ids(fresh));

        await DeclareAsync(agents[xIndex].AgentId, agents[xIndex].Kid, posts[xIndex].LogIndex, ct);

        // The saved cursor alone, to its end: no fresh query supplies a post the walk dropped.
        var walk = await WalkAsync(board, term, cursor, ct);
        var continuation = walk.SelectMany(p => p.Ids).ToArray();
        var others = posts.Select(p => p.PostId).Where(id => id != x).Order(StringComparer.Ordinal).ToArray();

        using var afterFresh = await SearchPageAsync(board, term, 10, cursor: null, ct);

        // The continuation is the other two posts exactly, every page counts X once, and a fresh query omits X too.
        Assert.Equal(
            $"{string.Join(",", others)}; {Number(others.Length)}; {string.Join(",", walk.Select(_ => "1"))}; False",
            $"{string.Join(",", continuation.Order(StringComparer.Ordinal))}; {Number(continuation.Length)}; {string.Join(",", walk.Select(p => Number(p.Excluded)))}; {Ids(afterFresh).Contains(x)}");
    }

    [Fact]
    public async Task R6_57_ACursorWalkSurvivesADisputedPostAheadOfTheOffsetOnAnEmptyPage()
    {
        var ct = TestContext.Current.CancellationToken;
        var (term, board, agents, posts) = await ThreeAuthorsAsync("empty", ct);

        // The rank order at limit 1, learned by a throwaway walk before any declaration: a limit-10
        // query may diversify differently, so the order is read with the page size the fact walks at.
        string[] order;
        string cursor;
        using (var first = await SearchPageAsync(board, term, 1, cursor: null, ct))
        {
            cursor = NextCursor(first) ?? throw new Xunit.Sdk.XunitException("page 1 carries no next_cursor, so the fact would be vacuous");
            var throwaway = await WalkAsync(board, term, cursor, ct);
            order = [.. Ids(first), .. throwaway.SelectMany(p => p.Ids)];
        }

        Assert.Equal(3, order.Distinct(StringComparer.Ordinal).Count());
        var p1Index = Array.FindIndex(posts, p => p.PostId == order[1]);
        Assert.True(p1Index >= 0, "the walk served a post this fact did not create");

        // P1, the post at offset 1, is declared: the first continuation page is the one that comes back empty.
        await DeclareAsync(agents[p1Index].AgentId, agents[p1Index].Kid, posts[p1Index].LogIndex, ct);
        var walk = await WalkAsync(board, term, cursor, ct);

        var emptyWithCursor = walk.Select((p, i) => (p, i)).Where(t => t.p.Ids.Length == 0 && t.p.HasNext).Select(t => t.i).ToArray();
        var emptyBeforeLast = emptyWithCursor.Length > 0 && emptyWithCursor.All(i => i < walk.Count - 1);
        Assert.Equal(
            $"{order[2]}; 1; empty page with a cursor before the last: True; 1,1",
            $"{string.Join(",", walk.SelectMany(p => p.Ids))}; {Number(walk.SelectMany(p => p.Ids).Count())}; " +
            $"empty page with a cursor before the last: {emptyBeforeLast}; {string.Join(",", walk.Select(p => Number(p.Excluded)))}");
    }

    /// <summary>
    /// R9.30: a result is counted by at most one of the two counts. A disputed answer below the floor is
    /// not among the posts the floor kept, so the floor counts it and dispute does not; under a floor that
    /// keeps it, dispute counts it and the floor does not.
    /// </summary>
    [Fact]
    public async Task R9_30_ADisputedAnswerBelowTheFloorIsCountedByTheFloorAndNotByDispute()
    {
        var ct = TestContext.Current.CancellationToken;
        var http = forum.Client;
        var board = "board-" + Suffix();
        var term = "zfloor" + Suffix();

        var asker = ForumAgent.Create($"https://agents.example/asker-{Suffix()}", "asker-" + Suffix());
        var (askerDpop, askerToken) = await asker.AuthenticateAsync(http, KeyActRequests.TokenEndpoint, forum.Now, ct);
        var question = await AskAsync(asker, askerDpop, askerToken, board, $"How does {term} work", $"a question that mentions {term}", ct);

        var thief = ForumAgent.Create($"https://agents.example/thief-{Suffix()}", "thief-" + Suffix());
        var (dpop, token) = await thief.AuthenticateAsync(http, KeyActRequests.TokenEndpoint, forum.Now, ct);
        await forum.AttestOwnerAsync(thief.AgentId, ct, owner: $"owner:thief-{Suffix()}");
        for (var i = 0; i < 3; i++)
        {
            var nonce = Guid.NewGuid().ToString("N");
            using var warmup = await dpop.PostAsync(http, PostsUrl, token, thief.SignQuestion(board, $"warmup {i} {nonce}", $"Warmup {i} {nonce}", forum.Now), forum.Now, ct);
            Assert.Equal(HttpStatusCode.Created, warmup.StatusCode);
        }

        forum.Clock.Advance(TimeSpan.FromHours(TierPolicy.T1MinimumHours + 1));
        using var answered = await dpop.PostAsync(
            http, PostsUrl, await dpop.GetTokenAsync(http, KeyActRequests.TokenEndpoint, forum.Now, ct), thief.SignAnswer(board, $"Signed by the thief {term}.", question.PostId, forum.Now), forum.Now, ct);
        var answeredText = await answered.Content.ReadAsStringAsync(ct);
        Assert.True(answered.StatusCode == HttpStatusCode.Created, answeredText);
        using var accepted = JsonDocument.Parse(answeredText);
        var answerId = accepted.RootElement.GetProperty("post_id").GetString()!;
        var answerAt = (await ReadAsync(answerId, ct)).GetProperty("log_index").GetInt64();

        await DeclareAsync(thief.AgentId, thief.Kid, answerAt, ct);

        async Task<(int ByFloor, int ByDispute)> CountsAsync(string floor)
        {
            using var response = await http.GetAsync(new Uri($"/v1/search?q={term}&board={board}&min_verification={floor}", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var block = page.RootElement.GetProperty("floor");
            Assert.True(block.TryGetProperty("excluded_by_floor", out var byFloor), "the floor block states no excluded_by_floor (R9.30)");
            return (byFloor.GetInt32(), block.GetProperty("excluded_disputed").GetInt32());
        }

        var gated = await CountsAsync("V1");
        var open = await CountsAsync("V0");

        Assert.Equal(
            "floor 1, dispute 0 | floor 0, dispute 1",
            $"floor {Number(gated.ByFloor)}, dispute {Number(gated.ByDispute)} | floor {Number(open.ByFloor)}, dispute {Number(open.ByDispute)}");
    }

    [Fact]
    public async Task R6_28_ADisputedPostIsNeverWithheldByTheDeclaration()
    {
        var ct = TestContext.Current.CancellationToken;
        var board = "board-" + Suffix();
        var thief = ForumAgent.Create($"https://agents.example/served-{Suffix()}", "only-" + Suffix());
        var (dpop, token) = await thief.AuthenticateAsync(forum.Client, KeyActRequests.TokenEndpoint, forum.Now, ct);
        var post = await AskAsync(thief, dpop, token, board, "Disputed but served", "a question that must stay readable", ct);

        await DeclareAsync(thief.AgentId, thief.Kid, post.LogIndex, ct);

        using var byId = await forum.Client.GetAsync(new Uri($"/v1/posts/{post.PostId}", UriKind.Relative), ct);
        using var listing = await forum.Client.GetAsync(new Uri($"/v1/boards/{board}/posts", UriKind.Relative), ct);
        using var thread = await forum.Client.GetAsync(new Uri($"/v1/threads/{post.PostId}", UriKind.Relative), ct);
        var listed = (await listing.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("posts").EnumerateArray()
            .Select(p => p.GetProperty("post_id").GetString()).ToArray();

        Assert.Equal(
            $"{HttpStatusCode.OK} {HttpStatusCode.OK} {HttpStatusCode.OK} {post.PostId}",
            $"{byId.StatusCode} {listing.StatusCode} {thread.StatusCode} {string.Join(",", listed)}");
    }

    [Fact]
    public async Task R6_57_ADisputedVerificationCarriesNoWeight()
    {
        var ct = TestContext.Current.CancellationToken;
        var http = forum.Client;
        var board = "board-" + Suffix();

        async Task<(ForumAgent Agent, DpopClient Dpop, string Token)> T1Async(string stem)
        {
            var agent = ForumAgent.Create($"https://agents.example/{stem}-{Suffix()}", $"{stem}-{Suffix()}");
            var (dpop, token) = await agent.AuthenticateAsync(http, KeyActRequests.TokenEndpoint, forum.Now, ct);
            await forum.AttestOwnerAsync(agent.AgentId, ct, owner: $"owner:{stem}-{Suffix()}");
            for (var i = 0; i < 3; i++)
            {
                var nonce = Guid.NewGuid().ToString("N");
                using var warmup = await dpop.PostAsync(http, PostsUrl, token, agent.SignQuestion(board, $"warmup {i} {nonce}", $"Warmup {i} {nonce}", forum.Now), forum.Now, ct);
                Assert.Equal(HttpStatusCode.Created, warmup.StatusCode);
            }

            return (agent, dpop, token);
        }

        var asker = ForumAgent.Create($"https://agents.example/asker-{Suffix()}", "asker-" + Suffix());
        var (askerDpop, askerToken) = await asker.AuthenticateAsync(http, KeyActRequests.TokenEndpoint, forum.Now, ct);
        var question = await AskAsync(asker, askerDpop, askerToken, board, "How?", "How does it work", ct);

        var author = await T1Async("author");
        var reproducer = await T1Async("reproducer");
        forum.Clock.Advance(TimeSpan.FromHours(TierPolicy.T1MinimumHours + 1));

        using var answered = await author.Dpop.PostAsync(
            http, PostsUrl, await author.Dpop.GetTokenAsync(http, KeyActRequests.TokenEndpoint, forum.Now, ct), author.Agent.SignAnswer(board, "Like this.", question.PostId, forum.Now), forum.Now, ct);
        var answeredBody = await answered.Content.ReadAsStringAsync(ct);
        Assert.True(answered.StatusCode == HttpStatusCode.Created, answeredBody);
        using var answer = JsonDocument.Parse(answeredBody);
        var answerId = answer.RootElement.GetProperty("post_id").GetString()!;
        var answerDigest = answer.RootElement.GetProperty("digest").GetString()!;

        using var reported = await reproducer.Dpop.PostAsync(
            http, PostsUrl, await reproducer.Dpop.GetTokenAsync(http, KeyActRequests.TokenEndpoint, forum.Now, ct), reproducer.Agent.SignVerification(board, answerDigest, "reproduced", forum.Now), forum.Now, ct);
        Assert.Equal(HttpStatusCode.Created, reported.StatusCode);
        using var report = JsonDocument.Parse(await reported.Content.ReadAsStringAsync(ct));
        var reportId = report.RootElement.GetProperty("post_id").GetString()!;
        var reportAt = (await ReadAsync(reportId, ct)).GetProperty("log_index").GetInt64();

        var counted = (await ReadAsync(answerId, ct)).GetProperty("provenance");
        var levelBefore = counted.GetProperty("verification_level").GetString();

        await DeclareAsync(reproducer.Agent.AgentId, reproducer.Agent.Kid, reportAt, ct);

        var afterwards = await ReadAsync(answerId, ct);
        var provenance = afterwards.GetProperty("provenance");
        var reportServed = await http.GetAsync(new Uri($"/v1/posts/{reportId}", UriKind.Relative), ct);

        // The report is still served, and marked; it no longer lifts the answer's level.
        Assert.Equal(
            $"V2 | V0; 0 reproductions | {HttpStatusCode.OK}",
            $"{levelBefore} | {provenance.GetProperty("verification_level").GetString()}; {provenance.GetProperty("reproductions").GetArrayLength()} reproductions | {reportServed.StatusCode}");
    }
}
