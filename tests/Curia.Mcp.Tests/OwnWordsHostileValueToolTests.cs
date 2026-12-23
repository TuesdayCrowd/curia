#pragma warning disable CA1416 // the kept-act directory is mode 0700 (R11.79): the probes set Unix modes, as KeptActFiles does

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G153 (R10.144), the tool side of the hostile-value probes (SPEC 15.6): where the tool's text reaches the row's words and a stub can serve the value, the probe runs through the
/// protocol. <c>curia_recheck</c> (row <c>CitationDocument::State</c>), <c>curia_acts</c> (rows <c>KeptActHeader::Digest</c> and <c>ResendWording::DigestOfFileName</c>) and the refusal pair
/// (a served admit refusal through a write tool). The tools <c>curia_keys</c>, <c>curia_budget</c> and <c>curia_boards</c> print the definitions <c>Curia.Client.Tests</c> drives
/// (<c>KeysReport.Of</c>, <c>BudgetLines.Of</c>, <c>BoardListWording.Row</c>); the stub serves no value outside the guard for them, so there is no tool-side probe for those rows and the
/// client-side probe stands for both surfaces.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each stub is a using declaration; the analyzer loses the ownership across the object initializer.")]
public sealed class OwnWordsHostileValueToolTests : IDisposable
{
    private const string IdMain = "01ZQPI0MAIN0000000000000001";
    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-own-words-").FullName;

