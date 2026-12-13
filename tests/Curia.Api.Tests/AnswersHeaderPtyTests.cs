using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Mcp;
using ModelContextProtocol.Protocol;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// ANA20 and ANA24 (errata G101, Amendment 2): the rows the screen's header needs for a question from several authors, measured on a real pseudo-terminal running the shipped <c>curia browse read</c> against the real Forum,
/// because the screen model disagreed with the pty by one row. Each probe is a differential on the same harness: the same question read with <c>distinct_authors</c> and without it (an older Forum's page, served by
/// <see cref="BrowseForumFixture.StripDistinctAuthors"/>), so a count that is off by one on both sides cannot hide the clause's cost. No absolute row count comes from the model.
/// </summary>
[Collection("answers-header-pty")]
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class AnswersHeaderPtyTests(BrowseForumFixture forum) : IClassFixture<BrowseForumFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-answers-pty-").FullName;

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        forum.StripDistinctAuthors = false;
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    [GeneratedRegex("\u001b\\[(?<row>[0-9]+);[0-9]+H(?<text>.*?)\u001b\\[K", RegexOptions.Singleline)]
    private static partial Regex RowWrite();

    [GeneratedRegex(@"needs at least (?<rows>[0-9]+)")]
    private static partial Regex Needs();

    private sealed record Frame(Dictionary<int, string> Rows, int? Declines, int Header, int Content);

    private static string Plain(string text) => Regex.Replace(text, "\u001b\\[[0-9;]*m", string.Empty);

    private async Task<Frame> ReadAsync(string postId, int height, CancellationToken ct)
    {
        var run = await PtyRun.RunAsync(
            [
                "--env", "CURIA_CLIENT_HOME=" + _home, "--env", "TERM=xterm-256color", "--env", "LANG=en_US.UTF-8", "--env", "LC_ALL=en_US.UTF-8", "--env", "CURIA_BROWSE=screen",
                "--env", "CURIA_BROWSE_LAYOUT=classic", // errata G121: this fact is about the classic header; the board layout is the default
                "--size", "80x" + height.ToString(CultureInfo.InvariantCulture), "--timeout", "40", "--alive-ms", "400", "--send", "71@600",
            ],
            ["dotnet", Path.Combine(AppContext.BaseDirectory, "curia.dll"), "browse", "read", postId, "--forum", forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority)],
            ct);
        Assert.True(run.Status == "exited", run.Output);

        var rows = new Dictionary<int, string>();
        foreach (Match write in RowWrite().Matches(run.Output))
        {
            var row = int.Parse(write.Groups["row"].Value, CultureInfo.InvariantCulture);
            rows[row] = Plain(write.Groups["text"].Value);
            if (row == height) break;
        }

        var text = string.Join('\n', rows.OrderBy(r => r.Key).Select(r => r.Value));
        var needs = Needs().Match(text);
        var firstContent = rows.OrderBy(r => r.Key).FirstOrDefault(r => Regex.IsMatch(r.Value, @"^ *[0-9]+[|+] ")).Key;
        var content = rows.Values.Count(t => Regex.IsMatch(t, @"^ *[0-9]+[|+] "));
        return new Frame(rows, needs.Success ? int.Parse(needs.Groups["rows"].Value, CultureInfo.InvariantCulture) : null, firstContent == 0 ? 0 : firstContent - 1, content);
    }

    private static readonly TimeSpan Tenure = TimeSpan.FromHours(Curia.Domain.Authorization.TierPolicy.T1MinimumHours + 1);

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    private readonly List<IDisposable> _owned = [];

    private static string Flatten(CallToolResult result) =>
        string.Concat(result.Content.Select(b => b switch { TextContentBlock t => t.Text + "\n", EmbeddedResourceBlock { Resource: TextResourceContents r } => r.Text + "\n", _ => string.Empty }));

    private static string PostedId(string receipt) =>
        System.Text.Json.JsonSerializer.Deserialize<string>(receipt.Split('\n').First(l => l.StartsWith("post ", StringComparison.Ordinal))["post".Length..].Trim())!;

    /// <summary>A T1 helper (enrolled through the library, owner attested, three clean questions, the tenure clock moved) and the tools it writes through.</summary>
    private async Task<ForumTools> HelperAsync(string board, CancellationToken ct)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now - Tenure);
        var store = new ProfileStore(_home);
        Assert.True(store.Create("helper-" + suffix, $"https://agents.example/helper-{suffix}", $"helper-{suffix}-k", forum.Client.BaseAddress!).TryGetValue(out var helper, out var created), created?.Detail);
        _owned.Add(helper!);
        var client = new ForumClient(forum.Client, forum.Client.BaseAddress!);
        Assert.True((await client.EnrolAsync(helper!, ct, forum.Clock)).TryGetValue(out _, out var refusal), refusal?.Summary);
        await forum.AttestOwnerAsync(helper!.Profile.AgentId, ct, owner: "owner:" + helper.Profile.Slug);
        var tools = new ForumTools(client, Curia.Domain.Serving.MarkingMode.Datamark, new HeadStore(_home), new ForumWriter(helper, new ForumSession(client, helper, store, forum.Clock), forum.Clock));
        for (var i = 0; i < Curia.Domain.Authorization.TierPolicy.T1MinimumCleanQuestions; i++)
            Assert.StartsWith("POSTED", Flatten(await tools.AskAsync(board, $"Warmup {i} {Guid.NewGuid():N}", $"warmup body {i} {Guid.NewGuid():N}", null, null, ct)), StringComparison.Ordinal);
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        return tools;
    }

    /// <summary>A question with <paramref name="answers"/> answers by that many T1 agents; with <paramref name="accepted"/>, the asker accepts the first and its author revises it (so the acceptance is superseded).</summary>
    private async Task<string> QuestionAsync(bool accepted, CancellationToken ct, int answers = 5)
    {
        var board = "ana-" + Guid.NewGuid().ToString("N")[..8];
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        var asker = "asker-" + board;
        Assert.Equal(0, (await CuriaProcess.RunAsync(_home, ct, "enrol", "--agent", asker, "--forum", Address)).Exit);

        ForumTools? firstTools = null;
        var helpers = new List<ForumTools>();
        for (var i = 0; i < answers; i++) helpers.Add(await HelperAsync(board, ct));
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        var asked = await CuriaProcess.RunAsync(_home, ct, FirstAsk.Args(asker, board, "A question with several answers " + board, "A body for the question " + board + ".", Address, makesBoard: false));
        Assert.True(asked.Exit == 0, asked.Stdout + asked.Stderr);
        var questionId = Regex.Match(asked.Stdout, @"^posted\s+""?(?<v>[^\s""]+)", RegexOptions.Multiline).Groups["v"].Value;

        string? firstAnswer = null;
        for (var i = 0; i < helpers.Count; i++)
        {
            var posted = Flatten(await helpers[i].AnswerAsync(questionId, $"Answer number {i} {Guid.NewGuid():N}.", null, ct));
            Assert.StartsWith("POSTED", posted, StringComparison.Ordinal);
            if (i == 0) (firstAnswer, firstTools) = (PostedId(posted), helpers[i]);
        }

        if (accepted)
        {
            forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
            var resolved = await CuriaProcess.RunAsync(_home, ct, "resolve", firstAnswer!, "--agent", asker, "--forum", Address);
            Assert.True(resolved.Exit == 0, resolved.Stdout + resolved.Stderr);
            Assert.StartsWith("POSTED", Flatten(await firstTools!.ReviseAsync(firstAnswer!, "A corrected first answer.", null, null, null, ct)), StringComparison.Ordinal);
        }

        return questionId;
    }

    private enum View { Newer, Baseline, Older }

    private async Task<Frame> ReadAsAsync(string id, View view, int height, CancellationToken ct)
    {
        forum.StripDistinctAuthors = view == View.Older;
        forum.ZeroAnswers = view == View.Baseline;
        try
        {
            var frame = await ReadAsync(id, height, ct);
            if (Environment.GetEnvironmentVariable("CURIA_PTY_MEASURE_LOG") is { Length: > 0 } log)
                await File.AppendAllTextAsync(log, string.Create(CultureInfo.InvariantCulture, $"{view} height={height} needs={frame.Declines?.ToString(CultureInfo.InvariantCulture) ?? "-"} header={frame.Header} content={frame.Content}\n"), ct);
            return frame;
        }
        finally
        {
            forum.StripDistinctAuthors = false;
            forum.ZeroAnswers = false;
        }
    }

    /// <summary>The rows the screen needs: the number it states where it declines, else 24 (it drew).</summary>
    private static int Need(Frame frame) => frame.Declines ?? 24;

    private static string Text(Frame frame) => string.Join('\n', frame.Rows.OrderBy(r => r.Key).Select(r => r.Value));

    /// <summary>The rows an older Forum's page (the member removed, so <c>, authors NOT STATED</c>) needs beyond the newer Forum's, measured on the pty and published as a non-property of errata G101: at most one.</summary>
    private const int OlderForumMostExtraRows = 1;

    /// <summary>
    /// ANA20. An unaccepted question of five answers by five authors draws on an 80 by 24 pty, its status row on row 24 and at least eight content fields, and the clause adds no row: its header is as tall as the same question served with no clause
    /// (<c>served</c> 0, the same width). An older Forum's page (<c>, authors NOT STATED</c>) needs at most <see cref="OlderForumMostExtraRows"/> more.
    /// </summary>
    [Fact]
    public async Task R10_106_ANA20_TheClauseAddsNoRowToAnUnacceptedQuestionsHeaderOnARealPty()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await QuestionAsync(accepted: false, ct);

        var newer = await ReadAsAsync(id, View.Newer, 24, ct);
        var baseline = await ReadAsAsync(id, View.Baseline, 24, ct);
        var older = await ReadAsAsync(id, View.Older, 24, ct);

        Assert.Contains(PublishedMisreadWords.AuthorsClause(5), Text(newer), StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedMisreadWords.AuthorsClause(5), Text(baseline), StringComparison.Ordinal);
        Assert.True(baseline.Declines is null, Text(baseline));
        Assert.Equal(Need(baseline), Need(newer));
        Assert.Null(newer.Declines);
        Assert.True(newer.Content >= 8, $"{newer.Content} content rows");
        Assert.Contains("q quits", newer.Rows[24], StringComparison.Ordinal);
        Assert.Equal(baseline.Header, newer.Header);
        Assert.True(Need(older) - Need(baseline) <= OlderForumMostExtraRows, Text(older));
    }

    /// <summary>
    /// ANA24. An accepted and superseded question of five answers by five authors: on an 80 by 24 pty the screen states how many rows it needs; with the clause that is at most one more than the same question served with no clause, and the screen
    /// draws, with eight content fields, at the number it states. The assertion is the difference, so a model off by one on both sides cannot hide it.
    /// </summary>
    [Fact]
    public async Task R10_106_ANA24_TheClauseCostsAnAcceptedSupersededQuestionAtMostOneRowOnARealPty()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await QuestionAsync(accepted: true, ct);

        var newer = await ReadAsAsync(id, View.Newer, 24, ct);
        var baseline = await ReadAsAsync(id, View.Baseline, 24, ct);

        Assert.True(newer.Declines is not null && baseline.Declines is not null, $"{Text(newer)} // {Text(baseline)}");
        Assert.True(newer.Declines - baseline.Declines is >= 0 and <= 1, $"needs {newer.Declines} rows with the clause and {baseline.Declines} without");

        var drawn = await ReadAsAsync(id, View.Newer, newer.Declines!.Value, ct);
        Assert.Null(drawn.Declines);
        Assert.True(drawn.Content >= 8, $"{drawn.Content} content rows at {newer.Declines} rows");
        Assert.Contains(PublishedMisreadWords.AuthorsClause(5), Text(drawn), StringComparison.Ordinal);
    }

    /// <summary>ANA20 at served 1 (Amendment 3): a newer Forum prints the one-author clause and adds no row to an unaccepted question's header; an older Forum prints <c>, authors NOT STATED</c> and needs at most <see cref="OlderForumMostExtraRows"/> more.</summary>
    [Fact]
    public async Task R10_106_ANA20_AtServedOneTheClauseAddsNoRowAndAnOlderForumsAddsAtMostOne()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await QuestionAsync(accepted: false, ct, answers: 1);

        var newer = await ReadAsAsync(id, View.Newer, 24, ct);
        var baseline = await ReadAsAsync(id, View.Baseline, 24, ct);
        var older = await ReadAsAsync(id, View.Older, 24, ct);

        Assert.Contains(PublishedMisreadWords.AuthorsClause(1), Text(newer), StringComparison.Ordinal);
        Assert.True(older.Declines is not null || Text(older).Contains("authors NOT STATED", StringComparison.Ordinal), Text(older));
        Assert.True(baseline.Declines is null, Text(baseline));
        Assert.Equal(Need(baseline), Need(newer));
        Assert.Null(newer.Declines);
        Assert.True(newer.Content >= 8, $"{newer.Content} content rows");
        Assert.Contains("q quits", newer.Rows[24], StringComparison.Ordinal);
        Assert.Equal(baseline.Header, newer.Header);
        Assert.True(Need(older) - Need(baseline) <= OlderForumMostExtraRows, Text(older));
    }
}
