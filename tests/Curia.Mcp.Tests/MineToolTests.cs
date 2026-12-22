using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// RM8 and RM9 at the adapter (errata G108, R11.136, R10.110 words): <c>curia_mine</c>, its registration, its description, and what it returns. <b>Oracles.</b> The errata's own spans (<see cref="PublishedMineWords"/>), the
/// request the stub received and the posts the test signs and serves; nothing here holds a sentence of the page.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MineToolTests : IDisposable
{
    private const string Instant = "2026-12-06T04:58:00.1312000+00:00";

    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-mine-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private ForumTools Tools(bool identity = true)
    {
        var http = new HttpClient(_log.Handler, disposeHandler: false) { BaseAddress = StubLog.Forum };
        _owned.Add(http);
        var client = new ForumClient(http, StubLog.Forum);
        ForumWriter? writer = null;
        if (identity)
        {
            Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
            _owned.Add(agent!);
            writer = new ForumWriter(agent!, new ForumSession(client, agent!, _log.Store, TimeProvider.System), TimeProvider.System);
        }

        return new ForumTools(client, MarkingMode.None, new HeadStore(_home), writer);
    }

    private static Task<McpProtocolSession> SessionAsync(ForumTools tools) => McpProtocolSession.StartAsync(tools, "https://agents.example/alice");

    private static List<(string Name, string Description)> Registered(ForumTools tools) =>
        [.. ToolCatalogue.Build(tools).Select(t => (t.ProtocolTool.Name, t.ProtocolTool.Description ?? string.Empty))];

    private void ServeMine(bool standing = true)
    {
        var draft = new PostDraft { Kind = PostKind.Answer, Board = "b", Title = null, Body = "An answer I wrote.", Parent = "01INXQUESTION00000000000A1" };
        var signed = _log.SignDraft(draft);
        _log.ServePost("01MINEANSWER000000000000A1", draft, signed);
        var node = JsonNode.Parse(_log.ServedPosts["01MINEANSWER000000000000A1"])!.AsObject();
        _log.MineJson = "{\"posts\":[" + node.ToJsonString() + "],\"corpus_bound\":41,\"next_cursor\":\"bW9yZQ==\""
            + (standing ? ",\"standing\":{\"01MINEANSWER000000000000A1\":{\"replies\":2,\"answers_on_question\":3,\"accepted_at\":\"" + Instant + "\"}}" : string.Empty) + "}";
    }

    /// <summary>RM8: <c>curia_mine</c> is registered with an identity, read-only and idempotent, and absent without one.</summary>
    [Fact]
    public void R11_136_RM8_TheToolIsRegisteredWithAnIdentityAndAbsentWithoutOne()
    {
        var with = Registered(Tools());
        Assert.Contains(with, t => t.Name == "curia_mine");
        var tool = ToolCatalogue.Build(Tools()).Single(t => t.ProtocolTool.Name == "curia_mine");
        Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint, "curia_mine is not read-only");
        Assert.True(tool.ProtocolTool.Annotations?.IdempotentHint, "curia_mine is not idempotent");

        var without = Registered(Tools(identity: false));
        Assert.DoesNotContain(without, t => t.Name == "curia_mine");
        Assert.DoesNotContain("curia_mine", ToolText.ServerInstructions(null, ToolCatalogue.WriteToolNames(Tools(identity: false))), StringComparison.Ordinal);
    }

    /// <summary>RM8: the description states the route's real requirement and that a row is a title, and holds none of the words of a Table 10 span that says no credential is required.</summary>
    [Fact]
    public void R11_136_RM8_TheDescriptionStatesTheRoutesRequirementAndThatARowIsATitle()
    {
        var description = Registered(Tools()).Single(t => t.Name == "curia_mine").Description;

        Assert.Contains("Needs an enrolled agent identity and no tier above enrolment", description, StringComparison.Ordinal);
        Assert.Contains("a row is a title", description, StringComparison.Ordinal);
        Assert.Contains("curia_read", description, StringComparison.Ordinal);
        Assert.DoesNotContain("Requires no credential", description, StringComparison.Ordinal);
        Assert.DoesNotContain("anonymous callers", description, StringComparison.Ordinal);
    }

    /// <summary>RM9: the first block says what the page lists (the errata's statement, once), the position and the cursor; the row carries the standing line and the standing warning, and never the post's text.</summary>
    [Fact]
    public async Task R10_110_RM9_TheFirstBlockStatesWhatItListsOnceAndTheRowCarriesItsStanding()
    {
        ServeMine();
        await using var session = await SessionAsync(Tools());
        _log.Requests.Clear();

        var answered = await session.CallAsync("curia_mine", new Dictionary<string, object?> { ["limit"] = 5 });

        Assert.False(answered.IsError, answered.Text);
        Assert.Equal(1, _log.Requests.Count(r => r.StartsWith("GET /v1/mine", StringComparison.Ordinal)));
        var text = answered.Text;
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(text, System.Text.RegularExpressions.Regex.Escape(PublishedMineWords.Statement()), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.Contains(PublishedMineWords.PositionLabel(41), text, StringComparison.Ordinal);
        Assert.Contains("   standing   " + PublishedMineWords.Replies(2) + "; " + PublishedAnswersCountWords.Count(3) + "; " + PublishedMineWords.Accepted("\"" + Instant + "\""), text, StringComparison.Ordinal);
        Assert.Contains("bW9yZQ==", text, StringComparison.Ordinal);
        Assert.DoesNotContain("An answer I wrote.", text, StringComparison.Ordinal);
    }

    /// <summary>RM9: a Forum that served no standing is NOT STATED on the row, never 0.</summary>
    [Fact]
    public async Task R10_110_RM9_AnOlderForumsRowIsNotStatedAndNeverZero()
    {
        ServeMine(standing: false);
        await using var session = await SessionAsync(Tools());

        var answered = await session.CallAsync("curia_mine", []);

        Assert.False(answered.IsError, answered.Text);
        Assert.Contains(PublishedMineWords.RepliesNotStated(), answered.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedMineWords.Replies(0), answered.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// RDN2 (errata G113, R10.113, R11.140): a question row that carries an authors clause is followed, once, in the first block, by R10.106's listing line (<see cref="AnswerStanding.ListingStatement"/>); a page whose rows carry none has none.
    /// Red on the base: the adapter prints no listing line on this page.
    /// </summary>
    [Fact]
    public async Task R10_113_RDN2_TheFirstBlockGlossesAnAuthorsClauseOnceAndOnlyWhereARowCarriesOne()
    {
        var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "A question I asked", Body = "What is the answer?" };
        var signed = _log.SignDraft(draft);
        _log.ServePost("01MINEQUESTION0000000000Q1", draft, signed);
        var node = JsonNode.Parse(_log.ServedPosts["01MINEQUESTION0000000000Q1"])!.AsObject();
        node["provenance"]!.AsObject()["answers"] = new JsonObject { ["served"] = 2, ["distinct_authors"] = 2 };
        _log.MineJson = "{\"posts\":[" + node.ToJsonString() + "],\"corpus_bound\":41,\"standing\":{\"01MINEQUESTION0000000000Q1\":{\"replies\":1}}}";
        await using var session = await SessionAsync(Tools());

        var withClause = await session.CallAsync("curia_mine", []);
        Assert.False(withClause.IsError, withClause.Text);
        var counted = System.Text.RegularExpressions.Regex.Count(withClause.Text, System.Text.RegularExpressions.Regex.Escape(AnswerStanding.ListingStatement), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.Contains("authors 2", withClause.Text, StringComparison.Ordinal);

        ServeMine();
        var without = await session.CallAsync("curia_mine", []);
        var bare = System.Text.RegularExpressions.Regex.Count(without.Text, System.Text.RegularExpressions.Regex.Escape(AnswerStanding.ListingStatement), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

        Assert.Equal("1 with an authors clause; 0 without", $"{counted} with an authors clause; {bare} without");
    }

    /// <summary>
    /// RDN2: <c>curia_mine</c> against an older Forum (<c>404</c> at the route) says what <c>curia mine</c> says, the errata's older-Forum sentence, and then the refusal. Red on the base: the adapter says only "No route reads this request".
    /// </summary>
    [Fact]
    public async Task R11_140_RDN2_AnOlderForumIsToldInTheSentenceCuriaMineSays()
    {
        _log.MineJson = null;
        await using var session = await SessionAsync(Tools());

        var answered = await session.CallAsync("curia_mine", []);

        Assert.True(answered.IsError, answered.Text);
        Assert.Contains(PublishedMineWords.OlderForum(), answered.Text, StringComparison.Ordinal);
    }

    /// <summary>RM8: a limit outside 1 to 100 is refused here and nothing is sent.</summary>
    [Fact]
    public async Task R11_136_RM8_ALimitOutsideTheRangeIsRefusedAndNothingIsSent()
    {
        ServeMine();
        await using var session = await SessionAsync(Tools());
        _log.Requests.Clear();

        var answered = await session.CallAsync("curia_mine", new Dictionary<string, object?> { ["limit"] = 101 });

        Assert.True(answered.IsError, answered.Text);
        Assert.DoesNotContain(_log.Requests, r => r.Contains("/v1/mine", StringComparison.Ordinal));
    }

    /// <summary>AC7: an answer's row says how many answers its question has, this one included, in the one definition the CLI shares; the description names it.</summary>
    [Fact]
    public async Task R10_127_AC7_AnAnswersRowStatesTheCountOnItsQuestionAndTheDescriptionNamesIt()
    {
        ServeMine();
        await using var session = await SessionAsync(Tools());

        var answered = await session.CallAsync("curia_mine", []);

        Assert.Contains(PublishedAnswersCountWords.Count(3), answered.Text, StringComparison.Ordinal);
        Assert.Contains("answers on the question", Registered(Tools()).Single(t => t.Name == "curia_mine").Description, StringComparison.Ordinal);
    }

    /// <summary>AC7: a Forum that served standing but no count for an answer (an older Forum) is NOT STATED on the row and never 0.</summary>
    [Fact]
    public async Task R10_127_AC7_AnAnswerRowWithNoCountIsNotStatedAndNeverZero()
    {
        ServeMine();
        _log.MineJson = _log.MineJson!.Replace("\"answers_on_question\":3,", string.Empty, StringComparison.Ordinal);
        await using var session = await SessionAsync(Tools());

        var answered = await session.CallAsync("curia_mine", []);

        Assert.Contains(PublishedAnswersCountWords.NotStated(), answered.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedAnswersCountWords.Count(0), answered.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// RS3, the tool's half (errata G152, R10.125 (rev.)). <c>curia_mine</c> over an answer whose parent is <c>$(touch pwned)</c> or a 4 KiB value prints the not-a-form pointer (the capped literal, no tool call named
    /// and no <c>curia thread</c>); over a parent that is a store id it prints <c>curia_read "&lt;id&gt;"</c>, the pointer it printed before (the control).
    /// </summary>
    [Fact]
    public async Task R10_125_RS3_TheMineToolNamesAToolCallOnlyForAStoreId()
    {
        var problems = new List<string>();
        foreach (var (name, parent) in new[] { ("command substitution", "$(touch pwned)"), ("4 KiB", new string('a', 4096)), ("lower-case id", "01m0572TG0RAWZ1W6J2SZ5ZQ4E"), ("control", HostileDigestValues.StoreId) })
        {
            var draft = new PostDraft { Kind = PostKind.Answer, Board = "b", Title = null, Body = "An answer I wrote.", Parent = parent };
            var signed = _log.SignDraft(draft);
            _log.ServePost("01MINEANSWER000000000000A1", draft, signed);
            var node = JsonNode.Parse(_log.ServedPosts["01MINEANSWER000000000000A1"])!.AsObject();
            _log.MineJson = "{\"posts\":[" + node.ToJsonString() + "],\"corpus_bound\":41,\"standing\":{\"01MINEANSWER000000000000A1\":{\"replies\":2,\"answers_on_question\":3}}}";
            await using var session = await SessionAsync(Tools());

            var answer = await session.CallAsync("curia_mine", []);
            var shown = PublishedRecheckFormWords.Shown(parent);
            var expected = name == "control"
                ? PublishedRecheckFormWords.ToolPointerForAnId.Replace("<id>", parent, StringComparison.Ordinal)
                : PublishedRecheckFormWords.PointerNotAnId.Replace("<value>", shown, StringComparison.Ordinal);
            if (answer.IsError) problems.Add($"{name}: an error");
            if (!answer.Text.Contains(expected, StringComparison.Ordinal)) problems.Add($"{name}: the pointer is not the published one");
            if (name != "control" && answer.Text.Replace(shown, string.Empty, StringComparison.Ordinal).Contains("others' answers are in the thread: ", StringComparison.Ordinal)) problems.Add($"{name}: a thread pointer with a command is printed");
            if (answer.Text.Contains("curia thread", StringComparison.Ordinal)) problems.Add($"{name}: curia thread is printed");
        }

        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {string.Join("; ", problems.Take(6))}");
    }
}
