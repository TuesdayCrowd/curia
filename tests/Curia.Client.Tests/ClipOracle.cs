using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using Curia.Client.Cli;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// The oracle and the readers of the board index's author cell (errata G151, R10.143). <b>Independence.</b> The oracle below is written from the published rule (R10.143's text; the record's SPEC 11.2, 11.3, 13.1 and 14.7) and calls
/// no <c>Meta</c>, <c>ShortName</c>, <c>IsShortened</c>, <c>LastSegmentCells</c>, <c>Cut</c> or <c>ItemOf</c>; it uses the grid only to read cells, <c>ContentLayout.Escape</c> for the escape (shared code, named as such) and its own copy of
/// R10.75's cell measure. The constant <see cref="K"/> and the map of widths are data from the captures <c>c-Z-c1-map.txt</c> and <c>c-Z-b2-shapes.txt</c> of the record, not read from the code.
/// </summary>
internal static class ClipOracle
{
    /// <summary>The panel room from which the wide shape is drawn (R10.143: 67 cells); a datum of the record, never read from the code under test.</summary>
    internal const int K = 67;

    internal const string Mark = "…";
    internal const string Dot = "  ·  ";
    internal const string OwnerYes = " ● owner verified";
    internal const string OwnerNo = " ○ owner NOT verified";

    /// <summary>A scalar written by code point, so a hostile or invisible character is never a raw character in this source.</summary>
    internal static string U(int codePoint) => char.ConvertFromUtf32(codePoint);

    internal sealed record Case(string Author, int? Answers, bool Owner, string Age);

    internal static int W(Rune r) => r.Value is >= 0x20 and <= 0x7E ? 1 : 2;

    internal static int Cells(string s)
    {
        var n = 0;
        foreach (var r in s.EnumerateRunes()) n += W(r);
        return n;
    }

    /// <summary>The author's escape as the index draws it: the writer's escape, and a served U+2026 as the six characters backslash, u, 2, 0, 2, 6 (so that the client's mark is the one such glyph in the cell).</summary>
    internal static string EscapeAuthor(string raw) => ContentLayout.Escape(raw).Replace("…", ((char)92).ToString() + "u2026", StringComparison.Ordinal);

    internal static int Rc(string s) => s.EnumerateRunes().Count();

    internal static bool IsMark(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark;

    /// <summary>The clusters of an escaped text by the category walk: a scalar that is not Mn or Me and the marks that follow it.</summary>
    internal static List<string> Clusters(string s)
    {
        var list = new List<string>();
        var cur = new StringBuilder();
        foreach (var r in s.EnumerateRunes())
        {
            if (!IsMark(r) && cur.Length > 0)
            {
                list.Add(cur.ToString());
                cur.Clear();
            }

            cur.Append(r.ToString());
        }

        if (cur.Length > 0) list.Add(cur.ToString());
        return list;
    }

    /// <summary>The text elements of the platform's segmentation: a different walk from the writer's, used by the cluster probes.</summary>
    internal static List<string> Elements(string s)
    {
        var l = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) l.Add((string)e.Current);
        return l;
    }

    internal static string AnswersText(int? n) => n is { } v ? v.ToString(CultureInfo.InvariantCulture) + (v == 1 ? " answer" : " answers") : "answers not stated";

    internal sealed record Drawn(string Text, string Shape, int R, int H, int T, bool AuthorClipped, bool AgeReplaced, bool OwnerReplaced, bool AtFloor, string HeadText, string TailText);

    private static void PutOwn(List<string> cells, string s)
    {
        foreach (var r in s.EnumerateRunes()) cells.Add(r.ToString());
    }

    private static void PutClusters(List<string> cells, IEnumerable<string> cl)
    {
        foreach (var c in cl)
        {
            cells.Add(c);
            for (var i = 1; i < Cells(c); i++) cells.Add(string.Empty);
        }
    }

