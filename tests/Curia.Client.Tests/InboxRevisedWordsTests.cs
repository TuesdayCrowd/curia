using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// X15-10 (amended): the inbox's revised label, its header count and the help sentence, from the errata's words (R10.126 words) and never from the code. <b>Oracles.</b> The errata's spans; the rows the Forum's page lists, with and without
/// a served revision; the number of rows by hand.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InboxRevisedWordsTests : IDisposable
{
    private const string Digest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Digest2 = "sha256:2222222222222222222222222222222222222222222222222222222222222222";
    private readonly StubLog _log = new();

    public void Dispose()
    {
        _log.Dispose();
        GC.SuppressFinalize(this);
    }

    private InboxPage Page(params ImmutableArray<Successor>[] rows)
    {
        var json = new List<string>();
        for (var i = 0; i < rows.Length; i++)
        {
            var id = $"01RVWORDS000000000000000{i}A";
            var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "T" + i, Body = "B" + i };
            _log.ServePost(id, draft, _log.SignDraft(draft), rows[i]);
            json.Add(_log.ServedPosts[id]);
        }

        var parsed = JsonReader.Parse(Encoding.UTF8.GetBytes("{\"results\":[" + string.Join(",", json) + "]}"), ClientJson.Limits);
        Assert.True(parsed.TryGetValue(out var value, out var error), error?.Type);
        Assert.True(ForumDocuments.ReadInbox(value!).TryGetValue(out var page, out var readError), readError?.Type);
        return page!;
    }

    private static ImmutableArray<Successor> Served(string id) => [new Successor(Digest, id)];

    /// <summary>The row sentence is the errata's, with the read command and each served revision's id; a fork names each; no served revision labels nothing.</summary>
    [Fact]
    public void X15_10_TheRowSaysRevisedAndWhereTheRevisionIs()
    {
        var page = Page(Served("01REVISION0000000000000R1"), [new Successor(Digest, "01REVISION0000000000000R1"), new Successor(Digest2, "01REVISION0000000000000R2")], [], [new Successor(Digest2, null)], default);

        var template = PublishedInboxRevisedWords.RevisedRow();
        Assert.Equal(template.Replace("<read>", "curia read 01REVISION0000000000000R1", StringComparison.Ordinal), InboxWording.RevisedRow(page.Results[0], id => "curia read " + id)!.Value.Text);
        Assert.Equal(template.Replace("<read>", "curia read 01REVISION0000000000000R1, curia read 01REVISION0000000000000R2", StringComparison.Ordinal), InboxWording.RevisedRow(page.Results[1], id => "curia read " + id)!.Value.Text);
        Assert.Null(InboxWording.RevisedRow(page.Results[2], id => "curia read " + id));
        Assert.Null(InboxWording.RevisedRow(page.Results[3], id => "curia read " + id));
        Assert.Null(InboxWording.RevisedRow(page.Results[4], id => "curia read " + id));
    }

    /// <summary>The header counts the rows the page marks (two of five here), and is absent at none.</summary>
    [Fact]
    public void X15_10_TheHeaderIsTheNumberOfMarkedRows()
    {
        var two = Page(Served("01REVISION0000000000000R1"), [], Served("01REVISION0000000000000R2"), [new Successor(Digest2, null)], default);
        Assert.Equal(PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "2", StringComparison.Ordinal), InboxWording.RevisedHeader(two)!.Value.Text);

        Assert.Null(InboxWording.RevisedHeader(Page([], [new Successor(Digest2, null)], default)));
        Assert.Null(InboxWording.RevisedHeader(Page()));
    }

    /// <summary><c>curia inbox --help</c> carries the listing statement, read from the errata.</summary>
    [Fact]
    public void X15_10_TheHelpCarriesTheListingStatement()
    {
        var help = string.Join(' ', Help.For("inbox")!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(PublishedInboxRevisedWords.ListingStatement(), help, StringComparison.Ordinal);
    }
}
