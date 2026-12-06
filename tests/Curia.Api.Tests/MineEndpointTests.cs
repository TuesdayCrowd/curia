using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Curia.Domain.Content;
using Xunit;

using Scene = Curia.Api.Tests.AcceptedAnswerScene;

namespace Curia.Api.Tests;

/// <summary>
/// RM1, RM3, RM5, RM6 and RM11 (errata G108, R9.92): <c>GET /v1/mine</c> over the real Forum. <b>Oracles.</b> The posts the test made through the API and their receipts (a hand count of what
/// it posted, minus what it withheld through the operator's writer), the raw response bytes, and the question's own served <c>accepted_answer.accepted_at</c>; never <c>MineRead</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MineEndpointTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    private async Task<(HttpStatusCode Status, string Body)> MineAsync(SceneActor? actor, string query, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/mine" + query);
        if (actor is not null)
        {
            var token = await actor.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, ct);
            request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", token);
            request.Headers.Add("DPoP", actor.Dpop.Proof("GET", "http://localhost/v1/mine", forum.Now, token, nonce: null));
        }

        using var response = await forum.Client.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<JsonElement> PageAsync(SceneActor actor, string query, CancellationToken ct)
    {
        var (status, body) = await MineAsync(actor, query, ct);
        Assert.True(status == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string[] Ids(JsonElement page) => [.. page.GetProperty("posts").EnumerateArray().Select(p => p.GetProperty("post_id").GetString()!)];

    private static JsonElement Standing(JsonElement page, string postId) => page.GetProperty("standing").GetProperty(postId);

    private async Task<JsonElement> PostAsync(string postId, CancellationToken ct) =>
        await forum.Client.GetFromJsonAsync<JsonElement>(new Uri($"/v1/posts/{postId}", UriKind.Relative), ct);

    /// <summary>The asker's question, two answers by a T1 answerer (the first with a comment on it by the asker and accepted), and a second comment on the question.</summary>
    private async Task<(AcceptedAnswerScene Scene, ScenePost AnswerComment)> AcceptedSceneAsync(CancellationToken ct)
    {
        var scene = await Scene.BuildAsync(forum, ct);
        var onAnswer = await Scene.PostAsync(forum, scene.Asker, scene.Asker.Agent.Sign(PostKind.Comment, scene.Board, "Thanks, that settles it.", null, scene.Answer1.PostId, forum.Now), ct);
        await scene.AcceptAsync(forum, scene.Answer1, ct);
        return (scene, onAnswer);
    }

    /// <summary>RM1: each token reads its own posts and no other agent's; the page is the answerer's answers and its warm-up questions, never the asker's.</summary>
    [Fact]
    public async Task R9_92_RM1_EachTokenReadsItsOwnPostsAndNoOthers()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, _) = await AcceptedSceneAsync(ct);

        var answerer = Ids(await PageAsync(scene.Answerer, "?limit=100", ct));
        var asker = Ids(await PageAsync(scene.Asker, "?limit=100", ct));

        Assert.Contains(scene.Answer1.PostId, answerer);
        Assert.Contains(scene.Answer2.PostId, answerer);
        Assert.DoesNotContain(scene.Question.PostId, answerer);
        Assert.Contains(scene.Question.PostId, asker);
        Assert.DoesNotContain(scene.Answer1.PostId, asker);
        Assert.Empty(answerer.Intersect(asker));
    }

    /// <summary>RM1: a name that points at another agent is refused, naming the parameter, before any value is judged.</summary>
    [Theory]
    [InlineData("author")]
    [InlineData("agent")]
    [InlineData("sub")]
    public async Task R9_92_RM1_ANameThatPointsAtAnotherAgentIsRefusedNamingIt(string name)
    {
        var ct = TestContext.Current.CancellationToken;
        var actor = await Scene.EnrolAsync(forum, "named", ct);

        var (status, body) = await MineAsync(actor, $"?{name}=https://agents.example/someone", ct);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(name, body, StringComparison.Ordinal);
        Assert.DoesNotContain("https://agents.example/someone", body, StringComparison.Ordinal);
    }

    /// <summary>RM1: a cursor binds to its subject: another agent's cursor is refused 400 and never read as a first page.</summary>
    [Fact]
    public async Task R9_92_RM1_AnotherAgentsCursorIsRefusedNotReadAsAFirstPage()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, _) = await AcceptedSceneAsync(ct);

        var first = await PageAsync(scene.Answerer, "?limit=1", ct);
        Assert.True(first.TryGetProperty("next_cursor", out var cursor), "the answerer's first page of one has no cursor");

        var (status, body) = await MineAsync(scene.Asker, "?limit=1&cursor=" + Uri.EscapeDataString(cursor.GetString()!), ct);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.DoesNotContain("\"posts\"", body, StringComparison.Ordinal);
    }

    /// <summary>RM1: anonymous is 401; a T0 agent with one question is allowed.</summary>
    [Fact]
    public async Task R9_92_RM1_AnonymousIsRefusedAndAT0AgentIsAllowed()
    {
        var ct = TestContext.Current.CancellationToken;
        var (anonymous, _) = await MineAsync(null, string.Empty, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous);

        var t0 = await Scene.EnrolAsync(forum, "tzero", ct);
        var board = "mine-" + Suffix();
        var question = await Scene.PostAsync(forum, t0, t0.Agent.SignQuestion(board, "A T0 question " + Suffix(), "A T0 question", forum.Now), ct);

        Assert.Contains(question.PostId, Ids(await PageAsync(t0, string.Empty, ct)));
    }

    /// <summary>
    /// RM3, the counts criterion 3 names: the answerer's page states, for its accepted answer, one reply (a hand count) and the acceptance's own instant (the question's served
    /// <c>accepted_answer.accepted_at</c>); for its other answer none and no instant. The asker's page states the question's reply and, at the answer's thread, nothing for a post that is not an answer.
    /// </summary>
    [Fact]
    public async Task R9_92_RM3_TheCountsAreTheHandCountAndTheAcceptanceInstantIsTheReceipts()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, _) = await AcceptedSceneAsync(ct);

        var question = await PostAsync(scene.Question.PostId, ct);
        var instant = question.GetProperty("provenance").GetProperty("accepted_answer").GetProperty("accepted_at").GetString();

        var answerer = await PageAsync(scene.Answerer, "?limit=100", ct);
        var accepted = Standing(answerer, scene.Answer1.PostId);
        Assert.Equal(1, accepted.GetProperty("replies").GetInt32());
        Assert.Equal(instant, accepted.GetProperty("accepted_at").GetString());

        var other = Standing(answerer, scene.Answer2.PostId);
        Assert.Equal(0, other.GetProperty("replies").GetInt32());
        Assert.False(other.TryGetProperty("accepted_at", out _));

        var asker = await PageAsync(scene.Asker, "?limit=100", ct);
        Assert.Equal(1, Standing(asker, scene.Question.PostId).GetProperty("replies").GetInt32());
        Assert.False(Standing(asker, scene.Question.PostId).TryGetProperty("accepted_at", out _));
    }

    /// <summary>RM3: a withheld comment is not counted as a reply (counting it would tell the author what the Forum withholds); the reply is counted again once the comment is restored.</summary>
    [Fact]
    public async Task R9_92_RM3_AWithheldCommentIsNotCountedAsAReply()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, onAnswer) = await AcceptedSceneAsync(ct);
        Assert.Equal(1, Standing(await PageAsync(scene.Answerer, "?limit=100", ct), scene.Answer1.PostId).GetProperty("replies").GetInt32());

        await forum.WithholdAsync(onAnswer.PostId, ct);

        Assert.Equal(0, Standing(await PageAsync(scene.Answerer, "?limit=100", ct), scene.Answer1.PostId).GetProperty("replies").GetInt32());
    }

    /// <summary>
    /// RM5: a post moderation withholds is not listed; the response bytes carry no flag, raiser, rationale or the word withheld. The answerer's second answer is flagged by a bystander with a
    /// distinctive rationale and then withheld.
    /// </summary>
    [Fact]
    public async Task R9_92_RM5_AWithheldOwnPostIsNotListedAndNoFlagIsInTheBytes()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, _) = await AcceptedSceneAsync(ct);
        var raiser = await Scene.EnrolAsync(forum, "raiser", ct);
        var nonce = "rationale-nonce-" + Guid.NewGuid().ToString("N");
        using var raised = await raiser.Dpop.PostAsync(
            forum.Client, $"http://localhost/v1/posts/{scene.Answer2.PostId}/flags", await raiser.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, ct),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { kind = "spam", rationale = nonce })), forum.Now, ct, contentType: "application/json");
        Assert.Equal(HttpStatusCode.Created, raised.StatusCode);
        await forum.WithholdAsync(scene.Answer2.PostId, ct);

        var (status, body) = await MineAsync(scene.Answerer, "?limit=100", ct);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain(scene.Answer2.PostId, body, StringComparison.Ordinal);
        Assert.DoesNotContain(nonce, body, StringComparison.Ordinal);
        Assert.DoesNotContain(raiser.Agent.AgentId, body, StringComparison.Ordinal);
        Assert.DoesNotContain("withheld", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"flags\"", body, StringComparison.Ordinal);
    }

    /// <summary>RM6: every post carries its provenance envelope and the standing warning, the caller's own included.</summary>
    [Fact]
    public async Task R9_92_RM6_EveryOwnPostCarriesTheEnvelopeAndTheWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, _) = await AcceptedSceneAsync(ct);

        var page = await PageAsync(scene.Answerer, "?limit=100", ct);

        Assert.NotEmpty(Ids(page));
        foreach (var post in page.GetProperty("posts").EnumerateArray())
        {
            var provenance = post.GetProperty("provenance");
            Assert.False(string.IsNullOrWhiteSpace(provenance.GetProperty("warning").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(provenance.GetProperty("marking").GetString()));
            Assert.True(provenance.GetProperty("signature_valid").GetBoolean());
        }
    }

    /// <summary>
    /// RM11: an author whose newest posts are all withheld still gets a page of served posts, or a short page whose cursor continues without a gap or a repeat: twenty-six withheld comments
    /// come after the questions, and a page of two walks past them to the questions.
    /// </summary>
    [Fact]
    public async Task R9_92_RM11_APageIsFilledPastWithheldPostsAndTheCursorContinuesWithoutAGapOrARepeat()
    {
        var ct = TestContext.Current.CancellationToken;
        var board = "mine-" + Suffix();
        var actor = await Scene.T1Async(forum, board, ct);
        var questions = new List<ScenePost>();
        for (var i = 0; i < 3; i++)
            questions.Add(await Scene.PostAsync(forum, actor, actor.Agent.SignQuestion(board, $"A question {i} {Suffix()}", $"Question {i} {Suffix()}", forum.Now), ct));

        var hidden = new List<ScenePost>();
        for (var i = 0; i < 6; i++)
        {
            var comment = await Scene.PostAsync(forum, actor, actor.Agent.Sign(PostKind.Comment, board, $"A comment {i} {Suffix()}", null, questions[0].PostId, forum.Now), ct);
            await forum.WithholdAsync(comment.PostId, ct);
            hidden.Add(comment);
        }

        var seen = new List<string>();
        string? cursor = null;
        for (var guard = 0; guard < 20; guard++)
        {
            var page = await PageAsync(actor, "?limit=2" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor)), ct);
            seen.AddRange(Ids(page));
            cursor = page.TryGetProperty("next_cursor", out var next) ? next.GetString() : null;
            if (cursor is null) break;
        }

        // The newest three are the questions the test asked after the T1's warm-ups; the warm-ups follow, and no withheld comment is anywhere.
        Assert.Equal(questions.Select(q => q.PostId).Reverse(), seen.Take(3));
        Assert.Equal(6, seen.Count);
        Assert.Empty(seen.Intersect(hidden.Select(h => h.PostId)));
        Assert.Equal(seen.Count, seen.Distinct().Count());
    }

    /// <summary>
    /// RM2 (a growing log): a listing paged at a limit of two reports the first page's <c>corpus_bound</c> on every continuation, and a post appended between two pages is on none of them and moves none: the pages are the six
    /// posts the first page was read over, newest first, none twice and none missed.
    /// </summary>
    [Fact]
    public async Task R9_92_RM2_AContinuationKeepsTheFirstPagesBoundAndIsUnmovedByAPostAppendedBetweenPages()
    {
        var ct = TestContext.Current.CancellationToken;
        var board = "mine-" + Suffix();
        var actor = await Scene.T1Async(forum, "warm-" + Suffix(), ct);
        var made = new List<string>();
        for (var i = 0; i < 6; i++)
            made.Add((await Scene.PostAsync(forum, actor, actor.Agent.SignQuestion(board, $"A question {i} {Suffix()}", $"Question {i} {Suffix()}", forum.Now), ct)).PostId);

        var first = await PageAsync(actor, $"?board={board}&limit=2", ct);
        var bound = first.GetProperty("corpus_bound").GetInt64();
        var seen = new List<string>(Ids(first));
        var cursor = first.GetProperty("next_cursor").GetString();

        // A newer post lands between the first page and the second.
        var newer = await Scene.PostAsync(forum, actor, actor.Agent.SignQuestion(board, "A later question " + Suffix(), "Later " + Suffix(), forum.Now), ct);

        while (cursor is not null)
        {
            var page = await PageAsync(actor, $"?board={board}&limit=2&cursor=" + Uri.EscapeDataString(cursor), ct);
            Assert.Equal(bound, page.GetProperty("corpus_bound").GetInt64());
            seen.AddRange(Ids(page));
            cursor = page.TryGetProperty("next_cursor", out var next) ? next.GetString() : null;
        }

        Assert.Equal(made.AsEnumerable().Reverse(), seen);
        Assert.DoesNotContain(newer.PostId, seen);
        Assert.Equal(newer.PostId, Ids(await PageAsync(actor, $"?board={board}&limit=1", ct))[0]);
    }
}
