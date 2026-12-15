using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Curia.Domain.Content;
using Xunit;

using Scene = Curia.Api.Tests.AcceptedAnswerScene;

namespace Curia.Api.Tests;

/// <summary>
/// AC1 to AC6 (errata G133, R9.95, register item 458): <c>answers_on_question</c> on an answer's standing entry of <c>GET /v1/mine</c>. <b>Oracles.</b> The hand count of the answers the test posted to a question, minus what it withheld through the
/// operator's writer, and the question's own served <c>answers.served</c> (the member every reader of the question already has); never <c>MineRead</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MineAnswersCountTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    private async Task<JsonElement> PageAsync(SceneActor actor, string query, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/mine" + query);
        var token = await actor.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, ct);
        request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", token);
        request.Headers.Add("DPoP", actor.Dpop.Proof("GET", "http://localhost/v1/mine", forum.Now, token, nonce: null));
        using var response = await forum.Client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static JsonElement Standing(JsonElement page, string postId) => page.GetProperty("standing").GetProperty(postId);

    private static int? OnQuestion(JsonElement page, string postId) =>
        Standing(page, postId).TryGetProperty("answers_on_question", out var n) ? n.GetInt32() : null;

    private static string[] Ids(JsonElement page) => [.. page.GetProperty("posts").EnumerateArray().Select(p => p.GetProperty("post_id").GetString()!)];

    private async Task<int> QuestionServedAsync(string questionId, CancellationToken ct)
    {
        var question = await forum.Client.GetFromJsonAsync<JsonElement>(new Uri($"/v1/posts/{questionId}", UriKind.Relative), ct);
        return question.GetProperty("provenance").GetProperty("answers").GetProperty("served").GetInt32();
    }

    private async Task<(AcceptedAnswerScene Scene, SceneActor Rival, ScenePost RivalAnswer)> WithRivalAsync(CancellationToken ct)
    {
        var scene = await Scene.BuildAsync(forum, ct);
        var rival = await Scene.T1Async(forum, scene.Board, ct);
        var answer = await Scene.PostAsync(forum, rival, rival.Agent.SignAnswer(scene.Board, "A rival way " + Suffix(), scene.Question.PostId, forum.Now), ct);
        return (scene, rival, answer);
    }

    /// <summary>AC1: each of a question's answers, on every author's page, states the hand count of the answers to the question, itself included, and it is the number the question states.</summary>
    [Fact]
    public async Task R9_95_AC1_AnAnswersRowStatesTheCountOfAnswersOnItsQuestionThisOneIncluded()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, rival, rivalAnswer) = await WithRivalAsync(ct);

        var answerer = await PageAsync(scene.Answerer, "?limit=100", ct);
        Assert.Equal(3, OnQuestion(answerer, scene.Answer1.PostId));
        Assert.Equal(3, OnQuestion(answerer, scene.Answer2.PostId));
        Assert.Equal(3, OnQuestion(await PageAsync(rival, "?limit=100", ct), rivalAnswer.PostId));
        Assert.Equal(3, await QuestionServedAsync(scene.Question.PostId, ct));
    }

    /// <summary>AC2: a withheld rival is not counted; a revision of a rival counts once (it is no answer); a comment on the question is none.</summary>
    [Fact]
    public async Task R9_95_AC2_AWithheldRivalAndARevisionAndACommentAreNotCountedAsAnswers()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, rival, rivalAnswer) = await WithRivalAsync(ct);

        await Scene.PostAsync(forum, rival, rival.Agent.SignRevision(scene.Board, "A rival way, corrected " + Suffix(), rivalAnswer.PostId, rivalAnswer.Digest, forum.Now), ct);
        await Scene.PostAsync(forum, scene.Asker, scene.Asker.Agent.Sign(PostKind.Comment, scene.Board, "Another comment " + Suffix(), null, scene.Question.PostId, forum.Now), ct);
        Assert.Equal(3, OnQuestion(await PageAsync(scene.Answerer, "?limit=100", ct), scene.Answer1.PostId));

        await forum.WithholdAsync(rivalAnswer.PostId, ct);

        var after = await PageAsync(scene.Answerer, "?limit=100", ct);
        Assert.Equal(2, OnQuestion(after, scene.Answer1.PostId));
        Assert.Equal(2, await QuestionServedAsync(scene.Question.PostId, ct));
    }

    /// <summary>AC3: only an answer's entry carries the member; a question's, a comment's and a revision's do not.</summary>
    [Fact]
    public async Task R9_95_AC3_OnlyAnAnswersEntryCarriesTheMember()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await Scene.BuildAsync(forum, ct);

        var asker = await PageAsync(scene.Asker, "?limit=100&kind=question,comment,revision", ct);
        foreach (var id in Ids(asker))
            Assert.False(Standing(asker, id).TryGetProperty("answers_on_question", out _), id);

        Assert.Contains(scene.Question.PostId, Ids(asker));
        Assert.Contains(scene.Comment.PostId, Ids(asker));
        Assert.Contains(scene.Revision.PostId, Ids(asker));
    }

    /// <summary>AC4: the count is stated on every page of a listing, whichever window the answer was read in.</summary>
    [Fact]
    public async Task R9_95_AC4_EveryPageOfAListingStatesTheCountOnItsAnswers()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, _, _) = await WithRivalAsync(ct);

        var first = await PageAsync(scene.Answerer, $"?board={scene.Board}&kind=answer&limit=1", ct);
        Assert.Equal(3, OnQuestion(first, Ids(first)[0]));
        var second = await PageAsync(scene.Answerer, $"?board={scene.Board}&kind=answer&limit=1&cursor=" + Uri.EscapeDataString(first.GetProperty("next_cursor").GetString()!), ct);
        Assert.Equal(3, OnQuestion(second, Ids(second)[0]));
    }

    /// <summary>
    /// AC5 (ruling C): the count is as of the page it is on. A rival appended between two pages changes the count on the later page and moves no row (RM2's rows are unmoved).
    /// </summary>
    [Fact]
    public async Task R9_95_AC5_ASiblingAppendedBetweenPagesChangesTheLaterCountAndMovesNoRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await Scene.BuildAsync(forum, ct);

        var first = await PageAsync(scene.Answerer, $"?board={scene.Board}&kind=answer&limit=1", ct);
        Assert.Equal([scene.Answer2.PostId], Ids(first));
        Assert.Equal(2, OnQuestion(first, scene.Answer2.PostId));

        var rival = await Scene.T1Async(forum, scene.Board, ct);
        var late = await Scene.PostAsync(forum, rival, rival.Agent.SignAnswer(scene.Board, "A late rival " + Suffix(), scene.Question.PostId, forum.Now), ct);

        var second = await PageAsync(scene.Answerer, $"?board={scene.Board}&kind=answer&limit=1&cursor=" + Uri.EscapeDataString(first.GetProperty("next_cursor").GetString()!), ct);
        Assert.Equal([scene.Answer1.PostId], Ids(second));
        Assert.DoesNotContain(late.PostId, Ids(second));
        Assert.Equal(3, OnQuestion(second, scene.Answer1.PostId));
    }

    /// <summary>AC6: a window of answers to different questions states each one's own count.</summary>
    [Fact]
    public async Task R9_95_AC6_AnswersToDifferentQuestionsEachStateTheirOwnQuestionsCount()
    {
        var ct = TestContext.Current.CancellationToken;
        var (scene, rival, _) = await WithRivalAsync(ct);
        var other = await Scene.PostAsync(forum, scene.Asker, scene.Asker.Agent.SignQuestion(scene.Board, "A second question " + Suffix(), "Second " + Suffix(), forum.Now), ct);
        var sole = await Scene.PostAsync(forum, rival, rival.Agent.SignAnswer(scene.Board, "The only answer " + Suffix(), other.PostId, forum.Now), ct);

        var page = await PageAsync(rival, "?limit=100&kind=answer", ct);
        Assert.Equal(1, OnQuestion(page, sole.PostId));
        Assert.Equal(3, OnQuestion(page, Ids(page).First(id => id != sole.PostId)));
    }
}