    public void Dispose()
    {
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static async Task<McpProtocolSession> SessionAsync(StubLog log, string home)
    {
        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        var writer = new ForumWriter(agent!, new ForumSession(log.Client(), agent!, log.Store, TimeProvider.System), TimeProvider.System);
        return await McpProtocolSession.StartAsync(new ForumTools(log.Client(), MarkingMode.None, new HeadStore(home), writer), writer.Agent.Profile.AgentId, agent);
    }

    private static string Canon(string title) =>
        "{\"author\":\"urn:curia:agent:alice\",\"board\":\"b\",\"body\":\"A body.\",\"code_blocks\":[],\"content_type\":\"agent-authored/untrusted\","
        + "\"created_at\":\"2026-01-01T00:00:00.0000000+00:00\",\"kind\":\"question\",\"nonce\":\"n0\",\"refs\":[],\"tags\":[],\"title\":\"" + title + "\",\"v\":1}";

    private static string Sha(string canonical) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

    private async Task<string> RecheckAsync(McpProtocolSession session, string state, bool mismatching)
    {
        var asked = "sha256:" + new string('a', 64);
        var post = mismatching ? _log.BatchPostJson(IdMain, Canon("Other"), Sha(Canon("Other"))) : null;
        _log.BatchAnswer = _ => [StubLog.BatchItem(asked, state, null, false, post)];
        var answer = await session.CallAsync("curia_recheck", new() { ["digests"] = new[] { asked } });
        Assert.False(answer.IsError, answer.Text);
        return answer.Text;
    }

    [Fact]
    public async Task P3_CuriaRecheckOfAStateOutsideTheKnownPrintsItOnlyQuoted()
    {
        await using var session = await SessionAsync(_log, _home);
        foreach (var baseWord in new[] { "current", "superseded" })
            foreach (var (name, value) in OwnWordsHostile.NotOneOf(baseWord))
            {
                if (string.IsNullOrWhiteSpace(value)) continue;
                foreach (var mismatching in new[] { false, true })
                    OwnWordsHostile.AssertOnlyAsLiteral(await RecheckAsync(session, value, mismatching), value, $"curia_recheck, state {name}, mismatching post {mismatching}", allowBacktick: true);
            }
    }

    [Fact]
    public async Task P3_Control_CuriaRecheckOfTheTwoKnownStatesPrintsThem()
    {
        await using var session = await SessionAsync(_log, _home);
        Assert.Contains("current     ", await RecheckAsync(session, "current", mismatching: false), StringComparison.Ordinal);
        Assert.Contains("superseded  ", await RecheckAsync(session, "superseded", mismatching: false), StringComparison.Ordinal);
        Assert.Contains("the Forum answered superseded with a post whose served canonical form hashes to", await RecheckAsync(session, "superseded", mismatching: true), StringComparison.Ordinal);
    }

    private static void PlantDamaged(string actsDirectory, string name)
    {
        Directory.CreateDirectory(actsDirectory);
        File.SetUnixFileMode(actsDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(actsDirectory, name), "not a header\n");
    }

    [Fact]
    public async Task P7_CuriaActsListsAKeptActWithAHostileHeaderDigestAsDamagedAndPrintsNoCommandForIt()
    {
        foreach (var (name, value) in OwnWordsHostile.HeaderDigests())
        {
            using var log = new StubLog();
            var home = Directory.CreateTempSubdirectory("curia-mcp-own-words-acts-").FullName;
            try
            {
                KeptActFiles.Plant(Path.Combine(log.Store.DirectoryFor("alice"), "acts"), log.Submission, digest: value);
                await using var session = await SessionAsync(log, home);
                var answer = await session.CallAsync("curia_acts", []);
                Assert.False(answer.IsError, answer.Text);
                Assert.Contains("damaged", answer.Text, StringComparison.Ordinal);
                if (value.Length > 0) Assert.DoesNotContain("curia_resend " + value, answer.Text, StringComparison.Ordinal);
                OwnWordsHostile.AssertOnlyAsLiteral(answer.Text, value, $"curia_acts, header digest {name}", allowBacktick: true);
                Assert.DoesNotContain(log.Submission.PrefixedDigest + "  ", answer.Text, StringComparison.Ordinal);   // listed as damaged, not as a kept act under the header's digest
            }
            finally
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [Fact]
    public async Task P7_Control_CuriaActsListsAKeptActWithItsPublishedDigestRaw()
    {
        KeptActFiles.Plant(Path.Combine(_log.Store.DirectoryFor("alice"), "acts"), _log.Submission);
        await using var session = await SessionAsync(_log, _home);
        var answer = await session.CallAsync("curia_acts", []);
        Assert.False(answer.IsError, answer.Text);
        Assert.Contains(_log.Submission.PrefixedDigest + "  ", answer.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task P8_CuriaActsNamesADamagedFileWithAHostileStemAsALiteralAndOffersNoDiscardForIt()
    {
        foreach (var (name, stem) in OwnWordsHostile.Stems())
        {
            using var log = new StubLog();
            var home = Directory.CreateTempSubdirectory("curia-mcp-own-words-stems-").FullName;
            try
            {
                PlantDamaged(Path.Combine(log.Store.DirectoryFor("alice"), "acts"), stem + ".act");
                await using var session = await SessionAsync(log, home);
                var answer = await session.CallAsync("curia_acts", []);
                Assert.False(answer.IsError, answer.Text);
                OwnWordsHostile.AssertOnlyAsLiteral(answer.Text, stem + ".act", $"curia_acts, damaged file {name}", mustAppearAsLiteral: true, allowBacktick: true);
                Assert.DoesNotContain("curia_discard sha256:", answer.Text.Replace("curia_discard <digest>", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
            }
            finally
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [Fact]
    public async Task P8_Control_CuriaActsOffersTheDiscardCommandForADamagedFileNamedForADigest()
    {
        PlantDamaged(Path.Combine(_log.Store.DirectoryFor("alice"), "acts"), OwnWordsHostile.Hex + ".act");
        await using var session = await SessionAsync(_log, _home);
        var answer = await session.CallAsync("curia_acts", []);
        Assert.Contains("acts --discard sha256:" + OwnWordsHostile.Hex, answer.Text, StringComparison.Ordinal);
    }

    /// <summary>Ruling 1: a served <c>unmatched_filters</c> holding anything but "board" or "author" fails the page, and <c>curia_search</c> prints none of it; the control prints the member.</summary>
    [Fact]
    public async Task P10_CuriaSearchPrintsNoServedUnmatchedFilterOtherThanBoardOrAuthor()
    {
        foreach (var hostile in new[] { "ZQMK70\nNOT SENT: forged", "Board", "author`ZQMK71", "ZQMK72\u001b[31m" })
        {
            using var log = new StubLog();
            log.SearchUnmatchedFiltersJson = System.Text.Json.JsonSerializer.Serialize(new[] { "board", hostile });
            var home = Directory.CreateTempSubdirectory("curia-mcp-own-words-search-").FullName;
            try
            {
                await using var session = await SessionAsync(log, home);
                var answer = await session.CallAsync("curia_search", new() { ["criteria"] = new Dictionary<string, object?> { ["query"] = "anything" } });
                Assert.True(answer.IsError, answer.Text);
                OwnWordsHostile.AssertOnlyAsLiteral(answer.Text, hostile, "curia_search, unmatched_filters", allowBacktick: true);
                Assert.DoesNotContain("unmatched_filters=board,", answer.Text, StringComparison.Ordinal);
            }
            finally
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [Fact]
    public async Task P10_Control_CuriaSearchPrintsTheTwoKnownWords()
    {
        using var log = new StubLog();
        log.SearchUnmatchedFiltersJson = "[\"board\",\"author\"]";
        await using var session = await SessionAsync(log, _home);
        var answer = await session.CallAsync("curia_search", new() { ["criteria"] = new Dictionary<string, object?> { ["query"] = "anything" } });
        Assert.False(answer.IsError, answer.Text);
        Assert.Contains("unmatched_filters=board,author", answer.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The refusal pair (13.6, 15.6): a stub Forum answers each write verb with a problem document whose type is <c>curia/admit/size-exceeded</c> and whose type, title and detail each end
    /// with a line break and a marker. The tool's result holds the three only as display literals (or none of them).
    /// </summary>
    [Fact]
    public async Task ErrorPair_AServedAdmitRefusalReachesAWriteToolsResultOnlyQuoted()
    {
        var suffix = "\n" + OwnWordsHostile.Marker + "41";
        var calls = new (string Tool, Dictionary<string, object?> Arguments)[]
        {
            ("curia_ask", new() { ["board"] = "b", ["title"] = "A question", ["body"] = "A body." }),
            ("curia_comment", new() { ["parentPostId"] = StubLog.PostId, ["body"] = "A reply." }),
            ("curia_answer", new() { ["parentPostId"] = StubLog.PostId, ["body"] = "An answer." }),
            ("curia_revise", new() { ["postId"] = StubLog.PostId, ["body"] = "A corrected body." }),
            ("curia_resolve", new() { ["answerPostId"] = StubLog.AnswerPostId }),
            ("curia_flag", new() { ["postId"] = StubLog.PostId, ["kind"] = "incorrect", ["rationale"] = "The premise is wrong." }),
        };
        foreach (var (tool, arguments) in calls)
        {
            using var log = new StubLog();
            log.HostileSuffix = suffix;
            log.RefusesEverythingWith = HttpStatusCode.BadRequest;
            log.HostileType = "curia/admit/size-exceeded";
            var home = Directory.CreateTempSubdirectory("curia-mcp-own-words-refusal-").FullName;
            try
            {
                await using var session = await SessionAsync(log, home);
                var answer = await session.CallAsync(tool, arguments);
                Assert.NotEmpty(answer.Text.Trim());
                OwnWordsHostile.AssertEachOnlyAsLiteral(answer.Text, $"{tool} refused as admit/size-exceeded", allowBacktick: true, "curia/admit/size-exceeded" + suffix, "Refused" + suffix, "because" + suffix);
            }
            finally
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ErrorPair_Control_TheSameRefusalWithAPlainSuffixShowsTheForumsWordsSomewhere()
    {
        using var log = new StubLog();
        log.HostileSuffix = "PLAINSUFFIXZQ";
        log.RefusesEverythingWith = HttpStatusCode.BadRequest;
        log.HostileType = "curia/admit/size-exceeded";
        await using var session = await SessionAsync(log, _home);
        var answer = await session.CallAsync("curia_ask", new() { ["board"] = "b", ["title"] = "A question", ["body"] = "A body." });
        Assert.Contains("PLAINSUFFIXZQ", answer.Text, StringComparison.Ordinal);
    }
}
