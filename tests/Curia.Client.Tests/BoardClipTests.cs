using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Xunit;
using static Curia.Client.Tests.ClipOracle;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G151 (R10.143): the board index's author cell. <b>Oracle.</b> Every expected row is a literal pasted from a capture of the real client (<c>c-Z-b2-lookalikes-K67.txt</c>, <c>c-Z-b6-namecells-Z.txt</c>, <c>c-Z-c4-res2.txt</c>,
/// <c>c-Z-c3-g7.txt</c> of the record) or is computed by <see cref="ClipOracle"/> from the published rule with no call into <c>Meta</c>, <c>ShortName</c>, <c>IsShortened</c>, <c>LastSegmentCells</c>, <c>Cut</c> or <c>ItemOf</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe names they enforce verbatim.")]
public sealed class BoardClipTests
{
    private static readonly string[] Four = ["https://agents.example/alice", "https://other.example/alice", "urn:curia:agent:alice", "agent:alice"];

    private static string Trimmed(Case c, int width) => Read(c, width).Text.TrimEnd();

    // ---- AL12: the shape map ------------------------------------------------------------------------------------------------------

    /// <summary>AL12: the wide shape runs at 75 to 89 and 100 to 160 columns and the narrow at 60 to 74 and 90 to 99, and the panel's room at the edges is the capture's (66 at 74, 67 at 75, 81 at 89, 57 at 90, 66 at 99, 67 at 100).</summary>
    [Fact]
    public void AL12_TheShapeMapIsTheCapturesAtEveryWidth()
    {
        var rooms = new Dictionary<int, int> { [60] = 52, [72] = 64, [74] = 66, [75] = 67, [80] = 72, [89] = 81, [90] = 57, [99] = 66, [100] = 67, [130] = 97 };
        var wrong = new List<string>();
        foreach (var width in Enumerable.Range(60, 101))
        {
            var row = Read(new Case("https://agents.example/alice", 0, false, "now"), width);
            if (rooms.TryGetValue(width, out var room) && room != row.PanelRoom) wrong.Add($"room at {width}: {row.PanelRoom} != {room}");
            var isNarrow = row.Text.StartsWith(Mark, StringComparison.Ordinal);
            if (isNarrow == WideAt(width)) wrong.Add($"shape at {width}: drew {(isNarrow ? "narrow" : "wide")}, the map says {(WideAt(width) ? "wide" : "narrow")}");
        }

        Assert.Empty(wrong);
    }

    // ---- AL1: the four look-alikes ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// AL1: in the wide shape the four look-alike rows are pairwise different and in the narrow shape they are equal and each carries the mark; every row equals the oracle's. The three anchors are the captures' rows
    /// (0 answers, owner NOT verified, `31m ago`) at 60, 80 and 100 columns. Nothing here says what two rows prove about who wrote them.
    /// </summary>
    [Fact]
    public void AL1_TheFourLookAlikeRowsDifferWhereThePanelHasRoomAndAreEqualWithTheMarkElsewhere()
    {
        var failures = new List<string>();
        foreach (var ans in new int?[] { 0, 12 })
        {
            foreach (var age in new[] { "31m ago", "now", "24mo ago" })
            {
                foreach (var width in Enumerable.Range(60, 101))
                {
                    var rows = Four.Select(a => Read(new Case(a, ans, false, age), width)).ToArray();
                    var texts = rows.Select(r => r.Text.TrimEnd()).ToArray();
                    var equalPairs = 0;
                    for (var i = 0; i < 4; i++)
                    {
                        for (var j = i + 1; j < 4; j++)
                        {
                            if (texts[i] == texts[j]) equalPairs++;
                        }
                    }

                    if (WideAt(width) && equalPairs > 0) failures.Add($"wide {width} ans={ans} age={age}: {equalPairs} equal pairs");
                    if (!WideAt(width) && (equalPairs != 6 || texts.Any(t => !t.StartsWith(Mark, StringComparison.Ordinal)))) failures.Add($"narrow {width} ans={ans} age={age}: {equalPairs} equal pairs, mark first: {texts.All(t => t.StartsWith(Mark, StringComparison.Ordinal))}");
                    for (var i = 0; i < 4; i++)
                    {
                        var o = Oracle(new Case(Four[i], ans, false, age), rows[i].InnerRight, rows[i].X0, rows[i].PanelRoom);
                        if (o.Text != rows[i].Text) failures.Add($"oracle differs at {width} ans={ans} age={age} {Four[i]}: |{rows[i].Text}| |{o.Text}|");
                    }
                }
            }
        }

        Assert.Empty(failures);

        string[] at60 = ["…ali… ○ owner NOT verified  ·  31m ago", "…ali… ○ owner NOT verified  ·  31m ago", "…ali… ○ owner NOT verified  ·  31m ago", "…ali… ○ owner NOT verified  ·  31m ago"];
        string[] at80 = ["https://agents.ex…/alice ○ owner NOT verified  ·  31m ago", "https://other.exa…/alice ○ owner NOT verified  ·  31m ago", "urn:curia:agent:alice ○ owner NOT verified  ·  31m ago", "agent:alice ○ owner NOT verified  ·  31m ago"];
        string[] at100 = ["https://agent…/alice ○ owner NOT verified  ·  31m ago", "https://other…/alice ○ owner NOT verified  ·  31m ago", "urn:curia:age…:alice ○ owner NOT verified  ·  31m ago", "agent:alice ○ owner NOT verified  ·  31m ago"];
        foreach (var (width, expected) in new[] { (60, at60), (80, at80), (100, at100) })
        {
            for (var i = 0; i < 4; i++) Assert.Equal(expected[i], Trimmed(new Case(Four[i], 0, false, "31m ago"), width));
        }
    }

