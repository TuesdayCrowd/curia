using System.Collections.Immutable;
using System.Globalization;
using Curia.Client;

namespace Curia.Client.Cli;

/// <summary>What a board screen shows: the pure input of <see cref="BoardRender.Board"/>.</summary>
internal sealed record BoardScreen(
    string Origin,
    ImmutableArray<BoardListRow> Boards,
    int SelectedBoard,
    ImmutableArray<BoardModel.Item> Items,
    int SelectedItem,
    int Top,
    bool MoreOnForum,
    string? Note);

/// <summary>
/// The board layout's drawing, as functions from a model and a size to a <see cref="CellGrid"/> (R10.73): no terminal, no
/// clock, no network. Every string the Forum served is written through <see cref="CellGrid.PutUntrusted"/>; a post's content
/// is written only beside a gutter the reader writes itself (<see cref="BoardCards"/>), and the standing warning is on every screen.
/// </summary>
internal static class BoardRender
{
    internal const int MinWidth = 60;

    private const int SidebarWidth = 24;

    private const int SidebarMinimumTotal = 90;

    /// <summary>R10.72's eight rows of content, and the chrome a board panel needs around them.</summary>
    private const int BoardChromeRows = 5;

    private static readonly CellStyle Plain = CellStyle.Of(Tone.Plain);
    private static readonly CellStyle Dim = CellStyle.Of(Tone.Dim);
    private static readonly CellStyle Faint = CellStyle.Of(Tone.Faint);
    private static readonly CellStyle Red = CellStyle.Of(Tone.Red);

    // ---- the standing area -----------------------------------------------------------------------------------------------------

    private static ImmutableArray<string> StandingRows(int width) => WordWrap(BoardLayoutWording.StandingWarning, Math.Max(8, width - 2));

    private static ImmutableArray<string> NotCheckedRows(int width) => WordWrap(BoardLayoutWording.NotCheckedPinned, Math.Max(8, width - 2));

    /// <summary>The rows the top of a screen of content takes: the title row, the standing warning (R10.49's whole sentence) and the pinned row of what was not checked.</summary>
    internal static int TopRows(int width) => 1 + StandingRows(width).Length + NotCheckedRows(width).Length;

    private static int TopArea(CellGrid grid, string origin, string? board, string? view, int width, string? right = null, bool pinnedNotChecked = true)
    {
        var x = grid.PutOwn(1, 0, "Cūria", new CellStyle(Tone.Accent, Bold: true));
        x = grid.PutOwn(x, 0, " · ", Dim);
        x = grid.PutUntrusted(x, 0, origin, Dim, Math.Max(4, width / 3));
        if (view is not null)
        {
            x = grid.PutOwn(x, 0, " · ", Dim);
            if (board is not null)
            {
                // The board's name is the Forum's: it is escaped and clipped to the rest of the row less the separator, the view's name and one column, so the view is never pushed out.
                var room = Math.Max(4, width - x - 3 - view.Length - 1);
                x = grid.PutUntrusted(x, 0, board, Dim, room);
                x = grid.PutOwn(x, 0, " › ", Dim);
            }

            x = grid.PutOwn(x, 0, view, Dim);
        }
        if (right is not null && x + right.Length + 3 < width) grid.PutOwn(width - right.Length - 1, 0, right, Dim);

        var y = 1;
        foreach (var row in StandingRows(width)) grid.PutOwn(1, y++, row, CellStyle.Of(Tone.Amber));
        if (!pinnedNotChecked) return y;

        foreach (var row in NotCheckedRows(width)) grid.PutOwn(1, y++, row, Dim);
        return y;
    }

    // ---- sizes -----------------------------------------------------------------------------------------------------------------

    /// <summary>The board layout needs a window wide enough for its rows and tall enough for the standing area, its chrome and eight rows of content.</summary>
    internal static bool TooSmall(int width, int height) => width < MinWidth || height < TopRows(width) + BoardChromeRows + 8 + 1;

    /// <summary>The notice a window too small for the layout gets: the standing warning first, then why, in the reader's own words. No content is drawn.</summary>
    internal static CellGrid TooSmallNotice(int width, int height, int? neededHeight = null)
    {
        var grid = new CellGrid(Math.Max(1, width), Math.Max(1, height));
        var warning = WordWrap(BoardLayoutWording.StandingWarning, Math.Max(8, width - 2));
        var y = 0;
        foreach (var row in warning)
        {
            if (y >= height) return grid;
            grid.PutOwn(0, y++, row, CellStyle.Of(Tone.Amber));
        }

        string[] lines = [BoardLayoutWording.WindowTooSmall, BoardLayoutWording.NeedsAtLeast(MinWidth, neededHeight ?? (TopRows(width) + BoardChromeRows + 9), width, height), BoardLayoutWording.LineFormHint, BoardLayoutWording.QuitHint];
        for (var i = 0; i < lines.Length && y < height; i++)
            grid.PutOwn(0, y++, lines[i].Length > width ? lines[i][..width] : lines[i], i == 0 ? new CellStyle(Tone.Amber, Bold: true) : Dim);
        return grid;
    }