    /// <summary>The cells the rule draws from <paramref name="x0"/> to <paramref name="innerRight"/>, one string per cell.</summary>
    internal static Drawn Oracle(Case c, int innerRight, int x0, int panelRoom)
    {
        var n = innerRight - x0 + 1;
        var cells = new List<string>();
        var owner = c.Owner ? OwnerYes : OwnerNo;
        var age = Dot + c.Age;
        var tail = Rc(owner) + Rc(age);
        var avail = n;
        var wide = panelRoom >= K;
        var sep = Math.Max(c.Author.LastIndexOf(':'), c.Author.LastIndexOf('/'));
        var shortened = sep >= 0 && sep < c.Author.Length - 1;
        var clipped = false;
        var r = 0;
        var h = 0;
        var t = 0;
        var floor = false;
        var headText = string.Empty;
        var tailText = string.Empty;
        if (wide)
        {
            r = Math.Min(24, Math.Max(4, avail - tail));
            floor = avail - tail < 4;
            var e = EscapeAuthor(c.Author);
            var cl = Clusters(e);
            if (Cells(e) <= r)
            {
                PutClusters(cells, cl);
            }
            else if (r >= 6)
            {
                clipped = true;
                var es = Math.Max(e.LastIndexOf(':'), e.LastIndexOf('/'));
                var w = Cells(es < 0 ? e : e[es..]);
                t = Math.Min(Math.Min(Math.Max(w, 6), 12), r - 5);
                h = r - 1 - t;
                var head = new List<string>();
                var used = 0;
                foreach (var g in cl)
                {
                    var gw = Cells(g);
                    if (used + gw > h) break;
                    head.Add(g);
                    used += gw;
                }

                PutClusters(cells, head);
                while (cells.Count < h) cells.Add(" ");
                headText = string.Concat(head);
                cells.Add(Mark);
                var tl = new List<string>();
                used = 0;
                for (var i = cl.Count - 1; i >= 0; i--)
                {
                    var gw = Cells(cl[i]);
                    if (used + gw > t) break;
                    tl.Insert(0, cl[i]);
                    used += gw;
                }

                tailText = string.Concat(tl);
                for (var i = 0; i < t - used; i++) cells.Add(" ");
                PutClusters(cells, tl);
            }
            else
            {
                clipped = true;
                var used = 0;
                var head = new List<string>();
                foreach (var g in cl)
                {
                    var gw = Cells(g);
                    if (used + gw > r - 1) break;
                    head.Add(g);
                    used += gw;
                }

                PutClusters(cells, head);
                cells.Add(Mark);
            }
        }
        else
        {
            if (shortened)
            {
                PutOwn(cells, Mark);
                clipped = true;
            }

            r = Math.Min(24, Math.Max(4, avail - (shortened ? 1 : 0) - tail));
            floor = avail - (shortened ? 1 : 0) - tail < 4;
            // The narrow name is the last segment of the ESCAPED text (R10.143, SPEC 15.2 item 2): a tab's width depends on the column it starts in, so the escape of the segment alone is not the segment of the escape.
            var whole = EscapeAuthor(c.Author);
            var cutAt = Math.Max(whole.LastIndexOf(':'), whole.LastIndexOf('/'));
            var e = ContentLayout.Escape(cutAt >= 0 && cutAt < whole.Length - 1 ? whole[(cutAt + 1)..] : whole); // the writer escapes the segment again: a mark that began it has no base there
            var cl = Clusters(e);
            if (Cells(e) <= r)
            {
                PutClusters(cells, cl);
            }
            else
            {
                var used = 0;
                var head = new List<string>();
                foreach (var g in cl)
                {
                    var gw = Cells(g);
                    if (used + gw > r - 1) break;
                    head.Add(g);
                    used += gw;
                }

                PutClusters(cells, head);
                cells.Add(Mark);
            }
        }

        var ownerReplaced = false;
        var ageReplaced = false;
        if (cells.Count + Rc(owner) <= n)
        {
            PutOwn(cells, owner);
            if (cells.Count + Rc(age) <= n)
            {
                PutOwn(cells, age);
            }
            else
            {
                ageReplaced = true;
                if (cells.Count < n) PutOwn(cells, Mark);
            }
        }
        else
        {
            ownerReplaced = true;
            ageReplaced = true;
            if (cells.Count < n) PutOwn(cells, Mark);
        }

        while (cells.Count < n) cells.Add(" ");
        return new Drawn(string.Concat(cells), wide ? "wide" : "narrow", r, h, t, clipped, ageReplaced, ownerReplaced, floor, headText, tailText);
    }

    internal sealed record Row(string Text, int Start, int InnerRight, int X0, int PanelRoom, string[] Cells, string[] Ref, int Rb, int Y);

    private static readonly ImmutableArray<BoardListRow> Boards = ImmutableArray.Create(new BoardListRow("rust", 3, 2, null));

    internal static BoardModel.Item ItemFor(Case c) =>
        new("01J0SWEEP00000000000000001", BoardModel.Standing.Verified, "T", c.Author, c.Owner, c.Answers, false, false, c.Age, DateTimeOffset.UnixEpoch);

