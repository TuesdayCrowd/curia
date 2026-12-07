using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>R7.37 (errata G95): the Forum on a real socket with enrolment open, in Production. The oracle of ENR1: what the router accepts is read from this Forum's own answers.</summary>
public sealed class EnrolmentOpenKestrelFixture : ForumFixture
{
    public EnrolmentOpenKestrelFixture() => UseReservedKestrelPort();

    protected override string? HostingEnvironment => "Production";

    protected override string? Enrolment => "open";
}

/// <summary>R7.37 (errata G95): the Forum on a real socket with enrolment closed, in Production.</summary>
public sealed class EnrolmentClosedKestrelFixture : ForumFixture
{
    public EnrolmentClosedKestrelFixture() => UseReservedKestrelPort();

    protected override string? HostingEnvironment => "Production";

    protected override string? Enrolment => "closed";
}

/// <summary>
/// ENR4a's host (R7.37): enrolment closed, the nonce store, the replay cache and the key store armed to throw on any touch by the test, every log read inside a request counted, and the appends counted. A closed request
/// that reads or writes anything is answered <c>503</c> or counted, and neither is the gate's <c>403</c> with a count of zero.
/// </summary>
public sealed class EnrolmentClosedCountingFixture : FaultableForumFixture
{
    internal Counter Reads { get; } = new();

    protected override string? Enrolment => "closed";

    protected override void ConfigureStore(IServiceCollection services)
    {
        base.ConfigureStore(services);
        services.CountRequestReads(Reads);
    }
}

