using System.Collections.Immutable;
using System.Globalization;
using Curia.Client;

namespace Curia.Client.Cli;

/// <summary>
/// The board layout (R10.72 to R10.75, extended): a sidebar of boards, a board's questions one tidy pair of rows each, and a
/// thread as cards. It is the same screen as today's for everything that matters: the posts are fetched and verified by
/// <see cref="ForumBrowseSource"/>, a post's words reach the grid only through <see cref="BoardModel.Read"/> (a failed,
/// unchecked or disputed post shows a standing and no content) and <see cref="CellGrid.PutUntrusted"/> (every string a stranger
/// wrote is escaped), the exit is the ledger's worst outcome of every post it showed, and today's detailed view is reached with
/// <c>i</c> through the unchanged <see cref="BrowseState"/>.
/// </summary>
internal sealed class BoardApp(IBoardSource source, Uri forum, ColorMode colors, TimeProvider clock) : IScreenApp
{
    /// <summary>A board is read this many posts to a request, and at most this many requests when it is opened: 500 posts.</summary>
    internal const int PageSize = 100;

    internal const int MaxPages = 5;

    private enum Mode
    {
        Board,
        Thread,
        Help,
        Detail,
    }

    private readonly Dictionary<string, (ImmutableArray<Passage> Posts, string? Cursor)> _loaded = new(StringComparer.Ordinal);
    private ImmutableArray<BoardListRow> _boards = [];
    private int _board;
    private ImmutableArray<BoardModel.Item> _items = [];
    private int _selected;
    private int _top;
    private Mode _mode = Mode.Board;
    private Mode _before = Mode.Board;
    private Mode _helpFrom = Mode.Board;
    private string? _note;

    private BoardModel.Thread? _thread;
    private ImmutableArray<Passage> _threadPosts = [];
    private (BoardRender.ThreadLayout Layout, int Width)? _laid;
    private int _offset;

    /// <summary>The card Tab last selected, an index into the thread document's spans (card order and count do not change with the height); null until Tab and again after any other key that moves the window, so <c>i</c> and <c>!</c> then act on the card at the top.</summary>
    private int? _focus;

    private Passage? _detailPassage;
    private (CardDocument Doc, int Width)? _detailDocument;

    public OutcomeLedger Ledger { get; } = new();

