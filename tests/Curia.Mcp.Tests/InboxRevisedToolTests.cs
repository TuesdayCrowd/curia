using System.Diagnostics.CodeAnalysis;
using System.Collections.Immutable;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// X15-10 (amended): <c>curia_inbox</c> labels a question that has a served revision and counts the labelled rows in its first block, from the errata's words (R10.126 words) and never from the code. <b>Oracles.</b> The errata's
/// spans, the posts the stub serves with and without a <c>superseded_by</c>, and the rows the tool returns. Falsified by dropping the label, by labelling a row with no served revision, and by a header count the rows do not hold.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InboxRevisedToolTests : IDisposable
{
    private const string Revised = "01RVQUESTION00000000000A1";
    private const string Plain = "01RVQUESTION00000000000A2";
    private const string DigestOnly = "01RVQUESTION00000000000A3";
    private const string Revision = "01RVREVISION00000000000R1";
    private const string Digest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Digest2 = "sha256:2222222222222222222222222222222222222222222222222222222222222222";

    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-inboxrev-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private ForumTools Tools()
    {
        var http = new HttpClient(_log.Handler, disposeHandler: false) { BaseAddress = StubLog.Forum };
        _owned.Add(http);
        var client = new ForumClient(http, StubLog.Forum);
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        var writer = new ForumWriter(agent!, new ForumSession(client, agent!, _log.Store, TimeProvider.System), TimeProvider.System);
        return new ForumTools(client, MarkingMode.None, new HeadStore(_home), writer);
    }

    private void Serve(params (string Id, ImmutableArray<Successor> Superseded)[] rows)
    {
        foreach (var (id, superseded) in rows)
        {
            var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "Title of " + id, Body = "Body of " + id };
            _log.ServePost(id, draft, _log.SignDraft(draft), superseded);
        }

        _log.InboxJson = "{\"results\":[" + string.Join(",", rows.Select(r => _log.ServedPosts[r.Id])) + "],\"next_cursor\":null,\"open_before_exclusions\":" + rows.Length + ",\"excluded_as_own\":0,\"excluded_as_already_answered\":0}";
    }

    private async Task<McpAnswer> InboxAsync()
    {
        await using var session = await McpProtocolSession.StartAsync(Tools(), "https://agents.example/alice");
        return await session.CallAsync("curia_inbox", new Dictionary<string, object?>());
    }

    /// <summary>The row of a question with a served revision carries the errata's sentence with the revision's id and <c>curia_read</c>; a row with no revision, or one listed by digest alone, carries none.</summary>
    [Fact]
    public async Task X15_10_ARowWithAServedRevisionSaysSoAndOthersSayNothing()
    {
        Serve((Revised, [new Successor(Digest, Revision)]), (Plain, []), (DigestOnly, [new Successor(Digest2, null)]));

        var answer = await InboxAsync();

        var expected = PublishedInboxRevisedWords.RevisedRow().Replace("<read>", $"curia_read \"{Revision}\"", StringComparison.Ordinal);
        Assert.Contains(expected, answer.Blocks[1], StringComparison.Ordinal);
        Assert.DoesNotContain("revised:", answer.Blocks[2], StringComparison.Ordinal);
        Assert.DoesNotContain("revised:", answer.Blocks[3], StringComparison.Ordinal);
    }

    /// <summary>The first block counts the labelled rows of the page, and says nothing where there are none.</summary>
    [Fact]
    public async Task X15_10_TheHeaderCountsTheRowsTheyMark()
    {
        Serve((Revised, [new Successor(Digest, Revision)]), (Plain, []), (DigestOnly, [new Successor(Digest2, null)]));
        var marked = await InboxAsync();
        Assert.Contains(PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "1", StringComparison.Ordinal), marked.Blocks[0], StringComparison.Ordinal);

        Serve((Plain, []), (DigestOnly, [new Successor(Digest2, null)]));
        var none = await InboxAsync();
        Assert.DoesNotContain("Revised among these rows", none.Blocks[0], StringComparison.Ordinal);
    }

    /// <summary>The tool's description carries the listing statement, read from the errata.</summary>
    [Fact]
    public async Task X15_10_TheDescriptionCarriesTheListingStatement()
    {
        await using var session = await McpProtocolSession.StartAsync(Tools(), "https://agents.example/alice");
        var tool = (await session.ListAsync()).Single(t => t.Name == "curia_inbox");
        Assert.Contains(PublishedInboxRevisedWords.ListingStatement(), tool.Description, StringComparison.Ordinal);
    }
}
