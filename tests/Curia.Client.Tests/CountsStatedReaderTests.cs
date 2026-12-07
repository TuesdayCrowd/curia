using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// PL32 (errata G94, fourth part, R10.104): the client reads <c>counts_stated</c> strictly. A boolean or absent; <c>true</c> with a count missing, <c>false</c> with a count present, and anything else (null, a string, a number) is a malformed page naming the
/// member; an absent one is an older Forum and reads as it always did. A count the Forum did not state is written as <c>not stated</c> (inbox) or <c>NOT STATED</c> (boards) and never as 0, with the reason from <see cref="CountsWording"/> and no figure.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CountsStatedReaderTests
{
    private static JsonValue Parse(string json)
    {
        var parsed = JsonReader.Parse(Encoding.UTF8.GetBytes(json), ClientJson.Limits);
        Assert.True(parsed.TryGetValue(out var value, out var error), error?.Type);
        return value!;
    }

    private const string ThreeCounts = "\"open_before_exclusions\":5,\"excluded_as_own\":1,\"excluded_as_already_answered\":2";

    private static string Inbox(string members) => "{\"results\":[]" + (members.Length == 0 ? string.Empty : "," + members) + "}";

    [Theory]
    [InlineData("\"counts_stated\":null")]
    [InlineData("\"counts_stated\":\"true\"")]
    [InlineData("\"counts_stated\":1")]
    [InlineData("\"counts_stated\":{}")]
    public void PL32_AnInboxWhoseCountsStatedIsNotABooleanIsMalformed(string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        var read = ForumDocuments.ReadInbox(Parse(Inbox(member)));
        Assert.False(read.TryGetValue(out _, out var error));
        Assert.Contains("counts_stated", error!.Detail ?? error.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void PL32_AnInboxThatSaysTrueWithACountMissingIsMalformed()
    {
        Assert.False(ForumDocuments.ReadInbox(Parse(Inbox("\"counts_stated\":true,\"open_before_exclusions\":5,\"excluded_as_own\":1"))).TryGetValue(out _, out _));
        Assert.False(ForumDocuments.ReadInbox(Parse(Inbox("\"counts_stated\":true"))).TryGetValue(out _, out _));
    }

    [Theory]
    [InlineData("\"open_before_exclusions\":5")]
    [InlineData("\"excluded_as_own\":0")]
    [InlineData(ThreeCounts)]
    public void PL32_AnInboxThatSaysFalseWithACountPresentIsMalformed(string counts)
    {
        Assert.False(ForumDocuments.ReadInbox(Parse(Inbox("\"counts_stated\":false," + counts))).TryGetValue(out _, out _));
    }

    [Fact]
    public void PL32_TheThreeStatesOfAnInboxAreReadAsTheyAre()
    {
        var stated = ForumDocuments.ReadInbox(Parse(Inbox("\"counts_stated\":true," + ThreeCounts)));
        Assert.True(stated.TryGetValue(out var a, out _));
        Assert.Equal(CountsStanding.Stated, a!.Counts);
        Assert.Equal("5 open before exclusions, of which 1 yours and 2 already answered by you; 0 listed.", InboxWording.Summary(a, continued: false));

        var notCounted = ForumDocuments.ReadInbox(Parse(Inbox("\"counts_stated\":false")));
        Assert.True(notCounted.TryGetValue(out var b, out _));
        Assert.Equal(CountsStanding.NotCounted, b!.Counts);
        Assert.Null(b.OpenBeforeExclusions);

        var older = ForumDocuments.ReadInbox(Parse(Inbox(ThreeCounts)));
        Assert.True(older.TryGetValue(out var c, out _));
        Assert.Equal(CountsStanding.Unsaid, c!.Counts);
        Assert.Equal(a.OpenBeforeExclusions, c.OpenBeforeExclusions);

        var olderAbsent = ForumDocuments.ReadInbox(Parse(Inbox(string.Empty)));
        Assert.True(olderAbsent.TryGetValue(out var d, out _));
        Assert.Equal("not stated open before exclusions, of which not stated yours and not stated already answered by you; 0 listed.", InboxWording.Summary(d!, continued: false));
    }

    [Fact]
    public void PL34_ANotCountedInboxSaysWhyOnceAndPrintsNoFigureAndNeverZero()
    {
        var read = ForumDocuments.ReadInbox(Parse(Inbox("\"counts_stated\":false")));
        Assert.True(read.TryGetValue(out var page, out _));
        var summary = InboxWording.Summary(page!, continued: false);
        Assert.Contains(CountsWording.InboxNotCounted, summary, StringComparison.Ordinal);
        Assert.Contains(Curia.Tests.Shared.PublishedClientWords.InboxFirstEmpty, summary, StringComparison.Ordinal);   // errata G96, R10.105 words: the first page's words, read from the errata
        Assert.DoesNotContain(" 0 open", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("24", summary, StringComparison.Ordinal);
        Assert.Equal(summary, Program.Summary(page!, continued: false));
    }

    private static string Boards(string members, string rows) => "{\"boards\":[" + rows + "]," + members + ",\"corpus_bound\":7}";

    private const string StatedRow = "{\"board\":\"a\",\"posts\":2,\"authors\":1,\"latest_post_at\":\"2026-11-27T12:00:00.000000Z\"}";

    [Fact]
    public void PL32_TheThreeStatesOfTheBoardListAreReadAsTheyAre()
    {
        Assert.True(ForumDocuments.ReadBoardPage(Parse(Boards("\"total\":1,\"counts_stated\":true", StatedRow))).TryGetValue(out var stated, out _));
        Assert.Equal(CountsStanding.Stated, stated!.Counts);
        Assert.Equal(2, stated.Boards[0].Posts);

        Assert.True(ForumDocuments.ReadBoardPage(Parse(Boards("\"counts_stated\":false", "{\"board\":\"a\"}"))).TryGetValue(out var notCounted, out _));
        Assert.Equal(CountsStanding.NotCounted, notCounted!.Counts);
        Assert.Null(notCounted.Total);
        Assert.Null(notCounted.Boards[0].Posts);

        Assert.True(ForumDocuments.ReadBoardPage(Parse(Boards("\"total\":1", StatedRow))).TryGetValue(out var older, out _));
        Assert.Equal(CountsStanding.Unsaid, older!.Counts);
    }

    [Theory]
    [InlineData("\"counts_stated\":false,\"total\":1", "{\"board\":\"a\"}")]
    [InlineData("\"counts_stated\":false", StatedRow)]
    [InlineData("\"counts_stated\":false", "{\"board\":\"a\",\"posts\":0}")]
    [InlineData("\"counts_stated\":true", StatedRow)]
    [InlineData("\"counts_stated\":true,\"total\":1", "{\"board\":\"a\"}")]
    [InlineData("\"counts_stated\":null,\"total\":1", StatedRow)]
    [InlineData("\"counts_stated\":\"false\"", "{\"board\":\"a\"}")]
    [InlineData("\"total\":1", "{\"board\":\"a\"}")]
    [InlineData("", "{\"board\":\"a\"}")]
    public void PL32_AMalformedBoardListIsNeverReadAsEitherState(string members, string rows)
    {
        ArgumentNullException.ThrowIfNull(members);
        var body = "{\"boards\":[" + rows + "]" + (members.Length == 0 ? string.Empty : "," + members) + ",\"corpus_bound\":7}";
        Assert.False(ForumDocuments.ReadBoardPage(Parse(body)).TryGetValue(out _, out _));
    }

    [Fact]
    public void PL34_ANotCountedBoardListMarksEachRowAndTheHeaderAndStatesNoCount()
    {
        Assert.True(ForumDocuments.ReadBoardPage(Parse(Boards("\"counts_stated\":false", "{\"board\":\"a\"},{\"board\":\"b\"}"))).TryGetValue(out var page, out _));
        var header = BoardListWording.Header(page!.Boards.Length, page.Total);
        Assert.Contains(CountsWording.BoardsNotCounted, header, StringComparison.Ordinal);
        Assert.Contains("2 shown", header, StringComparison.Ordinal);
        Assert.DoesNotContain("2 of ", header, StringComparison.Ordinal);
        foreach (var row in page.Boards)
        {
            var line = BoardListWording.Row(row);
            Assert.Contains(CountsWording.BoardRowMarker, line, StringComparison.Ordinal);
            Assert.DoesNotContain("posts", line, StringComparison.Ordinal);
            Assert.DoesNotContain("0", line, StringComparison.Ordinal);
        }

        Assert.Contains(CountsWording.BoardLineNotCounted, BoardListWording.BoardLine("a", new BoardCheckResult(BoardCheckOutcome.OnList, page.Boards[0]), false, adapter: false)!, StringComparison.Ordinal);
    }
}