/// <summary>
/// R7.37 (errata G95, D126), over a <b>real Kestrel socket</b> (trap 304: <c>TestServer</c> normalises the path and declares a length). <b>Written red first</b>: the unchanged Forum has no closure, so every closed-state row is red
/// by its own assertion (an enrolment answers as it does open); the controls (an unrouted path, a wrong method, the open Forum's answers) are green on the tree. The accepted set of ENR1 is computed from the open Forum's
/// own answers and never typed from the gate (vacuity 4), with the size of the table held at what Task 0 found (vacuity 1).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class EnrolmentGateTests(EnrolmentOpenKestrelFixture open, EnrolmentClosedKestrelFixture closed, EnrolmentClosedCountingFixture counting)
    : IClassFixture<EnrolmentOpenKestrelFixture>, IClassFixture<EnrolmentClosedKestrelFixture>, IClassFixture<EnrolmentClosedCountingFixture>
{
    private const string ClosedType = "curia/enrol/closed";
    private const string NoRoute = "curia/request/no-route";

    // sha256 of task 0's raw/direct.tsv, the table whose accepted rows are the floors below: 16 spellings of POST /v1/agents and 22 of GET /v1/enroll/nonce.
    private const string DirectTableSha = "9e6d4ad7612d8bdd722b54a5a1e521091d2402bc01e088979de687c89efbcba4";
    private const int AgentsFloor = 16;
    private const int NonceFloor = 22;

    private const string Baseline405Body = "{\"type\":\"curia/request/method-not-allowed\",\"title\":\"This route does not take this method\",\"detail\":null}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A Kestrel fixture binds when its host is first built, which is lazy: build all three before any raw socket dials one.
    [SuppressMessage("Performance", "CA1823:Avoid unused private fields", Justification = "Held for its initializer: it builds the three hosts before the first socket dials one.")]
    private readonly bool _started = StartHosts(open, closed, counting);

    private static bool StartHosts(params ForumFixture[] forums) => forums.All(f => f.Services is not null);

    private static readonly string[] AgentsSpellings =
    [
        "/v1/agents", "/V1/agents", "/v1/Agents", "/V1/AGENTS", "/v1/AGENTS", "/v1/agents/", "/V1/Agents/", "/v1/agents//", "//v1/agents", "/v1//agents", "/v1/./agents", "/v1/x/../agents", "/v1/%61gents", "/v1/%41gents",
        "/%76%31/agents", "/v1%2Fagents", "/v1/agents;a=b", "/v1/agents;", "/v1/agents?x", "/v1/agents?x=1&y=2", "/v1/agents%20", "/v1/agents.", "/v1/agents/.", "/v1/agents%2F", "/v1/agents/%2e", "/v1/agents%09",
        "/v1/%2561gents", "/v1/agents/x", "/v1/agents%c0%af", "/v1/agents%00", "/v1/agents/..;/agents", "/v1/a%C4%9Fents",
    ];

    private static readonly string[] NonceSpellings =
    [
        "/v1/enroll/nonce", "/V1/enroll/nonce", "/v1/Enroll/Nonce", "/V1/ENROLL/NONCE", "/v1/ENROLL/NONCE", "/v1/enroll/nonce/", "/V1/Enroll/Nonce/", "/v1/enroll/nonce//", "//v1/enroll/nonce", "/v1//enroll/nonce",
        "/v1/./enroll/nonce", "/v1/x/../enroll/nonce", "/v1/%65nroll/nonce", "/v1/%45nroll/nonce", "/%76%31/enroll/nonce", "/v1%2Fenroll/nonce", "/v1/enroll/nonce;a=b", "/v1/enroll/nonce;", "/v1/enroll/nonce?x",
        "/v1/enroll/nonce?x=1&y=2", "/v1/enroll/nonce%20", "/v1/enroll/nonce.", "/v1/enroll/nonce/.", "/v1/enroll/nonce%2F", "/v1/enroll/nonce/%2e", "/v1/enroll/nonce%09", "/v1/enroll/nonce/x", "/v1/enroll/nonce%c0%af",
        "/v1/enroll/nonce%00", "/v1/enroll/nonce/..;/agents", "/v1/e%C3%B1roll/nonce", "/v1/enroll%2Fnonce", "/v1/enroll//nonce", "/v1/enroll/./nonce", "/v1/enroll/%6Eonce", "/v1/enroll/nonce?", "/v1/enroll/nonce?x=1",
        "/v1/Enroll/nonce", "/v1/enroll/Nonce", "/v1/enroll", "/v1/enroll/",
    ];

    private static (int Port, string Host) Addr(ForumFixture forum)
    {
        var origin = new Uri(forum.PublicOrigin);
        return (origin.Port, origin.Authority);
    }

    private static Task<RawHttp.Reply> SendAsync(ForumFixture forum, string method, string path, string? host = null)
    {
        var (port, authority) = Addr(forum);
        var head = $"{method} {path} HTTP/1.1\r\nHost: {host ?? authority}\r\n" + (method is "GET" or "HEAD" or "TRACE" or "get" ? string.Empty : "Content-Length: 0\r\nContent-Type: application/json\r\n") + "Connection: close\r\n\r\n";
        return RawHttp.SendAsync(port, head, _ => Task.CompletedTask, 10, Ct);
    }

    /// <summary>Whether the router routed the request to a handler: a Forum problem document that is not the no-route one, or the nonce route's <c>200</c>; never a bare <c>400</c> and never a <c>405</c>.</summary>
    private static bool Routed(RawHttp.Reply reply, bool nonceRoute) =>
        reply.Status != 405
        && ((nonceRoute && reply.Status == 200 && reply.Body.Contains("\"nonce\"", StringComparison.Ordinal))
            || (reply.Body.Contains("\"type\":\"curia/", StringComparison.Ordinal) && !reply.Body.Contains(NoRoute, StringComparison.Ordinal)));

    private static string TypeOf(RawHttp.Reply reply)
    {
        var at = reply.Body.IndexOf("\"type\":\"", StringComparison.Ordinal);
        if (at < 0) return string.Empty;
        var start = at + 8;
        return reply.Body[start..reply.Body.IndexOf('"', start)];
    }

    private static string Shape(RawHttp.Reply r) => $"{r.Status} {TypeOf(r)}";

    private async Task<List<string>> AcceptedAsync(string method, string[] spellings, bool nonceRoute)
    {
        var accepted = new List<string>();
        foreach (var path in spellings)
            if (Routed(await SendAsync(open, method, path), nonceRoute)) accepted.Add(path);
        return accepted;
    }

    /// <summary>
    /// ENR1, the differential. For each spelling in task 0's table, for <c>POST /v1/agents</c> and again for <c>GET /v1/enroll/nonce</c>: the open Forum routes it (the oracle), and the closed Forum answers it <c>403</c> of type
    /// <c>curia/enrol/closed</c> with a null detail and no <c>Allow</c> header. The accepted set is the open Forum's own answers; its size is held at the floors Task 0 found. Red on the tree: the closed Forum routes every one.
    /// </summary>
    [Fact]
    public async Task R7_37_ENR1_EverySpellingTheRouterAcceptsIsClosedByTheEndpoint()
    {
        Assert.Equal(64, DirectTableSha.Length);
        var failures = new List<string>();
        foreach (var (method, spellings, nonceRoute, floor) in new[] { ("POST", AgentsSpellings, false, AgentsFloor), ("GET", NonceSpellings, true, NonceFloor) })
        {
            var accepted = await AcceptedAsync(method, spellings, nonceRoute);
            Assert.True(accepted.Count >= floor, $"{method}: the open Forum accepted {accepted.Count} spellings, task 0 found {floor}: the table or the oracle shrank");
            foreach (var path in accepted)
            {
                var reply = await SendAsync(closed, method, path);
                if (reply.Status != 403 || TypeOf(reply) != ClosedType || !reply.Body.Contains("\"detail\":null", StringComparison.Ordinal) || reply.Headers.ContainsKey("Allow"))
                    failures.Add($"{method} {path}: {Shape(reply)} allow={reply.Headers.GetValueOrDefault("Allow")}");
            }
        }

        Assert.True(failures.Count == 0, "R7.37: spellings the router accepts that the closed Forum did not refuse with the gate's 403:\n" + string.Join('\n', failures));
    }

    /// <summary>
    /// ENR2, the control that keeps ENR1 meaningful: a path the router does not route is the router's <c>404</c> closed and open alike, and a wrong method is the <c>405</c> closed and open alike; the gate does not turn every path
    /// into a <c>403</c>. Green on the tree.
    /// </summary>
    [Fact]
    public async Task R7_37_ENR2_AnUnroutedPathAndAWrongMethodAreNotTheGates()
    {
        var failures = new List<string>();
        foreach (var (method, path) in new[] { ("POST", "/v1/agentz"), ("POST", "/v1/agents/x"), ("GET", "/v1/enroll"), ("GET", "/v1/enroll/nonce/x"), ("GET", "/v1/agentz"), ("GET", "/v1/agents"), ("POST", "/v1/enroll/nonce") })
        {
            var a = await SendAsync(open, method, path);
            var b = await SendAsync(closed, method, path);
            if (Shape(a) != Shape(b)) failures.Add($"{method} {path}: open {Shape(a)}, closed {Shape(b)}");
            if (TypeOf(b) == ClosedType) failures.Add($"{method} {path} is not an acting endpoint and was answered by the gate");
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    /// <summary>
    /// ENR3 (Amendment 1, ruling 8): every wrong method answers the unchanged <c>405</c> closed and open; the credentialed rotation routes are not the gate's <c>403</c> (the Forum's own answer, another type). Green on the tree for
    /// the 405 half; the rotation half is green too (the control for FENR9).
    /// </summary>
    [Fact]
    public async Task R7_37_ENR3_EveryWrongMethodIsTheRoutersMethodNotAllowedClosedAndOpen()
    {
        var failures = new List<string>();
        foreach (var (route, methods) in new[]
        {
            ("/v1/agents", new[] { "GET", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "FOO", "PROPFIND", "get" }),
            ("/v1/enroll/nonce", new[] { "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "FOO" }),
        })
        {
            foreach (var method in methods)
            {
                var a = await SendAsync(open, method, route);
                var b = await SendAsync(closed, method, route);
                if (a.Status != 405) failures.Add($"{method} {route} open: {Shape(a)}");
                if (b.Status != 405 || TypeOf(b) == ClosedType) failures.Add($"{method} {route} closed: {Shape(b)}");
            }
        }

        foreach (var path in new[] { "/v1/agents/x/keys", "/v1/agents/x/keys/k/retire" })
        {
            var reply = await SendAsync(closed, "POST", path);
            if (TypeOf(reply) == ClosedType) failures.Add($"POST {path} was closed by the enrolment gate");
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    /// <summary>
    /// ENR4a (Amendment 1, ruling 7): enrolment closed, the nonce store, the replay cache and the key store armed to throw on a touch, the log's reads counted: <c>GET /v1/enroll/nonce</c> and <c>POST /v1/agents</c> (a body that is
    /// not JSON, in several spellings) answer the gate's <c>403</c> and the counters of reads, plans, whole-log reads and appends are all zero. Red on the tree: the routes answer <c>503</c> or something else.
    /// </summary>
    [Fact]
    public async Task R7_37_ENR4a_AClosedRequestReadsAndWritesNothing()
    {
        counting.Nonces.Arm();
        counting.Replay.Arm();
        counting.Keys.Arm();
        using var client = counting.Client;
        var failures = new List<string>();
        foreach (var (method, path) in new[] { ("GET", "/v1/enroll/nonce"), ("GET", "/V1/Enroll/Nonce/"), ("POST", "/v1/agents"), ("POST", "/V1/Agents/") })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method == "POST") request.Content = new StringContent("this is not json", System.Text.Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);
            if ((int)response.StatusCode != 403 || !body.Contains(ClosedType, StringComparison.Ordinal)) failures.Add($"{method} {path}: {(int)response.StatusCode} {body}");
        }

        Assert.Equal(0, counting.Reads.Count);
        Assert.Equal(0, counting.Reads.Plans);
        Assert.Equal(0, counting.Reads.Whole);
        Assert.Equal(0, counting.Store.Appends);
        Assert.True(failures.Count == 0, "R7.37: a closed request did not get the gate's 403 with every store armed:\n" + string.Join('\n', failures));
    }

    /// <summary>
    /// ENR4b: on a real socket, a declared <c>Content-Length</c> of 1,048,576 and no body: the closed Forum answers <c>403</c> within two seconds, because the gate reads no body (the control, the open Forum, waits for the body and
    /// answers <c>408</c> after about six seconds, Task 0). Red on the tree: the closed Forum waits.
    /// </summary>
    [Fact]
    public async Task R7_37_ENR4b_TheGateDoesNotWaitForABody()
    {
        var (port, host) = Addr(closed);
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(System.Net.IPAddress.Loopback, port, Ct);
        var stream = tcp.GetStream();
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"POST /v1/agents HTTP/1.1\r\nHost: {host}\r\nContent-Length: 1048576\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n"), Ct);
        var clock = Stopwatch.StartNew();
        var text = new System.Text.StringBuilder();
        var buffer = new byte[4096];
        using var window = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        window.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            // The answer is complete at its chunked terminator; the host then waits out the unread body before it closes the connection, which is not the answer's latency.
            while (!text.ToString().Contains("\r\n0\r\n\r\n", StringComparison.Ordinal))
            {
                var n = await stream.ReadAsync(buffer, window.Token);
                if (n == 0) break;
                text.Append(System.Text.Encoding.UTF8.GetString(buffer, 0, n));
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            // silence for ten seconds: what was read is all there is
        }

        clock.Stop();
        var answer = text.ToString();
        Assert.True(answer.StartsWith("HTTP/1.1 403 ", StringComparison.Ordinal) && answer.Contains(ClosedType, StringComparison.Ordinal) && clock.Elapsed < TimeSpan.FromSeconds(2), $"expected the gate's 403 within 2 s, got '{(answer.Length > 80 ? answer[..80] : answer)}' after {clock.Elapsed.TotalSeconds:F2} s");
    }

    /// <summary>ENR4c (non-property (h)): a declared length of 2,000,000 on a closed route is the body bound's <c>413</c> <c>curia/request/too-large</c> and not the gate's <c>403</c>, on both routes' paths. Green on the tree.</summary>
    [Fact]
    public async Task R7_37_ENR4c_AnOversizeDeclaredBodyIsTooLargeBeforeItIsClosed()
    {
        var (port, host) = Addr(closed);
        var reply = await RawHttp.PostAsync(port, host, "/v1/agents", 2_000_000, 0, "application/json", Ct);
        Assert.True(reply.Status == 413 && TypeOf(reply) == "curia/request/too-large", $"expected the body bound's 413, got {Shape(reply)}");
    }

    /// <summary>
    /// ENR5 (Amendment 1, ruling 8): the <c>405</c>'s status, <c>Allow</c> (<c>POST</c> on <c>/v1/agents</c>, <c>GET</c> on the nonce route) and body are the bytes task 0 recorded from the unchanged tree
    /// (<c>raw/405/odd-baseline.txt</c>), in both states. Green on the tree; red under a gate that decides by path.
    /// </summary>
    [Fact]
    public async Task R7_37_ENR5_TheMethodNotAllowedBytesAreTheBaselinesInBothStates()
    {
        var failures = new List<string>();
        foreach (var (forum, state) in new (ForumFixture Forum, string State)[] { (open, "open"), (closed, "closed") })
        {
            foreach (var (route, method, allow) in new[] { ("/v1/agents", "GET", "POST"), ("/v1/agents", "DELETE", "POST"), ("/v1/enroll/nonce", "POST", "GET"), ("/v1/enroll/nonce", "PUT", "GET") })
            {
                var reply = await SendAsync(forum, method, route);
                var got = $"{reply.Status} allow={reply.Headers.GetValueOrDefault("Allow")} type={reply.Headers.GetValueOrDefault("Content-Type")} body={reply.Body}";
                var want = $"405 allow={allow} type=application/json; charset=utf-8 body={Baseline405Body}";
                if (got != want) failures.Add($"{state} {method} {route}:\n  got  {got}\n  want {want}");
            }
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    /// <summary>
    /// ENR9: the refusal is a problem document of the Forum's shape (a JSON object with a string <c>type</c>, a string <c>title</c> and a null <c>detail</c>), and nothing of the request, a header value or the credential, is
    /// echoed in the body or any header. Red on the tree: the closed Forum does not refuse.
    /// </summary>
    [Fact]
    public async Task R7_37_ENR9_TheRefusalIsAProblemDocumentThatEchoesNothing()
    {
        using var http = new HttpClient { BaseAddress = new Uri(closed.PublicOrigin) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/agents") { Content = new StringContent("not json zz-visible-body", System.Text.Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer zz-visible-secret");
        request.Headers.TryAddWithoutValidation("DPoP", "zz-visible-proof");
        request.Headers.TryAddWithoutValidation("X-Probe", "zz-visible-header");
        using var response = await http.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        var headers = string.Join('\n', response.Headers.Concat(response.Content.Headers).Select(h => $"{h.Key}: {string.Join(',', h.Value)}"));

        using var doc = System.Text.Json.JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.True(
            (int)response.StatusCode == 403
            && root.TryGetProperty("type", out var type) && type.GetString() == ClosedType
            && root.TryGetProperty("title", out var title) && title.ValueKind == System.Text.Json.JsonValueKind.String
            && root.TryGetProperty("detail", out var detail) && detail.ValueKind == System.Text.Json.JsonValueKind.Null
            && response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true,
            $"not the gate's problem document: {(int)response.StatusCode} {body}");
        Assert.DoesNotContain("zz-visible", body + headers, StringComparison.Ordinal);
    }

    /// <summary>
    /// ENR13 (Amendment 1 ruling 4): the gate is registered before <c>UseUtf8JsonBodies</c>, which reads the Content-Type header, so a closed route with a charset that middleware refuses answers the gate's <c>403</c> and not <c>415</c>
    /// (R7.37: nothing is read first). The control: the open Forum answers that request <c>415</c>, so the row is not vacuous. Red when the gate sits after that middleware.
    /// </summary>
    [Fact]
    public async Task R7_37_ENR13_AClosedRouteWithARefusedCharsetIsClosedNotUnsupported()
    {
        foreach (var (forum, expected) in new (ForumFixture Forum, int Status)[] { (open, 415), (closed, 403) })
        {
            var (port, host) = Addr(forum);
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(System.Net.IPAddress.Loopback, port, Ct);
            var stream = tcp.GetStream();
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"POST /v1/agents HTTP/1.1\r\nHost: {host}\r\nContent-Length: 0\r\nContent-Type: application/json; charset=latin1\r\nConnection: close\r\n\r\n"), Ct);
            var buffer = new byte[4096];
            var n = await stream.ReadAsync(buffer, Ct);
            var text = System.Text.Encoding.UTF8.GetString(buffer, 0, n);
            Assert.True(text.StartsWith($"HTTP/1.1 {expected} ", StringComparison.Ordinal), $"{(expected == 403 ? "closed" : "open")}: expected {expected}, got '{(text.Length > 60 ? text[..60] : text)}'");
        }
    }

    /// <summary>ENR11 (order): a wrong <c>Host</c> is <c>400</c> <c>curia/request/host-not-served</c> on the closed route, before the gate: <c>HostNotServed</c> stays outermost. Green on the tree.</summary>
    [Fact]
    public async Task R7_37_ENR11_AWrongHostIsRefusedBeforeTheGate()
    {
        foreach (var (method, path) in new[] { ("POST", "/v1/agents"), ("GET", "/v1/enroll/nonce") })
        {
            var reply = await SendAsync(closed, method, path, "not-the-forum.example");
            Assert.True(reply.Status == 400 && TypeOf(reply) == "curia/request/host-not-served", $"{method} {path} with a wrong Host: {Shape(reply)}");
        }
    }
}

/// <summary>
/// A host started with <c>Curia:Enrolment</c> (and, where a row says so, <c>CURIA_ENROLMENT</c> in the process) as given, for the start probes of R11.128. Not public, so ORG15 does not start it. The base fixture's setting is
/// <c>null</c> here (nothing written), so the value under test is the only one the host sees.
/// </summary>
internal sealed class EnrolmentProbeFixture(string? value, bool captureLog = false) : ForumFixture
{
    internal LogCapture Log { get; } = new();

    protected override string? HostingEnvironment => "Production";

    protected override string? Enrolment => null;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        if (value is not null) builder.UseSetting("Curia:Enrolment", value);
    }

    protected override void ConfigureStore(IServiceCollection services)
    {
        if (captureLog) services.AddSingleton<ILoggerProvider>(Log);
    }
}

/// <summary>
/// R11.128 (errata G95): the setting's default, its value table, its precedence and its start line. In-process starts (the Forum's start refusal is the exception chain the host's start throws, as
/// <c>HostingGuardTests</c> reads it) with the process variable controlled; non-parallel because a variable is process-wide. <c>Curia.Api.EnrolmentSetting</c> is read by reflection, so a probe written before the type exists
/// is red by an assertion and not a compile error.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("origin-env")]
public sealed class EnrolmentStartTests
{
    private const string TypeName = "Curia.Api.EnrolmentSetting";
    private const string Variable = "CURIA_ENROLMENT";
    private const string ClosedType = "curia/enrol/closed";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Named = ["Curia:Enrolment", Variable, "closed", "open"];
    private static readonly string[] Good = ["closed", "open"];
    private static readonly string[] Bad = ["Open", "CLOSED", " open", "true", "1", "", "closed,open", "secret-token"];

    private static string Chain(Exception? exception)
    {
        var messages = new List<string>();
        for (var e = exception; e is not null; e = e.InnerException) messages.Add(e.GetType().Name + ": " + e.Message);
        return string.Join(" | ", messages);
    }

    private static async Task<string?> StartAsync(EnrolmentProbeFixture fixture)
    {
        await using (fixture)
        {
            await fixture.InitializeAsync();
            return Record.Exception(() => fixture.Services) is { } failure ? Chain(failure) : null;
        }
    }

    private static async Task WithVariableAsync(string? value, Func<Task> body)
    {
        var previous = Environment.GetEnvironmentVariable(Variable);
        Environment.SetEnvironmentVariable(Variable, value);
        try
        {
            await body();
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, previous);
        }
    }

    /// <summary>The refusal's words (a constant of the setting), or a sentinel when the type does not exist, so that a start row is red by its own assertion about the start.</summary>
    private static string WordsOrMissing() =>
        typeof(Program).Assembly.GetType(TypeName)?.GetField("Words", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetRawConstantValue() as string
        ?? "<no Curia.Api.EnrolmentSetting.Words>";

    private static async Task<string> RouteAnswerAsync(EnrolmentProbeFixture fixture)
    {
        using var client = fixture.Client;
        using var response = await client.GetAsync("/v1/enroll/nonce", Ct);
        return $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}";
    }

    /// <summary>
    /// ENR6. The production default: a fixture that writes no setting, with no process variable, answers <c>403</c> <c>curia/enrol/closed</c> on both acting routes. The suite's default fixture is open (ruling 5), so this
    /// is the only row that holds "default closed". Red on the tree: the Forum is open.
    /// </summary>
    [Fact]
    public async Task R11_128_ENR6_AnAbsentSettingIsClosed()
    {
        await WithVariableAsync(null, async () =>
        {
            await using var fixture = new EnrolmentProbeFixture(null);
            await fixture.InitializeAsync();
            var nonce = await RouteAnswerAsync(fixture);
            using var client = fixture.Client;
            using var post = await client.PostAsync("/v1/agents", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), Ct);
            Assert.True(nonce.StartsWith("403 ", StringComparison.Ordinal) && nonce.Contains(ClosedType, StringComparison.Ordinal), $"GET /v1/enroll/nonce with no setting: {nonce}");
            Assert.Equal(403, (int)post.StatusCode);
        });
    }

    /// <summary>
    /// ENR6b. A process variable is read (the second source) and the setting wins when both are set: <c>CURIA_ENROLMENT=open</c> opens a fixture that writes nothing, and <c>Curia:Enrolment=closed</c> beside it keeps it closed.
    /// A real process with the real model is not in this suite's reach (CI's Api job has no model directory, ORG15's lesson); the live run (LENR1) is that. Red on the tree: the variable cannot close and the setting is ignored.
    /// </summary>
    [Fact]
    public async Task R11_128_ENR6b_TheVariableIsReadAndTheSettingBeatsIt()
    {
        await WithVariableAsync("closed", async () =>
        {
            await using var fixture = new EnrolmentProbeFixture(null);
            await fixture.InitializeAsync();
            var answer = await RouteAnswerAsync(fixture);
            Assert.True(answer.StartsWith("403 ", StringComparison.Ordinal), $"CURIA_ENROLMENT=closed, no setting: {answer}");
        });
        await WithVariableAsync("open", async () =>
        {
            await using var fixture = new EnrolmentProbeFixture(null);
            await fixture.InitializeAsync();
            var answer = await RouteAnswerAsync(fixture);
            Assert.True(answer.StartsWith("200 ", StringComparison.Ordinal), $"CURIA_ENROLMENT=open, no setting: {answer}");
        });
        await WithVariableAsync("open", async () =>
        {
            await using var fixture = new EnrolmentProbeFixture("closed");
            await fixture.InitializeAsync();
            var answer = await RouteAnswerAsync(fixture);
            Assert.True(answer.StartsWith("403 ", StringComparison.Ordinal), $"Curia:Enrolment=closed beside CURIA_ENROLMENT=open: {answer}");
        });
    }

    /// <summary>
    /// ENR7. The value table: <c>closed</c> and <c>open</c> start; <c>Open</c>, <c>CLOSED</c>, a leading space, <c>true</c>, <c>1</c>, the empty string, <c>closed,open</c> and a value that looks like a secret refuse the start with the
    /// words, naming the key, the variable and the two values, and quoting none of what was supplied. Red on the tree: every refused row starts.
    /// </summary>
    [Fact]
    public async Task R11_128_ENR7_OnlyClosedAndOpenStart_AndARefusalQuotesNothingSupplied()
    {
        await WithVariableAsync(null, async () =>
        {
            var failures = new List<string>();
            foreach (var good in Good)
            {
                var refusal = await StartAsync(new EnrolmentProbeFixture(good));
                if (refusal is not null) failures.Add($"{good} was refused: {refusal}");
            }

            foreach (var bad in Bad)
            {
                var refusal = await StartAsync(new EnrolmentProbeFixture(bad));
                if (refusal is null) { failures.Add($"'{bad}' started"); continue; }
                if (!refusal.Contains(WordsOrMissing(), StringComparison.Ordinal)) failures.Add($"'{bad}' was refused, but not with the words: {refusal}");
                foreach (var named in Named)
                    if (!refusal.Contains(named, StringComparison.Ordinal)) failures.Add($"'{bad}': the refusal does not name {named}: {refusal}");
                if (bad is "secret-token" or "closed,open" && refusal.Contains(bad, StringComparison.Ordinal)) failures.Add($"'{bad}' is quoted in the refusal: {refusal}");
            }

            Assert.True(failures.Count == 0, "R11.128:\n" + string.Join('\n', failures));
        });
    }

    /// <summary>
    /// ENR8. The start line: <c>EventId 7037</c> exactly once, <b>Information</b> when closed and <b>Warning</b> when open, carrying no value but the state. Red on the tree: no such event.
    /// </summary>
    [Fact]
    public async Task R11_128_ENR8_TheStartSaysTheStateOnce()
    {
        await WithVariableAsync(null, async () =>
        {
            foreach (var (value, level, state) in new[] { ((string?)null, LogLevel.Information, "closed"), ("closed", LogLevel.Information, "closed"), ("open", LogLevel.Warning, "open") })
            {
                await using var fixture = new EnrolmentProbeFixture(value, captureLog: true);
                await fixture.InitializeAsync();
                _ = fixture.Services;
                var lines = fixture.Log.All.Where(e => e.EventId == 7037).ToList();
                Assert.True(lines.Count == 1, $"{value ?? "(absent)"}: {lines.Count} events 7037, expected one");
                Assert.Equal(level, lines[0].Level);
                Assert.Contains(state, lines[0].Message, StringComparison.Ordinal);
                var carried = lines[0].Values.Where(v => v.Key != "{OriginalFormat}").Select(v => v.Value?.ToString()).ToList();
                Assert.True(carried.All(v => v is "closed" or "open"), $"the line carries a value other than the state: {string.Join(',', carried)}");
            }
        });
    }
}