    internal static CellGrid RenderItem(BoardModel.Item item, int width, int height = 24) =>
        BoardRender.Board(new BoardScreen("localhost:8120", Boards, 0, [item], 0, 0, false, null), width, height);

    internal static CellGrid RenderItems(IReadOnlyList<BoardModel.Item> items, int width, int height = 24, string? note = null) =>
        BoardRender.Board(new BoardScreen("localhost:8120", Boards, 0, [.. items], 0, 0, false, note), width, height);

    internal static CellGrid Render(Case c, int width, int height = 24) => RenderItem(ItemFor(c), width, height);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, string[]> RefRows = new();

    /// <summary>The meta row of the one item: its text from the column after the answers clause to the panel's inner edge, with the geometry read from the drawn grid.</summary>
    internal static Row Read(Case c, int width) => ReadGrid(c, Render(c, width), width);

    internal static Row ReadGrid(Case c, CellGrid grid, int width)
    {
        var clause = AnswersText(c.Answers) + Dot;
        var y = -1;
        for (var r = 1; r < grid.Height; r++)
        {
            if (grid.Text(r).Contains(clause, StringComparison.Ordinal))
            {
                y = r;
                break;
            }
        }

        Assert.True(y > 0, "no meta row at width " + width);
        var cellsRow = Enumerable.Range(0, width).Select(x => grid.At(x, y).Glyph).ToArray();
        var rb = Enumerable.Range(0, width).Last(x => grid.At(x, y - 1).Glyph == "│");
        var line = string.Concat(cellsRow);
        var start = line.IndexOf(clause, StringComparison.Ordinal);
        var x0 = start + clause.Length;
        var innerRight = rb - 1;
        var panelRoom = innerRight - start + 1;
        var text = string.Concat(cellsRow.Skip(x0).Take(innerRight - x0 + 1));
        var refCells = RefRows.GetOrAdd(width, w =>
        {
            var refGrid = Render(new Case("a", 0, false, "x"), w);
            return Enumerable.Range(0, w).Select(x => refGrid.At(x, y).Glyph).ToArray();
        });

        return new Row(text, start, innerRight, x0, panelRoom, cellsRow, refCells, rb, y);
    }

    /// <summary>Whether any cell at or beyond the border differs from a row that holds a plain author.</summary>
    internal static bool PastEdge(Row r)
    {
        for (var x = r.Rb; x < r.Cells.Length; x++)
        {
            if (r.Cells[x] != r.Ref[x]) return true;
        }

        return false;
    }

    internal static List<string> Authors()
    {
        var hostile = HostileValues().Select(h => h.Value).ToList();
        string Cjk(int n) => string.Concat(Enumerable.Range(0, n).Select(i => U(0x4e00 + i)));
        string Astral(int n) => string.Concat(Enumerable.Range(0, n).Select(i => U(0x10400 + i)));
        var a = new List<string>
        {
            "https://agents.example/alice", "https://other.example/alice", "urn:curia:agent:alice", "agent:alice", "plain", "https://x.example/", "a/b", "urn:curia:agent:honest", "urn:curia:agent:bob",
            "urn:curia:agent:" + new string('a', 1008), "x:" + new string('n', 22), "x:" + new string('n', 23), "x:" + new string('n', 24), "x:" + new string('n', 25),
            new string('n', 22), new string('n', 23), new string('n', 24), new string('n', 25),
            "x:" + Cjk(5), "x:" + Cjk(12), "x:" + Cjk(13), "x:" + Astral(12), "x:" + Astral(13),
            "agent:evil" + U(0x1b) + "]0;pwned" + U(7), "https://agents.example.evil.test/alice", "http://agents.example/alice", "https://agents.ex…/alice",
            "https://agents.e" + U(0x4f8b) + "xample/alice", "https://agents.e" + U(0x1F600) + "xample/alice",
        };
        foreach (var h in hostile)
        {
            a.Add("x:" + h);
            a.Add(h);
        }

        return a;
    }

    internal static readonly string[] HonestAuthors =
    [
        "urn:curia:agent:honest", "urn:curia:agent:bob", "urn:curia:agent:kq1", "urn:curia:agent:kq13", "urn:curia:agent:kq40", "urn:curia:agent:kq74", "urn:curia:agent:kq130",
        "urn:curia:agent:kd1", "urn:curia:agent:kd13", "plain", "https://x.example/b", "https://x.example/",
    ];

