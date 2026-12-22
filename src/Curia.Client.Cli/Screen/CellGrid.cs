using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Curia.Client.Cli;

/// <summary>
/// A rectangle of styled cells, the board layout's drawing surface. <b>Every string a stranger wrote goes in through
/// <see cref="PutUntrusted"/></b>, which writes it as <see cref="ContentLayout.Escape"/> writes it (control, format, separator,
/// private-use and unassigned scalar values, unpaired surrogates and stray combining marks become <c>\uXXXX</c>) and clips it to
/// the room it is given; <see cref="PutOwn"/> is for this client's own constants and counts. <see cref="BoardWriter"/> refuses
/// a control character in any cell, so a defect in either is a throw and not a byte a terminal acts on.
/// </summary>
internal sealed class CellGrid
{
    private const string Ellipsis = "…";

    private readonly Cell[][] _cells;

    internal CellGrid(int width, int height)
    {
        Width = width;
        Height = height;
        _cells = new Cell[height][];
        for (var y = 0; y < height; y++)
        {
            _cells[y] = new Cell[width];
            Array.Fill(_cells[y], Cell.Blank);
        }
    }

    internal int Width { get; }

    internal int Height { get; }

    /// <summary>One cell: its glyph (a base and its marks; empty for the second half of a wide one), its look, and whether a terminal might draw it at another width than the grid assumes.</summary>
    internal readonly record struct Cell(string Glyph, CellStyle Style, bool Risky)
    {
        internal static Cell Blank { get; } = new(" ", CellStyle.Of(Tone.Plain), false);
    }

    internal Cell At(int x, int y) => _cells[y][x];

    /// <summary>This client's own text, one cell per scalar value, starting at <paramref name="x"/>; returns the column after it.</summary>
    internal int PutOwn(int x, int y, string text, CellStyle style)
    {
        ArgumentNullException.ThrowIfNull(text);

        foreach (var rune in text.EnumerateRunes())
        {
            Set(x, y, rune.ToString(), style, IsRisky(rune));
            x++;
        }

        return x;
    }

    /// <summary>
    /// A stranger's text, escaped and then clipped to <paramref name="room"/> cells (an ellipsis marks a cut); returns the column
    /// after what was written. A scalar value outside printable ASCII takes two cells, as <see cref="CellWidth"/> assumes (R10.75).
    /// </summary>
    internal int PutUntrusted(int x, int y, string? text, CellStyle style, int room)
    {
        if (room <= 0 || string.IsNullOrEmpty(text)) return x;

        var escaped = ContentLayout.Escape(text);
        var clusters = Clusters(escaped);
        var total = clusters.Sum(c => CellWidth.Of(c));
        var limit = total > room ? room - 1 : room;
        var used = 0;

        foreach (var cluster in clusters)
        {
            var width = CellWidth.Of(cluster);
            if (used + width > limit) break;

            var risky = width > 1;
            Set(x, y, cluster, style, risky);
            for (var i = 1; i < width; i++) Set(x + i, y, string.Empty, style, false);
            x += width;
            used += width;
        }

        if (total > room) x = PutOwn(x, y, Ellipsis, style);
        return x;
    }

    /// <summary>The cells of <paramref name="escaped"/> as clusters: a base with the marks that follow it.</summary>
    private static ImmutableArray<string> Clusters(string escaped)
    {
        var clusters = ImmutableArray.CreateBuilder<string>();
        var current = new StringBuilder();
        foreach (var rune in escaped.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            var isMark = category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark;
            if (!isMark && current.Length > 0)
            {
                clusters.Add(current.ToString());
                current.Clear();
            }

            current.Append(rune.ToString());
        }

        if (current.Length > 0) clusters.Add(current.ToString());
        return clusters.ToImmutable();
    }

    /// <summary>
    /// The head and the tail of already-escaped text for a clip (R10.143): the longest run of whole clusters from its start that fits <paramref name="headCells"/> cells, and the longest from its end that fits <paramref name="tailCells"/>. A cluster is a
    /// scalar that is not a combining mark and the marks that follow it, so no part begins with a mark and the escape (which keeps a mark only after a base) leaves each part as it is. A cluster that does not fit is left out whole. The tail is found by
    /// walking back from the end, so the work is the cells asked for and not the length of the text. It takes escaped text only: an unpaired surrogate makes <c>Rune.GetRuneAt</c> throw.
    /// </summary>
    internal static (string Head, string Tail) Cut(string escaped, int headCells, int tailCells)
    {
        ArgumentNullException.ThrowIfNull(escaped);

        var headEnd = 0;
        var used = 0;
        var at = 0;
        while (at < escaped.Length)
        {
            var end = at + Rune.GetRuneAt(escaped, at).Utf16SequenceLength;
            while (end < escaped.Length && IsMark(Rune.GetRuneAt(escaped, end))) end += Rune.GetRuneAt(escaped, end).Utf16SequenceLength;
            var width = CellsOf(escaped.AsSpan(at, end - at));
            if (used + width > headCells) break;
            used += width;
            headEnd = end;
            at = end;
        }

        var tailStart = escaped.Length;
        used = 0;
        var back = escaped.Length;
        while (back > 0)
        {
            var start = back;
            while (start > 0)
            {
                Rune.DecodeLastFromUtf16(escaped.AsSpan(0, start), out var rune, out var length);
                start -= length;
                if (!IsMark(rune)) break;
            }

            var width = CellsOf(escaped.AsSpan(start, back - start));
            if (used + width > tailCells) break;
            used += width;
            tailStart = start;
            back = start;
        }

        return (escaped[..headEnd], escaped[tailStart..]);
    }

