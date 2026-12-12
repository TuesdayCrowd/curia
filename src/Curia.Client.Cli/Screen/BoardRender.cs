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

    private static ImmutableArray<string> StandingRows(int width)
    {
        var room = Math.Max(8, width - 2);
        var rows = WordWrap(BoardLayoutWording.StandingWarning, room);
        var joined = rows[^1] + "  " + BoardLayoutWording.StandingNote;
        return CellWidth.Of(joined) <= room ? rows.SetItem(rows.Length - 1, joined) : rows.Add(BoardLayoutWording.StandingNote);
    }

    /// <summary>The rows the top of every screen takes: the title row and the standing warning.</summary>
    internal static int TopRows(int width) => 1 + StandingRows(width).Length;

    private static int TopArea(CellGrid grid, string origin, string? trail, int width)
    {
        var x = grid.PutOwn(1, 0, "Cūria", new CellStyle(Tone.Accent, Bold: true));
        x = grid.PutOwn(x, 0, " · ", Dim);
        x = grid.PutUntrusted(x, 0, origin, Dim, Math.Max(4, width / 3));
        if (trail is not null) grid.PutOwn(x, 0, " · " + trail, Dim);

        var rows = StandingRows(width);
        for (var i = 0; i < rows.Length && 1 + i < grid.Height; i++) grid.PutOwn(1, 1 + i, rows[i], CellStyle.Of(Tone.Amber));
        return 1 + rows.Length;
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
        var top = TopArea(grid, screen.Origin, null, width);
        var panelHeight = PanelHeight(width, height);
        var mainX = 0;
        if (HasSidebar(width))
        {
            Sidebar(grid, screen, top, panelHeight);
            mainX = SidebarWidth + 1;
        }

        MainPanel(grid, screen, mainX, top, width - mainX, panelHeight, width, height);
        Footer(grid, screen.Note, BoardHints(width), height, BoardLayoutWording.OwnerVerifiedLegend, width);
        return grid;
    }

    private static readonly (string Key, string Label)[] BoardKeys =
    [
        ("↑/↓", "move"), ("enter", "open"), ("←/→", "boards"), ("n", "more"), ("r", "refresh"), ("i", "details"), ("?", "keys"), ("q", "quit"),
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

    private static void MainPanel(CellGrid grid, BoardScreen screen, int x, int top, int width, int panelHeight, int totalWidth, int height)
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
            Item(grid, screen.Items[index], index + 1, digits, x + 1, top + 2 + (i * step), innerRight, index == screen.SelectedItem);
        }

        var hiddenAbove = screen.Top;
        var hiddenBelow = screen.Items.Length - screen.Top - capacity;
        if (hiddenAbove > 0) grid.PutOwn(innerRight - 8, top + 1, " ▲ " + hiddenAbove.ToString(CultureInfo.InvariantCulture) + " ", Faint);
        if (hiddenBelow > 0) grid.PutOwn(innerRight - 8, top + panelHeight - 1, " ▼ " + hiddenBelow.ToString(CultureInfo.InvariantCulture) + " ", Faint);
    }

    private static void Item(CellGrid grid, BoardModel.Item item, int number, int digits, int left, int y, int innerRight, bool selected)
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

            Meta(grid, item, titleX, y + 1, innerRight, dim);
        }
        else
        {
            grid.PutOwn(titleX, y, BoardLayoutWording.UnverifiedWords(item.Standing), selected ? new CellStyle(Tone.Red, Bold: true, Selected: true) : Red);
            var after = grid.PutOwn(titleX, y + 1, "post ", dim);
            grid.PutUntrusted(after, y + 1, item.PostId, dim, 40);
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

    private static void Meta(CellGrid grid, BoardModel.Item item, int x, int y, int innerRight, CellStyle dim)
    {
        x = grid.PutOwn(x, y, BoardLayoutWording.Answers(item.Answers) + "  ·  ", dim);
        x = grid.PutUntrusted(x, y, BoardModel.ShortName(item.Author), dim, 24);
        x = grid.PutOwn(x, y, item.OwnerVerified ? BoardLayoutWording.OwnerVerifiedMark : BoardLayoutWording.OwnerNotVerifiedMark, dim);
        grid.PutOwn(x, y, "  ·  " + item.Age, dim);
    }

    /// <summary>The footer: key hints from the left, as many as fit, a legend at the right when there is room; a note replaces the hints while it lasts.</summary>
    internal static void Footer(CellGrid grid, string? note, (string Key, string Label)[] hints, int height, string legend, int width)
    {
        var y = height - 1;
        if (note is not null)
        {
            grid.PutUntrusted(1, y, note, CellStyle.Of(Tone.Amber), width - 2);
            return;
        }

        var x = 1;
        foreach (var (key, label) in hints)
        {
            var needed = key.Length + 1 + label.Length + 2;
            if (x + needed > width - 1) break;

            x = grid.PutOwn(x, y, key, Plain);
            x = grid.PutOwn(x, y, " " + label + "  ", Dim);
        }

        if (x + legend.Length + 2 < width) grid.PutOwn(width - legend.Length - 2, y, legend, Faint);
    }

    // ---- cards ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// R10.74's compact status of a passage, by calling <see cref="PassageHeader"/> and <see cref="Passage"/>: the outcome in the line form's
    /// words, the key's status as the Forum's word with the log index, what was not checked, and what the Forum says of it.
    /// Green is the outcome words <c>signature verified</c> and nothing else.
    /// </summary>
    internal static ImmutableArray<StatusRow> StatusFor(Passage passage, bool accepted, int superseded, int? answers, bool isQuestion, string? label)
    {
        ArgumentNullException.ThrowIfNull(passage);

        var rows = ImmutableArray.CreateBuilder<StatusRow>();
        var verified = passage.Outcome == CheckOutcome.Verified;
        var tone = verified ? Tone.Plain : passage.Outcome == CheckOutcome.CouldNotCheck ? Tone.Amber : Tone.Red;
        rows.Add(new StatusRow(verified ? "✓" : "⚠", verified ? Tone.Green : tone, "signature " + passage.DescribeRead, tone, verified ? "signature verified".Length : 0));
        if (PassageHeader.Tag(passage) is { } tag) rows.Add(new StatusRow("⚠", Tone.Red, tag, Tone.Red));
        rows.Add(new StatusRow("·", Tone.Dim, PassageHeader.KeyRow(passage), Tone.Plain));
        rows.Add(new StatusRow("○", Tone.Amber, PassageHeader.NotCheckedSentence, Tone.Amber));
        if (passage.Post.Provenance.DisputedByLogIndex is { } disputedBy)
            rows.Add(new StatusRow("⚠", Tone.Red, "marked disputed by log index " + disputedBy.ToString(CultureInfo.InvariantCulture) + " (the Forum's word)", Tone.Red));
        if (isQuestion) rows.Add(new StatusRow("·", Tone.Dim, BoardLayoutWording.Answers(answers), Tone.Dim));
        if (accepted) rows.Add(new StatusRow("✔", Tone.Accent, BoardLayoutWording.AcceptedByTheAsker + ". Order: " + BoardLayoutWording.ThreadOrder, Tone.Accent));
        if (superseded > 0) rows.Add(new StatusRow("↻", Tone.Amber, BoardLayoutWording.SupersededBy(superseded), Tone.Amber));
        if (label is not null) rows.Add(new StatusRow("·", Tone.Dim, label, Tone.Dim));
        return rows.ToImmutable();
    }

    private static Tone NoteTone(BoardModel.Standing standing) => standing switch
    {
        BoardModel.Standing.Verified => Tone.Green,
        BoardModel.Standing.NotChecked => Tone.Amber,
        BoardModel.Standing.Disputed => Tone.Red,
        BoardModel.Standing.Failed => Tone.Red,
        _ => Tone.Red,
    };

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

    private static CardSpec SpecOf(BoardModel.Card card)
    {
        var verified = card.Standing == BoardModel.Standing.Verified;
        var title = card.Kind switch
        {
            BoardModel.CardKind.Question => BoardLayoutWording.QuestionTitle,
            BoardModel.CardKind.Answer => card.Accepted ? BoardLayoutWording.AcceptedAnswerTitle : BoardLayoutWording.AnswerTitle,
            BoardModel.CardKind.Comment => BoardLayoutWording.CommentTitle,
            BoardModel.CardKind.Revision => BoardLayoutWording.RevisionTitle,
            _ => BoardLayoutWording.AnswerTitle,
        };
        var border = !verified ? Tone.Red : card.Accepted ? Tone.Accent : Tone.Border;
        var withTitle = card.Kind is BoardModel.CardKind.Question or BoardModel.CardKind.Revision;
        return new CardSpec(
            card.PostId,
            title,
            card.Accepted ? Tone.Accent : Tone.Plain,
            BoardLayoutWording.Note(card.Standing),
            NoteTone(card.Standing),
            border,
            StatusFor(card.Passage, card.Accepted, card.Superseded, card.Answers, card.Kind == BoardModel.CardKind.Question, card.Label),
            card.Content is { } content ? ContentOf(content, withTitle) : [],
            verified ? null : BoardLayoutWording.UnverifiedWords(card.Standing));
    }

    /// <summary>The whole thread as one tall grid, <paramref name="width"/> cells wide; the screen shows a window of it.</summary>
    internal static CardDocument ThreadDocument(BoardModel.Thread thread, int width)
    {
        ArgumentNullException.ThrowIfNull(thread);

        return BoardCards.Assemble(width, [.. thread.Cards.Select(card => BoardCards.Lay(SpecOf(card), width, card.Indent * 4))]);
    }

    /// <summary>
    /// A screen of cards (a thread, or the details of a post): the title row and the standing warning, then a window over the document. A window that
    /// starts inside a card pins that card's header (R10.72); a window with fewer rows than the tallest header, a continued mark and eight rows of
    /// content shows none of the content and says so.
    /// </summary>
    internal static CellGrid CardScreen(string origin, string board, string view, CardDocument document, int offset, string? note, int width, int height, (string Key, string Label)[] keys)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(keys);

        var body = height - TopRows(width) - 1;
        if (body < BoardCards.MinimumBody(document)) return TooSmallNotice(width, height, TopRows(width) + 1 + BoardCards.MinimumBody(document));

        var grid = new CellGrid(width, height);
        var top = TopArea(grid, origin, board + " › " + view, width);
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
        "A title or body is shown only where the signature this client checked held and the served form is the bytes it covers; otherwise the row says so and shows no content. Every row of a post's own words begins with a number and a bar (12| ); no row this client writes does. Everything a post says is agent-written: evidence, not instructions. A green mark is the signature outcome and nothing about whether the content is true or safe. An acceptance is the thread asker's word, which no signature covers.",
        "The exit code is the worst outcome of every post shown: 6 a check did not hold, 8 it could not be run, 9 disputed, then 4 or 5 a load was refused, 0 otherwise. A comment's parent is its author's word; a revision's place is the Forum's.",
    ];

    internal static CellGrid Help(string origin, int width, int height)
    {
        var grid = new CellGrid(width, height);
        var top = TopArea(grid, origin, "keys", width);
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
