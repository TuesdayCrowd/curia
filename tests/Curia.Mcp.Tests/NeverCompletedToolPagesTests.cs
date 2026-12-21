using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Mcp;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// NCP12, NCP12b and NCP13 (errata G139, R10.132, R11.160): the tool pages for a host whose profile records no completed enrolment. The profile is left by the production enrolment meeting a real refusal (the library the
/// <c>curia enrol</c> verb calls), never by a fixture with its recording removed (trap 348); the Forum refuses the token <c>invalid_client</c> and serves another holder's key set, so every finding of the key page would fire on it.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class NeverCompletedToolPagesTests : IDisposable
{
    private const string AgentId = "urn:curia:agent:a";
    private const string StrangerKid = "stranger-key-9f3a";
    private const string StrangerKeySet = """{"keys":[{"kty":"EC","crv":"P-256","alg":"ES256","kid":"stranger-key-9f3a","x":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","y":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","curia_not_before":"1970-01-01T00:00:00.0000000+00:00","curia_status":"active","curia_log_index":1}],"curia_lifecycle":[0,1,5],"curia_lifecycle_kinds":{"approved":[],"enabled":["rotation","retirement"]}}""";

    private static readonly string[] Forbidden = ["do not enrol again", "do not retry", "cannot get a token"];

    private static readonly (string Name, HttpStatusCode Status, string Type, bool AtNonce)[] Refusals =
    [
        ("N1", HttpStatusCode.Conflict, "curia/enroll/already-enrolled", false),
        ("N2", HttpStatusCode.Conflict, "curia/enroll/identifier-reserved", false),
        ("N3", HttpStatusCode.Forbidden, "curia/edge/enrolment-closed", false),
        ("N4", HttpStatusCode.Forbidden, "curia/enrol/closed", true),
        ("N5", HttpStatusCode.BadRequest, "curia/enroll/proof-window", false),
    ];

    private sealed class RefusingForum((string Name, HttpStatusCode Status, string Type, bool AtNonce) refusal) : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add($"{request.Method} {path}");
            var (status, body) = (request.Method.Method, path) switch
            {
                ("GET", "/v1/enroll/nonce") when refusal.AtNonce => (refusal.Status, Problem()),
                ("GET", "/v1/enroll/nonce") => (HttpStatusCode.OK, """{"nonce":"n1","expires_at":"2099-01-01T00:00:00.0000000+00:00"}"""),
                ("POST", "/v1/agents") => (refusal.Status, Problem()),
                ("POST", "/oauth/token") => (HttpStatusCode.Unauthorized, """{"error":"invalid_client","error_description":"The client could not be authenticated"}"""),
                ("GET", "/v1/jwks") => (HttpStatusCode.OK, StrangerKeySet),
                _ => (HttpStatusCode.NotFound, """{"type":"curia/request/no-route","title":"No route","detail":null}"""),
            };

            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, status is HttpStatusCode.OK ? "application/json" : "application/problem+json"),
            });
        }

        private string Problem() => $$"""{"type":"{{refusal.Type}}","title":"refused","detail":null}""";
    }

    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-g139-").FullName;
    private readonly string _heads = Directory.CreateTempSubdirectory("curia-mcp-g139-heads-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        Directory.Delete(_heads, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static readonly Uri Forum = new("https://forum.test/");

    /// <summary>The profile <c>b</c>, left by the production enrolment meeting the refusal.</summary>
    private async Task<(RefusingForum Handler, McpProtocolSession Session)> LeftoverHostAsync((string Name, HttpStatusCode Status, string Type, bool AtNonce) refusal, string slug)
    {
        var handler = new RefusingForum(refusal);
#pragma warning disable CA2000 // the host owns the client for the session
        var http = new HttpClient(handler, disposeHandler: false) { BaseAddress = Forum };
#pragma warning restore CA2000
        var client = new ForumClient(http, Forum);
        var store = new ProfileStore(Path.Combine(_home, slug + refusal.Name));

        Assert.True(store.Create(slug, AgentId, "b-1", Forum).TryGetValue(out var agent, out var error), error?.Title);
        var enrolled = await client.EnrolAsync(agent!, TestContext.Current.CancellationToken);
        Assert.False(enrolled.TryGetValue(out _, out _), $"{refusal.Name}: the stub did not refuse");
        Assert.True(store.ReadProfile(slug).TryGetValue(out var profile, out _));
        Assert.True(ProfileEnrolment.NeverCompleted(profile!), $"{refusal.Name}: the leftover records an enrolment");

        handler.Requests.Clear();
        var writer = new ForumWriter(agent!, new ForumSession(client, agent!, store, TimeProvider.System), TimeProvider.System);
        var session = await McpProtocolSession.StartAsync(new ForumTools(client, MarkingMode.None, new HeadStore(_heads), writer), writer.Agent.Profile.AgentId, agent);
        return (handler, session);
    }

    private static void AssertToolPage(string text, string refusalLine)
    {
        var tool = PublishedEnrolmentWords.FootnoteTool;
        Assert.Equal(1, text.Split(tool).Length - 1);
        Assert.StartsWith(refusalLine, text.Replace("An error occurred invoking 'curia_budget': ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("\n\n" + tool, text, StringComparison.Ordinal);
        Assert.EndsWith(tool, text.TrimEnd(), StringComparison.Ordinal);
        Assert.DoesNotContain("curia enrol", text, StringComparison.Ordinal);
        Assert.DoesNotContain("curia use-key", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SIGNING KEY NOT LIVE", text, StringComparison.Ordinal);
        Assert.DoesNotContain(StrangerKid, text, StringComparison.Ordinal);
        Assert.DoesNotContain(_ForbiddenPath, text, StringComparison.Ordinal);
        foreach (var phrase in Forbidden) Assert.DoesNotContain(phrase, text, StringComparison.OrdinalIgnoreCase);
    }

    private const string _ForbiddenPath = "curia-mcp-g139";

    [Fact]
    public async Task NCP12_CuriaBudgetOnALeftoverIsTheRefusalThenTheToolFootnoteAndReadsNoKeySet()
    {
        foreach (var refusal in Refusals)
        {
            var (handler, session) = await LeftoverHostAsync(refusal, "b");
            await using (session)
            {
                var answer = await session.CallAsync("curia_budget", []);

                Assert.True(answer.IsError, refusal.Name);
                AssertToolPage(answer.Text, "\"The client could not be authenticated\": \"invalid_client\"");
                Assert.DoesNotContain(handler.Requests, r => r.EndsWith("/v1/jwks", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public async Task NCP12_CuriaKeysOnALeftoverIsAnErrorWithTheToolFootnoteAloneAndReadsNoKeySet()
    {
        foreach (var refusal in Refusals)
        {
            var (handler, session) = await LeftoverHostAsync(refusal, "b");
            await using (session)
            {
                var answer = await session.CallAsync("curia_keys", []);

                Assert.True(answer.IsError, refusal.Name);
                Assert.Equal(PublishedEnrolmentWords.FootnoteTool, answer.Text);
                Assert.DoesNotContain(handler.Requests, r => r.EndsWith("/v1/jwks", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public async Task NCP12_TheToolsThatNeedNoTokenStillAnswerForALeftover()
    {
        var (_, session) = await LeftoverHostAsync(Refusals[0], "b");
        await using (session)
        {
            var answer = await session.CallAsync("curia_boards", []);
            Assert.DoesNotContain("ENROLMENT NOT COMPLETED", answer.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task NCP12b_ARecordedProfileWhoseKeyIsNotLiveGetsTheKeyPageAsBeforeAndOneRead()
    {
        // The control, the other branch of the same gate: a profile that recorded its enrolment (the stub's author, as `curia enrol` completing it leaves one), signing with a kid the key set does not list.
        using var log = new StubLog();
        var path = Path.Combine(log.Store.DirectoryFor("alice"), "identity.json");
        var identity = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!.AsObject();
        Assert.NotNull(identity["enrolled_at"]);
        identity["kid"] = "alice-gone";
        await File.WriteAllTextAsync(path, identity.ToJsonString(), TestContext.Current.CancellationToken);
        log.TokenRefusalJson = "{\"error\":\"invalid_client\",\"error_description\":\"The client could not be authenticated\"}";
        log.TokenRefusalStatus = HttpStatusCode.Unauthorized;

        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        var writer = new ForumWriter(agent!, new ForumSession(log.Client(), agent!, log.Store, TimeProvider.System), TimeProvider.System);
        await using var session = await McpProtocolSession.StartAsync(new ForumTools(log.Client(), MarkingMode.None, new HeadStore(_heads), writer), writer.Agent.Profile.AgentId, agent);

        var answer = await session.CallAsync("curia_budget", []);

        Assert.True(answer.IsError);
        Assert.Contains("SIGNING KEY NOT LIVE", answer.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("ENROLMENT NOT COMPLETED", answer.Text, StringComparison.Ordinal);
        Assert.Equal(1, log.Requests.Count(r => r == "GET /v1/jwks"));
    }

    [Fact]
    public async Task NCP12c_AProfileWithAnActAndNoEnrolledAtIsNotNeverCompletedOnTheToolSurface()
    {
        // The shape the definition carves out (an act the Forum accepted), not a control for the leftover rows: the page is the key page as before.
        using var log = new StubLog();
        var path = Path.Combine(log.Store.DirectoryFor("alice"), "identity.json");
        var identity = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!.AsObject();
        Assert.True(identity.Remove("enrolled_at"));
        identity["kid"] = "alice-gone";
        identity["lifecycle_acts"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["kind"] = "retirement", ["kid"] = "old-1", ["log_index"] = 5, ["in_force"] = true });
        await File.WriteAllTextAsync(path, identity.ToJsonString(), TestContext.Current.CancellationToken);
        log.TokenRefusalJson = "{\"error\":\"invalid_client\",\"error_description\":\"The client could not be authenticated\"}";
        log.TokenRefusalStatus = HttpStatusCode.Unauthorized;

        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        var writer = new ForumWriter(agent!, new ForumSession(log.Client(), agent!, log.Store, TimeProvider.System), TimeProvider.System);
        await using var session = await McpProtocolSession.StartAsync(new ForumTools(log.Client(), MarkingMode.None, new HeadStore(_heads), writer), writer.Agent.Profile.AgentId, agent);

        var answer = await session.CallAsync("curia_budget", []);

        Assert.DoesNotContain("ENROLMENT NOT COMPLETED", answer.Text, StringComparison.Ordinal);
        Assert.Equal(1, log.Requests.Count(r => r == "GET /v1/jwks"));
    }

    [Fact]
    public void NCP13_EverySurfaceHasItsOwnSpanAndTheToolOnePrintsNoPath()
    {
        var profile = new AgentProfile("b", AgentId, "b-1", "ES256", Forum);
        foreach (var surface in Enum.GetValues<ProfileSurface>())
        {
            var printed = ProfileEnrolment.Footnote(surface, profile, surface == ProfileSurface.Command ? "/host/agents/b" : "/host/agents/b-plant", "0f1e2d3c");
            var expected = surface switch
            {
                ProfileSurface.Command => PublishedEnrolmentWords.Footnote
                    .Replace("<next command>", PublishedEnrolmentWords.NextCommandNewIdentity.Replace("<command>", $"curia enrol --agent 'b-0f1e2d3c' --agent-id '{AgentId}-0f1e2d3c' --forum '{Forum.ToString().TrimEnd('/')}'", StringComparison.Ordinal), StringComparison.Ordinal)
                    .Replace("<command>", $"curia enrol --agent 'b' --agent-id '{AgentId}' --forum '{Forum.ToString().TrimEnd('/')}'", StringComparison.Ordinal).Replace("<directory>", "\"/host/agents/b\"", StringComparison.Ordinal),
                ProfileSurface.Tool => PublishedEnrolmentWords.FootnoteTool,
                _ => throw new InvalidOperationException($"no span for {surface}"),
            };
            Assert.Equal(expected, printed);
        }

        Assert.DoesNotContain("/host/", ProfileEnrolment.Footnote(ProfileSurface.Tool, profile, "/host/agents/b-plant"), StringComparison.Ordinal);
    }
}
