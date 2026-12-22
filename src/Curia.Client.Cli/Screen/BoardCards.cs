using System.Collections.Immutable;
using System.Globalization;
using Curia.Client;

namespace Curia.Client.Cli;

/// <summary>Where one card sits in a document: its first row, its height, the rows of its pinned header, and how many content rows it holds.</summary>
internal readonly record struct SpanInfo(string PostId, int Start, int Height, int HeaderRows, int ContentRows)
{
    /// <summary>The first row of the card's content.</summary>
    internal int ContentStart => Start + HeaderRows;
}

/// <summary>A document of cards drawn on one tall grid, and where each card is, so a window over it can pin a card's header.</summary>
internal sealed record CardDocument(CellGrid Grid, ImmutableArray<SpanInfo> Spans)
{
    internal ImmutableArray<int> Starts => [.. Spans.Select(s => s.Start)];
}

/// <summary>A card measured and ready to draw at a row.</summary>
internal sealed record LaidCard(string PostId, int Height, int HeaderRows, int ContentRows, Action<CellGrid, int> Draw);

/// <summary>One row of a card's pinned status: an own glyph, the words (a stranger's value may sit among them) and the tone; <see cref="GreenWords"/> is how many leading characters of the words are the outcome's.</summary>
internal sealed record StatusRow(string Mark, Tone MarkTone, string Text, Tone Tone, int HighlightedWords = 0);

/// <summary>One line of a post's content: laid out beside the gutter, never as a row of the reader's own.</summary>
internal sealed record ContentLine(string Text, Tone Tone, bool Bold = false);

/// <summary>What a card holds: the status the header pins, the content the gutter numbers, and a failure sentence for a post whose check did not verify (no content then).</summary>
internal sealed record CardSpec(
    string PostId,
    string Title,
    Tone TitleTone,
    string Note,
    Tone NoteTone,
    Tone Border,
    ImmutableArray<StatusRow> Status,
    ImmutableArray<ContentLine> Content,
    string? Failure,
    string? Author = null);

/// <summary>
/// Cards as R10.72 draws a screen's passage (errata G121): the card's top edge, then its status pinned with its content, then the
/// content, every row of which begins with the gutter the reader writes itself (<c>12| </c>, <c>+| </c> on a continuation) in
/// one-column ASCII cells, so a content line that spells a border, a status or a gutter is still preceded by the real one.
/// </summary>
internal static class BoardCards
{
    private const int MinimumGutterDigits = 2;

    /// <summary>The columns a gutter takes for a card of <paramref name="lines"/> content lines: its digits, the bar and a space.</summary>
    internal static int GutterWidth(int lines) => Math.Max(MinimumGutterDigits, lines.ToString(CultureInfo.InvariantCulture).Length) + 2;

    internal static string Gutter(int number, bool continuation, int digits) =>
        (continuation ? "+" : number.ToString(CultureInfo.InvariantCulture)).PadLeft(digits) + "| ";

    /// <summary>Measures <paramref name="spec"/> at <paramref name="width"/> columns in all, indented by <paramref name="indent"/>.</summary>
    internal static LaidCard Lay(CardSpec spec, int width, int indent)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var cardWidth = width - indent;
        var inner = Math.Max(10, cardWidth - 6);
        var status = spec.Status.Select(s => (Row: s, Lines: BoardRender.WordWrap(ContentLayout.Escape(s.Text), Math.Max(4, inner - 2)))).ToImmutableArray();
        var failure = spec.Failure is null ? [] : BoardRender.WordWrap(spec.Failure, inner);
        // The author row (errata G130): the card's own row of who the post claims to be by, in no status form (no mark, no outcome tone) and outside the gutter.
        var author = spec.Author is null ? [] : BoardRender.WordWrap(ContentLayout.Escape(spec.Author), Math.Max(4, inner));

        var digits = Math.Max(MinimumGutterDigits, spec.Content.Length.ToString(CultureInfo.InvariantCulture).Length);
        var textWidth = Math.Max(4, inner - digits - 2);
        var content = ImmutableArray.CreateBuilder<(string Gutter, string Text, ContentLine Line)>();
        for (var n = 0; n < spec.Content.Length; n++)
        {
            var wrapped = spec.Content[n].Text.Length == 0 ? [string.Empty] : BoardRender.WordWrap(ContentLayout.Escape(spec.Content[n].Text), textWidth);
            for (var r = 0; r < wrapped.Length; r++) content.Add((Gutter(n + 1, r > 0, digits), wrapped[r], spec.Content[n]));
        }

        // The header is the top edge, the status rows and the failure sentence; a card with no content has only that and its bottom edge.
        var headerRows = 1 + author.Length + status.Sum(s => s.Lines.Length) + failure.Length;
        var height = headerRows + content.Count + 1;

