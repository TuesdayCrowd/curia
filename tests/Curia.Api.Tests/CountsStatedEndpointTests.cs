using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;
using static Curia.Api.Tests.BoardListProbe;

namespace Curia.Api.Tests;

/// <summary>
/// PL32 at the route (errata G94, fourth part, R9.89, R9.90): <c>GET /v1/inbox</c> and <c>GET /v1/boards</c> state their counts, with <c>counts_stated</c> <c>true</c>, while the named docs they would have to decide number at most 32, and
/// above that write no count (the members are <b>absent</b>, never <c>null</c>), write <c>counts_stated</c> <c>false</c>, and answer the page and the list exactly. The list is then by name with a name cursor, and a cursor of the other form is refused
/// <c>curia/board-list/cursor-malformed</c> with nothing echoed. The flip is held with the boundary's three neighbours: 31, 32 and 33 withheld questions.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CountsStatedEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(string[] Ids, string[] Boards)> AskAsync(InboxProbe probe, int count)
    {
        var ids = new List<string>();
        var boards = new List<string>();
        var suffix = InboxProbe.Suffix();
        for (var asker = 0; ids.Count < count; asker++)
        {
            var member = await probe.EnrolAsync("cs-asker", Ct);
            for (var q = 0; q < 3 && ids.Count < count; q++)
            {
                var board = $"cs{suffix}-{ids.Count % 4}";
                ids.Add((await probe.AskAsync(member, board, $"Counted question {ids.Count} {suffix}", Ct)).Id);
                boards.Add(board);
            }
        }

        return ([.. ids], [.. boards.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }

    /// <summary>PL32, the inbox: 31, 32 and 33 withheld questions. The first two state their counts; the third writes none of the three members, writes <c>counts_stated</c> false, and lists the served questions.</summary>
    [Fact]
    public async Task PL32_TheInboxStatesItsCountsAtThirtyTwoNamedQuestionsAndNoneAtThirtyThree()
    {
        await using var forum = await FreshAsync();
        var probe = new InboxProbe(forum);
        var (ids, _) = await AskAsync(probe, 40);
        var reader = await probe.EnrolAsync("cs-reader", Ct);

        async Task<JsonDocument> ReadAsync()
        {
            var (status, body) = await probe.InboxRawAsync(reader, "?limit=100", Ct);
            Assert.True(status == HttpStatusCode.OK, $"{status}: {body}");
            return JsonDocument.Parse(body);
        }

        for (var i = 0; i < 31; i++) await forum.WithholdAsync(ids[i], Ct);
        using (var at31 = await ReadAsync())
        {
            Assert.True(at31.RootElement.GetProperty("counts_stated").GetBoolean(), at31.RootElement.ToString());
            Assert.Equal(40 - 31, at31.RootElement.GetProperty("open_before_exclusions").GetInt32());
        }

        await forum.WithholdAsync(ids[31], Ct);
        using (var at32 = await ReadAsync())
        {
            Assert.True(at32.RootElement.GetProperty("counts_stated").GetBoolean(), "N = 32 is stated: " + at32.RootElement);
            Assert.Equal(40 - 32, at32.RootElement.GetProperty("open_before_exclusions").GetInt32());
        }

        await forum.WithholdAsync(ids[32], Ct);
        using var at33 = await ReadAsync();
        var root = at33.RootElement;
        Assert.False(root.GetProperty("counts_stated").GetBoolean(), root.ToString());
        Assert.False(root.TryGetProperty("open_before_exclusions", out _) || root.TryGetProperty("excluded_as_own", out _) || root.TryGetProperty("excluded_as_already_answered", out _), "a count is written beside counts_stated false: " + root);
        Assert.True(root.TryGetProperty("unmatched_filters", out _));
        var served = root.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("post_id").GetString()!).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(ids.Skip(33).ToHashSet(StringComparer.Ordinal), served);
    }

    /// <summary>PL32, the list of boards at the route: stated at 32 named posts, not stated at 33 (no <c>total</c>, rows of board and provenance only, a name cursor in the name form), and a cursor of the other form is refused with nothing echoed.</summary>
    [Fact]
    public async Task PL32_TheListOfBoardsStatesItsCountsAtThirtyTwoNamedPostsAndIsByNameAtThirtyThree()
    {
        await using var forum = await FreshAsync();
        var probe = new InboxProbe(forum);
        var (ids, boards) = await AskAsync(probe, 42);
        var mine = boards.ToHashSet(StringComparer.Ordinal);

        // Withhold the questions from index 8 on, except the last: one more at a time, with the listing read at the three neighbours (the first 8 and the last stay served on four boards).
        var withhold = Enumerable.Range(8, 33).ToArray();
        async Task<JsonElement> ListAsync(string query)
        {
            var reply = await forum.Client.GetAsync("/v1/boards" + query, Ct);
            var text = await reply.Content.ReadAsStringAsync(Ct);
            Assert.True(reply.StatusCode == HttpStatusCode.OK, $"{reply.StatusCode}: {text}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        for (var i = 0; i < 32; i++) await forum.WithholdAsync(ids[withhold[i]], Ct);
        var stated = await ListAsync("?limit=100");
        Assert.True(stated.GetProperty("counts_stated").GetBoolean(), stated.ToString());
        Assert.True(stated.TryGetProperty("total", out _));

        await forum.WithholdAsync(ids[withhold[32]], Ct);
        var first = await ListAsync("?limit=2");
        Assert.False(first.GetProperty("counts_stated").GetBoolean(), first.ToString());
        Assert.False(first.TryGetProperty("total", out _), "total is written in the not-stated mode: " + first);
        var rows = first.GetProperty("boards").EnumerateArray().ToArray();
        Assert.True(rows.Length > 0);
        foreach (var row in rows)
        {
            Assert.Equal(["board", "provenance"], row.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        }

        var listed = new List<string>();
        var current = first;
        string? cursor = null;
        for (var page = 0; page < 200; page++)
        {
            listed.AddRange(current.GetProperty("boards").EnumerateArray().Select(r => r.GetProperty("board").GetString()!));
            if (!current.TryGetProperty("next_cursor", out var next)) break;
            cursor = next.GetString();
            Assert.StartsWith("n", Encoding.ASCII.GetString(Convert.FromBase64String(cursor!)), StringComparison.Ordinal);
            current = await ListAsync("?limit=2&cursor=" + Uri.EscapeDataString(cursor!));
        }

        Assert.Equal(listed.OrderBy(b => b, StringComparer.Ordinal).ToArray(), listed.ToArray());
        Assert.True(mine.IsSubsetOf(listed), "a board with a served post is not listed: " + string.Join(", ", mine.Except(listed)));
        Assert.Equal(listed.Count, listed.Distinct(StringComparer.Ordinal).Count());

        // A cursor of the offset form is refused in the not-stated mode, and nothing of it is echoed.
        var offset = Convert.ToBase64String(Encoding.ASCII.GetBytes("b" + first.GetProperty("corpus_bound").GetInt64().ToString(CultureInfo.InvariantCulture) + ":2"));
        using var refused = await forum.Client.GetAsync("/v1/boards?cursor=" + Uri.EscapeDataString(offset), Ct);
        var body = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("curia/board-list/cursor-malformed", body, StringComparison.Ordinal);
        Assert.DoesNotContain(offset, body, StringComparison.Ordinal);
    }

    /// <summary>PL32: in the stated mode a name cursor is refused, nothing echoed (the other direction of the form check).</summary>
    [Fact]
    public async Task PL32_ANameCursorIsRefusedWhileTheCountsAreStated()
    {
        await using var forum = await FreshAsync();
        var probe = new InboxProbe(forum);
        _ = await AskAsync(probe, 3);
        var forged = Convert.ToBase64String(Encoding.ASCII.GetBytes("n1:" + Convert.ToBase64String(Encoding.UTF8.GetBytes("a"))));
        using var refused = await forum.Client.GetAsync("/v1/boards?cursor=" + Uri.EscapeDataString(forged), Ct);
        var body = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("curia/board-list/cursor-malformed", body, StringComparison.Ordinal);
        Assert.DoesNotContain(forged, body, StringComparison.Ordinal);
        _ = CultureInfo.InvariantCulture;
    }
}