    /// <summary>The fourteen hostile values of the escape probes, each a scalar or a short run written by code point.</summary>
    internal static List<(string Name, string Value)> HostileValues() =>
    [
        ("RLO", U(0x202e)), ("ESC-OSC-BEL", U(0x1b) + "]0;x" + U(7)), ("LS", U(0x2028)), ("ZWSP", U(0x200b)), ("BOM", U(0xfeff)), ("TAG", U(0xE0041)), ("NEL", U(0x85)),
        ("PUA", U(0xF0000)), ("NUL", U(0)), ("TAB", U(9)), ("DEL", U(0x7f)), ("CSI", U(0x9b)), ("ESC", U(0x1b)), ("BEL", U(7)),
    ];

    /// <summary>The meta row of <paramref name="author"/> at <paramref name="width"/> with an age whose length sets the author's room <paramref name="room"/> (the answers clause held at 1).</summary>
    internal static (Row Row, string Age) ReadAtR(string author, int width, int room)
    {
        var probe = Read(new Case("a", 1, false, "x"), width);
        var avail = probe.InnerRight - probe.X0 + 1;
        var ageLen = avail - Rc(OwnerNo) - Rc(Dot) - room;
        var age = new string('x', ageLen);
        return (Read(new Case(author, 1, false, age), width), age);
    }

    /// <summary>
    /// The R cells the author field must show for a wide row, by R10.143's text over the platform's text elements (a different segmentation from the writer's category walk): the identifier whole when its escaped
    /// text fits, else the longest run of whole elements within <c>h</c> cells, the mark and the longest run within <c>t</c> cells.
    /// </summary>
    internal static List<string> ExpectedCells(string raw, int room, List<string>? elementsOut = null)
    {
        var e = EscapeAuthor(raw);
        var cl = Elements(e);
        elementsOut?.AddRange(cl);
        var cells = new List<string>();
        void Put(string c)
        {
            cells.Add(c);
            for (var i = 1; i < Cells(c); i++) cells.Add(string.Empty);
        }

        var total = cl.Sum(Cells);
        if (total <= room)
        {
            foreach (var c in cl) Put(c);
            while (cells.Count < room) cells.Add(" ");
            return cells;
        }

        var si = -1;
        for (var i = cl.Count - 1; i >= 0; i--)
        {
            if (cl[i].Length > 0 && (cl[i][0] == ':' || cl[i][0] == '/'))
            {
                si = i;
                break;
            }
        }

        var w = si < 0 ? total : cl.Skip(si).Sum(Cells);
        var t = Math.Min(Math.Min(Math.Max(w, 6), 12), room - 5);
        var h = room - 1 - t;
        var head = new List<string>();
        var used = 0;
        foreach (var g in cl)
        {
            if (used + Cells(g) > h) break;
            head.Add(g);
            used += Cells(g);
        }

        foreach (var g in head) Put(g);
        while (cells.Count < h) cells.Add(" ");
        cells.Add(Mark);
        var tl = new List<string>();
        used = 0;
        for (var i = cl.Count - 1; i >= 0; i--)
        {
            if (used + Cells(cl[i]) > t) break;
            tl.Insert(0, cl[i]);
            used += Cells(cl[i]);
        }

        for (var i = 0; i < t - used; i++) cells.Add(" ");
        foreach (var g in tl) Put(g);
        return cells;
    }

    /// <summary>The author field's cells of a row read at room <paramref name="room"/>, with what the cluster probes assert about them.</summary>
    internal static (int Ellipses, int MarkFirst, int Spelled, bool Within, string Joined, string[] Cells) AuthorField(Row row, int room, string[] spell)
    {
        var cells = row.Cells.Skip(row.X0).Take(room).ToArray();
        var ell = cells.Count(g => g.Contains('…', StringComparison.Ordinal));
        var mf = cells.Count(g => g.Length > 0 && IsMark(g.EnumerateRunes().First()));
        var joined = string.Concat(cells);
        var sp = spell.Count(x => joined.Contains(x, StringComparison.Ordinal));
        var after = string.Concat(row.Cells.Skip(row.X0 + room));
        return (ell, mf, sp, after.StartsWith(OwnerNo, StringComparison.Ordinal), joined, cells);
    }


