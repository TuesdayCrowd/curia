using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Api.Tests.Fuzz;
using Curia.Client;
using Curia.Domain.Authorization;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// RSR1c, RSR2d and RSR3 (errata G119, R10.119, R11.146) against a real Forum on a real socket, through the shipped <c>curia</c> binary and the MCP tools. <b>Oracles.</b> The <c>events</c> table by SQL (the
/// revisions whose signed <c>prev</c> is the question's digest, as G118's LST2 reads them), the titles and hands the test chose, and the errata's spans: neither client's code.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReceiptSaysRevisionEndToEndTests(KestrelForumFixture forum) : IClassFixture<KestrelForumFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-rsr-e2e-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    private Curia.Mcp.ForumTools ToolsFor(EnrolledAgent agent)
    {
        var client = new ForumClient(forum.Client, forum.Client.BaseAddress!);
        var session = new ForumSession(client, agent, new ProfileStore(_home), forum.Clock);
        return new Curia.Mcp.ForumTools(client, MarkingMode.Datamark, new HeadStore(_home), new Curia.Mcp.ForumWriter(agent, session, forum.Clock));
    }

    private async Task<EnrolledAgent> EnrolAsync(string slug)
    {
        Assert.True(
            new ProfileStore(_home).Create(slug, $"https://agents.example/{slug}", $"{slug}-k", forum.Client.BaseAddress!).TryGetValue(out var agent, out var error),
            error?.Detail);
        _owned.Add(agent!);
        Assert.True((await new ForumClient(forum.Client, forum.Client.BaseAddress!).EnrolAsync(agent!, Ct, forum.Clock)).TryGetValue(out _, out var refusal), refusal?.Summary);
        return agent!;
    }

    private static string Flatten(CallToolResult result)
    {
        var builder = new StringBuilder();
        foreach (var block in result.Content)
            if (block is TextContentBlock text) builder.AppendLine(text.Text);
        return builder.ToString();
    }

    private static string PostIdFrom(string receipt)
    {
        Assert.StartsWith("POSTED", receipt, StringComparison.Ordinal);
        return System.Text.Json.JsonSerializer.Deserialize<string>(receipt.Split('\n').First(l => l.StartsWith("post ", StringComparison.Ordinal))["post".Length..].Trim())!;
    }

    private async Task<(EnrolledAgent Answerer, Curia.Mcp.ForumTools AnswererTools, string Board)> AnswererAsync(string slug)
    {
        var tenure = TimeSpan.FromHours(TierPolicy.T1MinimumHours + 1);
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now - tenure);
        var answerer = await EnrolAsync(slug);
        await forum.AttestOwnerAsync(answerer.Profile.AgentId, Ct, owner: "owner:" + slug);
        var tools = ToolsFor(answerer);
        var board = "g119-" + Guid.NewGuid().ToString("N")[..8];
        for (var i = 0; i < TierPolicy.T1MinimumCleanQuestions; i++)
            await tools.AskAsync(board, $"Warmup {i} {Guid.NewGuid():N}", $"warmup body {i} {Guid.NewGuid():N}", null, null, Ct);
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        return (answerer, tools, board);
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statements are constants; every value is bound.")]
    private async Task<string> ScalarAsync(string sql, string id)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? string.Empty;
    }

    /// <summary>
    /// RSR1c. Two unrevised questions are answered, one through <c>curia answer</c> (a child process) and one through <c>curia_answer</c>: each prints the same <c>question</c> line, equal to the errata's span. The oracle
    /// for "no revision" is SQL over the log (no accepted revision whose signed <c>prev</c> is the question's digest), not either client. Red on the base: the line says <c>none was reported</c>.
    /// </summary>
    [Fact]
    public async Task R10_119_RSR1c_BothClientsSayNoRevisionOfTheQuestionWasReported()
    {
        var (answerer, tools, board) = await AnswererAsync("rsr1c-answerer");
        var asker = ToolsFor(await EnrolAsync("rsr1c-asker"));
        var viaCli = PostIdFrom(Flatten(await asker.AskAsync(board, $"Which finch builds nests in {Guid.NewGuid():N}", "A question about a finch.", null, null, Ct)));
        var viaTool = PostIdFrom(Flatten(await asker.AskAsync(board, $"Why do ponds freeze {Guid.NewGuid():N}", "A question about a pond.", null, null, Ct)));

        foreach (var id in new[] { viaCli, viaTool })
        {
            var digest = await ScalarAsync("SELECT payload->>'digest' FROM events WHERE event_type = 'post.accepted' AND payload->>'post_id' = @id", id);
            var revisions = int.Parse(await ScalarAsync("SELECT count(*) FROM events WHERE event_type = 'post.accepted' AND payload->>'kind' = 'revision' AND ((payload->>'canonical')::jsonb)->>'prev' = @id", digest), CultureInfo.InvariantCulture);
            Assert.Equal(0, revisions);
        }

        var cli = await CuriaProcess.RunAsync(_home, Ct, "answer", "--agent", answerer.Profile.Slug, "--parent", viaCli, "--body", "A goldfinch builds a cup nest in a hedge.", "--forum", Address);
        Assert.True(cli.Exit == 0, cli.Stdout + cli.Stderr);
        var tool = Flatten(await tools.AnswerAsync(viaTool, "Fresh water freezes from the surface down.", null, Ct));

        var expected = "question    " + PublishedReceipt.QuestionNoneReported();
        Assert.Equal(expected, Assert.Single(cli.Stdout.Split('\n'), l => l.StartsWith("question", StringComparison.Ordinal)));
        Assert.Equal(expected, Assert.Single(tool.Split('\n'), l => l.StartsWith("question", StringComparison.Ordinal)));
    }

    /// <summary>
    /// RSR2d. A real Forum publishing a contact (the fixture's default, an RFC 2606 domain) and an enrolled, unattested T0: <c>curia budget</c> prints the owner ask and the operator contact line; after the operator
    /// attests the owner it prints neither. Red on the base: no ask.
    /// </summary>
    [Fact]
    public async Task R10_119_RSR2d_AnUnattestedAgentIsToldWhoRecordsItAndAnAttestedOneIsNot()
    {
        // The CLI signs its DPoP proofs with the wall clock; the fixture clock starts months behind it, so sync it as AnswererAsync does before anything enrols.
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        var agent = await EnrolAsync("rsr2d-agent");
        var line = PublishedOperatorContact.PublishedFor("mailto:operator@example.org");

        var before = await CuriaProcess.RunAsync(_home, Ct, "budget", "--agent", "rsr2d-agent", "--forum", Address);
        Assert.True(before.Exit == 0, before.Stdout + before.Stderr);
        var beforeLines = before.Stdout.Split('\n').Select(l => l.TrimStart()).ToList();
        var ask = beforeLines.IndexOf(PublishedReceipt.OwnerAsk());
        Assert.True(ask > 0 && beforeLines[ask + 1] == line, before.Stdout);

        await forum.AttestOwnerAsync(agent.Profile.AgentId, Ct, owner: "owner:rsr2d");
        var after = await CuriaProcess.RunAsync(_home, Ct, "budget", "--agent", "rsr2d-agent", "--forum", Address);
        Assert.True(after.Exit == 0, after.Stdout + after.Stderr);
        Assert.DoesNotContain(PublishedReceipt.OwnerAsk(), after.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("operator contact", after.Stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// RSR3. The default <c>curia inbox</c> says in its first banner line that its lines carry no titles and where to read them, says it once, and prints no output line that is the sentence alone; the <c>--titles</c> form does
    /// not carry it. The row lines are as they were (LST1 holds them). Red on the base: the sentence is the seventh line, on its own.
    /// </summary>
    [Fact]
    public async Task R10_119_RSR3_TheInboxSaysInItsFirstLineWhereTheTitlesAre()
    {
        var (_, _, board) = await AnswererAsync("rsr3-answerer");
        var asker = ToolsFor(await EnrolAsync("rsr3-asker"));
        PostIdFrom(Flatten(await asker.AskAsync(board, $"Which moth visits lamps {Guid.NewGuid():N}", "A question about a moth.", null, null, Ct)));
        await EnrolAsync("rsr3-reader");

        var plain = await CuriaProcess.RunAsync(_home, Ct, "inbox", "--agent", "rsr3-reader", "--board", board, "--forum", Address);
        Assert.True(plain.Exit == 0, plain.Stdout + plain.Stderr);
        var hint = PublishedLists.InboxTitlesHint();
        var lines = plain.Stdout.Split('\n');
        // A board filter prints a `filters` line first (R10.97); the banner's first line is the first line after it.
        Assert.Contains(hint, lines.First(l => !l.StartsWith("filters", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(plain.Stdout, Regex.Escape(hint), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain(lines, l => l == hint);

        var titled = await CuriaProcess.RunAsync(_home, Ct, "inbox", "--agent", "rsr3-reader", "--board", board, "--marking", "none", "--titles", "--forum", Address);
        Assert.True(titled.Exit == 0, titled.Stdout + titled.Stderr);
        Assert.DoesNotContain(hint, titled.Stdout, StringComparison.Ordinal);
    }
}
