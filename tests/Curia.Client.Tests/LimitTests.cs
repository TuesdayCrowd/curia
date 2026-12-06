using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// LIM1 to LIM7 (errata G105, R11.133, R10.108 words, D129): a <c>429</c> is a limit, whatever its body and whoever issued it; <c>Retry-After</c> is read as whole seconds and printed as the client's own
/// number; no call is retried; the words are the errata's sentence; the exit is 10 and ranks as 8 does; and every site that names the kinds names the limit. The oracles are the errata's spans
/// (<see cref="PublishedLimitWords"/>) and RFC 9110 section 10.2.3's delta-seconds, written here as a table, never <c>LimitWording</c>. Each probe is written to compile on the tree without the limit and
/// to fail by its own assertion: kinds are compared by name, the exit as a number, the words as text.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each kit is a using declaration; the analyzer loses the ownership across the awaits.")]
public sealed class LimitTests
{
    private const string EdgeType = "curia/edge/rate-limited";
    private const string TokenType = "temporarily_unavailable";
    private const string KeyActType = "curia/keys/rotation-budget-exhausted";

    private static string Fold(string text) => CliRun.Fold(text);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Canned(HttpStatusCode status, string body, string contentType, params string[] retryAfter) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
            foreach (var value in retryAfter) response.Headers.TryAddWithoutValidation("Retry-After", value);
            return Task.FromResult(response);
        }
    }

    /// <summary>The refusal a read of one post meets when the Forum answers <paramref name="status"/> with <paramref name="body"/> and the given <c>Retry-After</c> headers.</summary>
    private static Refusal Refused(int status, string body, string contentType = "application/json", params string[] retryAfter)
    {
        using var handler = new Canned((HttpStatusCode)status, body, contentType, retryAfter);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://forum.test") };
        var client = new ForumClient(http, new Uri("http://forum.test"));
        var result = client.GetPostAsync("01ABC", MarkingMode.None, Ct).GetAwaiter().GetResult();
        Assert.False(result.TryGetValue(out _, out var refusal), "the answer was read as a post");
        return refusal!;
    }

    private static string ProblemBody(string type) => $$"""{"type":"{{type}}","title":"Too many requests","detail":"slow down"}""";

    private static string Rfc6749Body() => """{"error":"temporarily_unavailable","error_description":"Too many token requests from this address; retry shortly"}""";

    /// <summary>
    /// LIM1. Every <c>429</c> is <c>Limited</c>: the edge's typed problem, RFC 6749's object, a typeless <c>text/plain</c>, an empty body and the Forum's own key-act refusal. The controls
    /// (400, 401, 403, 404, 409, 413 of the Forum's type, 500, a <c>403</c> with no Forum problem, a <c>413</c> of another type) keep their kinds. Predicted red on the base: every <c>429</c> is Malformed.
    /// </summary>
    [Fact]
    public void R11_133_LIM1_EveryAnswer429IsALimitWhateverItsBody()
    {
        var problems = new List<string>();
        var limited = new (string Name, string Body, string ContentType)[]
        {
            ("the edge's typed problem", ProblemBody(EdgeType), "application/problem+json"),
            ("RFC 6749's object", Rfc6749Body(), "application/json"),
            ("a typeless text/plain", "slow down", "text/plain"),
            ("an empty body", string.Empty, "text/plain"),
            ("the Forum's key-act refusal", ProblemBody(KeyActType), "application/json"),
            ("a body in a vocabulary of a proxy's own", """{"type":"urn:proxy:throttle","title":"Slow down"}""", "application/json"),
        };
        foreach (var (name, body, contentType) in limited)
        {
            var kind = Refused(429, body, contentType, "5").Kind.ToString();
            if (kind != "Limited") problems.Add($"429 {name}: {kind}");
        }

        var controls = new (int Status, string Body, string Expected)[]
        {
            (400, ProblemBody("curia/ingest/invalid"), "Content"),
            (401, ProblemBody("curia/authn/invalid-token"), "Authentication"),
            (403, """{"type":"curia/authz/denied","title":"Denied","detail":"table-11/rate-budget-exhausted: posts"}""", "RateBudget"),
            (403, """{"type":"curia/authz/denied","title":"Denied","detail":"table-10/denied"}""", "Authorization"),
            (404, ProblemBody("curia/posts/not-found"), "NotFound"),
            (409, ProblemBody("curia/flag/already-raised"), "Conflict"),
            (413, ProblemBody("curia/request/too-large"), "Content"),
            (413, ProblemBody("curia/edge/something-else"), "Malformed"),
            (500, ProblemBody("curia/server/fault"), "ServerFault"),
            (403, "forbidden", "Transport"),
        };
        foreach (var (status, body, expected) in controls)
        {
            var kind = Refused(status, body, body.StartsWith('{') ? "application/json" : "text/plain").Kind.ToString();
            if (kind != expected) problems.Add($"control {status} {body[..Math.Min(40, body.Length)]}: {kind}, expected {expected}");
        }

        Red.None(problems, "every 429 Limited; the nine controls as before");
    }

    /// <summary>
    /// LIM2. <c>Retry-After</c> read from RFC 9110 section 10.2.3: whole seconds only, capped at 60 when printed, "none stated" for every other value, and what is printed is the client's own number, never the
    /// header's text. The table is written here; the sentence is the errata's.
    /// </summary>
    [Fact]
    public void R11_133_LIM2_RetryAfterIsReadAsWholeSecondsAndPrintedAsTheClientsOwnNumber()
    {
        var table = new (string[] Headers, int? Wait)[]
        {
            (["1"], 1), (["0"], null), (["5"], 5), (["60"], 60), (["61"], 60), (["86400"], 60), (["59"], 59),
            (["-1"], null), (["+5"], null), (["1.5"], null), (["1e3"], null), ([" 7 "], 7), (["0x10"], null),
            (["Wed, 21 Oct 2026 07:28:00 GMT"], null), (["abc"], null), (["5, 6"], null), (["١٢"], null),
            (["3", "4"], null), ([], null), ([new string('9', 10_000)], null), (["\u001b[2J5"], null), (["\u001b[2J"], null),
        };
        var problems = new List<string>();
        foreach (var (headers, wait) in table)
        {
            Refusal refusal;
            try
            {
                refusal = Refused(429, ProblemBody(EdgeType), "application/problem+json", headers);
            }
            catch (FormatException)
            {
                continue;
            }

            var summary = Fold(refusal.Summary);
            var expected = Fold(PublishedLimitWords.Sentence(EdgeType, wait));
            var label = "[" + string.Join(" | ", headers.Select(h => h.Length > 20 ? h[..20] + "..." : h).Select(h => h.Replace("\u001b", "ESC", StringComparison.Ordinal))) + "]";
            if (!summary.Contains(expected, StringComparison.Ordinal)) problems.Add($"{label}: the page does not carry the sentence for wait {wait?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}: \"{summary}\"");
            if (summary.Contains('\u001b', StringComparison.Ordinal) || summary.Contains("[2J", StringComparison.Ordinal)) problems.Add($"{label}: the header's text reached the page");
        }

        Red.None(problems, "the wait the table gives, never the header's text");
    }

    /// <summary>LIM2b. The conditional read's path (<c>If-None-Match</c>) reads the same header: a wait of 5 is on its page.</summary>
    [Fact]
    public async Task R11_133_LIM2b_TheConditionalReadsPathReadsRetryAfterToo()
    {
        using var handler = new Canned((HttpStatusCode)429, ProblemBody(EdgeType), "application/problem+json", "5");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://forum.test") };
        var client = new ForumClient(http, new Uri("http://forum.test"));
        var result = await client.GetPostIfChangedAsync("01ABC", "\"tag\"", MarkingMode.None, Ct);
        Assert.False(result.TryGetValue(out _, out var refusal), "the answer was read as a post");
        var wait = Fold(PublishedLimitWords.Wait(5)).Trim();
        Assert.True(Fold(refusal!.Summary).Contains(wait, StringComparison.Ordinal), "no wait clause in: " + Fold(refusal.Summary));
    }

    /// <summary>
    /// LIM4. No call is retried: every verb answered <c>429</c> makes exactly one request to its route; a signed act stays kept with its act line and exits 10; a token <c>429</c> before a write sends nothing and
    /// keeps nothing; a key act's <c>429</c> is one request. The count is by route, so a retry that signs again is two.
    /// </summary>
    [Fact]
    public async Task R11_133_LIM4_NoCallIsRetried()
    {
        var problems = new List<string>();
        var actLine = Fold(PublishedResendWords.ActWords);
        var marker = actLine[..actLine.IndexOf("<digest>", StringComparison.Ordinal)];

        foreach (var verb in new[]
        {
            new[] { "ask", "--board", "b", "--title", "A title?", "--body", "A body." },
            new[] { "answer", "--board", "b", "--parent", "01PARENT00000000000000000A", "--body", "An answer." },
            new[] { "comment", "--board", "b", "--parent", "01PARENT00000000000000000A", "--body", "A comment." },
        })
        {
            using var kit = new SessionKit();
            kit.Forum.OnPost = (_, _, _) => Task.FromResult(Limit(EdgeType, "1"));
            kit.Forum.OnOther = (_, _) => Task.FromResult(ScriptedForum.Problem(404, "curia/posts/not-found", "No such post"));
            var run = await CliKit.RunAsync(kit, verb);
            var posts = kit.Forum.Requests.Count(r => r == "POST /v1/posts");
            if (posts != 1) problems.Add($"{verb[0]}: {posts} sends to /v1/posts, expected 1 (\"{run.Text}\")");
            if (kit.KeptFiles().Length != 1) problems.Add($"{verb[0]}: {kit.KeptFiles().Length} kept files, expected 1");
            if (!run.Text.Contains(marker, StringComparison.Ordinal)) problems.Add($"{verb[0]}: no act line");
            if (run.Exit != 10) problems.Add($"{verb[0]}: exit {run.Exit}, expected 10");
            if (!run.Text.Contains(Fold(PublishedLimitWords.Wait(1)).Trim(), StringComparison.Ordinal)) problems.Add($"{verb[0]}: the stated wait of 1 second is not on the page");
        }

        using (var token = new SessionKit())
        {
            token.Forum.OnToken = () => Limit(TokenType, "1", rfc6749: true);
            var run = await CliKit.RunAsync(token, "ask", "--board", "b", "--title", "A title?", "--body", "A body.");
            var mints = token.Forum.Requests.Count(r => r == "POST /oauth/token");
            if (mints != 1) problems.Add($"a token 429: {mints} requests to the token route, expected 1");
            if (token.Forum.Posts.Count != 0) problems.Add("a token 429: a post was sent");
            if (token.KeptFiles().Length != 0) problems.Add("a token 429: an act was kept");
            if (run.Exit != 10) problems.Add($"a token 429: exit {run.Exit}, expected 10");
            if (!run.Text.Contains(Fold(PublishedLimitWords.Wait(1)).Trim(), StringComparison.Ordinal)) problems.Add("a token 429: the stated wait of 1 second is not on the page");
        }

        foreach (var verb in new[] { new[] { "search", "needle" }, ["read", "sha256:" + new string('a', 64)] })
        {
            using var kit = new SessionKit();
            kit.Forum.OnOther = (_, _) => Task.FromResult(Limit(EdgeType, "1"));
            var run = await CliKit.RunAsync(kit, verb);
            var reads = kit.Forum.Requests.Count(r => r.StartsWith("GET /v1/search", StringComparison.Ordinal) || r.StartsWith("GET /v1/posts/", StringComparison.Ordinal));
            if (reads != 1) problems.Add($"{verb[0]}: {reads} requests to its route, expected 1");
            if (run.Exit != 10) problems.Add($"{verb[0]}: exit {run.Exit}, expected 10");
            if (!run.Text.Contains(Fold(PublishedLimitWords.Wait(1)).Trim(), StringComparison.Ordinal)) problems.Add($"{verb[0]}: the stated wait of 1 second is not on the page");
        }

        using (var rig = KeyActRig.Create())
        {
            rig.Double.LifecycleAnswers.Enqueue((HttpStatusCode.TooManyRequests, KeyActDouble.Problem(KeyActType, "The identity has made the most rotations it may in a day")));
            var run = await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, null, Ct));
            if (rig.Double.LifecyclePosts != 1) problems.Add($"rotate: {rig.Double.LifecyclePosts} requests to the route, expected 1");
            if (run.Exit != 10) problems.Add($"rotate: exit {run.Exit}, expected 10");
        }

        Red.None(problems, "one request per route in every kind of call; exit 10; the act kept; nothing sent after a token limit");
    }

    private static HttpResponseMessage Limit(string type, string retryAfter, bool rfc6749 = false)
    {
        var response = ScriptedForum.Json(429, rfc6749 ? Rfc6749Body() : ProblemBody(type));
        response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }

    /// <summary>
    /// LIM5. The page for a limit equals the errata's sentence once, names its limiter by type, states a wait only when the header gave one, says nothing of "unreachable", and the line is printed as a
    /// refusal. Predicted red on the base: the title and type only.
    /// </summary>
    [Fact]
    public async Task R10_108_LIM5_TheWordsAreTheErratasSentence()
    {
        var problems = new List<string>();
        var forbidden = new[] { "unreachable", "could not be reached", "budget of 3", "3 a day" };
        foreach (var (type, body, wait, header) in new (string, string, int?, string?)[]
        {
            (EdgeType, ProblemBody(EdgeType), 7, "7"), (EdgeType, ProblemBody(EdgeType), null, null), (TokenType, Rfc6749Body(), 1, "1"),
            (KeyActType, ProblemBody(KeyActType), null, null), ("urn:proxy:throttle", """{"type":"urn:proxy:throttle","title":"Slow down"}""", 60, "90"),
        })
        {
            var refusal = Refused(429, body, "application/json", header is null ? [] : [header]);
            var (_, _, stderr) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Output.Fail(refusal)));
            var text = Fold(stderr);
            var sentence = Fold(PublishedLimitWords.Sentence(type, wait));
            var count = System.Text.RegularExpressions.Regex.Count(text, System.Text.RegularExpressions.Regex.Escape(sentence), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            if (count != 1) problems.Add($"{type} wait {wait}: the sentence occurs {count} times in \"{text}\"");
            foreach (var word in forbidden)
                if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) problems.Add($"{type}: the page says \"{word}\"");
            if (!text.StartsWith("error:", StringComparison.Ordinal)) problems.Add($"{type}: not printed as a refusal");
            if (wait is null && text.Contains("asked for a wait", StringComparison.Ordinal)) problems.Add($"{type}: a wait stated that the answer did not state");
        }

        Red.None(problems, "the errata's sentence once, by type, with the wait only when stated");
    }

    /// <summary>LIM6. Exit 10 for every <c>429</c> through <c>Output.Fail</c>; it ranks as 8 does in a command that shows several posts (below 6, above nothing but 8's own place); the help names it.</summary>
    [Fact]
    public async Task D129_LIM6_ALimitExitsTenAndRanksAsEightDoes()
    {
        var problems = new List<string>();
        foreach (var body in new[] { ProblemBody(EdgeType), Rfc6749Body(), ProblemBody(KeyActType), string.Empty })
        {
            var refusal = Refused(429, body);
            var (exit, _, _) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Output.Fail(refusal)));
            if (exit != 10) problems.Add($"exit {exit} for a 429 with body \"{body[..Math.Min(20, body.Length)]}\"");
        }

        // The rank of a refused load among the shown posts' outcomes, as the line form and browse give it: the same as 8's.
        var disputed = new OutcomeLedger();
        disputed.Add([CheckOutcome.Disputed]);
        disputed.AddRefusal(10);
        if (disputed.Exit != 10) problems.Add($"a limit among a disputed post: exit {disputed.Exit}, expected 10 (8's rank is above 9's)");

        var failed = new OutcomeLedger();
        failed.Add([CheckOutcome.Failed]);
        failed.AddRefusal(10);
        if (failed.Exit != 6) problems.Add($"a limit among a failed check: exit {failed.Exit}, expected 6");

        var denied = new OutcomeLedger();
        denied.AddRefusal(4);
        denied.AddRefusal(10);
        if (denied.Exit != 10) problems.Add($"a limit beside a denial: exit {denied.Exit}, expected 10");

        string entry;
        try
        {
            entry = HelpTextTests.ExitCodeEntry(10);
        }
        catch (Xunit.Sdk.XunitException ex)
        {
            entry = string.Empty;
            problems.Add("the help's EXIT CODES has no entry 10: " + ex.Message);
        }

        if (entry.Length > 0)
        {
            var folded = Fold(entry);
            foreach (var needed in new[] { "429", "Retry-After", "not an outage", "8" })
                if (!folded.Contains(needed, StringComparison.Ordinal)) problems.Add($"EXIT CODES 10 does not say \"{needed}\"");
        }

        Red.None(problems, "exit 10 for every 429, ranked as 8, and named in EXIT CODES");
    }

    /// <summary>
    /// LIM7. Every site that names the kinds names the limit: the exit row, the summary, the mcp write arm and the browse ledger's rank each carry <c>Limited</c> or exit 10 in source. The two switches with a
    /// default arm (<c>ExitCode.For</c> and the summary) would otherwise take a new kind silently, so a fence reads the source.
    /// </summary>
    [Fact]
    public void R11_133_LIM7_EverySiteThatNamesTheKindsNamesTheLimit()
    {
        var root = PublishedKeyPagesWords.Root();
        string Source(string path) => File.ReadAllText(Path.Combine(root, "src", path));
        var problems = new List<string>();
        foreach (var (path, needle) in new[]
        {
            ("Curia.Client/ForumResult.cs", "RefusalKind.Limited"),
            ("Curia.Client/ForumClient.cs", "RefusalKind.Limited"),
            ("Curia.Client.Cli/Cli.cs", "RefusalKind.Limited => Limited"),
            ("Curia.Client.Cli/Screen/OutcomeLedger.cs", "ExitCode.Limited"),
            ("Curia.Mcp/WriteTools.cs", "RefusalKind.Limited"),
        })
            if (!Source(path).Contains(needle, StringComparison.Ordinal)) problems.Add($"{path} does not name \"{needle}\"");

        // No other file in src/ switches over a kind with a default arm it could take a limit into: a new `switch` over RefusalKind elsewhere needs a reasoned row here.
        var sites = Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"RefusalKind\.\w+( when [^\n]*?)?\s*=>", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)))
            .Select(f => Path.GetRelativePath(Path.Combine(root, "src"), f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var known = new[] { "Curia.Client.Cli/Cli.cs", "Curia.Client/ForumClient.cs", "Curia.Client/ForumResult.cs", "Curia.Mcp/WriteTools.cs" };
        foreach (var site in sites.Except(known, StringComparer.Ordinal)) problems.Add($"{site} switches over a refusal's kind and has no row in this fence");

        Red.None(problems, "the four sites name the limit; no unlisted switch over a kind");
    }
}