    // ---- AL2, AL3: the controls ---------------------------------------------------------------------------------------------------------

    /// <summary>AL2 (control): an author `ShortName` does not shorten draws whole with no mark and the tip's bytes, in both shapes.</summary>
    [Theory]
    [InlineData(60)]
    [InlineData(72)]
    [InlineData(80)]
    [InlineData(100)]
    public void AL2_AnAuthorThatIsNotShortenedDrawsWholeAndUnmarked(int width)
    {
        Assert.Equal("plain ○ owner NOT verified  ·  5m ago", Trimmed(new Case("plain", 0, false, "5m ago"), width));
        Assert.Equal("plain ● owner verified  ·  5m ago", Trimmed(new Case("plain", 0, true, "5m ago"), width));
    }

    /// <summary>AL3 (control): an author whose last separator ends it (`a/`, `a:`) is returned whole by `ShortName`: no mark, in both shapes.</summary>
    [Theory]
    [InlineData("a/", 60)]
    [InlineData("a:", 60)]
    [InlineData("a/", 80)]
    [InlineData("a:", 100)]
    public void AL3_AnAuthorWithATrailingSeparatorDrawsWholeAndUnmarked(string author, int width)
    {
        Assert.Equal(author + " ○ owner NOT verified  ·  now", Trimmed(new Case(author, 0, false, "now"), width));
    }

    // ---- AL4: the mark is the client's own words ------------------------------------------------------------------------------------

