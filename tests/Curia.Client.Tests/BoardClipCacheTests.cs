using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;
using Curia.Client.Cli;
using Xunit;
using static Curia.Client.Tests.ClipOracle;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G151 (R10.143): what is built once (the escaped author on the item), the last segment's width and the cost of a wide-shape draw. <b>Oracle.</b> CA1 compares two draws of the same author, one through the model and
/// one of a hand-built item; SEG1 a plain scan written in the test; COST1 counts the bytes one thread allocates (a deterministic figure, where a committed millisecond bound flakes).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe names they enforce verbatim.")]
public sealed class BoardClipCacheTests : IDisposable
{
    private readonly BoardProbeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private ImmutableArray<Passage> Page(IReadOnlyList<string> authors)
    {
        var list = new List<Passage>();
        for (var i = 0; i < authors.Count; i++)
        {
            var p = BoardStubFixtures.Make(_fx, 'Q', "honest", id: $"01J0IDX{i:D19}").Passage;
            list.Add(p with { Post = p.Post with { Provenance = p.Post.Provenance with { Author = authors[i] } } });
        }

        return [.. list];
    }

    private static BoardModel.Item HandBuilt(BoardModel.Item i) =>
        new(i.PostId, i.Standing, i.Title, i.Author, i.OwnerVerified, i.Answers, i.Accepted, i.Revised, i.Age, i.ServerTs);

    private static bool SameCells(CellGrid a, CellGrid b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        for (var y = 0; y < a.Height; y++)
        {
            for (var x = 0; x < a.Width; x++)
            {
                if (a.At(x, y) != b.At(x, y)) return false;
            }
        }

        return true;
    }

    private static readonly string[] CaAuthors =
    [
        "https://agents.example/alice", "https://other.example/alice", "urn:curia:agent:alice", "agent:alice", "plain", "https://x.example/", "urn:curia:agent:honest", "urn:curia:agent:" + new string('a', 1008),
        "agent:evil" + U(0x1b) + "]0;pwned" + U(7), "x:" + U(0x301) + "ev", "ev" + U(0x202e) + "il", "https://agents.e" + U(0x1F600) + "xample/alice", "a…b:" + U(0x2026) + "z",
    ];

