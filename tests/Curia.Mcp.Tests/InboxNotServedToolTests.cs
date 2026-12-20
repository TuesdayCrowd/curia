using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G142 (R10.135, R11.163): <c>curia_inbox</c> says, in the row's own block, that a question's newest revision is not served, counts such rows in a line of its own in the first block, and ends a revised row with the branch
/// clause where another branch of its chain is unserved. The expected texts are the errata's spans (<see cref="PublishedNotServedWords"/>, <see cref="PublishedInboxRevisedWords"/>, <see cref="PublishedSweepWords"/>), the ids the
/// Forum's own lists, three posts deep or a fork. The F-404 and F-digest shapes are probed here on the tool form, which the sweep's tests never read.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InboxNotServedToolTests : IDisposable
{
    private const string Digest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Asked = "01NSTQUESTION0000000000A1";
    private const string Other = "01NSTQUESTION0000000000A2";
    private const string Unrevised = "01NSTQUESTION0000000000A3";
    private const string R1 = "01NSTREVISION00000000000R1";
    private const string R2 = "01NSTREVISION00000000000R2";
    private const string R1A = "01NSTREVISION0000000000R1A";
    private const string R1B = "01NSTREVISION0000000000R1B";
    private const string R2A = "01NSTREVISION0000000000R2A";
    private const string R2B = "01NSTREVISION0000000000R2B";

    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-inboxns-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static ImmutableArray<Successor> Served(params string[] ids) => [.. ids.Select(id => new Successor(Digest, id))];

    private static readonly ImmutableArray<Successor> DigestOnly = [new Successor(Digest, null)];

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

    private void ServeRevision(string id, ImmutableArray<Successor> superseded)
    {
        var draft = new PostDraft { Kind = PostKind.Revision, Board = "b", Parent = Asked, Prev = Digest, Body = "Body of " + id };
        _log.ServePost(id, draft, _log.SignDraft(draft), superseded);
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

    private static string Read(string id) => $"curia_read \"{id}\"";

    private static string[] Lines(string block) => block.Split('\n');

    /// <summary>Whether a whole line of <paramref name="block"/>, trimmed, is <paramref name="row"/>: a row with anything added after it is not that row.</summary>
    private static bool HasLine(string block, string row) => Lines(block).Any(l => l.Trim() == row);

    private static string NotServedRow(string id) => PublishedNotServedWords.NotServedRow;

    /// <summary>NST1: a question whose chain ends at a revision the Forum does not serve (three deep, then a fork) carries the errata's row in its own block, and no revised label.</summary>
    [Fact]
    public async Task R10_135_NST1_ANotServedRowIsInItsOwnBlockAndNotInTheFirstOne()
    {
        ServeRevision(R1, Served(R2));
        _log.RefusedPosts[R2] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        Serve((Asked, Served(R1)), (Other, DigestOnly), (Unrevised, []));

        var answer = await InboxAsync();

        Assert.False(answer.IsError);
        Assert.True(HasLine(answer.Blocks[1], NotServedRow(Asked)));
        Assert.True(HasLine(answer.Blocks[2], NotServedRow(Other)));
        Assert.DoesNotContain("newest revision NOT SERVED", answer.Blocks[3], StringComparison.Ordinal);
        Assert.DoesNotContain("newest revision NOT SERVED", answer.Blocks[0], StringComparison.Ordinal);
        Assert.DoesNotContain(R1, string.Join('\n', answer.Blocks[1].Split('\n').Where(l => l.Contains("NOT SERVED", StringComparison.Ordinal))), StringComparison.Ordinal);
    }

    /// <summary>NST2: the first block counts them on a line labelled `unserved`, with the right number, beside no revised header; no line of the block begins `revised` where no row is revised.</summary>
    [Fact]
    public async Task R10_135_NST2_TheHeaderLineIsLabelledUnservedAndNotRevised()
    {
        ServeRevision(R1, Served(R2));
        _log.RefusedPosts[R2] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        Serve((Asked, Served(R1)), (Other, DigestOnly), (Unrevised, []));

        var block = (await InboxAsync()).Blocks[0];

        var expected = "unserved  " + PublishedNotServedWords.NotServedHeader.Replace("<m>", "2", StringComparison.Ordinal);
        Assert.Contains(expected, Lines(block));
        Assert.DoesNotContain(Lines(block), l => l.StartsWith("revised", StringComparison.Ordinal));
        Assert.DoesNotContain("Revised among these rows", block, StringComparison.Ordinal);
    }

    /// <summary>NST3: a page of a revised row, a not-served row and an unrevised row counts one in each number, a row in one only, and exactly one line of the first block begins `revised`.</summary>
    [Fact]
    public async Task R10_135_NST3_AMixedPageCountsEachRowInOneNumberOnly()
    {
        ServeRevision(R1, []);
        ServeRevision(R2, Served(R1A));
        _log.RefusedPosts[R1A] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        Serve((Asked, Served(R1)), (Other, Served(R2)), (Unrevised, []));

        var block = (await InboxAsync()).Blocks[0];

        Assert.Contains("revised   " + PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "1", StringComparison.Ordinal), Lines(block));
        Assert.Contains("unserved  " + PublishedNotServedWords.NotServedHeader.Replace("<m>", "1", StringComparison.Ordinal), Lines(block));
        Assert.Single(Lines(block), l => l.StartsWith("revised", StringComparison.Ordinal));
    }

    /// <summary>NST4: the forks on the tool form: a served branch beside an unserved one (W and the clause, in that order, N5 and N5d), an unserved first hop answered 404 and one listed by digest alone (B and the clause, no W, N5b).</summary>
    [Fact]
    public async Task R10_135_NST4_AForkRowCarriesTheClauseAfterTheRowAndWhereTheSweepsClauseIsNotTrueIsWithoutIt()
    {
        string B(string id) => PublishedInboxRevisedWords.RevisedRow().Replace("<read>", Read(id), StringComparison.Ordinal);
        string W(string id) => PublishedSweepWords.RowWithEarlierRevision.Replace("<read>", Read(id), StringComparison.Ordinal);
        var e = PublishedNotServedWords.BranchClause;

        // N5: Q to {R1a head, R1b to R2b unserved}; N5d: Q to {R1a to R2a head, R1b digest-only}; N5b: an unserved first hop, answered 404 and listed by digest alone.
        ServeRevision(R1A, []);
        ServeRevision(R1B, Served(R2B));
        _log.RefusedPosts[R2B] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        const string forkTwoHops = "01NSTQUESTION0000000000A4";
        const string forkFirstHop404 = "01NSTQUESTION0000000000A5";
        const string forkFirstHopDigest = "01NSTQUESTION0000000000A6";
        const string twoHopsThenUnserved = "01NSTQUESTION0000000000A7";
        const string r1c = "01NSTREVISION0000000000R1C";
        ServeRevision(r1c, Served(R2A));
        ServeRevision(R2A, []);
        _log.RefusedPosts["01NSTREVISION0000000000R9X"] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        Serve((forkTwoHops, Served(R1A, R1B)), (forkFirstHop404, Served(R1A, "01NSTREVISION0000000000R9X")), (forkFirstHopDigest, [new Successor(Digest, R1A), new Successor(Digest, null)]), (twoHopsThenUnserved, [new Successor(Digest, r1c), new Successor(Digest, null)]));

        var answer = await InboxAsync();

        Assert.True(HasLine(answer.Blocks[1], W(R1A) + e), "W(R1A) + e on answer.Blocks[1]");
        Assert.True(HasLine(answer.Blocks[2], B(R1A) + e), "B(R1A) + e on answer.Blocks[2]");
        Assert.True(HasLine(answer.Blocks[3], B(R1A) + e), "B(R1A) + e on answer.Blocks[3]");
        Assert.True(HasLine(answer.Blocks[4], W(R2A) + e), "W(R2A) + e on answer.Blocks[4]");
        Assert.DoesNotContain("first revisions the Forum lists", answer.Blocks[2], StringComparison.Ordinal);
        Assert.DoesNotContain("first revisions the Forum lists", answer.Blocks[3], StringComparison.Ordinal);
        Assert.Contains(PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "4", StringComparison.Ordinal), answer.Blocks[0], StringComparison.Ordinal);
        Assert.DoesNotContain("unserved  ", answer.Blocks[0], StringComparison.Ordinal);
    }

    /// <summary>NST5: the description carries the listing statement and the exit statement, read from the errata.</summary>
    [Fact]
    public async Task R10_135_NST5_TheDescriptionCarriesTheListingStatementAndTheExitStatement()
    {
        await using var session = await McpProtocolSession.StartAsync(Tools(), "https://agents.example/alice");
        var tool = (await session.ListAsync()).Single(t => t.Name == "curia_inbox");

        Assert.Contains(PublishedNotServedWords.ListingStatement, tool.Description, StringComparison.Ordinal);
        Assert.Contains(PublishedNotServedWords.ExitStatement, tool.Description, StringComparison.Ordinal);
        Assert.Contains(PublishedInboxRevisedWords.ListingStatement(), tool.Description, StringComparison.Ordinal);
    }
}
