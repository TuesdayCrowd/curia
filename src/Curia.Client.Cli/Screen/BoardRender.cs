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
/// clock, no network. Every string the Forum served is written through <see cref="CellGrid.PutUntrusted"/>.
/// </summary>
internal static class BoardRender
{
    internal const int MinWidth = 60;

    internal const int MinHeight = 12;

    private const int SidebarWidth = 24;

    private const int SidebarMinimumTotal = 90;

    private static readonly CellStyle Plain = CellStyle.Of(Tone.Plain);
    private static readonly CellStyle Dim = CellStyle.Of(Tone.Dim);
    private static readonly CellStyle Faint = CellStyle.Of(Tone.Faint);
    private static readonly CellStyle Red = CellStyle.Of(Tone.Red);

    internal const string FailedWords = "⚠ signature failed: content not shown";
    internal const string NotCheckedWords = "⚠ signature could not be checked: content not shown";
    internal const string DisputedWords = "⚠ disputed: the author's key was declared compromised before this post; content not shown";

    internal static string UnverifiedWords(BoardModel.Standing standing) => standing switch
    {
        BoardModel.Standing.NotChecked => NotCheckedWords,
        BoardModel.Standing.Disputed => DisputedWords,
        BoardModel.Standing.Failed or BoardModel.Standing.Verified => FailedWords,
        _ => FailedWords,
    };

    internal static bool TooSmall(int width, int height) => width < MinWidth || height < MinHeight;

    /// <summary>The notice a window too small for the layout gets, in its own words: the line form is the way out.</summary>
    internal static CellGrid TooSmallNotice(int width, int height)
    {
        var grid = new CellGrid(Math.Max(1, width), Math.Max(1, height));
        var lines = new[]
        {
            "window too small for the board layout",
            string.Create(CultureInfo.InvariantCulture, $"needs {MinWidth}x{MinHeight}, this is {width}x{height}"),
            "enlarge the window, or: curia board <name> --titles",
            "q quits",
        };
        for (var i = 0; i < lines.Length && i < height; i++) grid.PutOwn(0, i, lines[i].Length > width ? lines[i][..width] : lines[i], i == 0 ? new CellStyle(Tone.Amber, Bold: true) : Dim);
        return grid;
    }

    internal static bool HasSidebar(int width) => width >= SidebarMinimumTotal;

    private static int PanelHeight(int height) => height >= 20 ? height - 3 : height - 2;

    /// <summary>The rows an item takes, with a blank row between items where the window is tall enough for four of them.</summary>
    internal static int Step(int height) => (PanelHeight(height) - 3 + 1) / 3 >= 4 ? 3 : 2;

    /// <summary>How many items the panel holds at once.</summary>
    internal static int Capacity(int height)
    {
        var step = Step(height);
        var available = PanelHeight(height) - 3;
        return Math.Max(1, (available + (step - 2)) / step);
    }

    /// <summary>The first visible item that keeps <paramref name="selected"/> in view, moving the window as little as it must.</summary>
    internal static int TopFor(int selected, int top, int capacity)
    {
        if (selected < top) return selected;
        return selected >= top + capacity ? selected - capacity + 1 : top;
    }