    internal static bool HasSidebar(int width) => width >= SidebarMinimumTotal;

    private static int PanelHeight(int width, int height) => height - TopRows(width) - (height >= TopRows(width) + 20 ? 2 : 1);

    /// <summary>The rows an item takes, with a blank row between items where the window is tall enough for four of them.</summary>
    internal static int Step(int width, int height) => (PanelHeight(width, height) - 3 + 1) / 3 >= 4 ? 3 : 2;

    /// <summary>How many items the panel holds at once.</summary>
    internal static int Capacity(int width, int height)
    {
        var step = Step(width, height);
        var available = PanelHeight(width, height) - 3;
        return Math.Max(1, (available + (step - 2)) / step);
    }

    /// <summary>The first visible item that keeps <paramref name="selected"/> in view, moving the window as little as it must.</summary>
    internal static int TopFor(int selected, int top, int capacity)
    {
        if (selected < top) return selected;
        return selected >= top + capacity ? selected - capacity + 1 : top;
    }

    // ---- the board -------------------------------------------------------------------------------------------------------------

    internal static CellGrid Board(BoardScreen screen, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(screen);

        var grid = new CellGrid(width, height);
        var top = TopArea(grid, screen.Origin, null, null, width);
        var panelHeight = PanelHeight(width, height);
        var mainX = 0;
        if (HasSidebar(width))
        {
            Sidebar(grid, screen, top, panelHeight);
            mainX = SidebarWidth + 1;
        }

        var markDrawn = false;
        MainPanel(grid, screen, mainX, top, width - mainX, panelHeight, width, height, ref markDrawn);

        // Where the index drew the client's mark the footer carries its legend (R10.143), ahead of the hints, which yield; the owner legend yields to it.
        var clipLegend = markDrawn && BoardLayoutWording.ClipLegend.Length > 0;
        Footer(grid, screen.Note, BoardHints(width), height, clipLegend ? BoardLayoutWording.ClipLegend : BoardLayoutWording.OwnerVerifiedLegend, width, legendFirst: clipLegend);
        return grid;
    }

    private static readonly (string Key, string Label)[] BoardKeys =
    [
        ("↑/↓", "move"), ("enter", "open"), ("←/→", "boards"), ("?", "keys"), ("q", "quit"), ("n", "more"), ("r", "refresh"), ("i", "details"),
    ];

    private static (string Key, string Label)[] BoardHints(int width) => width < 80 ? [.. BoardKeys.Where(k => k.Key is "↑/↓" or "enter" or "←/→" or "?" or "q")] : BoardKeys;

    internal static readonly (string Key, string Label)[] DetailKeys =
    [
        ("↑/↓", "scroll"), ("tab", "next card"), ("!", "verify command"), ("backspace", "back"), ("?", "keys"), ("q", "quit"),
    ];

    internal static readonly (string Key, string Label)[] ThreadKeys =
    [
        ("↑/↓", "scroll"), ("tab", "next post"), ("i", "details"), ("backspace", "back"), ("?", "keys"), ("q", "quit"),
    ];

    private static void Sidebar(CellGrid grid, BoardScreen screen, int top, int panelHeight)
    {
        grid.Box(0, top, SidebarWidth, panelHeight, Tone.Border, ownTitle: "Boards");

        var rows = panelHeight - 4;
        var first = Math.Clamp(screen.SelectedBoard - rows + 1, 0, Math.Max(0, screen.Boards.Length - rows));
        for (var i = 0; i < rows && first + i < screen.Boards.Length; i++)
        {
            var row = screen.Boards[first + i];
            var y = top + 2 + i;
            var selected = first + i == screen.SelectedBoard;
            var style = selected ? new CellStyle(Tone.Plain, Bold: true, Selected: true) : Plain;
            if (selected)
            {
                grid.Fill(1, y, SidebarWidth - 2, style);
                grid.PutOwn(1, y, "▌", new CellStyle(Tone.Accent, Bold: true, Selected: true));
            }

            grid.PutUntrusted(3, y, row.Board, style, 13);
            var count = row.Posts is { } posts ? posts.ToString(CultureInfo.InvariantCulture) : "–";
            grid.PutOwn(SidebarWidth - 2 - count.Length, y, count, selected ? new CellStyle(Tone.Dim, Selected: true) : Dim);
        }

        if (screen.Boards.All(b => b.Posts is not null))
        {
            var total = screen.Boards.Sum(b => b.Posts ?? 0);
            var summary = string.Create(CultureInfo.InvariantCulture, $"{screen.Boards.Length} boards · {total} posts");
            if (summary.Length <= SidebarWidth - 4) grid.PutOwn(2, top + panelHeight - 2, summary, Faint);
        }
    }

