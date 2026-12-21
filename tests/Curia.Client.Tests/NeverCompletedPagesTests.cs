using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>NCP3 to NCP7 (errata G139, R10.132, R11.160): the pages a profile that records no completed enrolment is told, against a Forum that refuses its enrolment and serves another holder's key set.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class NeverCompletedPagesTests : IDisposable
{
    private readonly NeverCompletedKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task NCP3_ABudgetAfterEachOfTheFiveRefusalsPrintsTheFootnoteAndReadsNoKeySet()
    {
        Assert.Equal(5, NeverCompletedKit.Refusals.Select(r => r.Type).Distinct().Count());

        foreach (var refusal in NeverCompletedKit.Refusals)
        {
            var home = await _kit.LeftoverAsync(refusal);
            _kit.Refuse(refusal);
            var before = _kit.Reads("/v1/jwks");

            var (exit, _, stderr) = await NeverCompletedKit.RunAsync(home, "budget", "--agent", "b");

            Assert.True(NeverCompletedKit.Count(stderr, _kit.ExpectedFootnote(home, stderr)) == 1, $"{refusal.Name}: the footnote is not printed exactly once: {stderr}");
            NeverCompletedKit.AssertNoRefusedWords(stderr);
            Assert.Equal(before, _kit.Reads("/v1/jwks"));
            Assert.Equal(8, exit);
            Assert.NotEqual(6, exit);
        }
    }

    /// <summary>The verbs the CLI dispatches that need no token, by name; with the token verbs they are the dispatch table (asserted below), so a verb added to neither fails.</summary>
    private static readonly string[] NoTokenVerbs = ["enrol", "enroll", "whoami", "agents", "acts", "keys", "read", "recheck", "thread", "board", "boards", "browse", "verify", "contract", "search"];

    private static readonly string[] TokenVerbs = ["ask", "answer", "comment", "finding", "revision", "endorse", "reproduce", "contradict", "resolve", "inbox", "mine", "flag", "flags", "budget", "resend", "rotate", "retire", "use-key"];

    private static IEnumerable<string> DispatchedVerbs()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        var lines = File.ReadAllLines(Path.Combine(dir!.FullName, "src", "Curia.Client.Cli", "Program.cs"));
        var start = Array.FindIndex(lines, l => l.Contains("\"enrol\" or \"enroll\" =>", StringComparison.Ordinal));
        Assert.True(start > 0);
        foreach (var line in lines.Skip(start).Take(45))
        {
            var m = Regex.Match(line, "^\\s+((?:\"[a-z-]+\"\\s*or\\s*)*\"[a-z-]+\")\\s*=>", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            if (!m.Success) continue;
            foreach (Match v in Regex.Matches(m.Groups[1].Value, "\"([a-z-]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))) yield return v.Groups[1].Value;
        }
    }

    [Fact]
    public void NCP3b_TheTokenAndNoTokenListsTogetherAreTheDispatchTable()
    {
        var table = DispatchedVerbs().OrderBy(v => v, StringComparer.Ordinal).ToArray();
        var lists = TokenVerbs.Concat(NoTokenVerbs).OrderBy(v => v, StringComparer.Ordinal).ToArray();
        Assert.True(table.SequenceEqual(lists), $"dispatch: {string.Join(' ', table)} / lists: {string.Join(' ', lists)}");
    }

    [Theory]
    [InlineData("budget")]
    [InlineData("inbox")]
    [InlineData("mine")]
    [InlineData("flags")]
    [InlineData("ask", "--board", "b", "--title", "a title", "--body", "a body")]
    public async Task NCP3b_ATokenVerbOnALeftoverPrintsTheFootnoteOnce(params string[] verb)
    {
        ArgumentNullException.ThrowIfNull(verb);
        var refusal = NeverCompletedKit.Refusals[0];
        var home = await _kit.LeftoverAsync(refusal);
        _kit.Refuse(refusal);

        var (exit, _, stderr) = await NeverCompletedKit.RunAsync(home, [.. verb, "--agent", "b"]);

        Assert.True(NeverCompletedKit.Count(stderr, _kit.ExpectedFootnote(home, stderr)) == 1, $"{verb[0]}: the footnote is not printed exactly once (exit {exit}): {stderr}");
        NeverCompletedKit.AssertNoRefusedWords(stderr);
        Assert.Equal(0, _kit.Reads("/v1/jwks"));
        Assert.NotEqual(6, exit);
    }

    [Fact]
    public async Task NCP4_AnEnrolledProfileWhoseKeyIsNotLiveIsStillToldDoNotEnrolAgain()
    {
        var home = _kit.EnrolledHome();
        _kit.Refuse(NeverCompletedKit.Refusals[0]);

        var (exit, _, stderr) = await NeverCompletedKit.RunAsync(home, "budget", "--agent", "b");

        Assert.Contains("SIGNING KEY NOT LIVE", stderr, StringComparison.Ordinal);
        Assert.Contains("do not enrol again", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("ENROLMENT NOT COMPLETED", stderr, StringComparison.Ordinal);
        Assert.Equal(1, _kit.Reads("/v1/jwks"));
        Assert.Equal(6, exit);
    }

    [Fact]
    public async Task NCP4_AProfileWithOneActAndNoEnrolledAtIsNotNeverCompleted()
    {
        var home = _kit.NewHome();
        var store = new ProfileStore(home);
        Assert.True(store.Create("b", NeverCompletedKit.AgentId, "held-kid-1", _kit.Forum.Address).TryGetValue(out var agent, out _));
        using (agent) await File.WriteAllTextAsync(Path.Combine(store.DirectoryFor("b"), "identity.json"),
            $"{{\"agent_id\":\"{NeverCompletedKit.AgentId}\",\"alg\":\"ES256\",\"forum\":\"{_kit.Forum.Address}\",\"kid\":\"held-kid-1\",\"lifecycle_acts\":[{{\"kind\":\"retirement\",\"kid\":\"old-1\",\"log_index\":5,\"in_force\":true}}]}}", TestContext.Current.CancellationToken);
        _kit.Refuse(NeverCompletedKit.Refusals[0]);

        var (_, _, stderr) = await NeverCompletedKit.RunAsync(home, "budget", "--agent", "b");

        Assert.DoesNotContain("ENROLMENT NOT COMPLETED", stderr, StringComparison.Ordinal);
        Assert.Equal(1, _kit.Reads("/v1/jwks"));
    }

    [Fact]
    public async Task NCP5_KeysOnALeftoverPrintsTheFootnoteAloneAndExitsEight()
    {
        foreach (var refusal in NeverCompletedKit.Refusals)
        {
            var home = await _kit.LeftoverAsync(refusal);
            _kit.Refuse(refusal);

            var (exit, stdout, stderr) = await NeverCompletedKit.RunAsync(home, "keys", "--agent", "b");

            Assert.Equal(_kit.ExpectedFootnote(home, stderr), stderr.TrimEnd('\n'));
            Assert.Equal(string.Empty, stdout);
            Assert.Equal(0, _kit.Reads("/v1/jwks"));
            Assert.Equal(8, exit);
        }
    }

    [Fact]
    public async Task NCP5_KeysOnAnEnrolledProfileIsTheReportAsBefore()
    {
        var home = _kit.EnrolledHome();
        _kit.Refuse(NeverCompletedKit.Refusals[0]);

        var (exit, stdout, stderr) = await NeverCompletedKit.RunAsync(home, "keys", "--agent", "b");

        Assert.Contains(NeverCompletedKit.StrangerKid, stdout + stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("ENROLMENT NOT COMPLETED", stdout + stderr, StringComparison.Ordinal);
        Assert.Equal(6, exit);
    }

    [Fact]
    public async Task NCP6_WhoamiOnALeftoverSaysNotCompletedAndMakesNoRequest()
    {
        var home = await _kit.LeftoverAsync(NeverCompletedKit.Refusals[0]);
        var before = _kit.Forum.Requests.Count;

        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(home, "whoami", "--agent", "b");

        var line = PublishedEnrolmentWords.WhoamiLine.Replace("<command>", _kit.ExpectedCommand, StringComparison.Ordinal);
        Assert.Contains("\n" + line + "\n", "\n" + stdout, StringComparison.Ordinal);
        Assert.Equal(0, exit);
        Assert.Equal(before, _kit.Forum.Requests.Count);
        Assert.StartsWith("agent     \"b\"\n", stdout, StringComparison.Ordinal);
        Assert.Contains("token     \"none cached\"\n" + line + "\n", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NCP6_WhoamiOnAnEnrolledProfileKeepsItsEnrolledLineAndHasNoMarker()
    {
        var home = _kit.EnrolledHome();
        var before = _kit.Forum.Requests.Count;

        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(home, "whoami", "--agent", "b");

        Assert.Matches("enrolled  \"2026-01-01T00:00:00Z\"  \\(\\d+ day\\(s\\) ago\\)", stdout);
        Assert.DoesNotContain("NOT COMPLETED", stdout, StringComparison.Ordinal);
        Assert.Equal(0, exit);
        Assert.Equal(before, _kit.Forum.Requests.Count);
    }

    [Fact]
    public async Task NCP7_AgentsMarksOnlyTheProfileThatRecordsNoCompletedEnrolment()
    {
        var home = _kit.NewHome();
        var store = new ProfileStore(home);
        foreach (var slug in new[] { "enrolled", "leftover", "withact" })
        {
            Assert.True(store.Create(slug, "urn:curia:agent:" + slug, slug + "-1", _kit.Forum.Address).TryGetValue(out var agent, out _));
            using (agent)
            {
                if (slug == "enrolled") store.RecordEnrollment(agent!.Profile, "2026-01-01T00:00:00Z");
                if (slug == "withact") await File.WriteAllTextAsync(Path.Combine(store.DirectoryFor(slug), "identity.json"),
                    $"{{\"agent_id\":\"urn:curia:agent:{slug}\",\"alg\":\"ES256\",\"forum\":\"{_kit.Forum.Address}\",\"kid\":\"{slug}-1\",\"lifecycle_acts\":[{{\"kind\":\"retirement\",\"kid\":\"old-1\",\"log_index\":5,\"in_force\":true}}]}}", TestContext.Current.CancellationToken);
            }
        }

        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(home, "agents");

        Assert.Equal(0, exit);
        var lines = stdout.TrimEnd('\n').Split('\n').OrderBy(l => l, StringComparer.Ordinal).ToArray();
        Assert.Equal(["\"enrolled\"", "\"leftover\"  ENROLMENT NOT COMPLETED (curia whoami says what to run)", "\"withact\""], lines);
        Assert.Equal(PublishedEnrolmentWords.AgentsMarker.Replace("<slug>", "\"leftover\"", StringComparison.Ordinal), lines[1]);
    }

    [Fact]
    public async Task NCP7_AnEmptyHomeSaysNoAgents()
    {
        var home = _kit.NewHome();
        var (_, stdout, _) = await NeverCompletedKit.RunAsync(home, "agents");
        Assert.StartsWith("no agents under ", stdout, StringComparison.Ordinal);
    }
}
