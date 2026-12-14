#pragma warning disable CA1305, CA1308, CA1707, CA1822, CA1031, CA2007, CA1861, CA1859, CA1062, CA1307, CA1310, CA1002, CA1819
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// KPG14 and KPG15 (errata G102, R12.11 (add.)): each verb of <c>curia-operator</c> answers <c>--help</c> and <c>-h</c> with its own paragraph of the overview and exit 0, and refuses any other argument as it did (exit 1,
/// "takes no argument"). The paragraphs are cut from the overview <c>curia-operator --help</c> prints, a different artifact from the dispatch; the verb list is the overview's headings and not a list typed here.
/// Red before: "unexpected argument '--help'" on the six verbs that take no argument, exit 1.
/// </summary>
public sealed class VerbHelpTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] NoArgumentVerbs = ["reindex-search", "search-audit", "backfill-nodes", "backfill-posture", "backfill-leaves"];

    /// <summary>The overview's verb paragraphs, by verb: a heading is a line that begins two spaces and <c>curia-operator </c>; a paragraph runs to the next heading or the first unindented line.</summary>
    private static Dictionary<string, string> Paragraphs(string overview)
    {
        var lines = overview.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Length; i++)
        {
            var heading = Regex.Match(lines[i], @"^  curia-operator ([a-z-]+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            if (!heading.Success) continue;
            var end = i + 1;
            while (end < lines.Length && !Regex.IsMatch(lines[end], @"^  curia-operator ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)) && (lines[end].Length == 0 || lines[end][0] == ' ')) end++;
            result[heading.Groups[1].Value] = string.Join('\n', lines[i..end]).TrimEnd();
        }

        return result;
    }

    private static async Task<(ForumFixture Forum, OperatorActsApi Api, Dictionary<string, string> Overview)> StartAsync()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var overview = await api.OperatorAsync(Ct, "--help");
        Assert.Equal(0, overview.Exit);
        return (forum, api, Paragraphs(overview.Out));
    }

    /// <summary>KPG14: each of the six verbs that take no argument answers <c>--help</c> and <c>-h</c> with its paragraph and exit 0, and refuses <c>--bogus</c> exit 1 with the old sentence and nothing on standard output.</summary>
    [Fact]
    public async Task R12_11_KPG14_ASixVerbAnswersHelpWithItsParagraphAndRefusesAnythingElse()
    {
        var (forum, api, overview) = await StartAsync();
        await using var _f = forum;

        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var verb in NoArgumentVerbs)
        {
            Assert.True(overview.ContainsKey(verb), $"the overview holds no paragraph for {verb}");
            foreach (var flag in new[] { "--help", "-h" })
            {
                var run = await api.OperatorAsync(Ct, verb, flag);
                expected.Add($"{verb} {flag}: exit 0; its paragraph");
                actual.Add($"{verb} {flag}: exit {run.Exit}; {(run.Out.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() == overview[verb] ? "its paragraph" : "not its paragraph: " + run.Err.Trim())}");
            }

            var bogus = await api.OperatorAsync(Ct, verb, "--bogus");
            expected.Add($"{verb} --bogus: exit 1; takes no argument; nothing on stdout");
            actual.Add($"{verb} --bogus: exit {bogus.Exit}; {(bogus.Err.Contains($"{verb} takes no argument.", StringComparison.Ordinal) ? "takes no argument" : "other words: " + bogus.Err.Trim())}; {(bogus.Out.Length == 0 ? "nothing on stdout" : "stdout printed")}");
        }

        // lifecycle-audit takes --obligations <file> (errata G126) and nothing else: its paragraph is the overview's own and any other argument is refused by name.
        Assert.True(overview.ContainsKey("lifecycle-audit"), "the overview holds no paragraph for lifecycle-audit");
        foreach (var flag in new[] { "--help", "-h" })
        {
            var run = await api.OperatorAsync(Ct, "lifecycle-audit", flag);
            expected.Add($"lifecycle-audit {flag}: exit 0; its paragraph");
            actual.Add($"lifecycle-audit {flag}: exit {run.Exit}; {(run.Out.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() == overview["lifecycle-audit"] ? "its paragraph" : "not its paragraph: " + run.Err.Trim())}");
        }

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit", "--bogus");
        expected.Add("lifecycle-audit --bogus: exit 1; takes only --obligations");
        actual.Add($"lifecycle-audit --bogus: exit {audit.Exit}; {(audit.Err.Contains("lifecycle-audit takes --obligations <file>", StringComparison.Ordinal) ? "takes only --obligations" : "other words: " + audit.Err.Trim())}");

        WholeText.Same(string.Join('\n', expected), string.Join('\n', actual));
    }

    /// <summary>KPG15, the fence: every verb the overview lists answers <c>--help</c> with a paragraph that is the overview's own (read from the overview, not from the dispatch), and the overview lists at least the six and the verbs with arguments.</summary>
    [Fact]
    public async Task R12_11_KPG15_EveryVerbTheOverviewListsAnswersHelpWithItsOwnParagraph()
    {
        var (forum, api, overview) = await StartAsync();
        await using var _f = forum;

        var expected = new List<string> { "the overview lists the six" };
        var actual = new List<string> { NoArgumentVerbs.Append("lifecycle-audit").All(overview.ContainsKey) && overview.Count >= 13 ? "the overview lists the six" : $"the overview lists {overview.Count}: {string.Join(", ", overview.Keys)}" };
        foreach (var (verb, paragraph) in overview.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var run = await api.OperatorAsync(Ct, verb, "--help");
            expected.Add($"{verb}: exit 0; its paragraph");
            actual.Add($"{verb}: exit {run.Exit}; {(run.Out.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() == paragraph ? "its paragraph" : "not its paragraph: " + run.Err.Trim())}");
        }

        WholeText.Same(string.Join('\n', expected), string.Join('\n', actual));
    }
}