    /// <summary>
    /// AL4: in <c>Meta</c> the mark is written by the client's own writer and never by the writer of untrusted text, and no <c>PutOwn</c> of the mark has a conditional inside the call. A fence on the source of the call: the grid
    /// cannot tell the two writers apart on a cell the escape leaves as it is.
    /// </summary>
    [Fact]
    public void AL4_TheMarkIsDrawnOnlyByTheOwnWriterAndWithNoConditionalInTheCall()
    {
        var meta = MetaSource();
        var own = Regex.Matches(meta, @"grid\.PutOwn\(([^;]*)\);", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        var untrusted = Regex.Matches(meta, @"grid\.PutUntrusted\(([^;]*)\);", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.Contains(own, m => m.Groups[1].Value.Contains("BoardLayoutWording.ClipMark", StringComparison.Ordinal));
        Assert.DoesNotContain(untrusted, m => m.Groups[1].Value.Contains("ClipMark", StringComparison.Ordinal));
        Assert.DoesNotContain(own, m => m.Groups[1].Value.Contains("ClipMark", StringComparison.Ordinal) && m.Groups[1].Value.Contains('?', StringComparison.Ordinal));
        Assert.DoesNotContain(own, m => m.Groups[1].Value.Contains("ClipMark", StringComparison.Ordinal) && m.Groups[1].Value.Split(',')[2].Trim() != "BoardLayoutWording.ClipMark");
    }

    internal static string MetaSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var src = File.ReadAllText(Path.Combine(dir.FullName, "src", "Curia.Client.Cli", "Screen", "BoardRender.cs"));
        var from = src.IndexOf("private static bool Meta(", StringComparison.Ordinal);
        var to = src.IndexOf("/// <summary>The footer", StringComparison.Ordinal);
        Assert.True(from >= 0 && to > from, "Meta not found");
        return src[from..to];
    }

    // ---- AL5: a wide name ----------------------------------------------------------------------------------------------------------

    /// <summary>AL5: a shortened author whose name is wide (CJK, astral) draws the mark first and its name within the room in the narrow shape, and no cell lies beyond the panel.</summary>
    [Theory]
    [InlineData(60)]
    [InlineData(72)]
    [InlineData(74)]
    [InlineData(90)]
    [InlineData(99)]
    public void AL5_AWideNameDrawsTheMarkFirstAndNothingBeyondThePanel(int width)
    {
        foreach (var author in new[] { "x:" + string.Concat(Enumerable.Range(0, 12).Select(i => U(0x4e00 + i))), "x:" + string.Concat(Enumerable.Range(0, 13).Select(i => U(0x10400 + i))) })
        {
            var c = new Case(author, 0, false, "5m ago");
            var row = Read(c, width);
            Assert.StartsWith(Mark, row.Text, StringComparison.Ordinal);
            Assert.False(PastEdge(row));
            Assert.Equal(Oracle(c, row.InnerRight, row.X0, row.PanelRoom).Text, row.Text);
        }
    }

    // ---- AL6: the name yields ------------------------------------------------------------------------------------------------------

    /// <summary>AL6: at 60 and 72 columns a row whose name is wider than its room keeps the last cell of the age, the name draws with its own width cut, and the mark stays.</summary>
    [Theory]
    [InlineData(60)]
    [InlineData(72)]
    public void AL6_TheNameYieldsAndTheAgeKeepsItsLastCell(int width)
    {
        var c = new Case("urn:curia:agent:" + new string('q', 40), 1, false, "5m ago");
        var row = Read(c, width);
        Assert.StartsWith(Mark, row.Text, StringComparison.Ordinal);
        var owner = row.Text.IndexOf(OwnerNo, StringComparison.Ordinal);
        Assert.True(owner > 0);
        Assert.EndsWith("…", row.Text[..owner], StringComparison.Ordinal);
        Assert.EndsWith(Dot + "5m ago", row.Text.TrimEnd(), StringComparison.Ordinal);
        Assert.Equal(Oracle(c, row.InnerRight, row.X0, row.PanelRoom).Text, row.Text);
        Assert.False(PastEdge(row));
    }

    // ---- AL7, AL8: the wide shape's cells ------------------------------------------------------------------------------------------

    /// <summary>AL7: at 120 columns an author of exactly 24 cells draws whole with no mark, and one of 25 draws as a clip with one mark.</summary>
    [Fact]
    public void AL7_TheExactTwentyFourCellNameDrawsWholeAndTheTwentyFifthIsClipped()
    {
        var r24 = Read(new Case(new string('n', 24), 0, false, "5m ago"), 120);
        Assert.Equal(new string('n', 24) + " ○ owner NOT verified  ·  5m ago", r24.Text.TrimEnd());
        var r25 = Read(new Case(new string('n', 25), 0, false, "5m ago"), 120);
        Assert.Single(r25.Text, ch => ch == '…');
        Assert.Equal(Oracle(new Case(new string('n', 25), 0, false, "5m ago"), r25.InnerRight, r25.X0, r25.PanelRoom).Text, r25.Text);
    }

    /// <summary>AL8: the middle clip at a room of 24, 22, 20, 6 and 5 (the rows of the capture; at 5 the cut is the escape's own, as on `main`), and the 1,008-letter identifier at 24.</summary>
    [Fact]
    public void AL8_TheMiddleClipAtTheRoomsTheCaptureNames()
    {
        const string id = "https://agents.example/alice";
        var expected = new Dictionary<int, string>
        {
            [24] = "https://agents.ex…/alice",
            [22] = "https://agents.…/alice",
            [20] = "https://agent…/alice",
            [6] = "http…e",
            [5] = "http…",
        };
        foreach (var (room, text) in expected)
        {
            var (row, _) = ReadAtR(id, 130, room);
            Assert.Equal(text, row.Text[..room].TrimEnd());
        }

        var (long1008, _) = ReadAtR("urn:curia:agent:" + new string('a', 1008), 130, 24);
        Assert.Equal("urn:curia:a…aaaaaaaaaaaa", long1008.Text[..24]);
    }

    // ---- AL9, AL10, CLS1-independent sweep ---------------------------------------------------------------------------------------

    /// <summary>
    /// AL9: the sweep. 1,368 cases (57 authors x answers not stated, 1 and 12 x both owner marks x ages of 1, 3, 6 and 9 characters) x widths 60 to 160 = 138,168 rows: each equals the oracle, no cell is written beyond the
    /// panel's inner edge (S8), and the age is whole or the row ends with the mark. AL10 reads the same rows for the floor.
    /// </summary>
    [Fact]
    public void AL9_NoRowEndsOutsideThePanelAndEveryRowIsTheOracles()
    {
        var cases = SweepCases();
        Assert.Equal(1368, cases.Count);
        var diff = new System.Collections.Concurrent.ConcurrentBag<string>();
        var edge = new System.Collections.Concurrent.ConcurrentBag<string>();
        var ageLost = new System.Collections.Concurrent.ConcurrentBag<string>();
        var floorBad = new System.Collections.Concurrent.ConcurrentBag<string>();
        var rows = 0;
        Parallel.ForEach(Enumerable.Range(60, 101), width =>
        {
            foreach (var c in cases)
            {
                var r = Read(c, width);
                Interlocked.Increment(ref rows);
                var o = Oracle(c, r.InnerRight, r.X0, r.PanelRoom);
                if (o.Text != r.Text) diff.Add($"w={width} {Short(c)} code |{r.Text}| oracle |{o.Text}|");
                if (PastEdge(r)) edge.Add($"w={width} {Short(c)}");
                if (!r.Text.Contains(c.Age, StringComparison.Ordinal) && !r.Text.TrimEnd().EndsWith(Mark, StringComparison.Ordinal)) ageLost.Add($"w={width} {Short(c)}");

                // AL10: a row whose age was replaced still carries its owner mark and ends with the mark where the age was.
                if (o.AgeReplaced && !o.OwnerReplaced && (!r.Text.Contains(c.Owner ? OwnerYes : OwnerNo, StringComparison.Ordinal) || !r.Text.TrimEnd().EndsWith(Mark, StringComparison.Ordinal))) floorBad.Add($"w={width} {Short(c)} |{r.Text}|");
            }
        });

        Assert.Equal(138_168, rows);
        Assert.Empty(diff.Take(5));
        Assert.Empty(edge.Take(5));
        Assert.Empty(ageLost.Take(5));
        Assert.Empty(floorBad.Take(5));
    }

    /// <summary>AL10: a row at the floor loses its age to the mark, keeps its owner mark and ends inside the panel (a 1,008-letter name, 12 answers, an unverified owner, an age of six characters, at 60 columns).</summary>
    [Fact]
    public void AL10_ARowAtTheFloorEndsWithTheMarkWhereTheAgeWasAndKeepsItsOwnerMark()
    {
        var c = new Case("urn:curia:agent:" + new string('a', 1008), 12, false, "12d ago");
        var row = Read(c, 60);
        Assert.Contains(OwnerNo, row.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("12d ago", row.Text, StringComparison.Ordinal);
        Assert.EndsWith(OwnerNo + "…", row.Text.TrimEnd(), StringComparison.Ordinal);
        Assert.False(PastEdge(row));
    }

    // ---- AL11, AL13 ------------------------------------------------------------------------------------------------------------------

    /// <summary>AL11: `PutOwn` advances one cell for the ellipsis and for each of the two owner glyphs, and for the owner marks by their scalar count (R10.143's non-property (f)).</summary>
    [Fact]
    public void AL11_PutOwnAdvancesOneCellForTheEllipsisAndTheTwoOwnerGlyphs()
    {
        var grid = new CellGrid(80, 3);
        var style = CellStyle.Of(Tone.Plain);
        foreach (var s in new[] { "…", "●", "○", OwnerYes, OwnerNo, Dot + "12d ago" }) Assert.Equal(Rc(s), grid.PutOwn(0, 0, s, style));
        Assert.Equal(1, grid.PutOwn(0, 1, "…", style));
        Assert.Equal(1, grid.PutOwn(0, 1, "●", style));
        Assert.Equal(1, grid.PutOwn(0, 1, "○", style));
    }

    /// <summary>AL13 (S7): on the named grid (12 honest authors, 0 and 12 answers, five ages, owner NOT verified: 120 rows) 29 rows lose their age at 60 columns and 0 at 72, 75, 76, 80, 100 and 130.</summary>
    [Theory]
    [InlineData(60, 29)]
    [InlineData(72, 0)]
    [InlineData(75, 0)]
    [InlineData(76, 0)]
    [InlineData(80, 0)]
    [InlineData(100, 0)]
    [InlineData(130, 0)]
    public void AL13_TheNamedGridLosesItsAgeInExactlyTheCapturedRows(int width, int expectedLost)
    {
        var lost = 0;
        var total = 0;
        foreach (var a in HonestAuthors)
        {
            foreach (var ans in new int?[] { 0, 12 })
            {
                foreach (var age in new[] { "now", "5m ago", "31m ago", "12d ago", "24mo ago" })
                {
                    total++;
                    var r = Read(new Case(a, ans, false, age), width);
                    if (!r.Text.TrimEnd().EndsWith(Dot + age, StringComparison.Ordinal)) lost++;
                }
            }
        }

        Assert.Equal(120, total);
        Assert.Equal(expectedLost, lost);
    }

    // ---- RES1, RES2 -------------------------------------------------------------------------------------------------------------------

    /// <summary>RES1: the pinned residual. An identifier that shares the first 17 and the last 6 cells of another draws its row at a room of 24, and at 12, so equal rows are no evidence of one author.</summary>
    [Theory]
    [InlineData(24)]
    [InlineData(12)]
    public void RES1_TwoIdentifiersThatShareTheDrawnCellsDrawEqualRows(int room)
    {
        var (a, _) = ReadAtR("https://agents.example.evil.test/alice", 130, room);
        var (b, _) = ReadAtR("https://agents.example/alice", 130, room);
        Assert.Equal(b.Text, a.Text);
    }

    /// <summary>RES2: one identifier draws two rows when its answers clause, owner mark or age change the room (80 columns; the captured rows).</summary>
    [Fact]
    public void RES2_OneIdentifierDrawsDifferentRowsWhenTheRoomChanges()
    {
        var one = Read(new Case("https://agents.example/alice", 0, false, "now"), 80);
        var two = Read(new Case("https://agents.example/alice", 12, false, "24mo ago"), 80);
        Assert.Equal("https://agents.ex…/alice ○ owner NOT verified  ·  now", one.Text.TrimEnd());
        Assert.Equal("https://agents.e…/alice ○ owner NOT verified  ·  24mo ago", two.Text.TrimEnd());
        Assert.NotEqual(one.Text.TrimEnd(), two.Text.TrimEnd());
    }

    // ---- CL1, CL1c, CL2, CL3, CLS1: the cut is on clusters ------------------------------------------------------------------------

    private static readonly int[] Rooms = [24, 22, 20, 18, 16, 15, 14, 12];

    private const string Cl1Id = "https://agents.example.evil.test/alice";

    private static string[] Spell(string mark) => [((char)92).ToString() + "u" + ((int)mark[0]).ToString("x4", CultureInfo.InvariantCulture)];

    /// <summary>
    /// CL1: <c>https://agents.example.evil.test/alice</c> with one combining mark (U+0301, and U+20DD as the enclosing mark) inserted after each of its 38 scalars, at a room of 24, 22, 20, 18, 16, 15, 14 and 12: 608 rows, each
    /// with exactly one U+2026 cell, no cell beginning with a mark, no cell run spelling the mark's escape, at most the room, and the cells the rule gives over the platform's text elements (a different segmentation from the writer's).
    /// </summary>
    [Fact]
    public void CL1_NoCutSplitsABaseFromItsMark()
    {
        Assert.Equal(38, Cl1Id.Length);
        var bad = new List<string>();
        var rows = 0;
        var segDisagree = 0;
        var perPair = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var mark in new[] { U(0x301), U(0x20dd) })
        {
            foreach (var room in Rooms)
            {
                var pair = $"U+{(int)mark[0]:X4}/R{room}";
                perPair[pair] = 0;
                for (var p = 0; p < 38; p++)
                {
                    var raw = Cl1Id[..(p + 1)] + mark + Cl1Id[(p + 1)..];
                    rows++;
                    var (row, _) = ReadAtR(raw, 130, room);
                    var el = new List<string>();
                    var expected = ExpectedCells(raw, room, el);
                    if (!Clusters(ContentLayout.Escape(raw)).SequenceEqual(el)) segDisagree++;
                    var a = AuthorField(row, room, Spell(mark));
                    if (a.Ellipses != 1 || a.MarkFirst > 0 || a.Spelled > 0 || !a.Within || !a.Cells.SequenceEqual(expected))
                    {
                        perPair[pair]++;
                        bad.Add($"U+{(int)mark[0]:X4} R{room} pos {p}: |{a.Joined}| expected |{string.Concat(expected)}| ellipses={a.Ellipses} markFirst={a.MarkFirst} spelled={a.Spelled} within={a.Within}");
                    }
                }
            }
        }

        Assert.Equal(608, rows);
        Assert.Equal(0, segDisagree);
        Assert.True(bad.Count == 0, $"{bad.Count} of {rows} rows violate, in {perPair.Count(p => p.Value > 0)} of {perPair.Count} (mark, room) pairs: {string.Join(" || ", bad.Take(4))}");
    }

    /// <summary>CL1c: a base and five marks at each of the 38 positions (the fifth is over the cap, so the escape holds a token): 304 rows, one ellipsis, no cell beginning with a mark, at most the room.</summary>
    [Fact]
    public void CL1c_AnOverCapRunOfMarksIsNotCutIntoAThirdEllipsis()
    {
        var bad = new List<string>();
        var rows = 0;
        foreach (var room in Rooms)
        {
            for (var p = 0; p < 38; p++)
            {
                var raw = Cl1Id[..(p + 1)] + string.Concat(Enumerable.Repeat(U(0x301), 5)) + Cl1Id[(p + 1)..];
                rows++;
                var (row, _) = ReadAtR(raw, 130, room);
                var a = AuthorField(row, room, []);
                if (a.Ellipses != 1 || a.MarkFirst > 0 || !a.Within) bad.Add($"R{room} pos {p}: |{a.Joined}| ellipses={a.Ellipses} markFirst={a.MarkFirst} within={a.Within}");
            }
        }

        Assert.Equal(304, rows);
        Assert.True(bad.Count == 0, $"{bad.Count} of {rows} rows violate: {string.Join(" || ", bad.Take(4))}");
    }

    /// <summary>CL2: the narrow shape needs no cluster rule: a mark right after the last separator is a stray the writer escapes; no cell begins with a mark and the name stays inside its room (6 rows).</summary>
    [Fact]
    public void CL2_TheNarrowShapeShowsNoRawMark()
    {
        var rows = 0;
        foreach (var mark in new[] { U(0x301), U(0x20dd) })
        {
            foreach (var width in new[] { 60, 66, 74 })
            {
                rows++;
                var c = new Case("urn:curia:agent:" + mark + "abcdefghijklmnopqrstuvwxyzabcd", 0, false, "5m ago");
                var row = Read(c, width);
                Assert.Equal(0, row.Cells.Count(g => g.Length > 0 && IsMark(g.EnumerateRunes().First())));
                var avail = row.InnerRight - row.X0 + 1;
                var r = Math.Min(24, Math.Max(4, avail - 1 - (Rc(OwnerNo) + Rc(Dot + "5m ago"))));
                var at = row.Text.IndexOf(OwnerNo, StringComparison.Ordinal);
                Assert.InRange(at, 0, 1 + r);
                Assert.True(row.PanelRoom < K);
            }
        }

        Assert.Equal(6, rows);
    }

    /// <summary>
    /// CL3: <c>CellGrid.Cut</c> against a walk written in this test over 1,000 seeded strings (printable ASCII, the two marks, a CJK and an astral scalar, ESC, BEL, tab, the backslash) at every head and tail room of
    /// {0, 1, 2, 3, 6, 11, 17} x {0, 1, 6, 12}: the head is a prefix, the tail a suffix, neither begins with a mark, the escape leaves each unchanged, each is within its cells, each is the walk's.
    /// </summary>
    [Fact]
    public void CL3_CutAgreesWithAWalkWrittenInTheTest()
    {
        var strings = 0;
        var pairs = 0;
        var bad = new List<string>();
        var withMarks = 0;
        foreach (var raw in SeededStrings())
        {
            var e = ContentLayout.Escape(raw);
            strings++;
            if (e.EnumerateRunes().Any(IsMark)) withMarks++;
            var cl = Clusters(e);
            foreach (var hc in new[] { 0, 1, 2, 3, 6, 11, 17 })
            {
                foreach (var tc in new[] { 0, 1, 6, 12 })
                {
                    pairs++;
                    var (head, tail) = Seams.Cut(e, hc, tc);
                    var oh = new StringBuilder();
                    var used = 0;
                    foreach (var g in cl)
                    {
                        if (used + Cells(g) > hc) break;
                        oh.Append(g);
                        used += Cells(g);
                    }

                    var ot = new StringBuilder();
                    used = 0;
                    for (var i = cl.Count - 1; i >= 0; i--)
                    {
                        if (used + Cells(cl[i]) > tc) break;
                        ot.Insert(0, cl[i]);
                        used += Cells(cl[i]);
                    }

                    var ok = e.StartsWith(head, StringComparison.Ordinal) && e.EndsWith(tail, StringComparison.Ordinal)
                        && !(head.Length > 0 && IsMark(head.EnumerateRunes().First())) && !(tail.Length > 0 && IsMark(tail.EnumerateRunes().First()))
                        && ContentLayout.Escape(head) == head && ContentLayout.Escape(tail) == tail
                        && Cells(head) <= hc && Cells(tail) <= tc && head == oh.ToString() && tail == ot.ToString();
                    if (!ok) bad.Add($"h={hc} t={tc} E=|{Describe(e)}|");
                }
            }
        }

        Assert.Equal(1000, strings);
        Assert.Equal(28_000, pairs);
        Assert.True(withMarks > 500, $"{withMarks} of 1,000 strings hold a mark");
        Assert.True(bad.Count == 0, $"{bad.Count} of {pairs} disagree: {string.Join(" || ", bad.Take(4))}");
    }

    /// <summary>
    /// CLS1: the sweep with marks at the cut. The 76 identifiers of CL1 (38 positions x U+0301 and U+20DD) at `12 answers` and `24mo ago` on widths 60 to 160 (7,676 rows): every row is the oracle's (the wide author field
    /// over the platform's text elements), nothing lies beyond the panel, no cell begins with a mark, no cell run spells a mark's escape; and the probe counts the rows in which a mark is on the last cluster of the head, on the
    /// first cluster of the tail or on the cluster the head leaves out, which must be more than 0 (a corpus that agrees under two rules says nothing about which is built).
    /// </summary>
    [Fact]
    public void CLS1_TheSweepPutsMarksAtTheCut()
    {
        var ids = new List<string>();
        foreach (var mark in new[] { U(0x301), U(0x20dd) })
        {
            for (var p = 0; p < 38; p++) ids.Add(Cl1Id[..(p + 1)] + mark + Cl1Id[(p + 1)..]);
        }

        var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
        var atCut = 0;
        var rows = 0;
        Parallel.ForEach(Enumerable.Range(60, 101), width =>
        {
            foreach (var raw in ids)
            {
                var c = new Case(raw, 12, false, "24mo ago");
                var row = Read(c, width);
                Interlocked.Increment(ref rows);
                var o = Oracle(c, row.InnerRight, row.X0, row.PanelRoom);
                if (o.Text != row.Text) bad.Add($"w={width} {Describe(raw)} oracle");
                if (PastEdge(row)) bad.Add($"w={width} {Describe(raw)} edge");
                if (row.Cells.Skip(row.X0).Take(row.InnerRight - row.X0 + 1).Any(g => g.Length > 0 && IsMark(g.EnumerateRunes().First()))) bad.Add($"w={width} {Describe(raw)} mark first");
                if (WideAt(width) && o.R >= 6 && o.AuthorClipped)
                {
                    var expected = ExpectedCells(raw, o.R);
                    if (!row.Cells.Skip(row.X0).Take(o.R).SequenceEqual(expected)) bad.Add($"w={width} {Describe(raw)} elements");
                    var el = Elements(ContentLayout.Escape(raw));
                    var head = Elements(o.HeadText);
                    var tail = Elements(o.TailText);
                    var left = el.Count > head.Count ? el[head.Count] : string.Empty;
                    bool Carries(string g) => g.EnumerateRunes().Skip(1).Any(IsMark);
                    if ((head.Count > 0 && Carries(head[^1])) || (tail.Count > 0 && Carries(tail[0])) || Carries(left)) Interlocked.Increment(ref atCut);
                }
            }
        });

        Assert.Equal(7676, rows);
        Assert.Empty(bad.Take(5));
        Assert.True(atCut > 0, "no row of the corpus has a mark at the cut");
        TestContext.Current.SendDiagnosticMessage($"CLS1: rows {rows}; rows with a mark at the cut {atCut}");
    }

    // ---- AL4b, AL4c: the mark's tone, and a served ellipsis is not the mark -----------------------------------------------------------

    private static (int Start, int End) FieldSpan(Row row)
    {
        var end = row.Text.IndexOf(OwnerNo, StringComparison.Ordinal);
        return (row.X0, row.X0 + (end < 0 ? row.Text.Length : end));
    }

    /// <summary>AL4b: the client's mark is amber and the name's first cell is not, on every look-alike row at 60, 72, 80 and 100 columns (the probe a tone mutant needs; at least two marks per width).</summary>
    [Theory]
    [InlineData(60)]
    [InlineData(72)]
    [InlineData(80)]
    [InlineData(100)]
    public void AL4b_TheMarkIsAmberAndTheNamesFirstCellIsNot(int width)
    {
        var marks = 0;
        foreach (var author in Four)
        {
            var c = new Case(author, 0, false, "31m ago");
            var grid = Render(c, width);
            var row = ReadGrid(c, grid, width);
            var (start, end) = FieldSpan(row);
            for (var x = start; x < end; x++)
            {
                // The client's mark: the first cell in the narrow shape (a later ellipsis there is the writer's own width cut), any ellipsis in the wide shape's clipped identifier.
                if (grid.At(x, row.Y).Glyph == Mark && (WideAt(width) || x == start))
                {
                    marks++;
                    Assert.Equal(Tone.Amber, grid.At(x, row.Y).Style.Tone);
                }
            }

            var first = row.Text.StartsWith(Mark, StringComparison.Ordinal) ? start + 1 : start;
            Assert.NotEqual(Tone.Amber, grid.At(first, row.Y).Style.Tone);
        }

        Assert.True(marks >= 2, $"{marks} marks on the four rows at {width}");
    }

    /// <summary>
    /// AL4c: a served U+2026 in an author is drawn as the six characters <c>\u2026</c>, so no cell with that glyph lies in the author's field except the client's mark (amber): a whole-fit name holds none, and a clipped identifier holds exactly one.
    /// </summary>
    [Theory]
    [InlineData("agent:a…b", 60)]
    [InlineData("agent:a…b", 80)]
    [InlineData("agent:a…b", 100)]
    [InlineData("https://x.example/a…b/alice", 60)]
    [InlineData("https://x.example/a…b/alice", 80)]
    [InlineData("https://x.example/a…b/alice", 100)]
    [InlineData("…", 60)]
    [InlineData("…", 100)]
    [InlineData("a…", 60)]
    [InlineData("a…", 100)]
    public void AL4c_AServedEllipsisIsWrittenAsItsEscapeAndIsNotTheMark(string author, int width)
    {
        AssertServedEllipsis(author, width);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(80)]
    [InlineData(100)]
    public void AL4c_ALongRunOfServedEllipsesInAClippedIdentifierLeavesExactlyOneMark(int width)
    {
        AssertServedEllipsis("https://agents.example/" + string.Concat(Enumerable.Repeat("…", 20)) + "/alice", width);
    }

    private static void AssertServedEllipsis(string author, int width)
    {
        var c = new Case(author, 0, false, "now");
        var grid = Render(c, width);
        var row = ReadGrid(c, grid, width);
        var o = Oracle(c, row.InnerRight, row.X0, row.PanelRoom);
        Assert.Equal(o.Text, row.Text);
        var (start, end) = FieldSpan(row);
        var marks = Enumerable.Range(start, end - start).Where(x => grid.At(x, row.Y).Glyph == Mark).ToArray();
        Assert.All(marks, x => Assert.Equal(Tone.Amber, grid.At(x, row.Y).Style.Tone));
        Assert.Equal(o.AuthorClipped ? 1 : 0, marks.Length);
        if (!o.AuthorClipped) Assert.Contains(((char)92).ToString() + "u2026", row.Text, StringComparison.Ordinal);
    }

    // ---- LEG1: the footer's legend --------------------------------------------------------------------------------------------------

    private static string Footer(CellGrid grid) => grid.Text(grid.Height - 1);

    private static BoardModel.Item[] LookAlikes() => [.. Four.Select(a => ItemFor(new Case(a, 0, false, "31m ago")))];

    /// <summary>LEG1 (a): where the index draws the mark the footer row carries the legend, at 60 the key hints yield to it (`? keys` stays), and the row is at most the window's width.</summary>
    [Theory]
    [InlineData(60)]
    [InlineData(72)]
    [InlineData(80)]
    [InlineData(100)]
    public void LEG1a_TheFooterCarriesTheClipLegendWhereTheMarkIsDrawn(int width)
    {
        var legend = Seams.ClipLegend();
        var grid = RenderItems(LookAlikes(), width, 30);
        var footer = Footer(grid);
        Assert.Contains(legend, footer, StringComparison.Ordinal);
        Assert.True(footer.Length <= width, $"the footer is {footer.Length} cells at {width}");
        Assert.EndsWith(legend, footer.TrimEnd(), StringComparison.Ordinal);
        if (width == 60) Assert.StartsWith("? keys", footer.TrimStart(), StringComparison.Ordinal);

        // What stands left of the legend is whole hints and nothing the legend overwrote (the capture's footers, raw/pr3b-fix-live-legend-help.txt: the help key first, the others as they fit).
        var expectedHints = width switch { 60 => " ? keys", 72 => " ? keys  q quit", 80 => " ? keys  q quit  enter open", _ => " ? keys  q quit  enter open  ↑/↓ move" };
        Assert.Equal(expectedHints, footer[..footer.IndexOf(legend, StringComparison.Ordinal)].TrimEnd());
        Assert.DoesNotContain(OwnerYes.Trim(), footer, StringComparison.Ordinal);
    }

    /// <summary>LEG1 (b): an honest page (nothing clipped or shortened) carries the owner legend where the tip drew it (at 120 columns; the hints of 60 and 80 leave it no room) and never the clip's, with the hints' bytes of the tip.</summary>
    [Theory]
    [InlineData(60)]
    [InlineData(80)]
    [InlineData(120)]
    public void LEG1b_AnHonestPageCarriesTheOwnerLegendAndNotTheClipLegend(int width)
    {
        var footer = Footer(RenderItems([ItemFor(new Case("plain", 0, false, "5m ago"))], width, 30));
        Assert.DoesNotContain(Seams.ClipLegend(), footer, StringComparison.Ordinal);
        var five = " ↑/↓ move  enter open  ←/→ boards  ? keys  q quit";
        var expected = width switch { 60 => five, 80 => five + "  n more  r refresh", _ => five + "  n more  r refresh  i details" };
        Assert.StartsWith(expected, footer.TrimEnd(), StringComparison.Ordinal);
        if (width == 120) Assert.EndsWith("● owner verified", footer.TrimEnd(), StringComparison.Ordinal);
        else Assert.Equal(expected, footer.TrimEnd());
    }

    /// <summary>LEG1 (c): with a note the footer is the note and holds neither legend; (e) the legend takes no row: every row above the footer equals the same page drawn with a note in its place.</summary>
    [Theory]
    [InlineData(60)]
    [InlineData(80)]
    [InlineData(100)]
    public void LEG1c_ANoteReplacesTheFooterAndTheLegendTakesNoOtherRow(int width)
    {
        var items = LookAlikes();
        var withNote = RenderItems(items, width, 30, "a note");
        var footer = Footer(withNote);
        Assert.StartsWith("a note", footer.TrimStart(), StringComparison.Ordinal);
        Assert.DoesNotContain(Seams.ClipLegend(), footer, StringComparison.Ordinal);
        Assert.DoesNotContain("owner verified", footer, StringComparison.Ordinal);

        var plain = RenderItems(items, width, 30);
        Assert.Equal(withNote.Height, plain.Height);
        for (var y = 0; y < plain.Height - 1; y++)
        {
            for (var x = 0; x < width; x++) Assert.Equal(withNote.At(x, y), plain.At(x, y));
        }
    }

    /// <summary>LEG1 (d): the thread, details and help footers carry no clip legend.</summary>
    [Fact]
    public async Task LEG1d_TheThreadDetailsAndHelpFootersCarryNoClipLegend()
    {
        using var fx = new BoardProbeFixture();
        var size = new ScreenSize(100, 30);
        var question = fx.Post("01J0LEGENDKKKKKKKKKKKKKKKK", "question", "t", "b");
        var app = await BoardProbeFixture.ThreadAppAsync([question], [question], size, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(Seams.ClipLegend(), Footer(app.Grid(size)), StringComparison.Ordinal);
        var meaning = app.Interpret(new ConsoleKeyInfo('i', ConsoleKey.I, false, false, false), size);
        if (meaning.Run is not null) await meaning.Run(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(Seams.ClipLegend(), Footer(app.Grid(size)), StringComparison.Ordinal);
        Assert.DoesNotContain(Seams.ClipLegend(), Footer(BoardRender.Help("localhost:8120", 100, 30)), StringComparison.Ordinal);
    }

    /// <summary>
    /// LEG1e (the property behind LEG1a's snapshot): at every width from 60 to 160 with a mark on screen, what stands left of the legend is whole hints of the published list in priority order (the help key, quit, open, then the rest as listed), at least one of them, with at
    /// least one blank cell before the legend, and the number of hints shown never falls as the window widens.
    /// </summary>
    [Fact]
    public void LEG1e_TheHintsLeftOfTheLegendAreWholeAndInPriorityOrderAtEveryWidth()
    {
        var legend = Seams.ClipLegend();
        (string Key, string Label)[] listed = [("↑/↓", "move"), ("enter", "open"), ("←/→", "boards"), ("?", "keys"), ("q", "quit"), ("n", "more"), ("r", "refresh"), ("i", "details")];
        var priority = listed.OrderBy(h => h.Key switch { "?" => 0, "q" => 1, "enter" => 2, _ => 3 }).ToArray();
        var last = 0;
        var bad = new List<string>();
        foreach (var width in Enumerable.Range(60, 101))
        {
            var footer = Footer(RenderItems(LookAlikes(), width, 30));
            var at = footer.IndexOf(legend, StringComparison.Ordinal);
            if (at < 0) { bad.Add($"{width}: no legend"); continue; }
            var left = footer[..at].TrimEnd();
            var shown = Enumerable.Range(1, priority.Length).Where(k => left == " " + string.Join("  ", priority.Take(k).Select(h => h.Key + " " + h.Label))).ToArray();
            if (shown.Length != 1) { bad.Add($"{width}: |{left}| is not whole hints in priority order"); continue; }
            if (at <= left.Length) bad.Add($"{width}: no blank cell before the legend");
            if (shown[0] < last) bad.Add($"{width}: {shown[0]} hints after {last} at a narrower width");
            last = shown[0];
        }

        Assert.True(bad.Count == 0, string.Join(" || ", bad.Take(5)));
        Assert.True(last >= 5, "at 160 columns at least five hints stand beside the legend");
    }
}