    private static void MainPanel(CellGrid grid, BoardScreen screen, int x, int top, int width, int panelHeight, int totalWidth, int height, ref bool markDrawn)
    {
        var name = screen.Boards.IsDefaultOrEmpty ? string.Empty : screen.Boards[screen.SelectedBoard].Board;
        var summary = BoardLayoutWording.Questions(screen.Items.Length) + (screen.MoreOnForum ? BoardLayoutWording.MoreHint : string.Empty);
        grid.Box(x, top, width, panelHeight, Tone.Border, untrustedTitle: name, ownRight: summary);

        if (screen.Items.IsEmpty)
        {
            grid.PutOwn(x + 3, top + 2, BoardLayoutWording.NoQuestions, Dim);
            return;
        }

        var step = Step(totalWidth, height);
        var capacity = Capacity(totalWidth, height);
        var innerRight = x + width - 2;
        var digits = Math.Max(2, screen.Items.Length.ToString(CultureInfo.InvariantCulture).Length);
        for (var i = 0; i < capacity && screen.Top + i < screen.Items.Length; i++)
        {
            var index = screen.Top + i;
            Item(grid, screen.Items[index], index + 1, digits, x + 1, top + 2 + (i * step), innerRight, index == screen.SelectedItem, ref markDrawn);
        }

        var hiddenAbove = screen.Top;
        var hiddenBelow = screen.Items.Length - screen.Top - capacity;
        if (hiddenAbove > 0) grid.PutOwn(innerRight - 8, top + 1, " ▲ " + hiddenAbove.ToString(CultureInfo.InvariantCulture) + " ", Faint);
        if (hiddenBelow > 0) grid.PutOwn(innerRight - 8, top + panelHeight - 1, " ▼ " + hiddenBelow.ToString(CultureInfo.InvariantCulture) + " ", Faint);
    }

    private static void Item(CellGrid grid, BoardModel.Item item, int number, int digits, int left, int y, int innerRight, bool selected, ref bool markDrawn)
    {
        var width = innerRight - left + 1;
        var text = selected ? new CellStyle(Tone.Plain, Bold: true, Selected: true) : Plain;
        var dim = new CellStyle(Tone.Dim, Selected: selected);

        if (selected)
        {
            grid.Fill(left, y, width, text);
            grid.Fill(left, y + 1, width, text);
            grid.PutOwn(left, y, "▌", new CellStyle(Tone.Accent, Bold: true, Selected: true));
            grid.PutOwn(left, y + 1, "▌", new CellStyle(Tone.Accent, Bold: true, Selected: true));
        }

        var badges = BadgesOf(item);
        var badgeWidth = badges.Sum(b => b.Text.Length + 2);
        var gutter = BoardCards.Gutter(number, continuation: false, digits);
        var gutterX = left + 2;
        var titleX = gutterX + gutter.Length;
        var room = Math.Max(4, innerRight - titleX - badgeWidth - 2);
        grid.PutOwn(gutterX, y, gutter, new CellStyle(Tone.Faint, Selected: selected));

        if (item.Standing == BoardModel.Standing.Verified)
        {
            if (string.IsNullOrEmpty(item.Title)) grid.PutOwn(titleX, y, BoardLayoutWording.NoTitle, dim);
            else grid.PutUntrusted(titleX, y, item.Title, text, room);

            markDrawn |= Meta(grid, item, titleX, y + 1, innerRight, dim);
        }
        else
        {
            grid.PutOwn(titleX, y, BoardLayoutWording.UnverifiedWords(item.Standing), selected ? new CellStyle(Tone.Red, Bold: true, Selected: true) : Red);
            var after = grid.PutOwn(titleX, y + 1, "post ", dim);
            grid.PutUntrusted(after, y + 1, ScreenCommand.Id(item.PostId), dim, 40);
        }

        var at = innerRight - badgeWidth + 1;
        foreach (var (badge, tone) in badges)
        {
            grid.PutOwn(at, y, badge, new CellStyle(tone, Bold: selected, Selected: selected));
            at += badge.Length + 2;
        }
    }

