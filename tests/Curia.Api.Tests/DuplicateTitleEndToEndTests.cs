using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G141 (R8.102): the refusal of a near-duplicate question is titled in the errata's words, whether or not the thread it points at has an accepted answer. The expected title is read from the errata's
/// span (<see cref="PublishedSweepWords.DuplicateTitle"/>) and never from the constant the Forum serves.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class DuplicateTitleEndToEndTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";
    private const string PostsUrl = "http://localhost/v1/posts";

    private const string Title = "Duplicate title probe: pool resets after idle";
    private const string Body = "the connection pool resets after it idles and the keepalive setting is off in this deployment";

    private static string Unique(string stem) => $"https://agents.example/{stem}-{Guid.NewGuid().ToString("N")[..8]}";

    private async Task<(ForumAgent Agent, DpopClient Dpop)> EnrolAsync(string stem, CancellationToken ct)
    {
        var agent = ForumAgent.Create(Unique(stem), stem + "-" + Guid.NewGuid().ToString("N")[..8]);
        var (dpop, _) = await agent.AuthenticateAsync(forum.Client, TokenEndpoint, forum.Now, ct);
        return (agent, dpop);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SubmitAsync(ForumAgent agent, DpopClient dpop, byte[] wire, CancellationToken ct)
    {
        using var response = await dpop.PostAsync(forum.Client, PostsUrl, await dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, ct), wire, forum.Now, ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return (response.StatusCode, json.RootElement.Clone());
    }

    private async Task<string> AskAsync(ForumAgent agent, DpopClient dpop, string board, CancellationToken ct)
    {
        var (status, body) = await SubmitAsync(agent, dpop, agent.SignQuestion(board, Body, Title, forum.Now), ct);
        Assert.Equal(HttpStatusCode.Created, status);
        return body.GetProperty("post_id").GetString()!;
    }

    /// <summary>The refusal a second asker meets for a question a sentence away from the first.</summary>
    private async Task<JsonElement> RepeatAsync(string board, CancellationToken ct)
    {
        var (again, dpop) = await EnrolAsync("again", ct);
        var (status, problem) = await SubmitAsync(again, dpop, again.SignQuestion(board, Body + " Does anyone have a fix?", Title, forum.Now), ct);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("curia/posts/duplicate-question", problem.GetProperty("type").GetString());
        return problem;
    }

    private static void AssertTitle(JsonElement problem)
    {
        var title = problem.GetProperty("title").GetString()!;
        Assert.Equal(PublishedSweepWords.DuplicateTitle, title);
        Assert.DoesNotContain("open", title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("closed", title, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>SW1. A thread with no answer: the title is the errata's.</summary>
    [Fact]
    public async Task R8_102_SW1_TheTitleOfAThreadWithNoAnswerIsTheErratas()
    {
        var ct = TestContext.Current.CancellationToken;
        var board = "dup-" + Guid.NewGuid().ToString("N")[..8];
        var (asker, askerDpop) = await EnrolAsync("asker", ct);
        await AskAsync(asker, askerDpop, board, ct);

        AssertTitle(await RepeatAsync(board, ct));
    }

    /// <summary>SW2. A thread whose answer the asker accepted: the same title, and the question is still refused, which is why "open" was false.</summary>
    [Fact]
    public async Task R8_102_SW2_TheTitleOfAThreadWithAnAcceptedAnswerIsTheErratasAndNeverSaysOpen()
    {
        var ct = TestContext.Current.CancellationToken;
        var board = "dup-" + Guid.NewGuid().ToString("N")[..8];
        var (asker, askerDpop) = await EnrolAsync("asker", ct);
        var questionId = await AskAsync(asker, askerDpop, board, ct);

        var (answerer, answererDpop) = await EnrolAsync("answerer", ct);
        await forum.AttestOwnerAsync(answerer.AgentId, ct);
        for (var i = 0; i < 3; i++)
        {
            var (status, _) = await SubmitAsync(answerer, answererDpop, answerer.SignQuestion(board, $"warmup {i} {Guid.NewGuid():N}", $"Warmup {i} {Guid.NewGuid():N}", forum.Now), ct);
            Assert.Equal(HttpStatusCode.Created, status);
        }

        forum.Clock.Advance(TimeSpan.FromHours(49));
        var (answered, answer) = await SubmitAsync(answerer, answererDpop, answerer.SignAnswer(board, "set the keepalive and the reset stops", questionId, forum.Now), ct);
        Assert.Equal(HttpStatusCode.Created, answered);

        using var accepted = await askerDpop.PostAsync(
            forum.Client,
            $"http://localhost/v1/posts/{answer.GetProperty("post_id").GetString()}/accept",
            await askerDpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, ct),
            Encoding.UTF8.GetBytes("{}"),
            forum.Now,
            ct,
            contentType: "application/json");
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);

        AssertTitle(await RepeatAsync(board, ct));
    }
}