    /// <summary>The 1,000 raw strings of CL3 and SEG1: 0 to 60 draws from printable ASCII, the two marks, a CJK and an astral scalar, ESC, BEL, tab and the backslash, by a generator written here (a runtime's own seeded generator is not specified across runtimes).</summary>
    internal static List<string> SeededStrings()
    {
        var alphabet = new List<string> { "a", "b", "z", ":", "/", ".", " ", U(0x301), U(0x20dd), U(0x4e2d), U(0x1F600), U(0x1b), U(7), U(9), ((char)92).ToString() };
        ulong state = 20261221;
        int Next(int bound)
        {
            state = unchecked((state * 6364136223846793005UL) + 1442695040888963407UL);
            return (int)((state >> 33) % (ulong)bound);
        }

        var list = new List<string>();
        for (var n = 0; n < 1000; n++)
        {
            var len = Next(61);
            var sb = new StringBuilder();
            for (var i = 0; i < len; i++) sb.Append(alphabet[Next(alphabet.Count)]);
            list.Add(sb.ToString());
        }

        return list;
    }

    internal static string Describe(string s) => string.Concat(s.EnumerateRunes().Select(r => r.Value is >= 0x20 and <= 0x7e ? r.ToString() : $"U+{r.Value:X4}"));

    internal static string Short(Case c) => $"[{Describe(c.Author.Length > 40 ? c.Author[..40] + "..." + c.Author.Length.ToString(CultureInfo.InvariantCulture) : c.Author)}] ans={c.Answers?.ToString(CultureInfo.InvariantCulture) ?? "-"} owner={c.Owner} age={c.Age}";

    /// <summary>The sweep's cases: 57 authors x answers (not stated, 1, 12) x owner (verified, not) x ages (1, 3, 6 and 9 characters) = 1,368.</summary>
    internal static List<Case> SweepCases()
    {
        var cases = new List<Case>();
        foreach (var a in Authors())
        {
            foreach (int? n in new int?[] { null, 1, 12 })
            {
                foreach (var owner in new[] { true, false })
                {
                    foreach (var age in new[] { "x", "now", "5m ago", "123456789" }) cases.Add(new Case(a, n, owner, age));
                }
            }
        }

        return cases;
    }

    /// <summary>The wide widths of the record's map (c-Z-c1-map.txt): 75 to 89 and 100 to 160.</summary>
    internal static bool WideAt(int width) => width is >= 75 and <= 89 or >= 100 and <= 160;

    /// <summary>Reflection accessors for the members the build adds, so a probe compiles and goes red by name before they exist.</summary>
    internal static class Seams
    {
        private const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal static (string Head, string Tail) Cut(string escaped, int headCells, int tailCells)
        {
            var m = typeof(CellGrid).GetMethod("Cut", All, [typeof(string), typeof(int), typeof(int)]);
            Assert.True(m is not null, "CellGrid.Cut(string, int, int) does not exist");
            var r = m.Invoke(null, [escaped, headCells, tailCells])!;
            var t = (ValueTuple<string, string>)r;
            return (t.Item1, t.Item2);
        }

        internal static int LastSegmentCells(string escaped)
        {
            var m = typeof(BoardRender).GetMethod("LastSegmentCells", All, [typeof(string)]);
            Assert.True(m is not null, "BoardRender.LastSegmentCells(string) does not exist");
            return (int)m.Invoke(null, [escaped])!;
        }

        internal static object? EscapedOf(BoardModel.Item item)
        {
            var p = typeof(BoardModel.Item).GetProperty("Escaped", All);
            Assert.True(p is not null, "BoardModel.Item has no member Escaped");
            return p.GetValue(item);
        }

        internal static string SourceOf(object escape) => (string)escape.GetType().GetProperty("Source", All)!.GetValue(escape)!;

        internal static string TextOf(object escape) => (string)escape.GetType().GetProperty("Text", All)!.GetValue(escape)!;

        internal static int CellsOf(object escape) => (int)escape.GetType().GetProperty("Cells", All)!.GetValue(escape)!;

        internal static string Id(string postId)
        {
            var m = typeof(ScreenCommand).GetMethod("Id", All, [typeof(string)]);
            Assert.True(m is not null, "ScreenCommand.Id(string) does not exist");
            return (string)m.Invoke(null, [postId])!;
        }

        internal static string ClipLegend()
        {
            var f = typeof(BoardLayoutWording).GetField("ClipLegend", All);
            Assert.True(f is not null, "BoardLayoutWording has no member ClipLegend");
            return (string)f.GetValue(null)!;
        }

        internal static string ClipHelp()
        {
            var f = typeof(BoardLayoutWording).GetField("ClipHelp", All);
            Assert.True(f is not null, "BoardLayoutWording has no member ClipHelp");
            return (string)f.GetValue(null)!;
        }
    }
}
