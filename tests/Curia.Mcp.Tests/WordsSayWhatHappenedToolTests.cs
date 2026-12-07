using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// WSAY3m, WSAY3bm, WSAY4m and WSAY6 (errata G96, R10.105, R11.129, register items 406 and 410): the adapter's half of the words. <c>curia_inbox</c>'s first block says the errata's words for each of the four pages of an inbox the
/// Forum did not count and never mentions a cursor on a first page; <c>curia_boards</c>'s first sentence is the errata's; the version is the newest <c>R11.n</c> paragraph's and the catalogue's. Every sentence is read from the errata;
/// written against the unmodified tree, so red is an assertion.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class WordsSayWhatHappenedToolTests : IDisposable
{
    private const string NotCounted = "\"counts_stated\":false,\"unmatched_filters\":[]";
    private const string Counted = "\"counts_stated\":true,\"open_before_exclusions\":5,\"excluded_as_own\":1,\"excluded_as_already_answered\":2,\"unmatched_filters\":[]";

    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-words-").FullName;
    private readonly List<IDisposable> _owned = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private ForumTools Tools(bool identity)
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

    private static string FirstBlock(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    public static TheoryData<string, bool, bool> Pages() => new()
    {
        { "first-listed", false, true },
        { "first-empty", false, false },
        { "continued-listed", true, true },
        { "continued-empty", true, false },
    };

    private static string Span(bool continued, bool listed) => (continued, listed) switch
    {
        (false, true) => PublishedClientWords.InboxFirstListed,
        (false, false) => PublishedClientWords.InboxFirstEmpty,
        (true, true) => PublishedClientWords.InboxContinuedListed,
        _ => PublishedClientWords.InboxContinuedEmpty,
    };

    private async Task<string> AccountAsync(string tail, bool continued, bool listed)
    {
        var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "A question title", Body = "body" };
        _log.ServePost("01INXQUESTION00000000000A1", draft, _log.SignDraft(draft));
        _log.InboxJson = "{\"results\":[" + (listed ? _log.ServedPosts["01INXQUESTION00000000000A1"] : string.Empty) + "],\"next_cursor\":null," + tail + "}";
        var first = FirstBlock(await Tools(identity: true).InboxAsync(null, null, null, continued ? "SOMECURSOR" : null, Ct));
        return first.Split('\n').First(l => l.StartsWith("account", StringComparison.Ordinal));
    }

    private static void Red(string expected, string actual, string output) =>
        Assert.True(string.Equals(expected, actual, StringComparison.Ordinal), $"Expected: {expected}  Actual: {actual}\n--- output ---\n{output}");

    /// <summary>
    /// WSAY3m (item 406, the adapter's half): each of the four pages' account line says the errata's words, and a first page's account line never says <c>cursor</c>. Red on the tree: the first pages say <c>after this cursor</c>,
    /// and the continued pages say what the first pages say.
    /// </summary>
    [Theory]
    [MemberData(nameof(Pages))]
    public async Task WSAY3m_EachPagesAccountSaysItsOwnWords(string label, bool continued, bool listed)
    {
        var account = await AccountAsync(NotCounted, continued, listed);

        Red(
            $"[{label}] the errata's words said: yes; the account line names a cursor: {(continued ? "yes" : "no")}",
            $"[{label}] the errata's words said: {(PublishedClientWords.Says(account, Span(continued, listed)) ? "yes" : "no")}; the account line names a cursor: {(account.Contains("cursor", StringComparison.Ordinal) ? "yes" : "no")}",
            account);
    }

    /// <summary>WSAY3bm (control): the counted page's account line is what it always was, with or without a cursor, and a not-counted empty page never says 0 or "look elsewhere". Green on the tree.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WSAY3bm_TheCountedAccountIsUnchanged_Control(bool continued)
    {
        var counted = await AccountAsync(Counted, continued, listed: true);
        var empty = await AccountAsync(NotCounted, continued, listed: false);

        Red(
            "counted: account   5 open before exclusions, of which 1 yours and 2 already answered by you; 1 listed.; not counted: reads 0: no; says look elsewhere: no",
            $"counted: {counted.Trim()}; not counted: reads 0: {(empty.Contains(" 0 open", StringComparison.Ordinal) ? "yes" : "no")}; says look elsewhere: {(empty.Contains("look elsewhere", StringComparison.Ordinal) ? "yes" : "no")}",
            counted + "\n" + empty);
    }

    /// <summary>WSAY4m (item 410, the adapter's half): <c>curia_boards</c>'s description begins with the errata's first sentence. Red on the tree: <c>begins with the errata's sentence: no</c>.</summary>
    [Fact]
    public void WSAY4m_TheBoardsDescriptionBeginsWithTheErratasSentence()
    {
        var description = ToolCatalogue.Build(Tools(identity: true)).ToDictionary(t => t.ProtocolTool.Name, t => t.ProtocolTool.Description ?? string.Empty, StringComparer.Ordinal)["curia_boards"];
        var sentence = PublishedClientWords.BoardsToolFirstSentence;

        Red("begins with the errata's sentence: yes", $"begins with the errata's sentence: {(PublishedClientWords.Fold(description).StartsWith(PublishedClientWords.Fold(sentence), StringComparison.Ordinal) ? "yes" : "no")}", description);
    }

    /// <summary>
    /// WSAY6 (the version): the newest <c>R11.n</c> paragraph that states a version says the patch release G96 makes (0 . 13 . 1, written as a triple so VER1's fence of version literals holds) and
    /// <c>ToolCatalogue.Version</c> agrees; the hand-written twin is <c>BudgetToolTests</c>'. Red on the tree: the catalogue says the earlier patch.
    /// </summary>
    [Fact]
    public void WSAY6_TheVersionIs0131InTheErrataAndTheCatalogue()
    {
        // G96 made 0.13.1; a later stage moves the version on (G101: 0.13.2), so this holds that the errata and the catalogue agree on a version no earlier than the one G96 made.
        var floor = new Version(0, 13, 1);
        var errata = PublishedReadersLastWords.Version();
        var agree = errata == ToolCatalogue.Version && Version.Parse(errata) >= floor;

        Red($"the errata and the catalogue agree on a version of at least {floor}", agree ? $"the errata and the catalogue agree on a version of at least {floor}" : $"the errata says {errata}; the catalogue says {ToolCatalogue.Version}", string.Empty);
    }
}