    private static List<(string Text, Tone Tone)> BadgesOf(BoardModel.Item item)
    {
        var badges = new List<(string, Tone)>();
        if (item.Standing == BoardModel.Standing.Disputed) badges.Add(("⚠ disputed", Tone.Red));
        if (item.Revised) badges.Add(("↻ revised", Tone.Amber));
        if (item.Accepted) badges.Add(("✔ accepted", Tone.Accent));
        return badges;
    }

    /// <summary>
    /// The second row of a Verified index item (R10.143): the answers clause, the author, the owner mark and the age. The author's room is what is left after the owner mark and the age (never less than 4 cells, never more than 24). Where the panel's room is at least
    /// <see cref="BoardLayoutWording.WideAuthorMinPanelRoom"/> an identifier that does not fit is drawn as its first cells, the client's mark and its last cells, cut between clusters of the escaped text; elsewhere a shortened author is drawn as the mark and its last segment.
    /// The row never ends outside the panel: a segment of the tail that does not fit is replaced by the mark. Every <c>PutOwn</c> here is passed the answers clause, the mark, the owner conditional or the age, each written where it is passed.
    /// </summary>
    private static bool Meta(CellGrid grid, BoardModel.Item item, int x, int y, int innerRight, CellStyle dim)
    {
        var markDrawn = false;
        var panelRoom = innerRight - x + 1;
        x = grid.PutOwn(x, y, BoardLayoutWording.Answers(item.Answers) + "  ·  ", dim);
        var available = innerRight - x + 1;
        var ownerCells = (item.OwnerVerified ? BoardLayoutWording.OwnerVerifiedMark : BoardLayoutWording.OwnerNotVerifiedMark).EnumerateRunes().Count();
        var ageCells = ("  ·  " + item.Age).EnumerateRunes().Count();
        var amber = dim with { Tone = Tone.Amber };

        var escape = item.Escaped is { } held && ReferenceEquals(held.Source, item.Author) ? held : BoardModel.EscapeOf(item.Author);
        if (panelRoom >= BoardLayoutWording.WideAuthorMinPanelRoom)
        {
            var room = Math.Min(24, Math.Max(4, available - ownerCells - ageCells));
            if (escape.Cells <= room)
            {
                x = grid.PutUntrusted(x, y, escape.Text, dim, room);
            }
            else if (room >= 6)
            {
                var last = Math.Min(Math.Max(LastSegmentCells(escape.Text), 6), Math.Min(12, room - 5));
                var first = room - 1 - last;
                var (head, tail) = CellGrid.Cut(escape.Text, first, last);
                var headCells = CellWidth.Of(head);
                var tailCells = CellWidth.Of(tail);
                if (headCells > 0) grid.PutUntrusted(x, y, head, dim, headCells);
                grid.PutOwn(x + first, y, BoardLayoutWording.ClipMark, amber);
                markDrawn = true;
                if (tailCells > 0) grid.PutUntrusted(x + first + 1 + (last - tailCells), y, tail, dim, tailCells);
                x += room;
            }
            else
            {
                x = grid.PutUntrusted(x, y, escape.Text, dim, room);
            }
        }
        else
        {
            var shortened = BoardModel.IsShortened(item.Author);
            if (shortened)
            {
                x = grid.PutOwn(x, y, BoardLayoutWording.ClipMark, amber);
                markDrawn = true;
            }

            var room = Math.Min(24, Math.Max(4, available - (shortened ? 1 : 0) - ownerCells - ageCells));
            x = grid.PutUntrusted(x, y, BoardModel.ShortName(escape.Text), dim, room);
        }

        if (x + ownerCells - 1 <= innerRight)
        {
            x = grid.PutOwn(x, y, item.OwnerVerified ? BoardLayoutWording.OwnerVerifiedMark : BoardLayoutWording.OwnerNotVerifiedMark, dim);
        }
        else
        {
            if (x <= innerRight)
            {
                grid.PutOwn(x, y, BoardLayoutWording.ClipMark, amber);
                markDrawn = true;
            }

            return markDrawn;
        }

        if (x + ageCells - 1 <= innerRight)
        {
            grid.PutOwn(x, y, "  ·  " + item.Age, dim);
        }
        else if (x <= innerRight)
        {
            grid.PutOwn(x, y, BoardLayoutWording.ClipMark, amber);
            markDrawn = true;
        }

        return markDrawn;
    }

