using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.AuthN.Ports;
using Curia.Domain.Authorization;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using Scene = Curia.Api.Tests.AcceptedAnswerScene;

namespace Curia.Api.Tests;

/// <summary>
/// The Forum with one seam after the liveness read and one after the policy decision, so that a probe can commit a suspension in each of the two windows a request has: between authentication and the
/// authorization read, and between that read and the append. Disarmed, both pass through.
/// </summary>
public sealed class SuspensionSeamFixture : ForumFixture
{
    internal Func<Task>? AfterLiveness { get; set; }

    internal Func<Task>? AfterDecision { get; set; }

    /// <summary>Every line at Information or above, as rendered: the token endpoint's refusal is one.</summary>
    internal CapturedLog Log { get; } = new();

    protected override void ConfigureStore(IServiceCollection services)
    {
        var liveness = services.Last(d => d.ServiceType == typeof(IAgentKeyLiveness));
        services.Remove(liveness);
        services.AddSingleton<IAgentKeyLiveness>(sp => new SeamLiveness((IAgentKeyLiveness)liveness.ImplementationFactory!(sp), this));
        var policy = services.Last(d => d.ServiceType == typeof(IPolicyDecisionPoint));
        services.Remove(policy);
        services.AddSingleton<IPolicyDecisionPoint>(sp => new SeamPolicy((IPolicyDecisionPoint)policy.ImplementationFactory!(sp), this));
        services.AddSingleton<ILoggerProvider>(Log);
    }

    private sealed class SeamLiveness(IAgentKeyLiveness inner, SuspensionSeamFixture seams) : IAgentKeyLiveness
    {
        public async Task<Result<KeyStanding>> StatusAsync(AgentId agent, Kid kid, CancellationToken cancellationToken = default)
        {
            var read = await inner.StatusAsync(agent, kid, cancellationToken);
            if (seams.AfterLiveness is { } run) await run();
            return read;
        }
    }

    private sealed class SeamPolicy(IPolicyDecisionPoint inner, SuspensionSeamFixture seams) : IPolicyDecisionPoint
    {
        public async ValueTask<Result<AuthorizationDecision>> EvaluateAsync(AuthorizationRequest request, CancellationToken cancellationToken = default)
        {
            var decision = await inner.EvaluateAsync(request, cancellationToken);
            if (seams.AfterDecision is { } run) await run();
            return decision;
        }
    }

    internal sealed class CapturedLog : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

