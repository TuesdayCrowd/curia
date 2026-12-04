using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Reads;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AN19, AN20 and AN17 (errata G89, ruling 1, R6.71): at the route, each serving route reads its Acta from nodes in the plan's own snapshot, with the statements the reader reports (never a clock): one position statement and
/// one node statement, no leaf pass and no fall-back; the posts a response serves a proof for are exactly the posts it renders; and a route that renders a post the page did not name gets an <see cref="OutOfScopeException"/>
/// (a 500, never a missing <c>inclusion</c>).
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedRoutesNodesTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(string Body, int Status)> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        return (await response.Content.ReadAsStringAsync(Ct), (int)response.StatusCode);
    }

    private static (int Items, int WithProof) Proofs(string body)
    {
        using var doc = JsonDocument.Parse(body);

        // A board's page is an object of `posts` (errata G92); every other route answers the posts themselves.
        var root = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("posts", out var page) ? page : doc.RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root];
        return (items.Length, items.Count(i => i.TryGetProperty("inclusion_proof", out var p) && p.ValueKind == JsonValueKind.Object));
    }

    [Fact]
    public async Task AN19_EachServingRouteReadsItsProofsFromNodesAndServesAProofForExactlyThePostsItRenders()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        await scene.AcceptAsync(forum, scene.Answer1, Ct);
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();

        async Task<(string Name, int Items, int WithProof, ActaReadReport Report, string Body)> Run(string name, Func<Task<(string Body, int Status)>> request)
        {
            counter.Reports.Clear();
            var (body, status) = await request();
            Assert.Equal(200, status);
            var (items, withProof) = Proofs(body);
            return (name, items, withProof, Assert.Single(counter.Reports), string.Empty);
        }

        var runs = new[]
        {
            await Run("post", () => GetAsync(client, $"/v1/posts/{scene.Question.PostId}")),
            await Run("thread", () => GetAsync(client, $"/v1/threads/{scene.Question.PostId}")),
            await Run("board", () => GetAsync(client, $"/v1/boards/{scene.Board}/posts")),
            await Run("batch", async () =>
            {
                using var content = new StringContent(JsonSerializer.Serialize(new { digests = new[] { scene.Question.Digest, scene.Answer1.Digest } }), Encoding.UTF8, "application/json");
                using var response = await client.PostAsync("/v1/posts/batch", content, Ct);
                var text = await response.Content.ReadAsStringAsync(Ct);
                using var doc = JsonDocument.Parse(text);
                // The batch's items wrap a post: the proofs are in each item's `post`.
                var posts = doc.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("post")).Where(p => p.ValueKind == JsonValueKind.Object).ToArray();
                return (JsonSerializer.Serialize(posts), (int)response.StatusCode);
            }),
        };

        foreach (var run in runs)
        {
            Assert.True(run.Items > 0, run.Name + " rendered nothing: the probe is vacuous");
            Assert.True(run.Items == run.WithProof, $"{run.Name}: {run.Items} rendered, {run.WithProof} with an inclusion proof");
            Assert.Equal(run.Items, run.Report.ProofsServed);   // the proofs the plan read are exactly the proofs the route served
            // AN20: the statements from the reader's own report, never a clock.
            Assert.Equal(1, run.Report.NodeStatements);
            Assert.Equal(1, run.Report.PositionStatements);
            Assert.True(run.Report.PositionKeys == run.Report.RowsRanked || run.Report.PositionKeys == run.Report.RowsRanked + 1, $"{run.Name}: {run.Report.PositionKeys} positions asked for {run.Report.RowsRanked} rows (a row is looked up once)");
            Assert.Equal(0, run.Report.LeafPasses);
            Assert.Equal(0, run.Report.NodesFellBack);
            Assert.True(run.Report.KeysRead <= 2 * 63 * (run.Items + 1), $"{run.Name} read {run.Report.KeysRead} keys for {run.Items} proofs");
        }
    }

    /// <summary>AN19's double: a page asked for a proof of a post it did not render is a fault of the Forum (<see cref="OutOfScopeException"/>) and never a response without its member.</summary>
    [Fact]
    public async Task AN19_APostThePageDidNotRenderHasNoProofAndAskingForOneIsAFault()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        var reader = forum.Services.GetRequiredService<Curia.Application.Ports.IPositionedEventReader>();
        var verifier = forum.Services.GetRequiredService<Curia.Application.Credentials.LifecycleVerifier>();
        var page = await ServedPageRead.OfPostAsync(reader, verifier, Curia.Domain.Primitives.Boundary.PostId.Parse(scene.Question.PostId).Match(v => v, e => throw new InvalidOperationException(e.Type)), withActa: true, Ct);

        var rendered = Assert.Single(page.Rendered);
        var other = page.Posts.First(p => p.PostId != rendered.PostId);
        var acta = page.Acta!;
        Assert.NotNull(acta.IndexOf(other.PostId));   // the page holds the row and its rank
        var index = acta.IndexOf(rendered.PostId)!.Value;
        var size = acta.LatestHead is { } head && index < head.TreeSize ? head.TreeSize : acta.TreeSize;
        Assert.NotNull(acta.Inclusion(index, size));
        var otherIndex = acta.IndexOf(other.PostId)!.Value;
        var otherSize = acta.LatestHead is { } h2 && otherIndex < h2.TreeSize ? h2.TreeSize : acta.TreeSize;
        _ = Assert.Throws<OutOfScopeException>(() => acta.Inclusion(otherIndex, otherSize));
    }

    /// <summary>AN22: the key count of a page is a function of the posts it renders and not of the rows it chose: a board page of a few posts over many chosen rows reads about a few paths.</summary>
    [Fact]
    public async Task AN22_TheKeysAPageReadsAreAFunctionOfItsRenderedPostsAndNotOfTheRowsItChose()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();
        counter.Reports.Clear();
        var (body, status) = await GetAsync(client, $"/v1/boards/{scene.Board}/posts");
        Assert.Equal(200, status);
        var (items, _) = Proofs(body);
        var report = Assert.Single(counter.Reports);
        Assert.True(report.KeysRead <= 2 * 63 * (items + 1), $"{report.KeysRead} keys for {items} rendered posts");
        Assert.Equal(items, report.ProofsServed);
    }

    /// <summary>
    /// AN19's board with a signal on it: a vote is a row the board's read chooses and the listing does not render (R8.55, R8.59), so the page reads no proof for it, and a route that rendered it would be a fault. The listing
    /// renders the three questions and each has its proof, and the proofs the plan read are those three.
    /// </summary>
    [Fact]
    public async Task AN19_ABoardThatCarriesAVoteRendersItsDiscussionPostsAndReadsNoProofForTheVote()
    {
        var board = BoardListProbe.Name("an19");
        var questions = await BoardListProbe.StoreAsync(forum, board, 3, 2, Ct);
        _ = await BoardListProbe.StoreVoteAsync(forum, board, questions[0].Digest, Ct);
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();

        counter.Reports.Clear();
        var (body, status) = await GetAsync(client, $"/v1/boards/{board}/posts");
        Assert.Equal(200, status);
        var (items, withProof) = Proofs(body);
        var report = Assert.Single(counter.Reports);
        Assert.Equal(3, items);
        Assert.Equal(3, withProof);
        Assert.Equal(3, report.ProofsServed);
        Assert.True(report.RowsRanked > items, "the board's read chose no row the listing does not render: the probe is vacuous");
        Assert.Equal(0, report.NodesFellBack);
    }

    /// <summary>AN20 for the search plan: it ranks the rows each stage chose once (at most five lookups and the last row), reads one statement of nodes, and falls back never.</summary>
    [Fact]
    public async Task AN20_ASearchRanksEachRowOnceAndReadsOneStatementOfNodes()
    {
        var board = BoardListProbe.Name("an20");
        var questions = await BoardListProbe.StoreAsync(forum, board, 4, 2, Ct);
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();

        counter.Reports.Clear();
        var (body, status) = await GetAsync(client, $"/v1/search?board={board}&limit=10");
        Assert.Equal(200, status);
        using var doc = JsonDocument.Parse(body);
        var hits = doc.RootElement.GetProperty("results").GetArrayLength();
        Assert.True(hits >= 1 && questions.Count == 4, "the search returned no hit: the probe is vacuous");

        var report = Assert.Single(counter.Reports);
        Assert.Equal(1, report.NodeStatements);
        Assert.Equal(0, report.LeafPasses);
        Assert.Equal(0, report.NodesFellBack);
        Assert.InRange(report.PositionStatements, 1, 6);
        Assert.True(report.PositionKeys == report.RowsRanked || report.PositionKeys == report.RowsRanked + 1, $"{report.PositionKeys} positions asked for {report.RowsRanked} rows over {report.PositionStatements} statements: a row is looked up once");
        Assert.Equal(hits, report.ProofsServed);
    }
}