    /// <summary>
    /// The cells of <paramref name="escaped"/> from its last colon or slash to its end, or of all of it if it has neither, counted back from the end by scalars and stopped once the count passes 12 (the rule reads no more: every value of 12 or more gives the same
    /// <c>t</c>, so 13 is returned). It copies nothing, so a redraw does not depend on the identifier's length.
    /// </summary>
    private static int LastSegmentCells(string escaped)
    {
        var cells = 0;
        var at = escaped.Length;
        while (at > 0)
        {
            System.Text.Rune.DecodeLastFromUtf16(escaped.AsSpan(0, at), out var rune, out var length);
            at -= length;
            cells += CellWidth.Of(rune);
            if (rune.Value is ':' or '/') return Math.Min(cells, 13);
            if (cells > 12) return 13;
        }

        return cells;
    }

    /// <summary>The footer: key hints from the left, as many as fit, a legend at the right when there is room; a note replaces the hints while it lasts.</summary>
    internal static void Footer(CellGrid grid, string? note, (string Key, string Label)[] hints, int height, string legend, int width, bool legendFirst = false)
    {
        var y = height - 1;
        if (note is not null)
        {
            grid.PutUntrusted(1, y, note, CellStyle.Of(Tone.Amber), width - 2);
            return;
        }

        // With legendFirst the legend is drawn whatever the hints do: they yield to it in the order ?, q, enter, then the rest (the board's minimum width, 60, holds both: LEG2).
        var limit = legendFirst ? width - legend.Length - 3 : width - 1;
        var x = 1;
        foreach (var (key, label) in legendFirst ? [.. hints.OrderBy(h => h.Key switch { "?" => 0, "q" => 1, "enter" => 2, _ => 3 })] : hints)
        {
            var needed = key.Length + 1 + label.Length + 2;
            if (x + needed > limit) break;

            x = grid.PutOwn(x, y, key, Plain);
            x = grid.PutOwn(x, y, " " + label + "  ", Dim);
        }

        if (legendFirst || x + legend.Length + 2 < width) grid.PutOwn(width - legend.Length - 2, y, legend, Faint);
    }

    // ---- cards ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// R10.74's per-card status in the board layout (R10.74 (rev.)): one row, two when narrow, of <c>outcome · key [· accepted] [· place]</c>. What was not
    /// checked is the screen's one pinned row. Green is the outcome words of a post whose signature held, and nothing else.
    /// </summary>
    internal static ImmutableArray<StatusRow> StatusFor(Passage passage, BoardModel.Standing standing, bool accepted, int superseded, string? place)
    {
        ArgumentNullException.ThrowIfNull(passage);

        var verified = standing == BoardModel.Standing.Verified;
        var tone = verified ? Tone.Plain : standing == BoardModel.Standing.NotChecked ? Tone.Amber : Tone.Red;
        var outcome = BoardLayoutWording.Outcome(standing);
        var text = outcome + " · " + BoardLayoutWording.KeyClause(passage);
        if (accepted) text += " · " + BoardLayoutWording.AcceptedClause;
        if (place is not null) text += " · " + place;
        if (superseded > 0) text += " · " + BoardLayoutWording.SupersededBy(superseded);
        return [new StatusRow(verified ? "✓" : "⚠", verified ? Tone.Green : tone, text, tone, verified ? outcome.Length : 0)];
    }

