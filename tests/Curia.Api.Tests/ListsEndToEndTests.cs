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
/// LST1 and LST2 (errata G118, R10.118, R11.145) against a real Forum on a real socket, through the shipped <c>curia</c> binary. <b>Oracles.</b> The titles the test gave its questions, the order and hand count of the posts it
/// made, and the <c>events</c> table by SQL (the revisions whose signed <c>prev</c> is a post's digest, the acceptance row): neither the titled index's code nor the default line's.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class ListsEndToEndTests(KestrelForumFixture forum) : IClassFixture<KestrelForumFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-lists-e2e-").FullName;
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
        var board = "g118-" + Guid.NewGuid().ToString("N")[..8];
        for (var i = 0; i < TierPolicy.T1MinimumCleanQuestions; i++)
            await tools.AskAsync(board, $"Warmup {i} {Guid.NewGuid():N}", $"warmup body {i} {Guid.NewGuid():N}", null, null, Ct);
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        return (answerer, tools, board);
    }

    [GeneratedRegex(@"^""(?<id>[^""]+)""   score \d+ µ   ""V\d""(?<rest>.*)$", RegexOptions.Multiline)]
    private static partial Regex HitLine();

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
    /// LST1. A reader who has asked and answered nothing runs <c>curia inbox</c> over two open questions with distinct titles: the default form's lines are the base's lines (id, author, <c>answers N served</c>) and its banner is
    /// followed by the errata's sentence saying the lines carry no titles; <c>--titles</c> exits 0 and prints each question's title (the test's own, <c>--marking none</c>) with the count the Forum serves, and no
    /// <c>"id"   "author"</c> line. Red on the base: <c>--titles</c> is an unknown flag.
    /// </summary>
    [Fact]
    public async Task R10_118_LST1_TheInboxIsReadByTitleAndTheDefaultFormSaysItCarriesNone()
    {
        var (_, answererTools, board) = await AnswererAsync("lst1-answerer");
        var asker = ToolsFor(await EnrolAsync("lst1-asker"));
        var t1 = $"Which finch builds nests in {Guid.NewGuid():N}";
        var t2 = $"Why do ponds freeze {Guid.NewGuid():N}";
        var answered = PostIdFrom(Flatten(await asker.AskAsync(board, t1, "A question about a finch.", null, null, Ct)));
        var open = PostIdFrom(Flatten(await asker.AskAsync(board, t2, "A question about a pond.", null, null, Ct)));
        PostIdFrom(Flatten(await answererTools.AnswerAsync(answered, "A goldfinch.", null, Ct)));
        await EnrolAsync("lst1-reader");

        var plain = await CuriaProcess.RunAsync(_home, Ct, "inbox", "--agent", "lst1-reader", "--board", board, "--forum", Address);
        Assert.True(plain.Exit == 0, plain.Stdout + plain.Stderr);
        var lines = plain.Stdout.Split('\n');
        Assert.Contains(lines, l => l.StartsWith("\"" + answered + "\"   \"", StringComparison.Ordinal) && l.Contains("answers 1 served", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("\"" + open + "\"   \"", StringComparison.Ordinal) && l.Contains("answers 0 served", StringComparison.Ordinal));
        Assert.Contains(PublishedLists.InboxTitlesHint(), plain.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(plain.Stdout, Regex.Escape(PublishedLists.InboxTitlesHint()), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain(t1, plain.Stdout, StringComparison.Ordinal);

        var titled = await CuriaProcess.RunAsync(_home, Ct, "inbox", "--agent", "lst1-reader", "--board", board, "--marking", "none", "--titles", "--forum", Address);
        Assert.True(titled.Exit == 0, titled.Stdout + titled.Stderr);
        Assert.Contains(t1, titled.Stdout, StringComparison.Ordinal);
        Assert.Contains(t2, titled.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedLists.InboxTitlesHint(), titled.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(titled.Stdout.Split('\n'), l => l.StartsWith("\"" + open + "\"   \"", StringComparison.Ordinal));
        Assert.Contains("signature verified", titled.Stdout, StringComparison.Ordinal);
        Assert.Contains("answers 1 served", titled.Stdout, StringComparison.Ordinal);
        Assert.Contains("answers 0 served", titled.Stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// LST2. A thread with a question the asker accepted an answer of, the answerer's revision of that answer, a second, plain answer and a plain question: <c>curia search</c>'s default hit line says <c>accepted</c> and
    /// <c>superseded by 1 revision(s)</c> exactly where the log does (the oracle: SQL for the acceptance row and the revisions whose signed <c>prev</c> is the post's digest), says neither for a plain hit and leaves that line
    /// as it was; and each default line's clauses agree with the same hit's titled rows. Red on the base: no clause on any line.
    /// </summary>
    [Fact]
    public async Task R10_118_LST2_ADefaultHitLineSaysAcceptedAndSupersededWhereTheLogDoes()
    {
        var (_, answererTools, board) = await AnswererAsync("lst2-answerer");
        var askerTools = ToolsFor(await EnrolAsync("lst2-asker"));
        var term = "zq" + Guid.NewGuid().ToString("N")[..10];
        var question = PostIdFrom(Flatten(await askerTools.AskAsync(board, $"How is {term} settled", $"A question about {term}.", null, null, Ct)));
        var plainQuestion = PostIdFrom(Flatten(await askerTools.AskAsync(board, $"Where does {term} live", $"Another question about {term}.", null, null, Ct)));
        var accepted = PostIdFrom(Flatten(await answererTools.AnswerAsync(question, $"The first way to settle {term}.", null, Ct)));
        var plain = PostIdFrom(Flatten(await answererTools.AnswerAsync(question, $"The second way to settle {term}.", null, Ct)));
        Assert.False((await askerTools.ResolveAsync(accepted, Ct)).IsError ?? false);
        PostIdFrom(Flatten(await answererTools.ReviseAsync(accepted, $"A better first way to settle {term}.", null, null, null, Ct)));

        var search = await CuriaProcess.RunAsync(_home, Ct, "search", term, "--board", board, "--limit", "20", "--forum", Address);
        Assert.True(search.Exit == 0, search.Stdout + search.Stderr);
        var hits = HitLine().Matches(search.Stdout).ToDictionary(m => m.Groups["id"].Value, m => m.Groups["rest"].Value, StringComparer.Ordinal);

        var problems = new List<string>();
        foreach (var id in new[] { question, plainQuestion, accepted, plain })
        {
            if (!hits.TryGetValue(id, out var rest)) { problems.Add($"{id}: not listed"); continue; }

            var digest = await ScalarAsync("SELECT payload->>'digest' FROM events WHERE event_type = 'post.accepted' AND payload->>'post_id' = @id", id);
            var revisions = int.Parse(await ScalarAsync("SELECT count(*) FROM events WHERE event_type = 'post.accepted' AND payload->>'kind' = 'revision' AND ((payload->>'canonical')::jsonb)->>'prev' = @id", digest), CultureInfo.InvariantCulture);
            var acceptedByLog = await ScalarAsync("SELECT count(*) FROM events WHERE event_type = 'answer.accepted' AND payload->>'answer_id' = @id", id) != "0";

            var segments = rest.Split("   ", StringSplitOptions.RemoveEmptyEntries);
            if (segments.Contains(PublishedLists.HitAccepted()) != acceptedByLog) problems.Add($"{id}: accepted clause {(acceptedByLog ? "missing" : "present")}: {rest}");
            var superseded = segments.Where(s => s.StartsWith("superseded by", StringComparison.Ordinal)).ToArray();
            if (revisions == 0 && superseded.Length != 0) problems.Add($"{id}: a superseded clause with no revision: {rest}");
            if (revisions > 0 && (superseded.Length != 1 || superseded[0] != PublishedLists.HitSuperseded(revisions))) problems.Add($"{id}: expected \"{PublishedLists.HitSuperseded(revisions)}\" in {rest}");
        }

        // A plain hit's line is what it was: no clause between the level and the channel's mark.
        Assert.Matches(@"^(   answers \d+ served(; authors \d+)?)?   matched by [a-z ]+$", hits[plain]);

        // The titled form agrees: it states an acceptance and a supersession for the same posts and for no other.
        var titled = await CuriaProcess.RunAsync(_home, Ct, "search", term, "--board", board, "--limit", "20", "--titles", "--forum", Address);
        Assert.True(titled.Exit == 0, titled.Stdout + titled.Stderr);
        foreach (var block in Regex.Split(titled.Stdout, @"(?m)^#\d+ post ").Skip(1))
        {
            var id = Regex.Match(block, "^\"([^\"]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
            if (!hits.TryGetValue(id, out var rest)) continue;
            var defaultAccepted = rest.Contains("   " + PublishedLists.HitAccepted(), StringComparison.Ordinal);
            var defaultSuperseded = rest.Contains("   superseded by", StringComparison.Ordinal);
            var titledAccepted = block.Contains("accepted by the thread's asker", StringComparison.Ordinal);
            var titledSuperseded = Regex.IsMatch(block, @"(?m)^\s+superseded by ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            if (id == accepted && !(defaultAccepted == titledAccepted && defaultSuperseded == titledSuperseded)) problems.Add($"{id}: the two forms disagree");
            if (id == plain && (defaultAccepted || defaultSuperseded || titledAccepted || titledSuperseded)) problems.Add($"{id}: a plain answer is stated accepted or superseded");
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems) + "\n" + search.Stdout);
    }
}
