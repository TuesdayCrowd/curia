using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G135 (R10.128 words; probes WAT12 and WAT13, the adapter's leg): the first block of <c>curia_inbox</c> names the tool that answers and says (errata G165) answering needs no tier above T0, and glosses
/// "open before exclusions", from the errata's published template.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class InboxAnsweringWordsToolTests : IDisposable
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

    [Fact]
    public async Task WAT12_TheFirstBlockHoldsTheErratasAnsweringClauseAndGloss()
    {
        _log.InboxJson = "{\"results\":[],\"next_cursor\":null,\"counts_stated\":true,\"open_before_exclusions\":0,\"excluded_as_own\":0,\"excluded_as_already_answered\":0,\"unmatched_filters\":[]}";
        var first = FirstBlock(await Tools(identity: true).InboxAsync(null, null, null, null, Ct));

        Assert.Contains(PublishedWordsAfter15.Answering("call curia_answer with parentPostId set to that question's id and a body"), first, StringComparison.Ordinal);
        Assert.Contains(PublishedWordsAfter15.ExclusionsGloss(), first, StringComparison.Ordinal);
        Assert.Contains("Answering needs no tier above T0", first, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedWordsAfter15.TierSentence("T1"), first, StringComparison.Ordinal);
    }

    /// <summary>ITW3 (errata G138): the first block prints its <c>answering</c> and <c>terms</c> lines from the one definition every form prints (<c>InboxWording.Answering(Tool)</c>), each once, and they are the errata's words.</summary>
    [Fact]
    public async Task ITW3_TheFirstBlockPrintsTheToolFormsTwoLinesOnce()
    {
        _log.InboxJson = "{\"results\":[],\"next_cursor\":null,\"counts_stated\":true,\"open_before_exclusions\":0,\"excluded_as_own\":0,\"excluded_as_already_answered\":0,\"unmatched_filters\":[]}";
        var first = FirstBlock(await Tools(identity: true).InboxAsync(null, null, null, null, Ct));

        var lines = InboxWording.Answering(InboxForm.Tool, null, InboxWording.ToolCheckCommand);

        // Errata G141 (R10.134 words, SW21): the clause is followed by the tier check, the tool's own command.
        var check = PublishedSweepWords.TierCheck.Replace("<check command>", "call curia_budget", StringComparison.Ordinal);
        Assert.Equal([PublishedWordsAfter15.Answering("call curia_answer with parentPostId set to that question's id and a body") + " " + check, PublishedWordsAfter15.ExclusionsGloss()], lines);
        foreach (var line in lines)
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(first, System.Text.RegularExpressions.Regex.Escape(line), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
    }
}