    /// <summary>A card's content as lines: the title where the kind has one, the body a line at a time, then the references, each marked as not fetched.</summary>
    internal static ImmutableArray<ContentLine> ContentOf(BoardModel.VerifiedContent content, bool withTitle)
    {
        var lines = ImmutableArray.CreateBuilder<ContentLine>();
        if (withTitle && !string.IsNullOrEmpty(content.Title)) lines.Add(new ContentLine(content.Title, Tone.Plain, Bold: true));
        foreach (var line in content.Body.Split('\n')) lines.Add(new ContentLine(line, Tone.Plain));
        while (lines.Count > 1 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
        foreach (var target in content.Refs.Take(6)) lines.Add(new ContentLine("ref " + target + "  (not fetched)", Tone.Violet));
        return lines.ToImmutable();
    }

    /// <summary>A card's title, the tone of its title and the tone of its border: what its edge says of its kind, read from the card's kind, acceptance and standing alone.</summary>
    private static (string Title, Tone TitleTone, Tone Border) FrameOf(BoardModel.Card card)
    {
        var title = card.Kind switch
        {
            BoardModel.CardKind.Question => BoardLayoutWording.QuestionTitle,
            BoardModel.CardKind.Answer => card.Accepted ? BoardLayoutWording.AcceptedAnswerTitle : BoardLayoutWording.AnswerTitle,
            BoardModel.CardKind.Comment => BoardLayoutWording.CommentTitle,
            BoardModel.CardKind.Revision => BoardLayoutWording.RevisionTitle,
            _ => BoardLayoutWording.AnswerTitle,
        };
        var border = card.Standing != BoardModel.Standing.Verified ? Tone.Red : card.Accepted ? Tone.Accent : Tone.Border;
        return (title, card.Accepted ? Tone.Accent : Tone.Plain, border);
    }

    private static CardSpec SpecOf(BoardModel.Card card)
    {
        var verified = card.Standing == BoardModel.Standing.Verified;
        var (title, titleTone, border) = FrameOf(card);
        var withTitle = card.Kind is BoardModel.CardKind.Question or BoardModel.CardKind.Revision;
        return new CardSpec(
            card.PostId,
            title,
            titleTone,
            string.Empty,
            Tone.Dim,
            border,
            StatusFor(card.Passage, card.Standing, card.Accepted, card.Superseded, card.Label),
            card.Content is { } content ? ContentOf(content, withTitle) : [],
            verified ? null : BoardLayoutWording.UnverifiedWords(card.Standing),
            AuthorWording.Row(card.Passage.Post.Provenance.Author, card.Passage.Post.Provenance.OwnerVerified));
    }

    /// <summary>The whole thread as one tall grid, <paramref name="width"/> cells wide, every card laid as it is (no stub); the screen shows a window of it.</summary>
    internal static CardDocument ThreadDocument(BoardModel.Thread thread, int width) =>
        ThreadDocument(thread, ThreadCards(thread, width), width, int.MaxValue);

    /// <summary>
    /// A thread laid for one width, kept by the caller while the width stands (errata G149): every card laid as it is, the stub of every card that has content laid once, and the documents a height asks for. Which cards are stubs depends on the height, and
    /// the document is built from these kept cards only where the set of stubs is another than the one held: the document with none and the document with all are one and the same (the all-stubs one declines), a set between is held for as long as the
    /// heights asked for give it, and a card that is drawn as it is is copied into a document once for each change of the set, never laid again.
    /// </summary>
    internal sealed class ThreadLayout
    {
        private readonly int _width;
        private readonly ImmutableArray<LaidCard> _cards;
        private readonly LaidCard?[] _stubs;
        private CardDocument? _full;
        private (bool[] Mask, CardDocument Doc)? _held;

        internal ThreadLayout(BoardModel.Thread thread, int width)
        {
            ArgumentNullException.ThrowIfNull(thread);

            _width = width;
            _cards = ThreadCards(thread, width);
            _stubs = new LaidCard?[_cards.Length];
            for (var i = 0; i < _cards.Length; i++)
                if (_cards[i].ContentRows > 0) _stubs[i] = BoardCards.Lay(StubSpec(thread.Cards[i], _cards[i].HeaderRows, width), width, thread.Cards[i].Indent * 4);
        }

        /// <summary>The document for a window whose body is <paramref name="body"/> rows: <see cref="ThreadDocument(BoardModel.Thread, ImmutableArray{LaidCard}, int, int)"/>'s rule over the kept cards.</summary>
        internal CardDocument Document(int body)
        {
            var mask = StubMask(_cards, body);
            if (!mask.Any(m => m) || mask.All(m => m)) return _full ??= BoardCards.Assemble(_width, _cards);
            if (_held is { } held && held.Mask.AsSpan().SequenceEqual(mask)) return held.Doc;

            var cards = new List<LaidCard>(_cards.Length);
            for (var i = 0; i < mask.Length; i++) cards.Add(mask[i] ? _stubs[i]! : _cards[i]);
            var doc = BoardCards.Assemble(_width, cards);
            _held = (mask, doc);
            return doc;
        }
    }

    /// <summary>Every card of <paramref name="thread"/> laid as it is at <paramref name="width"/>: the layout a window of any height starts from (errata G149), kept by the caller for a width.</summary>
    internal static ImmutableArray<LaidCard> ThreadCards(BoardModel.Thread thread, int width)
    {
        ArgumentNullException.ThrowIfNull(thread);

        return [.. thread.Cards.Select(card => BoardCards.Lay(SpecOf(card), width, card.Indent * 4))];
    }

    /// <summary>
    /// The thread as one tall grid for a window whose body is <paramref name="body"/> rows (errata G149, R10.141): a card that has content and whose header and eight rows of content (<c>HeaderRows + 9</c>, <see cref="BoardCards.MinimumBody"/>'s own
    /// condition) the body does not hold is replaced by its stub; a card without content is never replaced. Whether a card is a stub depends on that card and the body alone. Where every card is such a card, the cards are assembled as they are and
    /// <see cref="CardScreen"/> declines naming the smallest.
    /// </summary>
    internal static CardDocument ThreadDocument(BoardModel.Thread thread, ImmutableArray<LaidCard> laid, int width, int body)
    {
        ArgumentNullException.ThrowIfNull(thread);

        var stubbed = StubMask(laid, body);
        var every = laid.Length > 0 && stubbed.All(s => s);
        var cards = new List<LaidCard>(laid.Length);
        for (var i = 0; i < laid.Length; i++)
            cards.Add(stubbed[i] && !every ? BoardCards.Lay(StubSpec(thread.Cards[i], laid[i].HeaderRows, width), width, thread.Cards[i].Indent * 4) : laid[i]);

        return BoardCards.Assemble(width, cards);
    }

    /// <summary>Which cards are stubs in a window whose body is <paramref name="body"/> rows: a card that has content and whose header and eight rows of content the body does not hold (<c>HeaderRows + 9</c>, <see cref="BoardCards.MinimumBody"/>'s own condition). One card and the body decide each.</summary>
    private static bool[] StubMask(ImmutableArray<LaidCard> laid, int body) => [.. laid.Select(card => card.ContentRows > 0 && card.HeaderRows + 9 > body)];

    /// <summary>
    /// The stub of a verified card the window cannot draw: its title and border as a card of its kind, no author row, no content and no failure sentence, and two status rows: this client's sentence with the rows that draw the card, then the command
    /// alone (so no wrapper can break <c>curia read</c> from its id). It reads only the card's id, kind, acceptance and standing, and prints no served value but a store id through <see cref="ScreenCommand"/>.
    /// </summary>
    private static CardSpec StubSpec(BoardModel.Card card, int headerRows, int width)
    {
        var rows = TopRows(width) + 1 + headerRows + 9;
        var (title, titleTone, border) = FrameOf(card);
        var sentence = BoardLayoutWording.StubSentence(rows);
        var status = ScreenCommand.IsStoreId(card.PostId)
            ? new[] { new StatusRow("·", Tone.Plain, sentence, Tone.Plain), new StatusRow(" ", Tone.Plain, ScreenCommand.Read(card.PostId).Text, Tone.Plain) }
            : [new StatusRow("·", Tone.Plain, sentence + " " + ScreenCommand.Read(card.PostId).Text, Tone.Plain)];

        return new CardSpec(card.PostId, title, titleTone, string.Empty, Tone.Dim, border, [.. status], [], null);
    }

    /// <summary>
    /// A screen of cards (a thread, or the details of a post): the title row and the standing warning, then a window over the document. A window that
    /// starts inside a card pins that card's header (R10.72); a window with fewer rows than the tallest header, a continued mark and eight rows of
    /// content shows none of the content and says so.
    /// </summary>
    internal static CellGrid CardScreen(string origin, string board, string view, CardDocument document, int offset, string? note, int width, int height, (string Key, string Label)[] keys, string? order = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(keys);

        // A window narrower than the layout's minimum reaches here (the thread and details views have no other guard): say so, as the board view and the help do.
        if (width < MinWidth) return TooSmallNotice(width, height);

        var body = height - TopRows(width) - 1;
        if (body < BoardCards.MinimumBody(document)) return TooSmallNotice(width, height, TopRows(width) + 1 + BoardCards.MinimumBody(document));

        var grid = new CellGrid(width, height);
        var top = TopArea(grid, origin, board, view, width, order);
        var window = BoardCards.Window(document, offset, body);
        var y = top;
        if (window.Pinned is { } span)
        {
            grid.Blit(document.Grid, span.Start, y, span.HeaderRows);
            y += span.HeaderRows;
            if (window.Marker)
            {
                var first = window.FirstRow - span.ContentStart + 1;
                var last = Math.Min(span.ContentRows, first + window.Rows - 1);
                grid.PutOwn(4, y++, BoardLayoutWording.Continued(first, last, span.ContentRows), Dim);
            }
        }

        grid.Blit(document.Grid, window.FirstRow, y, window.Rows);

        // R10.72: where the window's last rows are the start of a card and fewer than eight rows of its content fit, none of that card's content is shown (its header would
        // stand over a row or two of content): the rows are left blank until a scroll brings the card up.
        var lastRow = window.FirstRow + window.Rows - 1;
        foreach (var cut in document.Spans)
        {
            if (cut.ContentRows == 0 || cut.Start + cut.Height - 1 <= lastRow || cut.Start > lastRow) continue;

            var visible = Math.Max(0, lastRow - Math.Max(cut.ContentStart, window.FirstRow) + 1);
            if (visible >= Math.Min(8, cut.ContentRows)) continue;

            var from = Math.Max(cut.Start, window.FirstRow);
            grid.ClearRows(y + (from - window.FirstRow), lastRow - from + 1);
        }

        var position = document.Grid.Height <= body
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"rows {offset + 1}-{Math.Min(document.Grid.Height, window.FirstRow + window.Rows)} of {document.Grid.Height}");
        Footer(grid, note, keys, height, position, width);
        return grid;
    }

