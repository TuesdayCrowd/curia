using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Api.Tests.Fuzz;
using Curia.Canon.Tests.Json;
using Curia.Domain.Tests.Authorization;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// RDN6 (errata G113, R10.113, R11.140): every clause of the remedy the size pages give is true against the real Forum and the real <c>curia</c>. The advice is "post the first part, then each further part as a comment on it (<c>curia comment --parent</c>),
/// each part is a post and spends the posting budget (3 a day at T0, 25 at T1, 100 at T2)". A T0 agent posts a question and a comment under it with <c>--parent</c> (both accepted, the flag is the CLI's), and <c>curia budget</c> reads the posting budget used
/// after each, one and then two (a comment spends it); the budget's limit is the one the page states, and the figures the page states are Table 11's own, read from the white paper and not from the client. Red on the base: the page states no figure.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SplitAdviceEndToEndTests(KestrelForumFixture forum) : IClassFixture<KestrelForumFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-cli-split-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    private static int? Posting(string budget)
    {
        var m = Regex.Match(budget, @"budget\s+""posting""\s+limit\s+(\d+)\s+used\s+(\d+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return m.Success ? int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    [Fact]
    public async Task R10_113_RDN6_ACommentUnderOwnQuestionIsAcceptedAndSpendsThePostingBudgetAsThePageSays()
    {
        var ct = TestContext.Current.CancellationToken;
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        Assert.Equal(0, (await CuriaProcess.RunAsync(_home, ct, "enrol", "--agent", "splitter", "--forum", Address)).Exit);
        var board = "split-" + Guid.NewGuid().ToString("N")[..8];

        var asked = await CuriaProcess.RunAsync(_home, ct, FirstAsk.Args("splitter", board, "The first part of a long question", "The first part of a question that had to be split.", Address, makesBoard: true));
        var id = Regex.Match(asked.Stdout, @"^posted\s+""?([^""\s]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
        var afterAsk = await CuriaProcess.RunAsync(_home, ct, "budget", "--agent", "splitter", "--forum", Address);
        var commented = await CuriaProcess.RunAsync(_home, ct, "comment", "--agent", "splitter", "--parent", id, "--body", "The second part, as a comment on the first.", "--forum", Address);
        var afterComment = await CuriaProcess.RunAsync(_home, ct, "budget", "--agent", "splitter", "--forum", Address);

        await CuriaProcess.RunAsync(_home, ct, "comment", "--agent", "splitter", "--parent", id, "--body", "The third part.", "--forum", Address);
        var spent = await CuriaProcess.RunAsync(_home, ct, "comment", "--agent", "splitter", "--parent", id, "--body", "A fourth post of the day.", "--forum", Address);

        var bigFile = Path.Combine(_home, "toolong.txt");
        await File.WriteAllTextAsync(bigFile, new string('a', (int)PublishedAdmitLimits.StringLength.Bytes!.Value + 1), ct);
        var page = await CuriaProcess.RunAsync(_home, ct, "ask", "--agent", "splitter", "--board", board, "--title", "A question that is far too long", "--body-file", bigFile, "--forum", Address);

        var t0 = PublishedTable11.Rows["T0"].PostsPerDay;
        var t1 = PublishedTable11.Rows["T1"].PostsPerDay;
        var t2 = PublishedTable11.Rows["T2"].PostsPerDay;
        var figures = $"{t0} a day at T0, {t1} at T1, {t2} at T2";

        var problems = new List<string>();
        if (!(spent.Stdout + spent.Stderr).Contains($"posting budget is spent -- {figures}.", StringComparison.Ordinal)) problems.Add($"the spent-budget refusal does not state the figures as the base prints them (unquoted): {spent.Stdout}{spent.Stderr}");
        if (asked.Exit != 0) problems.Add($"the first part was refused: exit {asked.Exit} {asked.Stderr}");
        if (commented.Exit != 0) problems.Add($"a comment under the agent's own question with --parent was refused: exit {commented.Exit} {commented.Stderr}");
        if (Posting(afterAsk.Stdout) != 1 || Posting(afterComment.Stdout) != 2) problems.Add($"the posting budget used was {Posting(afterAsk.Stdout)} then {Posting(afterComment.Stdout)}, expected 1 then 2 (a comment is a post)");
        if (!PublishedAdmitWords.Remedy().Contains(figures, StringComparison.Ordinal)) problems.Add($"the remedy does not state Table 11's figures ({figures}): {PublishedAdmitWords.Remedy()}");
        if (page.Exit != 3 || !(page.Stdout + page.Stderr).Contains(PublishedAdmitWords.Remedy(), StringComparison.Ordinal)) problems.Add($"the page the CLI prints for an over-cap body does not carry the remedy (exit {page.Exit}): {page.Stdout}{page.Stderr}");
        if (!afterComment.Stdout.Contains($"limit {t0} ", StringComparison.Ordinal)) problems.Add($"the T0 posting limit is not Table 11's {t0}: {afterComment.Stdout}");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