        void Draw(CellGrid grid, int y)
        {
            grid.Box(indent, y, cardWidth, height, spec.Border, ownTitle: spec.Title, ownRight: spec.Note.Length == 0 ? null : spec.Note, rightTone: spec.NoteTone, titleTone: spec.TitleTone);
            var at = y + 1;
            foreach (var line in author)
                grid.PutUntrusted(indent + 2, at++, line, CellStyle.Of(Tone.Plain), Math.Max(1, cardWidth - 4));

            foreach (var (row, lines) in status)
            {
                grid.PutOwn(indent + 2, at, row.Mark, CellStyle.Of(row.MarkTone));
                for (var i = 0; i < lines.Length; i++)
                {
                    var x = indent + 4;
                    var line = lines[i];
                    var lead = i == 0 ? Math.Min(row.HighlightedWords, line.Length) : 0;
                    if (lead > 0) x = grid.PutUntrusted(x, at + i, line[..lead], new CellStyle(Tone.Green), inner);
                    grid.PutUntrusted(x, at + i, line[lead..], CellStyle.Of(row.Tone), Math.Max(1, indent + cardWidth - 2 - x));
                }

                at += lines.Length;
            }

            foreach (var line in failure)
            {
                grid.PutOwn(indent + 2, at++, line, new CellStyle(Tone.Red, Bold: true));
            }

            foreach (var (gutter, text, line) in content)
            {
                grid.PutOwn(indent + 2, at, gutter, CellStyle.Of(Tone.Faint));
                if (text.Length > 0) grid.PutUntrusted(indent + 2 + gutter.Length, at, text, new CellStyle(line.Tone, line.Bold), textWidth);
                at++;
            }
        }

        return new LaidCard(spec.PostId, height, headerRows, content.Count, Draw);
    }

    /// <summary>The cards one under another, a blank row between, on one tall grid.</summary>
    internal static CardDocument Assemble(int width, IReadOnlyList<LaidCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);

        var height = cards.Count == 0 ? 1 : cards.Sum(c => c.Height + 1) - 1;
        var grid = new CellGrid(width, Math.Max(1, height));
        var spans = ImmutableArray.CreateBuilder<SpanInfo>();
        var y = 0;
        foreach (var card in cards)
        {
            card.Draw(grid, y);
            spans.Add(new SpanInfo(card.PostId, y, card.Height, card.HeaderRows, card.ContentRows));
            y += card.Height + 1;
        }

        return new CardDocument(grid, spans.ToImmutable());
    }

    /// <summary>
    /// The rows a window shows from <paramref name="offset"/> on. A window that starts below a card's top edge and inside the card pins the card's
    /// header (and, once content rows have scrolled out, a continued mark), then shows the document from the first content row it reaches.
    /// </summary>
    internal static (SpanInfo? Pinned, int PinnedRows, int FirstRow, int Rows, bool Marker) Window(CardDocument document, int offset, int bodyRows)
    {
        ArgumentNullException.ThrowIfNull(document);

        foreach (var span in document.Spans)
        {
            if (span.ContentRows > 0 && offset > span.Start && offset < span.Start + span.Height - 1)
            {
                var first = Math.Max(offset, span.ContentStart);
                var marker = first > span.ContentStart;
                var pinnedRows = span.HeaderRows + (marker ? 1 : 0);
                return (span, pinnedRows, first, Math.Max(0, bodyRows - pinnedRows), marker);
            }
        }

        return (null, 0, offset, bodyRows, false);
    }

    /// <summary>The largest offset that still shows the last row, found by the window's own rule.</summary>
    internal static int MaxOffset(CardDocument document, int bodyRows)
    {
        ArgumentNullException.ThrowIfNull(document);

        for (var offset = 0; offset < document.Grid.Height; offset++)
        {
            var window = Window(document, offset, bodyRows);
            if (window.FirstRow + window.Rows >= document.Grid.Height) return offset;
        }

        return Math.Max(0, document.Grid.Height - 1);
    }

    /// <summary>
    /// The rows the window must have for any card's content to show: the smallest pinned header among the cards that have content, its continued mark and eight rows of content (R10.72, errata G149). A card whose own need the window does not hold
    /// is a stub (<see cref="BoardRender.ThreadDocument(BoardModel.Thread, ImmutableArray{LaidCard}, int, int)"/>) and has no content here, so what is left to decline for is a document in which every card with content cannot be drawn, and its figure is
    /// the smallest card's, a window in which one card draws.
    /// </summary>
    internal static int MinimumBody(CardDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var heads = document.Spans.Where(s => s.ContentRows > 0).Select(s => s.HeaderRows).ToList();
        return heads.Count == 0 ? 0 : heads.Min() + 1 + 8;
    }
}