    /// <summary>The Forum's list of boards and the first board's posts. A refusal of either is returned to the caller, who ends the command with it.</summary>
    internal async Task<Refusal?> StartAsync(string? board, ScreenSize size, CancellationToken ct)
    {
        var listed = await source.LoadBoardsAsync(ct).ConfigureAwait(false);
        if (listed.Refusal is { } refusal) return refusal;

        var rows = listed.Rows;
        if (board is not null && !rows.Any(r => string.Equals(r.Board, board, StringComparison.Ordinal)))
            rows = rows.Add(new BoardListRow(board, null, null, null));

        _boards = rows;
        if (rows.IsEmpty) return null;

        _board = board is not null
            ? rows.ToList().FindIndex(r => string.Equals(r.Board, board, StringComparison.Ordinal))
            : Math.Max(0, rows.ToList().FindIndex(r => r.Posts is > 0));

        return await LoadBoardAsync(rows[_board].Board, more: false, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>browse thread</c> and <c>browse read</c> in this layout: the post or thread is loaded and counted first, the board it is on is the one behind it
    /// (backspace goes there), and the view opens on it. A refusal of either load is returned to the caller.
    /// </summary>
    internal async Task<Refusal?> StartAtAsync(ViewSource first, ScreenSize size, CancellationToken ct)
    {
        var result = await source.LoadAsync(first, ct).ConfigureAwait(false);
        if (result.Refusal is { } refusal) return refusal;

        Ledger.Add(result.Passages.Select(p => p.Outcome));
        var board = result.Passages.FirstOrDefault(p => p.Post.PostId == first.Id)?.Post.Board ?? result.Passages.FirstOrDefault()?.Post.Board;
        var started = await StartAsync(board, size, ct).ConfigureAwait(false);
        if (started is not null) return started;

        _before = Mode.Board;
        _offsetBefore = 0;
        _offset = 0;
        _focus = null;
        if (first.Kind == ViewKind.Thread)
        {
            _threadPosts = result.Passages;
            _thread = BoardModel.ThreadOf(first.Id, _threadPosts, clock.GetUtcNow());
            _laid = null;
            _mode = Mode.Thread;
        }
        else
        {
            _detailPassage = result.Passages.FirstOrDefault();
            _detailDocument = null;
            _mode = _detailPassage is null ? Mode.Board : Mode.Detail;
        }

        return null;
    }

    public void Say(OwnText note)
    {
        _note = note.Text;
    }

    public ScreenBytes Render(ScreenSize size)
    {
        return BoardWriter.Serialize(Grid(size), colors);
    }

    /// <summary>The cells of the frame <see cref="Render"/> writes.</summary>
    internal CellGrid Grid(ScreenSize size)
    {
        var origin = forum.Authority;
        return _mode switch
        {
            Mode.Thread when _thread is not null => CardsGrid(origin, size, "thread", BoardRender.ThreadKeys),
            Mode.Detail when _detailPassage is not null => CardsGrid(origin, size, "details", BoardRender.DetailKeys),
            Mode.Help => BoardRender.TooSmall(size.Width, size.Height) ? BoardRender.TooSmallNotice(size.Width, size.Height) : BoardRender.Help(origin, size.Width, size.Height),
            Mode.Board or Mode.Thread or Mode.Detail => BoardGrid(origin, size),
            _ => BoardGrid(origin, size),
        };
    }

    private CellGrid BoardGrid(string origin, ScreenSize size)
    {
        if (BoardRender.TooSmall(size.Width, size.Height)) return BoardRender.TooSmallNotice(size.Width, size.Height);

        _top = BoardRender.TopFor(_selected, _top, BoardRender.Capacity(size.Width, size.Height));
        var more = _boards.IsEmpty || _loaded.GetValueOrDefault(_boards[_board].Board).Cursor is not null;
        return BoardRender.Board(new BoardScreen(origin, _boards, _board, _items, _selected, _top, more && !_boards.IsEmpty, _note), size.Width, size.Height);
    }

    private CellGrid CardsGrid(string origin, ScreenSize size, string view, (string Key, string Label)[] keys)
    {
        var document = Document(size);
        _offset = Math.Clamp(_offset, 0, MaxOffset(size));
        var board = _boards.IsEmpty ? string.Empty : _boards[_board].Board;
        var order = _mode == Mode.Thread && _thread is { } thread && thread.Cards.Any(c => c.Accepted) ? BoardLayoutWording.ThreadOrder : null;
        return BoardRender.CardScreen(origin, board, view, document, _offset, _note, size.Width, size.Height, keys, order);
    }

    /// <summary>
    /// The document on show at <paramref name="size"/>. The cards of a thread are laid once for a width and kept; which of them are stubs depends on the height (errata G149), so the document is assembled again, from the kept cards, only when
    /// the height changes the set of stubs (<see cref="BoardRender.ThreadLayout"/>). The details of a post have no stub and are kept for a width.
    /// </summary>
    private CardDocument Document(ScreenSize size)
    {
        var width = size.Width;
        if (_mode == Mode.Detail && _detailPassage is not null)
        {
            if (_detailDocument is { } held && held.Width == width) return held.Doc;

            _detailDocument = (BoardDetail.Document(_detailPassage, width), width);
            return _detailDocument.Value.Doc;
        }

        if (_laid is not { } laidAt || laidAt.Width != width) _laid = (new BoardRender.ThreadLayout(_thread!, width), width);
        return _laid.Value.Layout.Document(BoardRender.BodyRows(width, size.Height));
    }

    /// <summary>The sentence the status row says (it may be wider than the row), for the probes of what a key acted on.</summary>
    internal string? Note => _note;

    /// <summary>The document on show at <paramref name="size"/>, for the probes of what a resize reuses.</summary>
    internal CardDocument DocumentAt(ScreenSize size) => Document(size);

    private int MaxOffset(ScreenSize size) => BoardCards.MaxOffset(Document(size), BoardRender.BodyRows(size.Width, size.Height));

    // ---- keys ------------------------------------------------------------------------------

    public KeyMeaning Interpret(ConsoleKeyInfo key, ScreenSize size)
    {
        _note = null;
        if (BrowseSession.IsQuit(key)) return new KeyMeaning(true, false, null, false);
        if (BrowseSession.IsSuspend(key)) return new KeyMeaning(false, true, null, false);

        var back = key.Key is ConsoleKey.Backspace or ConsoleKey.Escape || key.KeyChar is '\u007f' or '\b';
        switch (_mode)
        {
            case Mode.Help:
                if (back || key.KeyChar == '?') _mode = _helpFrom;
                return None;
            case Mode.Detail:
                return InDetail(key, back, size);
            case Mode.Thread:
                return InThread(key, back, size);
            default:
                return InBoard(key, size);
        }
    }

    private static KeyMeaning None => new(false, false, null, false);

    /// <summary>A load: the status row says one is in flight, and the sentence is gone when it ends unless the load said something of its own.</summary>
    private KeyMeaning Load(Func<CancellationToken, Task<Refusal?>> run) => new(false, false, async ct =>
    {
        _note = null;
        return await run(ct).ConfigureAwait(false);
    }, ShowsLoading: true);

    private static bool IsUp(ConsoleKeyInfo key) => key.Key == ConsoleKey.UpArrow || key.KeyChar == 'k';

    private static bool IsDown(ConsoleKeyInfo key) => key.Key == ConsoleKey.DownArrow || key.KeyChar == 'j';

    private static bool IsEnter(ConsoleKeyInfo key) => key.Key == ConsoleKey.Enter || key.KeyChar is '\r' or '\n';

    private static int Page(ConsoleKeyInfo key) => key.Key == ConsoleKey.PageUp ? -1 : key.Key is ConsoleKey.PageDown or ConsoleKey.Spacebar || key.KeyChar == ' ' ? 1 : 0;

    private KeyMeaning InBoard(ConsoleKeyInfo key, ScreenSize size)
    {
        var capacity = BoardRender.Capacity(size.Width, size.Height);
        if (IsUp(key)) _selected = Math.Max(0, _selected - 1);
        else if (IsDown(key)) _selected = Math.Min(Math.Max(0, _items.Length - 1), _selected + 1);
        else if (Page(key) != 0) _selected = Math.Clamp(_selected + (Page(key) * capacity), 0, Math.Max(0, _items.Length - 1));
        else if (key.Key == ConsoleKey.Home) _selected = 0;
        else if (key.Key == ConsoleKey.End) _selected = Math.Max(0, _items.Length - 1);
        else if (key.Key == ConsoleKey.LeftArrow || (key.Key == ConsoleKey.Tab && key.Modifiers.HasFlag(ConsoleModifiers.Shift))) return SwitchBoard(-1);
        else if (key.Key is ConsoleKey.RightArrow or ConsoleKey.Tab || key.KeyChar == '\t') return SwitchBoard(1);
        else if (IsEnter(key)) return OpenThread();
        else if (key.KeyChar == 'n') return More();
        else if (key.KeyChar == 'r') return Reload();
        else if (key.KeyChar == 'i') return Detail(_items.IsEmpty ? null : _items[_selected].PostId, size);
        else if (key.KeyChar == '!') ShowCommand(_items.IsEmpty ? null : _items[_selected].PostId);
        else if (key.KeyChar == '?') Help();

        return None;
    }

    private KeyMeaning InThread(ConsoleKeyInfo key, bool back, ScreenSize size)
    {
        var rows = BoardRender.BodyRows(size.Width, size.Height);
        if (back)
        {
            _mode = Mode.Board;
            return None;
        }

        if (IsUp(key)) Move(Math.Max(0, _offset - 1));
        else if (IsDown(key)) Move(Math.Min(MaxOffset(size), _offset + 1));
        else if (Page(key) != 0) Move(Math.Clamp(_offset + (Page(key) * rows), 0, MaxOffset(size)));
        else if (key.Key == ConsoleKey.Home) Move(0);
        else if (key.Key == ConsoleKey.End) Move(MaxOffset(size));
        else if (key.Key == ConsoleKey.Tab || key.KeyChar == '\t') FocusNext(size);
        else if (key.KeyChar == 'r') return Reload();
        else if (key.KeyChar == 'n') _note = BoardLayoutWording.NextPageNone;
        else if (key.KeyChar == 'i') return Detail(CardAt(size), size);
        else if (key.KeyChar == '!') ShowCommand(CardAt(size));
        else if (key.KeyChar == '?') Help();

        return None;
    }

    /// <summary>Any key but Tab that moves the window: the card at the top is again the one <c>i</c> and <c>!</c> act on.</summary>
    private void Move(int offset)
    {
        _offset = offset;
        _focus = null;
    }

    /// <summary>
    /// Tab: the card after the focused one (after the card at the top where none is focused), the first after the last. The window moves to the card's start or to the largest offset, whichever is less; a card whose start is past the largest offset is selected all the same
    /// (the screen draws no selection, so no byte of any screen moves).
    /// </summary>
    private void FocusNext(ScreenSize size)
    {
        var spans = Document(size).Spans;
        if (spans.IsDefaultOrEmpty) return;

        var current = Math.Min(_focus ?? Math.Max(0, spans.ToList().FindLastIndex(span => span.Start <= _offset)), spans.Length - 1);
        _focus = (current + 1) % spans.Length;
        _offset = Math.Min(MaxOffset(size), spans[_focus.Value].Start);
    }

    private string? CardAt(ScreenSize size)
    {
        if (_thread is null || _thread.Cards.IsDefaultOrEmpty) return null;

        var spans = Document(size).Spans;
        if (_focus is { } focus) return spans[Math.Min(focus, spans.Length - 1)].PostId;

        var at = spans.ToList().FindLastIndex(span => span.Start <= _offset);
        return spans[Math.Max(0, at)].PostId;
    }

    private KeyMeaning InDetail(ConsoleKeyInfo key, bool back, ScreenSize size)
    {
        var rows = BoardRender.BodyRows(size.Width, size.Height);
        if (back)
        {
            _mode = _before;
            _offset = _offsetBefore;
            return None;
        }

        if (IsUp(key)) _offset = Math.Max(0, _offset - 1);
        else if (IsDown(key)) _offset = Math.Min(MaxOffset(size), _offset + 1);
        else if (Page(key) != 0) _offset = Math.Clamp(_offset + (Page(key) * rows), 0, MaxOffset(size));
        else if (key.Key == ConsoleKey.Home) _offset = 0;
        else if (key.Key == ConsoleKey.End) _offset = MaxOffset(size);
        else if (key.Key == ConsoleKey.Tab || key.KeyChar == '\t')
        {
            var starts = Document(size).Starts;
            if (!starts.IsDefaultOrEmpty) _offset = Math.Min(MaxOffset(size), starts.FirstOrDefault(s => s > _offset, starts[0]));
        }
        else if (key.KeyChar == '!') ShowCommand(_detailPassage?.Post.PostId);
        else if (key.KeyChar == 'r' && _detailPassage is { } shown) return Detail(shown.Post.PostId, size);
        else if (key.KeyChar == '?') Help();

        return None;
    }

    private void Help()
    {
        _helpFrom = _mode;
        _mode = Mode.Help;
    }

    private void ShowCommand(string? postId)
    {
        _note = postId is null
            ? BoardLayoutWording.NoPostForCommand
            : new FrameBuilder().Append($"the equivalent command, which also checks inclusion and the key's lifecycle: {ScreenCommand.Verify(postId)}").ToString();
    }

    private int _offsetBefore;

    private KeyMeaning Detail(string? postId, ScreenSize size)
    {
        if (postId is null)
        {
            _note = BoardLayoutWording.DetailsRefusedNoPost;
            return None;
        }

        var before = _mode == Mode.Detail ? _before : _mode;
        var offsetBefore = _mode == Mode.Detail ? _offsetBefore : _offset;
        return Load(async ct =>
        {
            var result = await source.LoadAsync(new ViewSource(ViewKind.Read, postId), ct).ConfigureAwait(false);
            if (result.Refusal is { } refusal)
            {
                Ledger.AddRefusal(ExitCode.For(refusal));
                return refusal;
            }

            Ledger.Add(result.Passages.Select(p => p.Outcome));
            _detailPassage = result.Passages.FirstOrDefault();
            _detailDocument = null;
            _before = before;
            _offsetBefore = offsetBefore;
            _offset = 0;
            _mode = _detailPassage is null ? before : Mode.Detail;
            return null;
        });
    }

    // ---- loads -----------------------------------------------------------------------------

    private KeyMeaning SwitchBoard(int step)
    {
        if (_boards.Length < 2) return None;

        var target = (_board + step + _boards.Length) % _boards.Length;
        var name = _boards[target].Board;
        if (_loaded.ContainsKey(name))
        {
            Select(target);
            return None;
        }

        return Load(async ct =>
        {
            var refusal = await Guard(LoadBoardAsync(name, more: false, ct)).ConfigureAwait(false);
            if (refusal is null) Select(target);
            return refusal;
        });
    }

    private void Select(int board)
    {
        _board = board;
        _selected = 0;
        _top = 0;
        Recompute(keep: null);
    }

    private KeyMeaning More()
    {
        if (_boards.IsEmpty) return None;

        var name = _boards[_board].Board;
        if (_loaded.GetValueOrDefault(name).Cursor is null)
        {
            _note = "the Forum names no further page of this board: " + BoardPageWording.LastPage;
            return None;
        }

        return Load(ct => Guard(LoadBoardAsync(name, more: true, ct)));
    }

    private KeyMeaning Reload()
    {
        if (_mode == Mode.Thread && _thread is { } thread) return Load(ct => Guard(LoadThreadAsync(thread.Root, ct)));
        if (_boards.IsEmpty) return None;

        var name = _boards[_board].Board;
        return Load(ct => Guard(LoadBoardAsync(name, more: false, ct)));
    }

    private KeyMeaning OpenThread()
    {
        if (_items.IsEmpty) return None;

        var root = _items[_selected].PostId;
        return Load(ct => Guard(LoadThreadAsync(root, ct)));
    }

    /// <summary>Counts a load the Forum refused in the ledger, as today's state does, and returns the refusal for the status row.</summary>
    private async Task<Refusal?> Guard(Task<Refusal?> load)
    {
        var refusal = await load.ConfigureAwait(false);
        if (refusal is not null) Ledger.AddRefusal(ExitCode.For(refusal));
        return refusal;
    }

    private async Task<Refusal?> LoadBoardAsync(string name, bool more, CancellationToken ct)
    {
        var posts = more ? _loaded[name].Posts : [];
        string? cursor = more ? _loaded[name].Cursor : null;
        var pages = 0;
        var maximum = more ? 1 : MaxPages;

        do
        {
            var result = await source.LoadAsync(new ViewSource(ViewKind.Board, name, cursor, PageSize), ct).ConfigureAwait(false);
            if (result.Refusal is { } refusal) return refusal;

            Ledger.Add(result.Passages.Select(p => p.Outcome));
            posts = posts.AddRange(result.Passages);
            cursor = result.NextCursor;
            pages++;
        }
        while (cursor is not null && pages < maximum);

        _loaded[name] = (posts, cursor);
        if (_boards.Length > 0 && string.Equals(_boards[_board].Board, name, StringComparison.Ordinal)) Recompute(more && _items.Length > _selected ? _items[_selected].PostId : null);
        return null;
    }

    private void Recompute(string? keep)
    {
        _focus = null;
        var name = _boards.IsEmpty ? null : _boards[_board].Board;
        _items = name is not null && _loaded.TryGetValue(name, out var data) ? BoardModel.Questions(data.Posts, clock.GetUtcNow()) : [];
        _selected = keep is null ? Math.Min(_selected, Math.Max(0, _items.Length - 1)) : Math.Max(0, _items.ToList().FindIndex(i => i.PostId == keep));
    }

    private async Task<Refusal?> LoadThreadAsync(string root, CancellationToken ct)
    {
        var result = await source.LoadAsync(new ViewSource(ViewKind.Thread, root), ct).ConfigureAwait(false);
        if (result.Refusal is { } refusal) return refusal;

        Ledger.Add(result.Passages.Select(p => p.Outcome));
        _threadPosts = result.Passages;
        _thread = BoardModel.ThreadOf(root, _threadPosts, clock.GetUtcNow());
        _laid = null;
        _focus = null;
        if (_mode != Mode.Thread) _offset = 0;
        _mode = Mode.Thread;
        return null;
    }
}
