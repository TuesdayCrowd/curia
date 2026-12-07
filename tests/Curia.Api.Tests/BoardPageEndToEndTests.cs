using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using Curia.Domain.Search;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// R9.85, R9.86 (errata G92): <c>GET /v1/boards/{board}/posts</c> over the Forum's own HTTP surface. A board of five questions is walked at limit 2 and its pages are the ledger of what was signed (oldest first); the limit is refused
/// and never clamped; every cursor the route did not mint is refused naming no value, one of another board is a mismatch, a blank one is no first page; a post appended after page 1 is no candidate of page 2; the response states no count and omits
/// <c>next_cursor</c> on the last page. The oracle is the ledger of posts the test signed, never a read of the route.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class BoardPageEndToEndTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(string pathAndQuery)
    {
        using var response = await forum.Client.GetAsync(new Uri(pathAndQuery, UriKind.Relative), Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static (string Type, string Detail) Problem(string body)
    {
        using var json = JsonDocument.Parse(body);
        string Read(string name) => json.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;
        return (Read("type"), Read("detail"));
    }

    private static string Base64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));

    // A minted cursor whose base64 length is a multiple of four carries no padding, so trimming '=' gives the minted cursor itself and is no forgery; which case occurs depends on the board's random name.
    private static string[] UnpaddedSpelling(string minted) => minted.EndsWith('=') ? [minted.TrimEnd('=')] : [];

    /// <summary>One question by a fresh T0 agent (a T0's posting budget is a few a day, so each post has its own author).</summary>
    private static async Task<string> AskAsync(InboxProbe probe, string board, string title) =>
        (await probe.AskAsync(await probe.EnrolAsync("page-asker", Ct), board, title + " " + InboxProbe.Suffix(), Ct)).Id;

    private async Task<(string Board, string[] Ids, InboxProbe Probe)> BoardOfAsync(int count)
    {
        var probe = new InboxProbe(forum);
        var board = "page-" + InboxProbe.Suffix();
        var ids = new List<string>();
        for (var i = 0; i < count; i++) ids.Add(await AskAsync(probe, board, "Question " + i));
        return (board, [.. ids], probe);
    }

    private sealed record Page(string[] Ids, string? Next, long Bound, bool HasTotal, bool NextIsNull);

    private async Task<Page> PageAsync(string board, string query)
    {
        var (status, body) = await GetAsync($"/v1/boards/{Uri.EscapeDataString(board)}/posts{query}");
        Assert.True(status == HttpStatusCode.OK, $"{status}: {body}");
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        var next = root.TryGetProperty("next_cursor", out var n) ? n : default;
        return new Page(
            [.. root.GetProperty("posts").EnumerateArray().Select(p => p.GetProperty("post_id").GetString()!)],
            next.ValueKind == JsonValueKind.String ? next.GetString() : null, root.GetProperty("corpus_bound").GetInt64(), root.TryGetProperty("total", out _), next.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task BP9_TheBoardIsWalkedOldestFirstInPagesOfTheLimit()
    {
        var (board, ids, _) = await BoardOfAsync(5);

        var walked = new List<string>();
        var sizes = new List<int>();
        var query = "?limit=2";
        for (var turn = 0; turn < 10; turn++)
        {
            var page = await PageAsync(board, query);
            Assert.False(page.HasTotal, "the page states no count of the board");
            Assert.False(page.NextIsNull, "next_cursor is omitted on the last page and never null");
            walked.AddRange(page.Ids);
            sizes.Add(page.Ids.Length);
            if (page.Next is null) break;
            query = "?limit=2&cursor=" + Uri.EscapeDataString(page.Next);
        }

        Assert.Equal(ids, walked);
        Assert.Equal([2, 2, 1], sizes);
    }

    [Fact]
    public async Task BP9_TheDefaultPageIsTwentyFiveAndAnotherLimitMidWalkIsHonoured()
    {
        var (board, ids, _) = await BoardOfAsync(3);
        Assert.Equal(ids, (await PageAsync(board, string.Empty)).Ids);

        var first = await PageAsync(board, "?limit=1");
        Assert.NotNull(first.Next);

        // The cursor binds the board and not the limit: an agent may ask for another page size on the next page.
        var rest = await PageAsync(board, "?limit=100&cursor=" + Uri.EscapeDataString(first.Next!));
        Assert.Equal(ids[1..], rest.Ids);
        Assert.Null(rest.Next);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("+5")]
    [InlineData("05")]
    [InlineData("")]
    [InlineData("%205")]
    [InlineData("abc")]
    [InlineData("2147483648")]
    public async Task BP9_ALimitThatIsNotAnIntegerFromOneToOneHundredIsRefusedAndNeverClamped(string limit)
    {
        var (board, _, _) = await BoardOfAsync(2);
        var (status, body) = await GetAsync($"/v1/boards/{board}/posts?limit={limit}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        var problem = Problem(body);
        Assert.Equal("curia/boards/invalid-limit", problem.Type);
        Assert.Contains("maximum=100", problem.Detail, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"/v1/boards/{board}/posts?limit=100")).Status);
    }

    [Fact]
    public async Task BP10_ACursorTheRouteDidNotMintIsRefusedAndNamesNoValue()
    {
        var (board, _, _) = await BoardOfAsync(3);
        var first = await PageAsync(board, "?limit=1");
        var binding = BoardPageCursor.BindingOf(board);
        var bound = first.Bound;

        string[] malformed =
        [
            "@@@",
            Base64($"b{bound}:1"),                           // the list of boards' cursor
            Base64($"c{bound}:1:{binding}"),                 // search's
            Base64($"p{bound}:1"),                           // no binding
            Base64($"p{bound}:1:{binding.ToUpperInvariant()}"),
            Base64($"p+{bound}:1:{binding}"),
            Base64($"p0{bound}:1:{binding}"),
            Base64($"p{bound}:01:{binding}"),
            Base64($"p{bound}: 1:{binding}"),
            Base64($"p{bound}:{bound + 1}:{binding}"),       // after beyond bound
            Base64($"p{bound + 1_000_000}:1:{binding}"),     // a bound the log has not reached
            Base64($"p{bound}:1:{binding}x"),
            .. UnpaddedSpelling(first.Next!),                // a spelling the route does not write
        ];

        foreach (var cursor in malformed)
        {
            var (status, body) = await GetAsync($"/v1/boards/{board}/posts?cursor={Uri.EscapeDataString(cursor)}");
            Assert.True(status == HttpStatusCode.BadRequest, $"{cursor}: {status} {body}");
            Assert.Equal("curia/boards/cursor-malformed", Problem(body).Type);
            Assert.DoesNotContain(cursor, body, StringComparison.Ordinal);
            Assert.DoesNotContain(binding, body, StringComparison.Ordinal);
        }

        // An unencoded '+' reads as a space and is refused, naming no value.
        var (rawStatus, rawBody) = await GetAsync($"/v1/boards/{board}/posts?cursor=a+b");
        Assert.Equal(HttpStatusCode.BadRequest, rawStatus);
        Assert.Equal("curia/boards/cursor-malformed", Problem(rawBody).Type);
    }

    [Fact]
    public async Task BP10_ACursorOfAnotherBoardIsAMismatchAndABlankCursorIsNoFirstPage()
    {
        var (board, _, probe) = await BoardOfAsync(3);
        var other = "page-" + InboxProbe.Suffix();
        await AskAsync(probe, other, "Elsewhere");
        var first = await PageAsync(board, "?limit=1");

        var (status, body) = await GetAsync($"/v1/boards/{other}/posts?cursor={Uri.EscapeDataString(first.Next!)}");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("curia/boards/cursor-query-mismatch", Problem(body).Type);
        Assert.DoesNotContain(board, body, StringComparison.Ordinal);

        foreach (var blank in new[] { "cursor=", "cursor=%20" })
        {
            var (blankStatus, blankBody) = await GetAsync($"/v1/boards/{board}/posts?{blank}");
            Assert.Equal(HttpStatusCode.BadRequest, blankStatus);
            Assert.Equal("curia/boards/blank-parameter", Problem(blankBody).Type);
        }
    }

    [Fact]
    public async Task BP11_APostAppendedAfterPageOneIsNoCandidateOfPageTwoAndAPositionPastTheEndIsAnEmptyPage()
    {
        var (board, ids, probe) = await BoardOfAsync(3);
        var first = await PageAsync(board, "?limit=2");
        var late = await AskAsync(probe, board, "Late");

        var second = await PageAsync(board, "?limit=2&cursor=" + Uri.EscapeDataString(first.Next!));
        Assert.Equal(ids[2..], second.Ids);
        Assert.DoesNotContain(late, second.Ids);
        Assert.Null(second.Next);
        Assert.Equal(first.Bound, second.Bound);

        // A fresh walk lists it; a cursor whose position is the bound itself is a page with nothing after it.
        Assert.Contains(late, (await PageAsync(board, "?limit=100")).Ids);
        var end = Base64($"p{first.Bound}:{first.Bound}:{BoardPageCursor.BindingOf(board)}");
        var past = await PageAsync(board, "?cursor=" + Uri.EscapeDataString(end));
        Assert.Empty(past.Ids);
        Assert.Null(past.Next);
    }

    [Fact]
    public async Task BP11_ABoardNoServedPostIsOnAnswersAnEmptyPage()
    {
        var empty = "page-nothing-" + InboxProbe.Suffix();
        var page = await PageAsync(empty, string.Empty);
        Assert.Empty(page.Ids);
        Assert.Null(page.Next);
        Assert.False(page.HasTotal);
    }
}
