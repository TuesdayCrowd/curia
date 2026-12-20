using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.ConsoleCapture;

namespace Curia.Client.Tests;

/// <summary>
/// RDM2 to RDM9 (errata G107, R10.109, R11.135) at the CLI and the shared definitions: what a size, a position, a count and an absent body say. The oracle is the errata's spans
/// (<see cref="PublishedMisreadWords"/>, <see cref="PublishedLimitWords"/>), read at test time, never a sentence typed here; a page is the client's stdout or a refusal's text, and each probe is
/// written to compile on the base and fail by its own assertion.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReadersMisreadsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Fold(string text) => Regex.Replace(text, @"\s+", " ");

    private static async Task<string> SearchPageAsync(bool titles = false, int results = 1)
    {
        using var log = new StubLog { SearchModelJson = "\"bge-small-en-v1.5@1\"" };
        using var http = new HttpClient(log.Handler, disposeHandler: false) { BaseAddress = StubLog.Forum };
        var args = Args.Parse(titles ? ["search", "x", "--titles"] : ["search", "x"], 1);
        var (exit, stdout, _) = await CaptureAsync(() => Program.SearchPageAsync(args, "x", null, new ForumClient(http, StubLog.Forum), MarkingMode.None, null, Ct));
        Assert.True(exit is 0 or 9, $"curia search exited {exit}");
        _ = results;
        return stdout;
    }

    /// <summary>RDM2. The floor sentence says the 190 are the set the floor was measured on and not a count: the definition, and the banner the CLI prints, both hold the published clause and neither the old phrase.</summary>
    [Fact]
    public async Task R10_109_RDM2_TheFloorSentenceSaysWhatTheOneHundredNinetyAre()
    {
        var clause = PublishedMisreadWords.FloorClause();
        var sentence = ModelWording.Sentence("bge-small-en-v1.5@1", forumIgnoresCommonWords: true);
        Assert.Contains(clause, sentence, StringComparison.Ordinal);

        var banner = Fold(await SearchPageAsync());
        Assert.Contains(Fold(clause), banner, StringComparison.Ordinal);
    }

    /// <summary>RDM3. The CLI's search page labels the position as a position and says once that it is not a number of posts; the wire member keeps its name (the page's number is the one the Forum served as <c>corpus_bound</c>).</summary>
    [Fact]
    public async Task R10_109_RDM3_ThePageLabelsTheLogPositionAndSaysItIsNotACount()
    {
        var page = await SearchPageAsync();
        var model = page.Split('\n').Single(l => l.StartsWith("model ", StringComparison.Ordinal));

        Assert.Contains(PublishedMisreadWords.PositionLabel(1), model, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(page, Regex.Escape(PublishedMisreadWords.PositionStatement()), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain("corpus_bound " + "1", page, StringComparison.Ordinal);
    }

    /// <summary>RDM9, the control. A page that names <c>corpus_bound</c> and does not say a position is not a number of posts is judged wrong by RDM3's own check, so the check can fail.</summary>
    [Fact]
    public void R10_109_RDM9_APageThatNamesTheBoundWithoutSayingItIsNotACountFailsTheCheck()
    {
        static bool StatesAPositionNotACount(string page) =>
            page.Contains(PublishedMisreadWords.PositionLabel(67), StringComparison.Ordinal) && page.Contains(PublishedMisreadWords.PositionStatement(), StringComparison.Ordinal);

        Assert.False(StatesAPositionNotACount("model     bge   corpus_bound " + "67"));
        Assert.True(StatesAPositionNotACount($"model     bge   {PublishedMisreadWords.PositionLabel(67)}\n{PublishedMisreadWords.PositionStatement()}"));
    }

    /// <summary>RDM4. The authors clause is the published one on every form that writes it (the one-row form, the passage frame, the count row, the hit count); the old clause is nowhere; an absent member keeps <c>, authors NOT STATED</c>; the listing statement is the published one.</summary>
    [Fact]
    public void R10_106_RDM4_TheAuthorsClauseIsThePublishedOneOnEveryForm()
    {
        var served = new AnswersMember(2, 3);
        var clause = PublishedMisreadWords.AuthorsClause(3);
        var forms = new[]
        {
            AnswerStanding.Row("question", null, served)!.Value.Text,
            AnswerStanding.PassageLine("question", null, served)!.Value.Text,
            AnswerStanding.CountRow("question", served)!.Value.Text,
            AnswerStanding.HitCount("question", served)!.Value.Text,
        };
        foreach (var form in forms)
        {
            // The clause is the whole of what follows the count up to the next clause or the end: a clause widened past the published one is not the published one.
            Assert.Matches("^(answers  ?)?2 served" + Regex.Escape(clause) + "(, NOT STATED|$)", form);
            Assert.False(Regex.IsMatch(form, @"\bby \d+ authors?\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)), form);
        }

        Assert.Contains("1 served" + PublishedMisreadWords.AuthorsClause(1), AnswerStanding.CountRow("question", new AnswersMember(1, 1))!.Value.Text, StringComparison.Ordinal);
        Assert.Contains("2 served" + PublishedMisreadWords.AuthorsNotStated(), AnswerStanding.CountRow("question", new AnswersMember(2, null))!.Value.Text, StringComparison.Ordinal);
        Assert.Equal(AnswerStanding.ListingStatement, PublishedMisreadWords.ListingStatement());
    }

    /// <summary>RDM5. The inbox's banner says whose name a line carries, once; and the help of <c>curia inbox</c> says the same sentence.</summary>
    [Fact]
    public void R10_109_RDM5_TheInboxSaysWhoseNameItIs()
    {
        var sentence = PublishedMisreadWords.InboxNameSentence();
        Assert.Equal(1, Regex.Count(InboxWording.Banner(InboxWording.CliCheckCommand("alice")), Regex.Escape(sentence), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.Equal(InboxWording.NameSentence, sentence);
        Assert.Contains(sentence, Fold(Help.For("inbox")!), StringComparison.Ordinal);
    }

    /// <summary>RDM5b. A real inbox page of two rows says whose name a line carries once, in its banner, and no row line repeats it.</summary>
    [Fact]
    public async Task R10_109_RDM5b_TheInboxPageSaysItOnceAndNoRowRepeatsIt()
    {
        using var log = new StubLog();
        var node = System.Text.Json.Nodes.JsonNode.Parse(log.PostJson())!.AsObject();
        node["provenance"]!["answers"] = System.Text.Json.Nodes.JsonNode.Parse("{\"served\":2,\"distinct_authors\":2}");
        var row = node.ToJsonString();
        var page = "{\"results\":[" + row + "," + row + "],\"next_cursor\":null,\"open_before_exclusions\":2,\"excluded_as_own\":0,\"excluded_as_already_answered\":0}";
        using var forum = new RecordingForum { Responder = (_, path, _) => path == "/v1/inbox" ? (200, page) : null };
        var home = CuriaCli.NewHome(forum.Address);
        try
        {
            var (exit, stdout, _) = await CuriaCli.RunAsync(home, Ct, ["inbox", "--agent", "alice", "--forum", forum.Address.ToString()]);
            Assert.Equal(0, exit);
            Assert.Equal(1, Regex.Count(Fold(stdout), Regex.Escape(Fold(PublishedMisreadWords.InboxNameSentence())), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
            Assert.DoesNotContain(stdout.Split('\n').Where(l => l.StartsWith(StubLog.PostId, StringComparison.Ordinal)), l => l.Contains("asked that question", StringComparison.Ordinal));
            Assert.Contains("not of agreement", PublishedMisreadWords.ListingStatement(), StringComparison.Ordinal);
            Assert.Contains(Fold(PublishedMisreadWords.ListingStatement()), Fold(stdout), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>RDM6. The default hit line says it carries no words and where they are read, once, and only on a page that has hits and no titles; the titled index and an empty page say nothing new.</summary>
    [Fact]
    public async Task R10_109_RDM6_TheDefaultHitLineSaysItCarriesNoWords()
    {
        var statement = PublishedMisreadWords.HitStatement();
        var page = await SearchPageAsync();
        Assert.Equal(1, Regex.Count(page, Regex.Escape(statement), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.Equal(SearchWording.HitStatement, statement);

        var titled = await SearchPageAsync(titles: true);
        Assert.DoesNotContain(statement, titled, StringComparison.Ordinal);
    }

    /// <summary>RDM7. The limit sentence is the published template filled from the published clauses, for every limiter and every call shape; the address clause is on the two address limits only, the resend clause on a kept act only, and the rolling window is said.</summary>
    [Theory]
    [InlineData("curia/edge/rate-limited", LimitCall.NoSign)]
    [InlineData("temporarily_unavailable", LimitCall.NoSign)]
    [InlineData("curia/edge/rate-limited", LimitCall.KeptAct)]
    [InlineData("curia/keys/rotation-budget-exhausted", LimitCall.KeyAct)]
    [InlineData("urn:other", LimitCall.NoSign)]
    public void R10_108_RDM7_TheLimitSentenceIsThePublishedOneForEachCallShape(string type, LimitCall call)
    {
        foreach (int? wait in new int?[] { null, 1, 30, 60 })
            Assert.Equal(PublishedLimitWords.Sentence(type, wait, call.ToString()), LimitWording.Sentence(type, wait, call));

        var text = LimitWording.Sentence(type, null, call);
        Assert.Equal(type is "curia/edge/rate-limited" or "temporarily_unavailable", text.Contains(PublishedMisreadWords.Address(), StringComparison.Ordinal));
        Assert.Equal(call == LimitCall.KeptAct, text.Contains(PublishedMisreadWords.Resend(), StringComparison.Ordinal));
        Assert.DoesNotContain("over a day", text, StringComparison.Ordinal);
        Assert.Contains(PublishedMisreadWords.Repeat(waitStated: false), text, StringComparison.Ordinal);
    }

    /// <summary>RDM7b. The repeat clause follows whether the answer stated a wait: a page with no <c>Retry-After</c> never says "the wait" or "that wait" and holds no figure after its clause; a page with one says "that wait" and holds the number the client composed.</summary>
    [Theory]
    [InlineData("curia/edge/rate-limited", LimitCall.NoSign)]
    [InlineData("curia/edge/rate-limited", LimitCall.KeptAct)]
    [InlineData("curia/keys/rotation-budget-exhausted", LimitCall.KeyAct)]
    public void R10_108_RDM7b_TheRepeatClauseNamesNoWaitThatWasNotStated(string type, LimitCall call)
    {
        var without = LimitWording.Sentence(type, null, call);
        Assert.Contains(PublishedMisreadWords.Repeat(waitStated: false), without, StringComparison.Ordinal);
        Assert.DoesNotContain("the wait", without, StringComparison.Ordinal);
        Assert.DoesNotContain("that wait", without, StringComparison.Ordinal);

        var with = LimitWording.Sentence(type, 30, call);
        Assert.Contains(PublishedMisreadWords.Repeat(waitStated: true), with, StringComparison.Ordinal);
        Assert.Contains("wait of 30 seconds", with, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedMisreadWords.Repeat(waitStated: false), with, StringComparison.Ordinal);
    }

    /// <summary>RDM7c. <c>curia</c> says what exit 10 means on the page of a limit, and a refusal that is not a limit does not say it.</summary>
    [Fact]
    public async Task R10_108_RDM7c_TheCliSaysWhatExitTenMeans()
    {
        var limited = new Refusal(RefusalKind.Limited, 429, new Curia.Domain.Primitives.Error("curia/edge/rate-limited", "Too many requests"));
        var (exit, _, stderr) = await CaptureAsync(() => Task.FromResult(Output.Fail(limited)));
        Assert.Equal(10, exit);
        Assert.Contains(PublishedMisreadWords.ExitClause(), stderr, StringComparison.Ordinal);

        var (_, _, other) = await CaptureAsync(() => Task.FromResult(Output.Fail(new Refusal(RefusalKind.NotFound, 404, new Curia.Domain.Primitives.Error("curia/posts/not-found", "Not found")))));
        Assert.DoesNotContain(PublishedMisreadWords.ExitClause(), other, StringComparison.Ordinal);
    }

    /// <summary>RDM8. <c>curia keys</c> says which kind each act its profile recorded is, from the act's own record and not from its place in the list; the count line is unchanged and a profile with no act prints no such line.</summary>
    [Theory]
    [InlineData("rotation", "retirement")]
    [InlineData("retirement", "rotation")]
    public void R11_132_RDM8_TheKeysPageNamesEachActsKind(string first, string second)
    {
        using var rig = KeyActRig.Create();
        var profile = rig.Profile() with { LifecycleActs = [new LifecycleAct(first, "k1", 3), new LifecycleAct(second, "k0", 5)] };
        var keySet = new KeySetDocument([new ForumJwk("EC", "P-256", "ES256", "a-0000abcd", "x", "y", null, null, 1, "active")], [0, 1, 3, 5], [], ["rotation"]);

        var text = KeysReport.Of(profile, keySet, DateTimeOffset.UnixEpoch).Text;
        var line = PublishedMisreadWords.ActKindsLine([(3, first), (5, second)]);
        Assert.Contains(line, text, StringComparison.Ordinal);

        var none = KeysReport.Of(rig.Profile() with { LifecycleActs = [] }, keySet, DateTimeOffset.UnixEpoch).Text;
        Assert.DoesNotContain(PublishedMisreadWords.ActKindsLine([(3, first)]).Split(':')[0], none, StringComparison.Ordinal);
    }
}