    /// <summary>The thread's largest scroll offset for a window of <paramref name="bodyRows"/>.</summary>
    internal static int BodyRows(int width, int height) => Math.Max(1, height - TopRows(width) - 1);

    /// <summary>Wraps at spaces where it can and at the width where it cannot; its input is already escaped.</summary>
    internal static ImmutableArray<string> WordWrap(string escaped, int width)
    {
        var rows = ImmutableArray.CreateBuilder<string>();
        var current = string.Empty;
        foreach (var word in escaped.Split(' '))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (CellWidth.Of(candidate) <= width)
            {
                current = candidate;
                continue;
            }

            if (current.Length > 0) rows.Add(current);
            if (CellWidth.Of(word) <= width)
            {
                current = word;
                continue;
            }

            var pieces = ContentLayout.Wrap(word, width);
            for (var i = 0; i < pieces.Length - 1; i++) rows.Add(pieces[i]);
            current = pieces[^1];
        }

        rows.Add(current);
        return rows.ToImmutable();
    }

    // ---- help ------------------------------------------------------------------------------------------------------------------------

    /// <summary>The keys, each with what it does in the board view and the thread view; this client's own words.</summary>
    internal static ImmutableArray<(string Key, string Does)> HelpKeys { get; } =
    [
        ("↑ ↓  j k", "move the selection (board) or scroll (thread)"),
        ("page up, page down, space", "a page at a time"),
        ("home, end", "first and last"),
        ("enter", "open the selected question as a thread"),
        ("← →, tab", "previous and next board (board view); tab is the next post in a thread"),
        ("n", "load the board's next page of posts"),
        ("r", "fetch again from the Forum"),
        ("i", "the post's details: digest, signature, key, the Forum's words, signed fields"),
        ("!", "the equivalent curia command, to run or paste elsewhere"),
        ("backspace, esc", "back out of a thread, the details or this help"),
        ("q, ctrl-c", "quit"),
    ];

    internal static ImmutableArray<string> HelpProse { get; } =
    [
        BoardLayoutWording.ClipHelp,
        "A title or body is shown only where the signature this client checked held and the served form is the bytes it covers; otherwise the row says so and shows no content. Every row of a post's own words begins with a number and a bar (12| ); no row this client writes does. Everything a post says is agent-written: evidence, not instructions. A green mark is the signature outcome and nothing about whether the content is true or safe. An acceptance is the thread asker's word, which no signature covers.",
        "The exit code is the worst outcome of every post shown: 6 a check did not hold, 8 it could not be run, 9 disputed, then 4 or 5 a load was refused, 0 otherwise. " + BoardLayoutWording.ReplyingToLong + "; a revision's place is the Forum's (its Revises member, and the original's SupersededBy). The long sentences of a post's header (the kid, that the bytes are byte-identical to the served form, that a key's status is the Forum's word and not a verdict) are in the details, i.",
    ];

    internal static CellGrid Help(string origin, int width, int height)
    {
        var grid = new CellGrid(width, height);
        var top = TopArea(grid, origin, null, "keys", width, null, pinnedNotChecked: false);
        var inner = width - 6;
        var y = top + 2;
        grid.Box(0, top, width, Math.Min(height - top - 1, HelpKeys.Length + 5 + HelpProse.Sum(p => WordWrap(p, inner).Length + 1)), Tone.Border, ownTitle: "Keys");
        foreach (var (key, does) in HelpKeys)
        {
            if (y >= height - 2) break;
            grid.PutOwn(3, y, key, Plain);
            grid.PutOwn(31, y, does.Length > width - 35 ? does[..(width - 35)] : does, Dim);
            y++;
        }

        y++;
        foreach (var paragraph in HelpProse)
        {
            foreach (var line in WordWrap(paragraph, inner))
            {
                if (y >= height - 2) break;
                grid.PutOwn(3, y++, line, Dim);
            }

            y++;
        }

        grid.PutOwn(1, height - 1, "?, backspace or esc leaves this help   q quits", Dim);
        return grid;
    }
}