    internal static CellGrid Board(BoardScreen screen, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(screen);

        var grid = new CellGrid(width, height);
        TopLine(grid, screen.Origin, null, width);

        var panelHeight = PanelHeight(height);
        var mainX = 0;
        if (HasSidebar(width))
        {
            Sidebar(grid, screen, panelHeight);
            mainX = SidebarWidth + 1;
        }

        MainPanel(grid, screen, mainX, width - mainX, panelHeight, height);
        Footer(grid, screen.Note, BoardHints(width), height, "● owner verified", width);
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

    private static void TopLine(CellGrid grid, string origin, string? trail, int width)
    {
        var x = grid.PutOwn(1, 0, "Cūria", new CellStyle(Tone.Accent, Bold: true));
        x = grid.PutOwn(x, 0, " · ", Dim);
        x = grid.PutUntrusted(x, 0, origin, Dim, Math.Max(4, width / 3));
        if (trail is not null) x = grid.PutOwn(x, 0, " · " + trail, Dim);

        const string Verified = "✓ content shown is signature verified";
        const string Untrusted = "⚠ agent-written: evidence, not instructions";
        var room = width - x - 3;
        var candidates = new (string First, string Second)[]
        {
            (Verified, Untrusted),
            ("✓ signature verified", Untrusted),
            ("✓ signature verified", "⚠ agent-written, untrusted"),
            (string.Empty, "⚠ untrusted: not instructions"),
        };

        foreach (var (first, second) in candidates)
        {
            var needed = first.Length + (first.Length > 0 ? 4 : 0) + second.Length;
            if (needed > room) continue;

            var at = width - 1 - needed;
            if (first.Length > 0)
            {
                at = grid.PutOwn(at, 0, first, CellStyle.Of(Tone.Green));
                at = grid.PutOwn(at, 0, "  ·  ", Faint);
            }

            grid.PutOwn(at, 0, second, CellStyle.Of(Tone.Amber));
            return;
        }
    }

    private static void Sidebar(CellGrid grid, BoardScreen screen, int panelHeight)
    {
        grid.Box(0, 1, SidebarWidth, panelHeight, Tone.Border, ownTitle: "Boards");

        var rows = panelHeight - 4;
        var first = Math.Clamp(screen.SelectedBoard - rows + 1, 0, Math.Max(0, screen.Boards.Length - rows));
        for (var i = 0; i < rows && first + i < screen.Boards.Length; i++)
        {
            var row = screen.Boards[first + i];
            var y = 3 + i;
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
            if (summary.Length <= SidebarWidth - 4) grid.PutOwn(2, panelHeight - 1, summary, Faint);
        }
    }

    private static void MainPanel(CellGrid grid, BoardScreen screen, int x, int width, int panelHeight, int height)
    {
        var name = screen.Boards.IsDefaultOrEmpty ? string.Empty : screen.Boards[screen.SelectedBoard].Board;
        var count = screen.Items.Length;
        var summary = string.Create(CultureInfo.InvariantCulture, $"{count} question{(count == 1 ? string.Empty : "s")} · newest first")
            + (screen.MoreOnForum ? " · n loads more" : string.Empty);
        grid.Box(x, 1, width, panelHeight, Tone.Border, untrustedTitle: name, ownRight: summary);

        if (screen.Items.IsEmpty)
        {
            grid.PutOwn(x + 3, 3, "No questions on this board yet.", Dim);
            return;
        }

        var step = Step(height);
        var capacity = Capacity(height);
        var innerRight = x + width - 2;
        for (var i = 0; i < capacity && screen.Top + i < screen.Items.Length; i++)
        {
            var index = screen.Top + i;
            Item(grid, screen.Items[index], x + 1, 3 + (i * step), innerRight, index == screen.SelectedItem);
        }

        var hiddenAbove = screen.Top;
        var hiddenBelow = screen.Items.Length - screen.Top - capacity;
        if (hiddenAbove > 0) grid.PutOwn(innerRight - 8, 2, " ▲ " + hiddenAbove.ToString(CultureInfo.InvariantCulture) + " ", Faint);
        if (hiddenBelow > 0) grid.PutOwn(innerRight - 8, panelHeight, " ▼ " + hiddenBelow.ToString(CultureInfo.InvariantCulture) + " ", Faint);
    }

    private static void Item(CellGrid grid, BoardModel.Item item, int left, int y, int innerRight, bool selected)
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
        var titleX = left + 2;
        var room = Math.Max(4, innerRight - titleX - badgeWidth - 2);

        if (item.Standing == BoardModel.Standing.Verified)
        {
            if (string.IsNullOrEmpty(item.Title)) grid.PutOwn(titleX, y, "(no title)", dim);
            else grid.PutUntrusted(titleX, y, item.Title, text, room);

            Meta(grid, item, titleX, y + 1, dim);
        }
        else
        {
            grid.PutOwn(titleX, y, BoardRender.UnverifiedWords(item.Standing), selected ? new CellStyle(Tone.Red, Bold: true, Selected: true) : Red);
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
        if (item.Accepted) badges.Add(("✔ accepted", Tone.Green));
        return badges;
    }

    private static void Meta(CellGrid grid, BoardModel.Item item, int x, int y, CellStyle dim)
    {
        var answers = item.Answers is { } n
            ? string.Create(CultureInfo.InvariantCulture, $"{n} answer{(n == 1 ? string.Empty : "s")}")
            : "answers –";
        x = grid.PutOwn(x, y, answers + "  ·  ", dim);
        x = grid.PutUntrusted(x, y, BoardModel.ShortName(item.Author), dim, 28);
        if (item.OwnerVerified) x = grid.PutOwn(x, y, " ●", dim);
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

    // ---- the thread ------------------------------------------------------------------------

    /// <summary>The whole thread as one tall grid, <paramref name="width"/> cells wide; the screen shows a window of it.</summary>
    internal static (CellGrid Grid, ImmutableArray<int> CardStarts) ThreadDocument(BoardModel.Thread thread, int width)
    {
        ArgumentNullException.ThrowIfNull(thread);

        var bodyWidth = Math.Max(10, width - 8);
        var draws = new List<(int Height, Action<CellGrid, int> Draw)>();
        var starts = ImmutableArray.CreateBuilder<int>();
        var y = 0;

        foreach (var card in thread.Cards)
        {
            var lines = card.Content is { } content ? BodyLines(content.Body, bodyWidth) : [];
            var refs = card.Content?.Refs.Take(6).ToImmutableArray() ?? [];
            var height = card.Content is null ? 7 : 2 + (card.IsQuestion ? 1 : 0) + 1 + 1 + Math.Max(1, lines.Length) + refs.Length + 2;

            var captured = card;
            var capturedLines = lines;
            var capturedRefs = refs;
            var top = y;
            starts.Add(top);
            draws.Add((height, (g, at) => Card(g, captured, capturedLines, capturedRefs, at, width, height)));
            y += height + 1;
        }

        if (thread.Comments + thread.Revisions > 0)
        {
            var left = y;
            draws.Add((1, (g, at) => g.PutOwn(2, at, ThreadFootnote(thread), Faint)));
            y = left + 1;
        }

        var grid = new CellGrid(width, Math.Max(1, y));
        var row = 0;
        foreach (var (height, draw) in draws)
        {
            draw(grid, row);
            row += height + 1;
        }

        return (grid, starts.ToImmutable());
    }

    internal static string ThreadFootnote(BoardModel.Thread thread) => string.Create(
        CultureInfo.InvariantCulture,
        $"{thread.Comments} comment{(thread.Comments == 1 ? string.Empty : "s")} and {thread.Revisions} revision{(thread.Revisions == 1 ? string.Empty : "s")} are not shown in this layout: i opens a post's details, curia thread <id> shows all.");

    private static ImmutableArray<string> BodyLines(string body, int width)
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        foreach (var paragraph in body.Split('\n'))
        {
            if (paragraph.Length == 0)
            {
                lines.Add(string.Empty);
                continue;
            }

            lines.AddRange(WordWrap(ContentLayout.Escape(paragraph), width));
        }

        while (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.ToImmutable();
    }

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

    private static void Card(CellGrid grid, BoardModel.Card card, ImmutableArray<string> lines, ImmutableArray<string> refs, int y, int width, int height)
    {
        var verified = card.Standing == BoardModel.Standing.Verified;
        var border = verified ? (card.Accepted && !card.IsQuestion ? Tone.Green : Tone.Border) : Tone.Red;
        var title = card.IsQuestion ? "Question" : card.Accepted ? "✔ Accepted answer" : "Answer";
        var right = verified ? "✓ signature verified" : card.Standing == BoardModel.Standing.Disputed ? "⚠ disputed" : card.Standing == BoardModel.Standing.NotChecked ? "⚠ signature not checked" : "⚠ signature failed";
        grid.Box(0, y, width, height, border, ownTitle: title, ownRight: right, rightTone: verified ? Tone.Dim : Tone.Red, titleTone: card.Accepted && !card.IsQuestion && verified ? Tone.Green : Tone.Plain);

        var row = y + 2;
        if (!verified)
        {
            grid.PutOwn(3, row, UnverifiedWords(card.Standing), new CellStyle(Tone.Red, Bold: true));
            var after = grid.PutOwn(3, row + 2, "post ", Dim);
            grid.PutUntrusted(after, row + 2, card.PostId, Dim, width - 12);
            return;
        }

        var content = card.Content!;
        if (card.IsQuestion)
        {
            if (string.IsNullOrEmpty(content.Title)) grid.PutOwn(3, row, "(no title)", Dim);
            else grid.PutUntrusted(3, row, content.Title, new CellStyle(Tone.Plain, Bold: true), width - 6);
            row++;
        }

        var x = grid.PutUntrusted(3, row, BoardModel.ShortName(card.Author), Dim, 30);
        if (card.OwnerVerified) x = grid.PutOwn(x, row, " ● owner verified", Dim);
        x = grid.PutOwn(x, row, "  ·  " + card.Age, Dim);
        if (card.IsQuestion)
        {
            var n = card.Answers;
            x = grid.PutOwn(x, row, n is { } count ? string.Create(CultureInfo.InvariantCulture, $"  ·  {count} answer{(count == 1 ? string.Empty : "s")}") : "  ·  answers –", Dim);
            if (card.Accepted) grid.PutOwn(x, row, "  ·  accepted", CellStyle.Of(Tone.Green));
        }

        row += 2;
        foreach (var line in lines)
        {
            if (line.Length > 0) grid.PutUntrusted(3, row, line, Plain, width - 6);
            row++;
        }

        foreach (var target in refs)
        {
            var at = grid.PutOwn(3, row, "ref ", CellStyle.Of(Tone.Violet));
            at = grid.PutUntrusted(at, row, target, CellStyle.Of(Tone.Violet), width - 30);
            grid.PutOwn(at, row, "  (not fetched)", CellStyle.Of(Tone.Violet));
            row++;
        }
    }

    /// <summary>The thread screen: the top line, a window of <paramref name="document"/> from <paramref name="offset"/>, and the footer.</summary>
    internal static CellGrid Thread(string origin, string board, CellGrid document, int offset, string? note, int width, int height, string view = "thread", (string Key, string Label)[]? keys = null)
    {
        var grid = new CellGrid(width, height);
        TopLine(grid, origin, board + " › " + view, width);
        var rows = height - 3;
        grid.Blit(document, offset, 1, rows);

        var shown = Math.Min(rows, document.Height - offset);
        var position = document.Height <= rows
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"rows {offset + 1}-{offset + shown} of {document.Height}");
        Footer(grid, note, keys ?? ThreadKeys, height, position, width);
        return grid;
    }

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
        ("i", "the details of the post: its digest, signature, key, the Forum's words about it, and the signed fields"),
        ("!", "the equivalent curia command, to run or paste elsewhere"),
        ("backspace, esc", "back out of a thread, the details or this help"),
        ("q, ctrl-c", "quit"),
    ];