    private static int CellsOf(ReadOnlySpan<char> text)
    {
        var width = 0;
        foreach (var rune in text.EnumerateRunes()) width += CellWidth.Of(rune);
        return width;
    }

    private static bool IsMark(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark;

    /// <summary>Blanks <paramref name="count"/> whole rows from <paramref name="y"/>: what a screen shows where it declines to draw a card's content.</summary>
    internal void ClearRows(int y, int count)
    {
        for (var row = y; row < Math.Min(Height, y + count); row++)
        {
            for (var x = 0; x < Width; x++) _cells[row][x] = Cell.Blank;
        }
    }

    internal void Fill(int x, int y, int width, CellStyle style)
    {
        for (var i = 0; i < width; i++) Set(x + i, y, " ", style, false);
    }

    internal void Restyle(int x, int y, int width, Func<CellStyle, CellStyle> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        for (var i = 0; i < width; i++)
        {
            if (x + i < 0 || x + i >= Width || y < 0 || y >= Height) continue;
            var cell = _cells[y][x + i];
            _cells[y][x + i] = cell with { Style = change(cell.Style) };
        }
    }

    /// <summary>A rounded panel with an optional title at the left and a note at the right of its top edge.</summary>
    internal void Box(int x, int y, int width, int height, Tone border, string? ownTitle = null, string? untrustedTitle = null, string? ownRight = null, Tone rightTone = Tone.Dim, Tone titleTone = Tone.Plain)
    {
        if (width < 4 || height < 2) return;

        var edge = CellStyle.Of(border);
        PutOwn(x, y, "╭" + new string('─', width - 2) + "╮", edge);
        PutOwn(x, y + height - 1, "╰" + new string('─', width - 2) + "╯", edge);
        for (var row = y + 1; row < y + height - 1; row++)
        {
            PutOwn(x, row, "│", edge);
            PutOwn(x + width - 1, row, "│", edge);
        }

        var cursor = x + 2;
        var right = ownRight is null ? 0 : ownRight.EnumerateRunes().Count() + 4;
        if (ownTitle is not null)
        {
            cursor = PutOwn(cursor, y, " " + ownTitle + " ", new CellStyle(titleTone, Bold: true));
        }
        else if (untrustedTitle is not null)
        {
            PutOwn(cursor, y, " ", CellStyle.Of(Tone.Plain));
            cursor = PutUntrusted(cursor + 1, y, untrustedTitle, new CellStyle(titleTone, Bold: true), Math.Max(0, width - 8 - right)) ;
            PutOwn(cursor, y, " ", CellStyle.Of(Tone.Plain));
        }

        if (ownRight is not null) PutOwn(x + width - right + 1, y, " " + ownRight + " ", CellStyle.Of(rightTone));
    }

    /// <summary>The text of row <paramref name="y"/> without styling, for tests and for the too-small notice.</summary>
    internal string Text(int y)
    {
        var text = new StringBuilder();
        for (var x = 0; x < Width; x++) text.Append(_cells[y][x].Glyph);
        return text.ToString();
    }

    /// <summary>Copies rows <paramref name="fromRow"/> onward of <paramref name="source"/> into this grid starting at <paramref name="toRow"/>, for <paramref name="rows"/> rows.</summary>
    internal void Blit(CellGrid source, int fromRow, int toRow, int rows)
    {
        ArgumentNullException.ThrowIfNull(source);

        for (var i = 0; i < rows; i++)
        {
            if (fromRow + i >= source.Height || toRow + i >= Height) break;
            for (var x = 0; x < Math.Min(Width, source.Width); x++) _cells[toRow + i][x] = source._cells[fromRow + i][x];
        }
    }

    private void Set(int x, int y, string glyph, CellStyle style, bool risky)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height) return;
        _cells[y][x] = new Cell(glyph, style, risky);
    }

    /// <summary>Glyphs outside printable ASCII and outside the box-drawing and block ranges, which a terminal may draw wider than one cell.</summary>
    private static bool IsRisky(Rune rune) => rune.Value > 0x7E && !(rune.Value is >= 0x2500 and <= 0x259F);
}
