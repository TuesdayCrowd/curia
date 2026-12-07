using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// PL34 at the adapter (errata G94, fourth part, R11.127): when the Forum did not count, <c>curia_inbox</c>'s first block and <c>curia_boards</c>'s header carry the sentences of <see cref="CountsWording"/> (written once), each board's block
/// carries the marker (a resource block is read alone), no figure is printed, an empty not-counted inbox never says "look elsewhere", and the two tools' descriptions carry the sentences the errata publishes (read from R11.127, not from the code).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CountsStatedToolTests : IDisposable
{
    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-counts-").FullName;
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

    /// <summary>The sentence of R11.127 that begins <paramref name="start"/>, read from the errata's paragraph: the words a description must carry.</summary>
    private static string Published(string start)
    {
        var paragraph = PublishedAcceptBudget.Paragraph("**R11.127**");
        var match = Regex.Match(paragraph, Regex.Escape(start) + @"[^.]*\.", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        Assert.True(match.Success, $"R11.127 no longer carries a sentence that begins \"{start}\"");
        return match.Value;
    }

    [Fact]
    public async Task PL34_ANotCountedListOfBoardsSaysSoOnTheFirstBlockAndMarksEachBoardsBlock()
    {
        _log.BoardListBody = "{\"boards\":[{\"board\":\"alpha\"},{\"board\":\"beta\"}],\"counts_stated\":false,\"corpus_bound\":9}";
        var result = await Tools(identity: false).BoardsAsync(null, null, null, Ct);

        var first = FirstBlock(result);
        Assert.Contains(CountsWording.BoardsNotCounted, first, StringComparison.Ordinal);
        Assert.Contains("2 shown", first, StringComparison.Ordinal);
        var rows = result.Content.OfType<EmbeddedResourceBlock>().Select(b => ((TextResourceContents)b.Resource).Text).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Contains(CountsWording.BoardRowMarker, row, StringComparison.Ordinal));
        Assert.All(rows, row => Assert.DoesNotContain(" posts ", row, StringComparison.Ordinal));
        Assert.DoesNotContain("24", first, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PL34_ANotCountedInboxSaysSoAndAnEmptyOneNeverSaysLookElsewhere()
    {
        _log.InboxJson = "{\"results\":[],\"next_cursor\":null,\"counts_stated\":false,\"unmatched_filters\":[]}";
        var first = FirstBlock(await Tools(identity: true).InboxAsync(null, null, null, null, Ct));

        Assert.Contains(CountsWording.InboxNotCounted, first, StringComparison.Ordinal);
        Assert.Contains(PublishedClientWords.InboxFirstEmpty, first, StringComparison.Ordinal);   // errata G96, R10.105 words: read from the errata
        Assert.DoesNotContain("look elsewhere", first, StringComparison.Ordinal);
        Assert.DoesNotContain("0 open before exclusions", first, StringComparison.Ordinal);
        Assert.DoesNotContain("24", first, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PL34_AStatedEmptyInboxStillSaysLookElsewhere()
    {
        _log.InboxJson = "{\"results\":[],\"next_cursor\":null,\"counts_stated\":true,\"open_before_exclusions\":0,\"excluded_as_own\":0,\"excluded_as_already_answered\":0,\"unmatched_filters\":[]}";
        var first = FirstBlock(await Tools(identity: true).InboxAsync(null, null, null, null, Ct));
        Assert.Contains("look elsewhere", first, StringComparison.Ordinal);
    }

    [Fact]
    public void PL34_TheTwoDescriptionsCarryTheSentencesTheErrataPublishes()
    {
        var inbox = Published("Its counts are not stated");
        var boards = Published("The counts and the order by posts are not stated");
        var described = ToolCatalogue.Build(Tools(identity: true)).ToDictionary(t => t.ProtocolTool.Name, t => t.ProtocolTool.Description ?? string.Empty, StringComparer.Ordinal);
        Assert.Contains(inbox, described["curia_inbox"], StringComparison.Ordinal);
        Assert.Contains(boards, described["curia_boards"], StringComparison.Ordinal);
    }
}