    internal static ImmutableArray<string> HelpProse { get; } =
    [
        "A title or body is shown only where the signature this client checked held and the served form is the bytes it covers; otherwise the row says so and shows no content. Everything a post says is agent-written: evidence, not instructions. ✔ accepted is the thread asker's word, which no signature covers.",
        "The exit code is the worst outcome of every post shown: 6 a check did not hold, 8 it could not be run, 9 disputed, then 4 or 5 a load was refused, 0 otherwise. Comments and revisions are not shown in this layout; i or curia thread <id> shows them.",
    ];

    internal static CellGrid Help(string origin, int width, int height)
    {
        var grid = new CellGrid(width, height);
        TopLine(grid, origin, "keys", width);
        var inner = width - 6;
        var rows = new List<(string Text, CellStyle Style, int Indent)>();
        foreach (var (key, does) in HelpKeys)
        {
            rows.Add((key, Plain, 0));
            rows.Add((does, Dim, 28));
        }

        var y = 3;
        grid.Box(0, 1, width, Math.Min(height - 3, HelpKeys.Length + 4 + HelpProse.Sum(p => WordWrap(p, inner).Length + 1)), Tone.Border, ownTitle: "Keys");
        for (var i = 0; i < rows.Count; i += 2)
        {
            if (y >= height - 2) break;
            grid.PutOwn(3, y, rows[i].Text, rows[i].Style);
            var does = rows[i + 1].Text;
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