        internal IReadOnlyList<string> Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) _lines.Enqueue($"{eventId.Id} {formatter(state, exception)}");
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// R4.56 as enforced (errata G163, second part): at sign-in, on every authenticated request, and against a write that races the suspension. Every refusal asserts the problem type and not the status alone, and
/// every refusal has its control before the suspension or after the lift.
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SuspensionEnforcementTests(SuspensionSeamFixture forum) : IClassFixture<SuspensionSeamFixture>
{
    private const string Origin = "http://localhost";
    private const string TokenEndpoint = Origin + "/oauth/token";
    private const string Suspended = "curia/agent/suspended";
    private const string TokenDescription = "This agent is suspended by the Forum's operator";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The routes an agent signs in for, each as its method and its pattern. A route the endpoint table holds that is in neither list fails SUS1b by name.</summary>
    private static readonly string[] Authenticated =
    [
        "POST /v1/posts",
        "POST /v1/posts/{postId}/flags",
        "POST /v1/posts/{postId}/accept",
        "POST /v1/agents/{id}/keys",
        "POST /v1/agents/{id}/keys/{kid}/retire",
        "GET /v1/flags",
        "GET /v1/budget",
        "GET /v1/inbox",
        "GET /v1/mine",
        "GET /v1/posts/{postId}/flags",
    ];

    private sealed record Reply(int Status, string Type, string Detail, string Body)
    {
        public override string ToString() => $"{Status} {Type}";
    }

    private static async Task<Reply> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        string type = "-", detail = "-";
        if (body.StartsWith('{'))
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String) type = t.GetString()!;
            if (json.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String) detail = d.GetString()!;
        }

        return new Reply((int)response.StatusCode, type, detail, body);
    }

    private async Task<Reply> SendAsync(SceneActor actor, string token, string method, string path, byte[]? body, string? contentType = "application/json")
    {
        if (method == "GET")
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", token);
            request.Headers.Add("DPoP", actor.Dpop.Proof("GET", Origin + path.Split('?')[0], forum.Now, token, nonce: null));
            using var got = await forum.Client.SendAsync(request, Ct);
            return await ReadAsync(got);
        }

        using var sent = await actor.Dpop.PostAsync(forum.Client, Origin + path, token, body!, forum.Now, Ct, contentType: contentType);
        return await ReadAsync(sent);
    }

    private Task<string> TokenAsync(SceneActor actor) => actor.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);

    private Task<Reply> PostQuestionAsync(SceneActor actor, string token, string board) =>
        SendAsync(actor, token, "POST", "/v1/posts", actor.Agent.SignQuestion(board, $"Which {Guid.NewGuid():N} settles?", $"Question {Guid.NewGuid():N}", forum.Now), contentType: null);

    private static KeyActRequests.KeyPair Pair(ForumAgent agent) => new(agent.Kid, agent.AssertionKey);

    private async Task<Reply> RotateAsync(SceneActor actor, string token, ForumAgent next) =>
        await SendAsync(actor, token, "POST", $"/v1/agents/{actor.Agent.AgentId}/keys",
            KeyActRequests.RotationBody(actor.Agent, Pair(next), await KeyActRequests.LatestLifecycleAsync(forum.Client, actor.Agent.AgentId, Ct)));

    private async Task<Reply> RetireAsync(SceneActor actor, string token, ForumAgent victim) =>
        await SendAsync(actor, token, "POST", $"/v1/agents/{actor.Agent.AgentId}/keys/{victim.Kid}/retire",
            KeyActRequests.RetirementBody(actor.Agent.AgentId, Pair(victim), await KeyActRequests.LatestLifecycleAsync(forum.Client, actor.Agent.AgentId, Ct)));

    private static ForumAgent NewKey(SceneActor actor) => ForumAgent.Create(actor.Agent.AgentId, "next-" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>An agent that may do all ten things, and the posts it will do them to.</summary>
    private sealed record Stage(SceneActor Agent, string Token, string Board, ScenePost[] Theirs, ScenePost Own, ScenePost[] Answers);

    private async Task<Stage> BuildAsync()
    {
        var board = "board-" + Guid.NewGuid().ToString("N")[..8];
        var agent = await Scene.T1Async(forum, board, Ct);
        var other = await Scene.T1Async(forum, board, Ct);
        var theirs = new List<ScenePost>();
        for (var i = 0; i < 3; i++)
            theirs.Add(await Scene.PostAsync(forum, other, other.Agent.SignQuestion(board, $"Theirs {i} {Guid.NewGuid():N}", $"Theirs {i} {Guid.NewGuid():N}", forum.Now), Ct));
        var own = await Scene.PostAsync(forum, agent, agent.Agent.SignQuestion(board, $"Mine {Guid.NewGuid():N}", $"Mine {Guid.NewGuid():N}", forum.Now), Ct);
        var answers = new List<ScenePost>();
        for (var i = 0; i < 3; i++)
            answers.Add(await Scene.PostAsync(forum, other, other.Agent.SignAnswer(board, $"Way {i} {Guid.NewGuid():N}", own.PostId, forum.Now), Ct));
        return new Stage(agent, await TokenAsync(agent), board, [.. theirs], own, [.. answers]);
    }

    private async Task<List<(string Route, Reply Reply)>> EveryRouteAsync(Stage s, int phase)
    {
        var next = NewKey(s.Agent);
        var said = new List<(string, Reply)>
        {
            ("POST /v1/posts", await PostQuestionAsync(s.Agent, s.Token, s.Board)),
            ("POST /v1/posts/{postId}/flags", await SendAsync(s.Agent, s.Token, "POST", $"/v1/posts/{s.Theirs[phase].PostId}/flags", TokenKeyLivenessTests.FlagBody())),
            ("POST /v1/posts/{postId}/accept", await SendAsync(s.Agent, s.Token, "POST", $"/v1/posts/{s.Answers[phase].PostId}/accept", TokenKeyLivenessTests.AcceptBody)),
            ("POST /v1/agents/{id}/keys", await RotateAsync(s.Agent, s.Token, next)),
            ("POST /v1/agents/{id}/keys/{kid}/retire", await RetireAsync(s.Agent, s.Token, next)),
        };
        foreach (var path in new[] { "/v1/flags", "/v1/budget", "/v1/inbox", "/v1/mine", $"/v1/posts/{s.Own.PostId}/flags" })
            said.Add(("GET " + (path.EndsWith("/flags", StringComparison.Ordinal) && path.StartsWith("/v1/posts/", StringComparison.Ordinal) ? "/v1/posts/{postId}/flags" : path), await SendAsync(s.Agent, s.Token, "GET", path, null)));
        return said;
    }

    [Fact]
    public async Task R4_56_SUS1_ATokenHeldBeforeTheSuspensionIsRefusedOnEveryAuthenticatedRoute()
    {
        var s = await BuildAsync();
        var before = await EveryRouteAsync(s, 0);
        await forum.SuspendAsync(s.Agent.Agent.AgentId, Ct);
        var during = await EveryRouteAsync(s, 1);
        await forum.LiftSuspensionAsync(s.Agent.Agent.AgentId, Ct);
        var after = await EveryRouteAsync(s, 2);

        Assert.Equal(Authenticated.Order(StringComparer.Ordinal), before.Select(r => r.Route).Order(StringComparer.Ordinal));
        Assert.Empty(before.Where(r => r.Reply.Status is not (200 or 201)).Select(r => $"before: {r.Route} {r.Reply.Status} {r.Reply.Body}"));
        Assert.Empty(during.Where(r => r.Reply.Status != 403 || r.Reply.Type != Suspended).Select(r => $"suspended: {r.Route} {r.Reply.Status} {r.Reply.Body}"));
        Assert.Empty(after.Where(r => r.Reply.Status is not (200 or 201)).Select(r => $"lifted: {r.Route} {r.Reply.Status} {r.Reply.Body}"));
    }

    /// <summary>The refusal is made where the token is accepted, before a route reads what was sent: a body no route could read is answered as the suspension and not as a fault of the body.</summary>
    [Fact]
    public async Task R4_56_SUS1c_ARequestNoRouteCouldReadIsStillAnsweredAsTheSuspension()
    {
        var s = await BuildAsync();
        var unreadable = System.Text.Encoding.UTF8.GetBytes("not an envelope");
        var before = await SendAsync(s.Agent, s.Token, "POST", "/v1/posts", unreadable);
        await forum.SuspendAsync(s.Agent.Agent.AgentId, Ct);
        var during = await SendAsync(s.Agent, s.Token, "POST", "/v1/posts", unreadable);

        Assert.NotEqual(403, before.Status);
        Assert.Equal((403, Suspended), (during.Status, during.Type));
    }

    [Fact]
    public async Task R4_56_SUS1b_EveryRouteOfTheEndpointTableIsOneSus1DrivesOrOneThatNeedsNoSignIn()
    {
        string[] open =
        [
            "POST /v1/agents", "GET /v1/enroll/nonce", "POST /oauth/token", "GET /v1/posts/{postId}", "POST /v1/posts/batch", "GET /v1/threads/{rootPostId}",
            "GET /v1/boards", "GET /v1/boards/{board}/posts", "GET /v1/search", "GET /v1/jwks", "GET /.well-known/reader-contract/v1", "GET /.well-known/curia-operator/v1", "GET /health",
            "GET /oauth/jwks", "GET /.well-known/oauth-authorization-server", "GET /v1/log/head", "GET /v1/log/proof/{index:long}", "GET /v1/log/consistency", "GET /v1/log/entries/{index:long}", "GET /v1/log/jwks",
        ];
        var table = forum.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => $"{m} {e.RoutePattern.RawText}"))
            .Order(StringComparer.Ordinal).ToArray();

        var unclassified = table.Except(open).Except(Authenticated).ToArray();
        Assert.Empty(unclassified);
        Assert.Empty(Authenticated.Except(table));

        // A route called open answers no 401 to a request that carries no token.
        foreach (var route in table.Except(Authenticated).Where(r => r != "POST /oauth/token"))
        {
            var parts = route.Split(' ');
            var path = System.Text.RegularExpressions.Regex.Replace(parts[1], "\\{[^}]*\\}", "1");
            using var request = new HttpRequestMessage(new HttpMethod(parts[0]), path);
            using var response = await forum.Client.SendAsync(request, Ct);
            Assert.True(response.StatusCode != HttpStatusCode.Unauthorized, $"{route} answered 401 to no token");
        }

        foreach (var route in Authenticated)
        {
            var parts = route.Split(' ');
            var path = System.Text.RegularExpressions.Regex.Replace(parts[1], "\\{[^}]*\\}", "1");
            using var request = new HttpRequestMessage(new HttpMethod(parts[0]), path);
            if (parts[0] == "POST") request.Content = new StringContent(Encoding.UTF8.GetString(TokenKeyLivenessTests.FlagBody()), Encoding.UTF8, "application/json");
            using var response = await forum.Client.SendAsync(request, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{route} answered {(int)response.StatusCode} to no token");
        }
    }

    [Fact]
    public async Task R4_56_SUS2_ASuspendedAgentIsIssuedNoTokenAndIsToldSoOnlyOverALiveKey()
    {
        var agent = await Scene.EnrolAsync(forum, "sus2", Ct);
        async Task<(int Status, string Error, string Description)> RequestAsync(DpopClient dpop)
        {
            var (status, body) = await dpop.RequestTokenAsync(forum.Client, TokenEndpoint, forum.Now, agent.Agent.AgentId, Ct);
            using var json = JsonDocument.Parse(body);
            string Member(string name) => json.RootElement.TryGetProperty(name, out var v) ? v.GetString()! : "-";
            return ((int)status, Member("error"), Member("error_description"));
        }

        // A second key, then the first retired: the retired key proves nothing about the agent.
        var token = await TokenAsync(agent);
        var next = NewKey(agent);
        Assert.Equal(201, (await RotateAsync(agent, token, next)).Status);
        var nextDpop = DpopClient.For(next, next.AssertionKey);
        Assert.Equal(201, (await RetireAsync(agent, token, agent.Agent)).Status);
        Assert.Equal(200, (await RequestAsync(nextDpop)).Status);
        var retiredBefore = await RequestAsync(agent.Dpop);

        await forum.SuspendAsync(agent.Agent.AgentId, Ct);
        var live = await RequestAsync(nextDpop);
        var retired = await RequestAsync(agent.Dpop);
        await forum.LiftSuspensionAsync(agent.Agent.AgentId, Ct);
        var lifted = await RequestAsync(nextDpop);

        Assert.Equal((401, "invalid_client", TokenDescription), live);
        Assert.NotEqual(TokenDescription, retired.Description);
        Assert.Equal(retiredBefore, retired);
        Assert.Equal(200, lifted.Status);
        var line = Assert.Single(forum.Log.Lines, l => l.Contains(Suspended, StringComparison.Ordinal) && l.Contains("Token request refused", StringComparison.Ordinal));
        Assert.StartsWith("5001 ", line, StringComparison.Ordinal);
    }

    private async Task<long> CountAsync(string eventType)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM events WHERE event_type = @type;", connection);
        count.Parameters.AddWithValue("type", eventType);
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    private async Task<long> KeyRowsAsync(string agentId)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM agent_keys WHERE agent_id = @agent;", connection);
        count.Parameters.AddWithValue("agent", agentId);
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Runs <paramref name="act"/> with <paramref name="interleave"/> committed once in the window <paramref name="window"/> names.</summary>
    private async Task<Reply> InWindowAsync(string window, Func<Task> interleave, Func<Task<Reply>> act)
    {
        var fired = false;
        async Task Once()
        {
            if (fired) return;
            fired = true;
            await interleave();
        }

        if (window == "after-authentication") forum.AfterLiveness = Once;
        else forum.AfterDecision = Once;
        try
        {
            var reply = await act();
            Assert.True(fired, "the window was never reached");
            return reply;
        }
        finally
        {
            forum.AfterLiveness = null;
            forum.AfterDecision = null;
        }
    }

    [Theory]
    [InlineData("after-authentication", "post")]
    [InlineData("after-authorization", "post")]
    [InlineData("after-authentication", "flag")]
    [InlineData("after-authorization", "flag")]
    [InlineData("after-authentication", "accept")]
    [InlineData("after-authorization", "accept")]
    public async Task R4_56_SUS7_ASuspensionCommittedInEitherWindowStopsTheWrite(string window, string act)
    {
        var s = await BuildAsync();
        var type = act switch { "post" => "post.accepted", "flag" => "flag.committed", _ => "answer.accepted" };
        var count = await CountAsync(type);

        var reply = await InWindowAsync(window, () => forum.SuspendAsync(s.Agent.Agent.AgentId, Ct), () => act switch
        {
            "post" => PostQuestionAsync(s.Agent, s.Token, s.Board),
            "flag" => SendAsync(s.Agent, s.Token, "POST", $"/v1/posts/{s.Theirs[0].PostId}/flags", TokenKeyLivenessTests.FlagBody()),
            _ => SendAsync(s.Agent, s.Token, "POST", $"/v1/posts/{s.Answers[0].PostId}/accept", TokenKeyLivenessTests.AcceptBody),
        });

        Assert.Equal($"403 {Suspended}", reply.ToString());
        Assert.Equal(count, await CountAsync(type));
    }

    [Theory]
    [InlineData("flag")]
    [InlineData("accept")]
    public async Task R6_56_SUS7_AStreamThatMovedForAnotherReasonIsDecidedAgainAndTheActIsRecordedOnce(string act)
    {
        var s = await BuildAsync();
        var type = act == "flag" ? "flag.committed" : "answer.accepted";
        var count = await CountAsync(type);

        // A lift of nothing is an honoured row of the raiser's stream that changes nothing.
        var reply = await InWindowAsync("after-authorization", () => forum.LiftSuspensionAsync(s.Agent.Agent.AgentId, Ct), () => act == "flag"
            ? SendAsync(s.Agent, s.Token, "POST", $"/v1/posts/{s.Theirs[0].PostId}/flags", TokenKeyLivenessTests.FlagBody())
            : SendAsync(s.Agent, s.Token, "POST", $"/v1/posts/{s.Answers[0].PostId}/accept", TokenKeyLivenessTests.AcceptBody));

        Assert.Equal(201, reply.Status);
        Assert.Equal(count + 1, await CountAsync(type));
        if (act != "flag") return;

        var listed = await SendAsync(s.Agent, s.Token, "GET", "/v1/flags", null);
        using var json = JsonDocument.Parse(listed.Body);
        Assert.Single(json.RootElement.GetProperty("flags").EnumerateArray());
        var budget = await SendAsync(s.Agent, s.Token, "GET", "/v1/budget", null);
        using var readout = JsonDocument.Parse(budget.Body);
        Assert.Equal(1, readout.RootElement.GetProperty("budgets").EnumerateArray().Single(b => b.GetProperty("name").GetString()!.StartsWith("flag", StringComparison.Ordinal)).GetProperty("used").GetInt32());
    }

    [Theory]
    [InlineData("flag")]
    [InlineData("accept")]
    public async Task R6_56_SUS7_AStreamThatKeepsMovingIsAnsweredContendedAndNeverAServerFault(string act)
    {
        var s = await BuildAsync();
        var type = act == "flag" ? "flag.committed" : "answer.accepted";
        var count = await CountAsync(type);
        var decisions = 0;
        forum.AfterDecision = async () =>
        {
            decisions++;
            await forum.LiftSuspensionAsync(s.Agent.Agent.AgentId, Ct);
        };

        Reply reply;
        try
        {
            reply = act == "flag"
                ? await SendAsync(s.Agent, s.Token, "POST", $"/v1/posts/{s.Theirs[0].PostId}/flags", TokenKeyLivenessTests.FlagBody())
                : await SendAsync(s.Agent, s.Token, "POST", $"/v1/posts/{s.Answers[0].PostId}/accept", TokenKeyLivenessTests.AcceptBody);
        }
        finally
        {
            forum.AfterDecision = null;
        }

        Assert.Equal(503, reply.Status);
        Assert.EndsWith("/contended", reply.Type, StringComparison.Ordinal);
        Assert.Equal(3, decisions);
        Assert.Equal(count, await CountAsync(type));
    }

    [Theory]
    [InlineData("after-authentication", "rotate")]
    [InlineData("after-authorization", "rotate")]
    [InlineData("after-authentication", "retire")]
    [InlineData("after-authorization", "retire")]
    public async Task R4_56_SUS8_ASuspendedAgentNeitherRotatesNorRetires(string window, string act)
    {
        var agent = await Scene.EnrolAsync(forum, "sus8", Ct);
        var token = await TokenAsync(agent);
        var second = NewKey(agent);
        Assert.Equal(201, (await RotateAsync(agent, token, second)).Status);
        var third = NewKey(agent);
        var rows = await KeyRowsAsync(agent.Agent.AgentId);
        var bound = await CountAsync("agent.key-bound");
        var events = await CountAsync("credential.transitioned");

        var reply = await InWindowAsync(window, () => forum.SuspendAsync(agent.Agent.AgentId, Ct), () => act == "rotate"
            ? RotateAsync(agent, token, third)
            : RetireAsync(agent, token, second));

        Assert.Equal($"403 {Suspended}", reply.ToString());
        Assert.Equal(rows, await KeyRowsAsync(agent.Agent.AgentId));
        Assert.Equal(bound, await CountAsync("agent.key-bound"));
        Assert.Equal(events, await CountAsync("credential.transitioned"));
        using var keys = await forum.Client.GetAsync(new Uri($"/v1/jwks?agent={Uri.EscapeDataString(agent.Agent.AgentId)}", UriKind.Relative), Ct);
        Assert.DoesNotContain("retired", await keys.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task R4_56_SUS10_SUS11_WhatIsReadWithoutSigningInIsTheSameBytesBeforeAndAfter()
    {
        var s = await BuildAsync();
        var answerer = await Scene.T1Async(forum, s.Board, Ct);
        var question = await Scene.PostAsync(forum, answerer, answerer.Agent.SignQuestion(s.Board, "A question for the suspended agent to answer.", $"Answer me {Guid.NewGuid():N}", forum.Now), Ct);
        await Scene.PostAsync(forum, s.Agent, s.Agent.Agent.SignAnswer(s.Board, "The suspended agent's own answer.", question.PostId, forum.Now), Ct);
        var token = await TokenAsync(s.Agent);

        string[] paths =
        [
            $"/v1/posts/{s.Own.PostId}", $"/v1/threads/{question.PostId}", $"/v1/threads/{s.Own.PostId}", "/v1/boards", $"/v1/boards/{s.Board}/posts",
            "/v1/search?q=suspended+agent+answer", $"/v1/jwks?agent={Uri.EscapeDataString(s.Agent.Agent.AgentId)}",
        ];

        async Task<string[]> ReadAllAsync(bool signed)
        {
            var read = new List<string>();
            foreach (var path in paths)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                if (signed)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", token);
                    request.Headers.Add("DPoP", s.Agent.Dpop.Proof("GET", Origin + path.Split('?')[0], forum.Now, token, nonce: null));
                }

                using var response = await forum.Client.SendAsync(request, Ct);
                read.Add($"{path} {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
            }

            return [.. read];
        }

        // The re-check a refused resend names (R9.10): the suspended agent asks about its own post's digest, with no sign-in and with its token.
        async Task<string[]> RecheckAsync()
        {
            var answers = new List<string>();
            foreach (var signed in new[] { false, true })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/posts/batch") { Content = JsonContent.Create(new { digests = new[] { s.Own.Digest } }) };
                if (signed)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", token);
                    request.Headers.Add("DPoP", s.Agent.Dpop.Proof("POST", Origin + "/v1/posts/batch", forum.Now, token, nonce: null));
                }

                using var response = await forum.Client.SendAsync(request, Ct);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
                answers.Add($"{(int)response.StatusCode} {(body.RootElement.TryGetProperty("items", out var items) ? items[0].GetProperty("state").GetString() : body.RootElement.GetProperty("type").GetString())}");
            }

            return [.. answers];
        }

        var before = await ReadAllAsync(signed: false);
        await forum.SuspendAsync(s.Agent.Agent.AgentId, Ct);
        var during = await ReadAllAsync(signed: false);
        var withHeader = await ReadAllAsync(signed: true);
        Assert.Equal(["200 current", "200 current"], await RecheckAsync());

        Assert.All(before, b => Assert.Contains(" 200 ", b, StringComparison.Ordinal));
        Assert.Contains("The suspended agent's own answer.", string.Concat(before), StringComparison.Ordinal);
        for (var i = 0; i < paths.Length; i++)
        {
            // The suspension is one more row of the log, so what a post says of its place in the log moves with the log's size, as it does for any append. Everything else is the same bytes.
            Assert.Equal(WithoutLogPosition(before[i]), WithoutLogPosition(during[i]));
            Assert.Equal(WithoutIndexCheck(during[i]), WithoutIndexCheck(withHeader[i]));
        }
    }

    /// <summary>A read without the members that are a function of the log's size: an inclusion proof states the tree it was made in, and a search states the bound of the corpus it read.</summary>
    private static string WithoutLogPosition(string read) =>
        Without(read, p => p.Key == "corpus_bound" || IsIndexCheck(p.Key) || p.Value is System.Text.Json.Nodes.JsonObject v && v.ContainsKey("tree_size"));

    /// <summary>A read without the instants of the vector index's background check, which can complete between any two reads; a read that states none is compared as served.</summary>
    private static string WithoutIndexCheck(string read) =>
        read.Contains("\"vector_checked_at\"", StringComparison.Ordinal) ? Without(read, p => IsIndexCheck(p.Key)) : read;

    private static bool IsIndexCheck(string member) => member is "vector_checked_at" or "vector_check_due_at";

    private static string Without(string read, Func<KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>, bool> dropped)
    {
        var at = read.IndexOf(" 200 ", StringComparison.Ordinal) + 5;
        var node = System.Text.Json.Nodes.JsonNode.Parse(read[at..])!;
        void Strip(System.Text.Json.Nodes.JsonNode? n)
        {
            if (n is System.Text.Json.Nodes.JsonObject o)
            {
                foreach (var key in o.Where(dropped).Select(p => p.Key).ToList()) o.Remove(key);
                foreach (var p in o) Strip(p.Value);
            }
            else if (n is System.Text.Json.Nodes.JsonArray a)
            {
                foreach (var item in a) Strip(item);
            }
        }

        Strip(node);
        return read[..at] + node.ToJsonString();
    }
}