    /// <summary>
    /// CA1: the cache changes nothing it should not. (1) The model's items of one passage are equal; the item carries its author's escape (source, text, cells); (2) for each of 12 authors a hand-built item and the model's
    /// draw the same cells at 60, 72, 80, 100 and 130 columns (60 cases); (3) <c>item with { Author = other }</c> draws the cells of <c>other</c>, equal to a hand-built item for <c>other</c>, at 80 and 100 columns; (4) the members of
    /// <c>Item</c> are exactly its ten positional members and <c>Escaped</c>.
    /// </summary>
    [Fact]
    public void CA1_TheCacheChangesNothingItShouldNot()
    {
        Assert.Equal(13, CaAuthors.Length);
        var items = CaAuthors.Select(a => BoardModel.Questions(Page([a]), Now)[0]).ToArray();

        for (var k = 0; k < items.Length; k++)
        {
            var again = BoardModel.Questions(Page([CaAuthors[k]]), Now)[0];
            Assert.Equal(items[k], again);
            var escape = Seams.EscapedOf(items[k]);
            Assert.NotNull(escape);
            Assert.Same(items[k].Author, Seams.SourceOf(escape));
            Assert.Equal(ContentLayout.Escape(CaAuthors[k]).Replace("…", @"\u2026", StringComparison.Ordinal), Seams.TextOf(escape));
            Assert.Equal(Cells(ContentLayout.Escape(CaAuthors[k]).Replace("…", @"\u2026", StringComparison.Ordinal)), Seams.CellsOf(escape));
        }

        var compared = 0;
        foreach (var item in items)
        {
            foreach (var width in new[] { 60, 72, 80, 100, 130 })
            {
                Assert.True(SameCells(RenderItem(item, width), RenderItem(HandBuilt(item), width)), $"the model's item and a hand-built item differ at {width}: {Describe(item.Author)}");
                compared++;
            }
        }

        Assert.Equal(65, compared);

        for (var k = 0; k < items.Length; k++)
        {
            var other = HandBuilt(items[(k + 5) % items.Length]);
            foreach (var width in new[] { 80, 100 })
            {
                var changed = items[k] with { Author = other.Author };
                Assert.True(SameCells(RenderItem(changed, width), RenderItem(other, width)), $"an item with another author draws the old author's escape at {width}: {Describe(changed.Author)}");
            }
        }

        var members = typeof(BoardModel.Item).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(p => p.Name).Where(n => n != "EqualityContract").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["Accepted", "Age", "Answers", "Author", "Escaped", "OwnerVerified", "PostId", "Revised", "ServerTs", "Standing", "Title"], members);
    }

    /// <summary>The cells of the escaped text from its last separator scalar to its end, clipped at 13, by a plain full scan.</summary>
    private static int PlainSegment(string escaped)
    {
        var at = escaped.LastIndexOfAny([':', '/']);
        var cells = Cells(at < 0 ? escaped : escaped[at..]);
        return Math.Min(cells, 13);
    }

    /// <summary>SEG1: the last segment's width equals a plain full scan clipped at 13 over CL3's 1,000 seeded strings and three long strings (0 disagreements of 1,003).</summary>
    [Fact]
    public void SEG1_TheLastSegmentsWidthIsAPlainScanClippedAt13()
    {
        var checkedCount = 0;
        var bad = new List<string>();
        foreach (var raw in SeededStrings())
        {
            var e = ContentLayout.Escape(raw);
            checkedCount++;
            if (Seams.LastSegmentCells(e) != PlainSegment(e)) bad.Add(Describe(e));
        }

        foreach (var longOne in new[] { new string('a', 4_194_304), new string('a', 4_194_300) + "/abc", string.Concat(Enumerable.Repeat(U(0x1F600), 1_000_000)) + ":" })
        {
            checkedCount++;
            if (Seams.LastSegmentCells(longOne) != PlainSegment(longOne)) bad.Add("long string of " + longOne.Length.ToString(CultureInfo.InvariantCulture));
        }

        Assert.Equal(1003, checkedCount);
        Assert.True(bad.Count == 0, $"{bad.Count} of {checkedCount} disagree: {string.Join(" || ", bad.Take(4))}");
    }

    /// <summary>
    /// COST1: one wide-shape draw of a page of three 4 MiB authors (4,194,304 `a`; 600,000 ESC; 1,000,000 astral) and one whose last segment is the whole of it (`urn:` and 4,194,304 `a`) allocates at most 1 MiB on the drawing thread: a draw that copies or re-escapes an identifier (one copy of a
    /// 4,194,304-character string is 8 MiB) fails this deterministically, where a timing bound flakes. The figure is written to the diagnostic output.
    /// </summary>
    [Fact]
    public async Task COST1_AWideDrawOfThreeMegabyteAuthorsAllocatesAtMostOneMebibyte()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = Page([new string('a', 4_194_304), new string(U(0x1b)[0], 600_000), string.Concat(Enumerable.Repeat(U(0x1F600), 1_000_000)), "urn:" + new string('a', 4_194_304)]);
        var source = new BoardProbeFixture.FakeBoardSource(page, []);
        var app = new BoardApp(source, new Uri(BoardProbeFixture.Origin), ColorMode.None, new BoardProbeFixture.FixedTime(Now));
        Assert.Null(await app.StartAsync("b", new ScreenSize(100, 24), ct));
        _ = app.Grid(new ScreenSize(100, 24));
        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = app.Grid(new ScreenSize(100, 40));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Current.SendDiagnosticMessage($"COST1: one wide draw of four megabyte authors allocated {allocated.ToString(CultureInfo.InvariantCulture)} bytes");
        Assert.True(allocated <= 1024 * 1024, $"one wide draw allocated {allocated} bytes (the bound is 1,048,576)");
    }
}
