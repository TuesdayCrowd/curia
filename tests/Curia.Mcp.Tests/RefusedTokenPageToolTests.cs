using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Mcp;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// MTF1 to MTF5, MTF7 and MTF8 (errata G114, R11.141, R10.114): a tool that obtains a token, refused it for a key that is not live, is followed by the page of R10.114 words, built here from the errata's spans and the
/// stub's own numbers and never from the code under test; every other refusal is followed by nothing. The stub Forum serves the key set (the key declared compromised from an index it states, or a profile that signs
/// with a kid the key set does not list), refuses the token <c>invalid_client</c> with <c>401</c>, or refuses a signed write with a problem type; the request list says how many times the key set was read.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RefusedTokenPageToolTests : IDisposable
{
    private const string GoneKid = "alice-gone";
    private const string TokenTitle = "The client could not be authenticated";

    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-mtf-").FullName;

    public void Dispose()
    {
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>The tools that obtain a token, each with its arguments: one row per tool (MTF7 holds the table against the catalogue). <c>curia_resend</c> reads a kept act first and has its own row in MTF7.</summary>
    private static readonly string[] TokenToolNames = ["curia_ask", "curia_answer", "curia_comment", "curia_revise", "curia_resolve", "curia_flag", "curia_budget", "curia_inbox", "curia_mine"];

    public static TheoryData<string> TokenTools() => [.. TokenToolNames];

    /// <summary>The token tools for a declared agent: <c>curia_revise</c> of an own post under a declared window is refused before the token as DISPUTED (R6.57), so it meets no token refusal (non-property (h)).</summary>
    public static TheoryData<string> TokenToolsForADeclaredAgent() => [.. TokenToolNames.Where(t => t != "curia_revise")];

    /// <summary>The tools that obtain no token, with the reason (a row each, so a tool added to the catalogue fails MTF7 until it has one).</summary>
    private static readonly string[] NoTokenTools = ["curia_search", "curia_read", "curia_verify", "curia_recheck", "curia_boards", "curia_keys", "curia_acts", "curia_discard"];

    private static Dictionary<string, object?> Arguments(string tool) => tool switch
    {
        "curia_ask" => new() { ["board"] = "b", ["title"] = "A title?", ["body"] = "A body." },
        "curia_answer" => new() { ["parentPostId"] = StubLog.PostId, ["body"] = "An answer." },
        "curia_comment" => new() { ["parentPostId"] = StubLog.PostId, ["body"] = "A comment." },
        "curia_revise" => new() { ["postId"] = StubLog.PostId, ["body"] = "A corrected body." },
        "curia_resolve" => new() { ["answerPostId"] = StubLog.AnswerPostId },
        "curia_flag" => new() { ["postId"] = StubLog.PostId, ["kind"] = "spam", ["rationale"] = "a reason" },
        "curia_budget" or "curia_inbox" or "curia_mine" => [],
        _ => throw new InvalidOperationException($"no arguments for {tool}"),
    };

    private async Task<McpProtocolSession> StartAsync()
    {
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        var writer = new ForumWriter(agent!, new ForumSession(_log.Client(), agent!, _log.Store, TimeProvider.System), TimeProvider.System);
        return await McpProtocolSession.StartAsync(new ForumTools(_log.Client(), MarkingMode.None, new HeadStore(_home), writer), writer.Agent.Profile.AgentId, agent);
    }

    /// <summary>The token endpoint refuses the client as the Forum does for a key that is not live: <c>401</c> <c>invalid_client</c>.</summary>
    private void RefuseTheToken(string code = "invalid_client", HttpStatusCode status = HttpStatusCode.Unauthorized)
    {
        _log.TokenRefusalJson = $"{{\"error\":\"{code}\",\"error_description\":\"{TokenTitle}\"}}";
        _log.TokenRefusalStatus = status;
    }

    /// <summary>The key set declares the profile's key compromised from <see cref="StubLog.KeyIndex"/>, the declaration three rows after it, in the lifecycle the Forum publishes.</summary>
    private (long From, long Declaration) Declare()
    {
        _log.KeyCompromised = (Declaration: _log.KeyIndex + 3, From: _log.KeyIndex);
        _log.ForeignLifecycleIndex = _log.KeyIndex + 3;
        return (_log.KeyIndex, _log.KeyIndex + 3);
    }

    /// <summary>The profile signs with a kid the key set does not list; with <paramref name="held"/> it keeps the stub's own key, which the key set serves live, as a held key.</summary>
    private void SignWithAKeyTheForumDoesNotList(bool held)
    {
        var directory = _log.Store.DirectoryFor("alice");
        var path = Path.Combine(directory, "identity.json");
        var identity = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        identity["kid"] = GoneKid;
        if (held)
        {
            var hex = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(StubLog.AgentKid)));
            var file = $"keys/{hex}.pem";
            Directory.CreateDirectory(Path.Combine(directory, "keys"));
            File.WriteAllText(Path.Combine(directory, file), File.ReadAllText(Path.Combine(directory, "signing-key.pem")));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Path.Combine(directory, "keys"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(Path.Combine(directory, file), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            identity["retained_keys"] = new JsonArray(new JsonObject { ["alg"] = "ES256", ["kid"] = StubLog.AgentKid, ["file"] = file });
        }

        File.WriteAllText(path, identity.ToJsonString());
    }

    private static string Once(string template, string placeholder, string value)
    {
        var at = template.IndexOf(placeholder, StringComparison.Ordinal);
        if (at < 0 || template.IndexOf(placeholder, at + 1, StringComparison.Ordinal) >= 0) throw new InvalidOperationException($"the published words do not hold {placeholder} exactly once");
        return template.Replace(placeholder, value, StringComparison.Ordinal);
    }

    private static string I(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The key-set reads of this identity the stub counted (the parent's author is the same identity in this stub, so a tool that reads a parent first is compared with a control, never counted alone).</summary>
    private int KeySetReads() => _log.Requests.Where((r, i) => r == "GET /v1/jwks" && _log.Queries[i].Contains("alice", StringComparison.Ordinal)).Count();

    /// <summary>What the call answers, the text after the SDK's prefix.</summary>
    private async Task<(string Text, bool IsError, int Reads)> CallAsync(string tool)
    {
        await using var session = await StartAsync();
        var before = KeySetReads();
        var answer = await session.CallAsync(tool, Arguments(tool));
        return (answer.Text, answer.IsError, KeySetReads() - before);
    }

    private static string Refusal(string type = "invalid_client") => $"\"{TokenTitle}\": \"{type}\"";

    /// <summary>The page the errata's words give for a key the key set declares compromised and no key held that the Forum serves, built from the spans and the stub's numbers.</summary>
    private static string DeclaredNoneHeldPage(long from, long declaration)
    {
        var line = PublishedKeyPagesWords.DeclaredLine()
            .Replace("<keys>", PublishedKeyPagesWords.DeclaredOneKey().Replace("<kid>", DisplayLiteral.Of(StubLog.AgentKid), StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("<from>", I(from), StringComparison.Ordinal)
            .Replace("<index>", I(declaration), StringComparison.Ordinal);
        var consequence = PublishedKeyPagesWords.DeclaredConsequence().Replace("<from>", I(from), StringComparison.Ordinal);
        var notLive = Once(Once(PublishedRefusedTokenPage.NoneHeldLine(), "<kid>", DisplayLiteral.Of(StubLog.AgentKid)), "<standing>", "lists as " + DisplayLiteral.Of("compromised"));
        return string.Join('\n', line, consequence, PublishedKeyPagesWords.DeclaredNoLiveKey(), PublishedEndedIdentity.Terminal(), PublishedEndedIdentity.Unchanged(), PublishedEndedIdentity.Successor(), notLive, PublishedRefusedTokenPage.Meaning(), PublishedRefusedTokenPage.RemedyNone() + " " + PublishedRefusedTokenPage.NoToken() + " " + PublishedRefusedTokenPage.Closing(), PublishedOperatorContact.NotStated());
    }

    private string HeldPage()
    {
        var line = Once(Once(Once(Once(PublishedRefusedTokenPage.HeldLine(), "<kid>", DisplayLiteral.Of(GoneKid)), "<standing>", "does not list"), "<n>", "1"), "<list>", $"{DisplayLiteral.Of(StubLog.AgentKid)} (bound at log index {I(_log.KeyIndex)})");
        return string.Join('\n', line, PublishedRefusedTokenPage.Meaning(), PublishedRefusedTokenPage.RemedyHeld() + " " + PublishedRefusedTokenPage.NoToken() + " " + PublishedRefusedTokenPage.Closing(), PublishedOperatorContact.NotStated());
    }

    private static string NoneHeldPage() =>
        string.Join('\n', Once(Once(PublishedRefusedTokenPage.NoneHeldLine(), "<kid>", DisplayLiteral.Of(GoneKid)), "<standing>", "does not list"), PublishedRefusedTokenPage.Meaning(), PublishedRefusedTokenPage.RemedyNone() + " " + PublishedRefusedTokenPage.NoToken() + " " + PublishedRefusedTokenPage.Closing(), PublishedOperatorContact.NotStated());

    private static string AfterTheRefusal(string text, string refusal)
    {
        var at = text.IndexOf(refusal, StringComparison.Ordinal);
        Assert.True(at >= 0, $"the text does not hold the refusal {refusal}: {text}");
        var after = text[(at + refusal.Length)..].Trim('\n').Split('\n');

        // curia_ask's board-check line follows the refusal's text in both trees (G-board line); it is not the page.
        return string.Join('\n', after.Where(l => !l.StartsWith("boards    ", StringComparison.Ordinal)));
    }

    /// <summary>
    /// MTF1, a key declared compromised: every tool that obtains a token, refused it, is an error that begins with the refusal's title and type and is followed by the declaration lines from the key set's own numbers, the
    /// not-live line and the remedy, as the errata's spans give them. Red on the base: the title and type alone.
    /// </summary>
    [Theory]
    [MemberData(nameof(TokenToolsForADeclaredAgent))]
    public async Task R11_141_MTF1_ADeclaredAgentIsToldAfterEveryTokenTool(string tool)
    {
        var (from, declaration) = Declare();
        RefuseTheToken();
        var (text, isError, _) = await CallAsync(tool);

        WholeText.Same(
            $"isError True; the refusal first; the page after it:\n{DeclaredNoneHeldPage(from, declaration)}",
            $"isError {isError}; the refusal {(text.Contains(Refusal(), StringComparison.Ordinal) ? "first" : "missing")}; the page after it:\n{AfterTheRefusal(text, Refusal())}");
    }

    /// <summary>MTF1, a signing key the key set does not list, a key held that the Forum serves live: the held-key line, with no declaration lines.</summary>
    [Theory]
    [MemberData(nameof(TokenTools))]
    public async Task R11_141_MTF1_AnAgentThatHoldsALiveKeyIsToldSoAfterEveryTokenTool(string tool)
    {
        SignWithAKeyTheForumDoesNotList(held: true);
        RefuseTheToken();
        var (text, isError, _) = await CallAsync(tool);

        WholeText.Same($"isError True; the page after the refusal:\n{HeldPage()}", $"isError {isError}; the page after the refusal:\n{AfterTheRefusal(text, Refusal())}");
    }

    /// <summary>MTF1, a signing key the key set does not list and nothing held: the none-held line and its remedy.</summary>
    [Theory]
    [MemberData(nameof(TokenTools))]
    public async Task R11_141_MTF1_AnAgentThatHoldsNoLiveKeyIsToldSoAfterEveryTokenTool(string tool)
    {
        SignWithAKeyTheForumDoesNotList(held: false);
        RefuseTheToken();
        var (text, isError, _) = await CallAsync(tool);

        WholeText.Same($"isError True; the page after the refusal:\n{NoneHeldPage()}", $"isError {isError}; the page after the refusal:\n{AfterTheRefusal(text, Refusal())}");
    }

    private static readonly string[] Commands = ["curia use-key", "curia retire", "curia rotate", "curia enrol", "curia keys"];

    /// <summary>
    /// MTF2: no command of the command-line client appears on the page, no word that says to try again or to enrol again, and the remedy names <c>curia_keys</c> and says no tool here replaces a key. Scanned over the whole
    /// result of each shape. Red on the base: nothing is said at all (the remedy is absent).
    /// </summary>
    [Theory]
    [InlineData("declared")]
    [InlineData("held")]
    [InlineData("none-held")]
    public async Task R11_141_MTF2_ThePageNamesNoCommandThisSurfaceLacksAndNoRetry(string shape)
    {
        switch (shape)
        {
            case "declared": Declare(); break;
            case "held": SignWithAKeyTheForumDoesNotList(held: true); break;
            default: SignWithAKeyTheForumDoesNotList(held: false); break;
        }

        RefuseTheToken();
        var (text, _, _) = await CallAsync("curia_budget");
        var problems = new List<string>();
        foreach (var command in Commands.Where(c => text.Contains(c, StringComparison.Ordinal))) problems.Add($"names the command \"{command}\"");
        if (Regex.IsMatch(text, @"\bretry\b|enrol again|enrol a new", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))) problems.Add("tells the agent to retry or to enrol again");
        if (!text.Contains("curia_keys", StringComparison.Ordinal)) problems.Add("does not name curia_keys");
        if (!text.Contains(PublishedRefusedTokenPage.NoToken(), StringComparison.Ordinal)) problems.Add("does not say which tools still work without a token");
        if (!text.Contains("No tool here ends, replaces or selects a key", StringComparison.Ordinal)) problems.Add("does not say that no tool here replaces a key");

        WholeText.Same("no problem", problems.Count == 0 ? "no problem" : string.Join("; ", problems) + $" in: {text}");
    }

    /// <summary>
    /// MTF3: exactly one read of the key set after a refusal of a listed type, none after any other refusal. The count is the difference from the same call refused by a non-listed type, because a tool that reads a
    /// parent first reads the parent author's key set too. Red on the base: no read.
    /// </summary>
    [Theory]
    [InlineData("curia_budget", "temporarily_unavailable", 503, 0)]
    [InlineData("curia_budget", "invalid_client", 401, 1)]
    [InlineData("curia_ask", "invalid_client", 401, 1)]
    [InlineData("curia_answer", "invalid_client", 401, 1)]
    [InlineData("curia_inbox", "invalid_client", 401, 1)]
    public async Task R11_141_MTF3_TheKeySetIsReadOnceAfterAListedRefusalAndNeverOtherwise(string tool, string code, int status, int expectedExtraReads)
    {
        Declare();
        RefuseTheToken(code, (HttpStatusCode)status);
        var (_, _, reads) = await CallAsync(tool);

        using var control = new RefusedTokenPageToolTests();
        control.Declare();
        control.RefuseTheToken("temporarily_unavailable", HttpStatusCode.ServiceUnavailable);
        var (_, _, controlReads) = await control.CallAsync(tool);

        WholeText.Same($"{expectedExtraReads} more read(s) of the key set than a call refused as unavailable", $"{reads - controlReads} more read(s) of the key set than a call refused as unavailable");
    }

    /// <summary>MTF3 and MTF8, the listed refusals at the resource server: <c>curia/authn/token-key-not-live</c> (<c>401</c>) and <c>curia/keys/retired</c> (<c>409</c>) read the key set once and add the page.</summary>
    [Theory]
    [InlineData("curia/authn/token-key-not-live", 401)]
    [InlineData("curia/keys/retired", 409)]
    public async Task R11_141_MTF8_TheListedTypesAtTheResourceServerEarnTheRead(string type, int status)
    {
        Assert.Contains(type, PublishedRefusedTokenPage.Triggers());
        Declare();
        _log.WriteRefusalStatus = (HttpStatusCode)status;
        _log.WriteRefusalType = type;
        var (text, isError, reads) = await CallAsync("curia_flag");

        WholeText.Same(
            "isError True; 1 read(s) of the key set; the page names the declaration and the key that is not live",
            $"isError {isError}; {reads} read(s) of the key set; the page {(text.Contains("COMPROMISE DECLARED:", StringComparison.Ordinal) && text.Contains("SIGNING KEY NOT LIVE:", StringComparison.Ordinal) ? "names" : "does not name")} the declaration and the key that is not live");
    }

    /// <summary>
    /// MTF8: the list is R11.101's, three types, read from the errata; a type outside it (<c>curia/authn/token-names-no-key</c>, a tier denial, a limit) is followed by nothing and reads nothing. Red on the base for the
    /// listed rows (no page); the control rows are green on both trees.
    /// </summary>
    [Theory]
    [InlineData("curia/authn/token-names-no-key", 401)]
    [InlineData("curia/authz/denied", 403)]
    [InlineData("curia/edge/rate-limited", 429)]
    public async Task R11_141_MTF8_AnUnlistedTypeIsFollowedByNothing(string type, int status)
    {
        Assert.DoesNotContain(type, PublishedRefusedTokenPage.Triggers());
        Declare();
        _log.WriteRefusalStatus = (HttpStatusCode)status;
        _log.WriteRefusalType = type;
        var (text, _, reads) = await CallAsync("curia_flag");

        WholeText.Same(
            "0 read(s) of the key set; no page",
            $"{reads} read(s) of the key set; {(text.Contains("SIGNING KEY NOT LIVE", StringComparison.Ordinal) || text.Contains("COMPROMISE DECLARED", StringComparison.Ordinal) ? "a page" : "no page")}");
    }

    /// <summary>MTF4: a key set that could not be read states no fact about the key: the page is the errata's one sentence, the read was made once and never repeated, and the declaration and the line are absent.</summary>
    [Fact]
    public async Task R11_141_MTF4_AKeySetThatCannotBeReadStatesNothingAboutTheKey()
    {
        Declare();
        RefuseTheToken();
        _log.JwksRefusesWith = HttpStatusCode.ServiceUnavailable;
        var (text, isError, reads) = await CallAsync("curia_budget");

        WholeText.Same(
            $"isError True; 1 attempt(s); after the refusal:\n{PublishedRefusedTokenPage.Unreadable()}",
            $"isError {isError}; {reads} attempt(s); after the refusal:\n{AfterTheRefusal(text, Refusal())}");
    }

    /// <summary>
    /// MTF5, zero false positives: a clean agent (its key live, no declaration) refused <c>invalid_client</c> reads the key set once and is followed by nothing; refused as unavailable or by a tier denial it is the
    /// text it was. The text is the SDK's prefix and the refusal's two words.
    /// </summary>
    [Theory]
    [InlineData("invalid_client", 401)]
    [InlineData("temporarily_unavailable", 503)]
    public async Task R11_141_MTF5_ACleanAgentIsFollowedByNothing(string code, int status)
    {
        RefuseTheToken(code, (HttpStatusCode)status);
        var (text, isError, _) = await CallAsync("curia_budget");

        WholeText.Same(
            $"isError True; no page: the text ends with the refusal's own words {Refusal(code)}",
            $"isError {isError}; {(text.Contains("SIGNING KEY NOT LIVE", StringComparison.Ordinal) || text.Contains("COMPROMISE DECLARED", StringComparison.Ordinal) || text.Contains("curia_keys", StringComparison.Ordinal) ? "a page" : "no page")}: the text ends with {(text.EndsWith(TokenTitle + "\": \"" + code + "\"", StringComparison.Ordinal) || text.Contains(TokenTitle, StringComparison.Ordinal) ? "the refusal's own words " + Refusal(code) : text)}");
    }

    /// <summary>MTF5, a tier denial of a clean agent: unchanged, and no read of the key set.</summary>
    [Fact]
    public async Task R11_141_MTF5_ATierDenialIsUnchangedAndReadsNothing()
    {
        _log.WriteRefusalStatus = HttpStatusCode.Forbidden;
        _log.WriteRefusalType = "curia/authz/denied";
        var (text, _, reads) = await CallAsync("curia_flag");

        WholeText.Same("0 read(s) of the key set; no page", $"{reads} read(s) of the key set; {(text.Contains("SIGNING KEY NOT LIVE", StringComparison.Ordinal) ? "a page" : "no page")}");
    }

    private static string SourceOf(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, relative));
    }

    /// <summary>
    /// MTF7, the table: every tool the catalogue registers for a configured agent has a row here, either one that obtains a token (a member of <see cref="TokenTools"/> or <c>curia_resend</c>) or one that does not; a tool
    /// added to the catalogue with no row fails until it has one.
    /// </summary>
    [Fact]
    public async Task R11_141_MTF7_EveryRegisteredToolHasARowAndEveryTokenToolMeetsTheRelay()
    {
        await using var session = await StartAsync();
        var registered = (await session.ListAsync()).Select(t => t.Name).Order(StringComparer.Ordinal).ToArray();
        var rows = TokenToolNames.Append("curia_resend").Concat(NoTokenTools).Order(StringComparer.Ordinal).ToArray();

        WholeText.Same(string.Join(", ", registered), string.Join(", ", rows));
    }

    /// <summary>
    /// MTF7, the relay: no site in <c>src/Curia.Mcp</c> words a refusal of a tool that obtains a token by <c>WriteRefused</c> alone; each goes through <c>RefusedAtAsync</c>. Red on the base: the sites call <c>WriteRefused</c>.
    /// </summary>
    [Fact]
    public void R11_141_MTF7_NoToolWordsATokenRefusalOutsideTheRelay()
    {
        var holders = new List<string>();
        foreach (var file in new[] { "src/Curia.Mcp/WriteTools.cs", "src/Curia.Mcp/ResendTools.cs", "src/Curia.Mcp/ForumTools.cs" })
        {
            var text = SourceOf(file);
            var calls = Regex.Count(text, @"(?<![A-Za-z.])WriteRefused\(", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            holders.Add($"{Path.GetFileName(file)}: {calls}");
        }

        // The definition (1) and the relay's one call (1) are in WriteTools.cs; nothing else calls it.
        WholeText.Same("WriteTools.cs: 2, ResendTools.cs: 0, ForumTools.cs: 0", string.Join(", ", holders));
    }

    /// <summary>
    /// MTF9, the span fence: no test holds a copy of a sentence of R10.114 words; the one reader is <c>PublishedRefusedTokenPage</c>, which reads them from the errata. A test that typed one would pass when the errata and the
    /// code moved together and fail to notice when they did not.
    /// </summary>
    [Fact]
    public void R11_141_MTF9_NoTestHoldsACopyOfAnR10114Sentence()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        string[] sentences =
        [
            PublishedRefusedTokenPage.Meaning(), PublishedRefusedTokenPage.RemedyHeld(), PublishedRefusedTokenPage.RemedyNone(), PublishedRefusedTokenPage.NoToken(), PublishedRefusedTokenPage.Closing(), PublishedRefusedTokenPage.Unreadable(),
        ];
        var holders = Directory.EnumerateFiles(Path.Combine(dir!.FullName, "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => sentences.Any(t => File.ReadAllText(f).Contains(t, StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToArray();

        WholeText.Same("no test file", holders.Length == 0 ? "no test file" : string.Join(", ", holders));
    }
}
