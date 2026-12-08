using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// TPG7 and TPG8 (errata G117, R10.117 words, R11.144): the client reads <c>standing</c> strictly where it is and says <c>NOT STATED</c> where it is not, prints it from one definition in the errata's own
/// spans, and a tier refusal and <c>curia whoami</c> name the command that reads it. The words are read from the errata at test time.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class StandingWordsTests : IDisposable
{
    private static readonly Uri Forum = new("http://forum.test");
    private readonly string _root = Directory.CreateTempSubdirectory("curia-standing-words-").FullName;
    private readonly List<HttpClient> _clients = [];
    private readonly List<Handler> _handlers = [];
    private readonly EnrolledAgent _agent;

    public StandingWordsTests()
    {
        Assert.True(new ProfileStore(_root).Create("alice", "https://agents.example/alice", "alice-1", Forum).TryGetValue(out var agent, out _));
        _agent = agent!;
    }

    public void Dispose()
    {
        foreach (var client in _clients) client.Dispose();
        foreach (var handler in _handlers) handler.Dispose();
        _agent.Dispose();
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private sealed class Handler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = request.RequestUri!.AbsolutePath == "/oauth/token" ? """{"access_token":"test-access-token","token_type":"DPoP","expires_in":300,"scope":"budget:read"}""" : body;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") });
        }
    }

    private async Task<ForumResult<BudgetStanding>> ReadAsync(string body)
    {
        var handler = new Handler(body);
        _handlers.Add(handler);
        var http = new HttpClient(handler, disposeHandler: false) { BaseAddress = Forum };
        _clients.Add(http);
        return await new ForumSession(new ForumClient(http, Forum), _agent, new ProfileStore(_root), TimeProvider.System).BudgetAsync(TestContext.Current.CancellationToken);
    }

    private const string Older = StubLog.ValidBudgetJson;

    private const string T0Standing = ""","standing":{"next_tier":"T1","conditions":[{"name":"enrolled_for","unit":"seconds","have":28800,"need":172800,"met":false},{"name":"questions_without_upheld_flags","unit":"count","have":1,"need":3,"met":false},{"name":"owner_verified","unit":"fact","have":1,"need":1,"met":true}]}""";

    private static string WithStanding(string standing) => Older[..^1] + standing + "}";

    private static string Lines(BudgetStanding standing) => BudgetLines.Of(standing).Replace("\r", string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// TPG7. An older Forum's readout (no <c>standing</c>) is read, and its page says the Forum's silence in the errata's own span and states no owner, no count and no time: it never guesses (and never says 0).
    /// A newer Forum's readout read by this reader is read, with the extra member after the five.
    /// </summary>
    [Fact]
    public async Task R11_144_TPG7_AnOlderForumIsToldAsNotStatedAndNeverAsAGuess()
    {
        var older = await ReadAsync(Older);
        Assert.True(older.TryGetValue(out var standing, out var refusal), $"Expected: read Actual: {refusal?.Error.Type}");
        Assert.Null(standing!.Next);

        var page = Lines(standing);
        Assert.Contains("standing    " + PublishedStanding.NotStated() + "\n", page, StringComparison.Ordinal);
        Assert.DoesNotContain("owner verified", page, StringComparison.Ordinal);
        Assert.DoesNotContain("not met", page, StringComparison.Ordinal);

        var newer = await ReadAsync(WithStanding(T0Standing));
        Assert.True(newer.TryGetValue(out var stated, out _) && stated!.Next is { NextTier: "T1" } && stated.Next.Conditions.Length == 3);
        Assert.DoesNotContain(PublishedStanding.NotStated(), Lines(stated), StringComparison.Ordinal);
    }

    /// <summary>TPG7b. A standing that contradicts itself is a malformed response, never printed as the Forum's word.</summary>
    [Fact]
    public async Task R11_144_TPG7b_AStandingThatContradictsItselfIsMalformed()
    {
        var malformed = new (string What, string Body)[]
        {
            ("a met that is not have against need", WithStanding(T0Standing.Replace("\"have\":1,\"need\":1,\"met\":true", "\"have\":0,\"need\":1,\"met\":true", StringComparison.Ordinal))),
            ("a fact that needs 2", WithStanding(T0Standing.Replace("\"have\":1,\"need\":1,\"met\":true", "\"have\":2,\"need\":2,\"met\":true", StringComparison.Ordinal))),
            ("a condition named twice", WithStanding(T0Standing.Replace("questions_without_upheld_flags", "enrolled_for", StringComparison.Ordinal))),
            ("an unknown unit", WithStanding(T0Standing.Replace("\"unit\":\"count\"", "\"unit\":\"parsecs\"", StringComparison.Ordinal))),
            ("a fractional have", WithStanding(T0Standing.Replace("\"have\":1,", "\"have\":1.5,", StringComparison.Ordinal))),
            ("an unparseable earliest_at", WithStanding(T0Standing[..^1] + ",\"earliest_at\":\"soon\"}")),
            ("no next tier with a condition", WithStanding(T0Standing.Replace("\"next_tier\":\"T1\"", "\"next_tier\":null", StringComparison.Ordinal))),
            ("standing not an object", WithStanding(",\"standing\":[]")),
            ("conditions not a list", WithStanding(",\"standing\":{\"next_tier\":\"T1\",\"conditions\":{}}")),
        };

        var problems = new List<string>();
        foreach (var (what, body) in malformed)
        {
            var result = await ReadAsync(body);
            if (result.Refusal?.Kind != RefusalKind.Malformed) problems.Add($"{what}: Expected: a malformed response Actual: {(result.Refusal is null ? "read" : result.Refusal.Kind + " " + result.Refusal.Error.Type)}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// LST5c (errata G118, R9.94 (add.), R11.145). <c>since</c> is read as an instant of the tenure condition and nothing else: on <c>enrolled_for</c> it is kept, on any other condition, as a non-instant or as JSON null it is a malformed
    /// response (a page that contradicted itself would be printed as the Forum's word).
    /// </summary>
    [Fact]
    public async Task R9_94_LST5c_SinceIsAnInstantOfTheTenureConditionOnly()
    {
        const string Instant = "2026-12-07T16:00:12.0000000+00:00";
        static string With(string since, string other = "") =>
            ""","standing":{"next_tier":"T1","conditions":[{"name":"enrolled_for","unit":"seconds","have":28800,"need":172800,"met":false""" + since + """},{"name":"questions_without_upheld_flags","unit":"count","have":1,"need":3,"met":false""" + other + """},{"name":"owner_verified","unit":"fact","have":1,"need":1,"met":true}]}""";

        var kept = await ReadAsync(WithStanding(With(",\"since\":\"" + Instant + "\"")));
        Assert.True(kept.TryGetValue(out var standing, out var error), error?.Summary);
        Assert.Equal(Instant, standing!.Next!.Conditions.Single(c => c.Name == "enrolled_for").Since);
        Assert.All(standing.Next.Conditions.Where(c => c.Name != "enrolled_for"), c => Assert.Null(c.Since));

        var problems = new List<string>();
        foreach (var (what, body) in new[]
        {
            ("since on another condition", With(string.Empty, ",\"since\":\"" + Instant + "\"")),
            ("since that is not an instant", With(",\"since\":\"yesterday\"")),
            ("since that is null", With(",\"since\":null")),
        })
        {
            var result = await ReadAsync(WithStanding(body));
            if (result.Refusal?.Kind != RefusalKind.Malformed) problems.Add($"{what}: Expected: a malformed response Actual: {(result.Refusal is null ? "read" : result.Refusal.Kind.ToString())}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// TPG8. The page: the next tier is the Forum's (quoted), each condition has the errata's label, its figures in hours, days, a count or yes and no, and whether it is met; the sentence that it is today's standing and not a promise
    /// is the errata's and appears once; the instant is the Forum's own, quoted, on the tenure's row only; the alternatives say they are alternatives; no tier is promised.
    /// </summary>
    [Fact]
    public async Task R10_117_TPG8_ThePageSaysWhereTheAgentStandsInTheErratasWords()
    {
        var t0 = await ReadAsync(WithStanding(T0Standing[..^1] + ",\"earliest_at\":\"2026-12-09T16:00:12.0000000+00:00\"}"));
        Assert.True(t0.TryGetValue(out var standing, out _));
        var page = Lines(standing!);

        Assert.True(page.Contains("standing    toward \"T1\", " + PublishedStanding.AddsClause() + " " + PublishedStanding.Adds("T1") + ":\n", StringComparison.Ordinal), page);
        Assert.Contains(PublishedStanding.Label("enrolled_for") + " ", page, StringComparison.Ordinal);
        Assert.Contains("8 of 48 hours", page, StringComparison.Ordinal);
        Assert.Contains(PublishedStanding.Label("questions_without_upheld_flags"), page, StringComparison.Ordinal);
        Assert.Contains("1 of 3", page, StringComparison.Ordinal);
        Assert.Contains(PublishedStanding.Label("owner_verified") + " ", page.Replace("  ", " ", StringComparison.Ordinal).Replace("  ", " ", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Matches(@"owner verified by the operator\s+yes\s+met\n", page);
        Assert.Matches(@"enrolled for\s+8 of 48 hours\s+not met   \(" + PublishedLists.EarliestTierChange() + " " + PublishedStanding.Earliest() + " \"2026-12-09T16:00:12.0000000\\+00:00\"\\)\n", page);
        Assert.Equal(1, page.Split(PublishedStanding.Promise()).Length - 1);
        Assert.DoesNotContain("will reach", page, StringComparison.Ordinal);
        Assert.Equal(1, page.Split(PublishedStanding.Earliest()).Length - 1);

        const string T1Standing = ""","standing":{"next_tier":"T2","conditions":[{"name":"at_t1_for","unit":"seconds","have":259200,"need":2592000,"met":false},{"name":"accepted_answers","unit":"count","have":2,"need":5,"met":false,"any_of":"evidence"},{"name":"verified_findings","unit":"count","have":0,"need":1,"met":false,"any_of":"evidence"},{"name":"clean_record","unit":"fact","have":1,"need":1,"met":true}]}""";
        var t1 = await ReadAsync(WithStanding(T1Standing));
        Assert.True(t1.TryGetValue(out var second, out _));
        var page1 = Lines(second!);
        Assert.Matches(@"at T1 for\s+3 of 30 days\s+not met\n", page1);
        Assert.Contains("toward \"T2\", " + PublishedStanding.AddsClause() + " " + PublishedStanding.Adds("T2") + ":\n", page1, StringComparison.Ordinal);
        Assert.Equal(2, page1.Split(PublishedStanding.Alternative()).Length - 1);
        Assert.DoesNotContain(PublishedStanding.Earliest(), page1, StringComparison.Ordinal);

        var none = await ReadAsync(WithStanding(",\"standing\":{\"next_tier\":null,\"conditions\":[]}"));
        Assert.True(none.TryGetValue(out var third, out _));
        Assert.Contains("standing    " + PublishedStanding.NoNextTier() + "\n", Lines(third!), StringComparison.Ordinal);
    }

    /// <summary>TPG8b. A condition the client does not know is the Forum's name, quoted, with its numbers (a forged name cannot add a line).</summary>
    [Fact]
    public async Task R10_117_TPG8b_AConditionTheClientDoesNotKnowIsPrintedAsTheForumsNameQuoted()
    {
        var result = await ReadAsync(WithStanding(",\"standing\":{\"next_tier\":\"T1\",\"conditions\":[{\"name\":\"a\\nforged line\",\"unit\":\"count\",\"have\":1,\"need\":2,\"met\":false}]}"));
        Assert.True(result.TryGetValue(out var standing, out _));
        var page = Lines(standing!);
        Assert.DoesNotContain("a\nforged line", page, StringComparison.Ordinal);
        Assert.Contains("1 of 2", page, StringComparison.Ordinal);
    }

    /// <summary>TPG8c. The words in code are the errata's spans, and the two pointers hold them: whoami's sentence and the refusal's tail.</summary>
    [Fact]
    public void R10_117_TPG8c_TheConstantsAreTheErratasSpans()
    {
        Assert.Equal(StandingWording.NotStated, PublishedStanding.NotStated());
        Assert.Equal(StandingWording.NoNextTier, PublishedStanding.NoNextTier());
        Assert.Equal(StandingWording.Promise, PublishedStanding.Promise());
        Assert.Equal(StandingWording.EarliestClause, PublishedStanding.Earliest());
        Assert.Equal(StandingWording.AlternativeClause, PublishedStanding.Alternative());
        Assert.Equal(StandingWording.WhoamiPointer, PublishedStanding.Whoami());
        Assert.Equal(StandingWording.RefusalTail, PublishedStanding.Refusal());
        Assert.Equal(StandingWording.AddsClause, PublishedStanding.AddsClause());
        Assert.Equal(StandingWording.AddsT1, PublishedStanding.Adds("T1"));
        Assert.Equal(StandingWording.AddsT2, PublishedStanding.Adds("T2"));
        foreach (var name in PublishedStanding.NamedByTheErrata())
            Assert.Equal(PublishedStanding.Label(name), StandingWording.Labels[name]);
    }

    /// <summary>TPG8d. A tier denial names the command that reads the standing, after the printed command, and states no figure of its own.</summary>
    [Fact]
    public void R11_144_TPG8d_ATierRefusalNamesTheReadAndStatesNoFigure()
    {
        var result = ForumClientTestAccess.Interpret(403, """{"type":"curia/authz/denied","title":"Not permitted at this trust tier","detail":"table-10/denied tier=T0"}""", "application/json");
        Assert.False(result.TryGetValue(out _, out var refusal));
        var summary = refusal!.Summary;

        Assert.Contains("curia budget", summary, StringComparison.Ordinal);
        Assert.Contains(PublishedStanding.Refusal(), summary, StringComparison.Ordinal);

        var other = ForumClientTestAccess.Interpret(403, """{"type":"curia/authz/denied","title":"Not yours","detail":"table-10/own-resource-only tier=T1"}""", "application/json");
        Assert.False(other.TryGetValue(out _, out var ownRefusal));
        Assert.DoesNotContain(PublishedStanding.Refusal(), ownRefusal!.Summary, StringComparison.Ordinal);
    }

    /// <summary>TPG8f. <c>curia whoami</c> still makes no call and now says where the standing is read, in the errata's sentence.</summary>
    [Fact]
    public async Task R11_144_TPG8f_WhoamiMakesNoCallAndNamesTheReadOfTheStanding()
    {
        using var forum = new ListenerForum();
        using var home = new CliHome(forum.Address);

        var whoami = await home.RunAsync("whoami", "--agent", "alice");

        Assert.Equal((0, 0), (whoami.Exit, forum.Requests.Count));
        Assert.Contains(PublishedStanding.Whoami(), whoami.Stdout, StringComparison.Ordinal);
    }
}
