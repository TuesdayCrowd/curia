using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.BoardStubFixtures;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G149 (R10.141), the board layout's thread view: a card that has content and cannot be drawn in the window is a stub, a card without content never is, and neither the stub nor any card's own state depends on another card.
/// <b>Oracles.</b> The base build's capture of the same threads (<see cref="BoardOracle"/>, by hand from <c>raw/pr3d-base-board.txt</c>), the published span 3 (<see cref="PublishedStubWords"/>), the honest control's state (all drawn, at every size).
/// All in process, by <c>BoardApp.Grid(size)</c>; a real terminal at 60x30 timed out in the measuring run and is not asserted.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardStubTests : IDisposable
{
    private readonly BoardProbeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    // What each mix holds: a card by role, and whether it is hostile, honest with content (V) or without (F).
    private static (char Role, char Kind)[] Plan(string mix) => mix switch
    {
        "B1" => [('Q', 'V'), ('A', 'H'), ('C', 'V')],
        "B2" => [('Q', 'V'), ('A', 'H'), ('C', 'F')],
        "B5" => [('Q', 'H')],
        "B6" => [('Q', 'H'), ('A', 'F'), ('C', 'F')],
        "B7" => [('Q', 'V'), ('c', 'H')],
        "B8" => [('Q', 'V'), ('A', 'H')],
        "B9" => [('Q', 'V'), ('A', 'V'), ('C', 'H')],
        "B10" => [('Q', 'V'), ('A', 'H'), ('C', 'F')],
        "BH" => [('Q', 'H'), ('A', 'H'), ('C', 'H')],
        _ => throw new ArgumentOutOfRangeException(nameof(mix)),
    };

    private static string RoleDoc(char role) => role switch { 'Q' => "B5", 'A' => "B8", 'C' => "B9", _ => "B7" };

    private static string IdOf(char role) => role switch { 'Q' => QuestionId, 'A' => AnswerId, _ => CommentId };

    private static string TitleOf(char role) => role switch { 'Q' => "Question", 'A' => "Answer", _ => "Comment" };

    public static TheoryData<string, string, int> Cases()
    {
        var data = new TheoryData<string, string, int>();
        foreach (var h in Authors)
            foreach (var mix in new[] { "B1", "B2", "B5", "B6", "B7", "B8", "B9", "B10", "BH" })
                for (var i = 0; i < Sizes.Length; i++) data.Add(h, mix, i);
        return data;
    }

    private static string Inner(List<string> card) =>
        string.Join(" ", card.Skip(1).Take(Math.Max(0, card.Count - 2)).Select(r => r.Trim('│', ' ')));

    private static string ExpectedStub(char role, int rows) => "· " + PublishedStubWords.BoardSentence(rows) + " " + $"curia read '{IdOf(role)}'";

    /// <summary>
    /// IND2: in every thread of the plan's mixes, by every hostile author, at every size: an honest card is drawn as it is in the honest control (with content, or whole where it has none); a hostile card with content is a stub of the number the
    /// base build's decline named for it alone, where the base build declined, and is drawn where the base build drew it; a card without content is never a stub; a thread of only hostile cards with content that cannot be drawn declines naming the
    /// smallest number; and removing any other card changes no card's state (IND2 corollary (c)).
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task IND2_ACardIsAStubIffItHasContentAndItsOwnNeedIsOverTheWindow_AndNoOtherCardDecidesIt(string h, string mix, int sizeIndex)
    {
        var size = Sizes[sizeIndex];
        var plan = Plan(mix);
        var thread = Thread(_fx, mix, h);
        var state = await StateAsync(_fx, thread, size);
        var where = $"{mix} by {h} at {size.Width}x{size.Height}";

        string[] expected = [.. plan.Select(c => c.Kind switch
        {
            'V' => "drawn",
            'F' => "whole",
            _ => BoardOracle.Decline(RoleDoc(c.Role), h, size) is null ? "drawn" : "stub",
        })];
        var allContentStubs = plan.All(c => c.Kind == 'H') && expected.All(e => e == "stub");
        if (allContentStubs)
        {
            Assert.True(state.Kind == "decline", $"{where}: every card is a card with content that cannot be drawn, and the thread is {state.Kind}");
            var smallest = plan.Select(c => BoardOracle.Decline(RoleDoc(c.Role), h, size)!.Value).Min();
            Assert.Equal(smallest, state.Figure);
            return;
        }

        Assert.True(state.Kind == "draw", $"{where}: the thread is {state.Kind}");
        Assert.True(expected.SequenceEqual(state.Cards), $"{where}: expected [{string.Join(",", expected)}], found [{string.Join(",", state.Cards)}]");
        for (var k = 0; k < plan.Length; k++)
        {
            if (expected[k] != "stub") continue;
            var need = BoardOracle.Decline(RoleDoc(plan[k].Role), h, size)!.Value;
            Assert.Equal(ExpectedStub(plan[k].Role, need), Inner(state.Rows[k]));
        }

        for (var drop = 1; drop < plan.Length; drop++)
        {
            var kept = thread.Where((_, i) => i != drop).ToArray();
            var smaller = await StateAsync(_fx, kept, size);
            if (smaller.Kind == "decline") continue;
            Assert.True(
                state.Cards.Where((_, i) => i != drop).SequenceEqual(smaller.Cards),
                $"{where}: removing card {drop + 1} changed the others from [{string.Join(",", state.Cards.Where((_, i) => i != drop))}] to [{string.Join(",", smaller.Cards)}]");
        }
    }

    /// <summary>IND2(a): the honest control's cards are all drawn with content at every size, the base capture of M8.</summary>
    [Fact]
    public async Task IND2_TheHonestControlDrawsEveryCardWithItsContentAtEverySize_AsTheBaseBuildDid()
    {
        foreach (var size in Sizes)
        {
            Assert.True(BoardOracle.Drew("M8", "x", size));
            var state = await StateAsync(_fx, Thread(_fx, "M8", "x"), size);
            Assert.Equal("draw", state.Kind);
            Assert.Equal(["drawn", "drawn", "drawn"], state.Cards);
        }
    }

    /// <summary>IND2(d): the card's own condition is the drawing: at the rows its stub states the card is drawn, at one less it is a stub that states them (the base build's number for the 1,024-character author's answer).</summary>
    [Theory]
    [InlineData(80, 34)]
    [InlineData(72, 36)]
    [InlineData(60, 42)]
    public async Task IND2d_AStubStatesTheRowsAtWhichItsCardIsDrawn(int width, int need)
    {
        Assert.Equal(need, BoardOracle.Decline("B8", "ascii1024", new ScreenSize(width, width == 60 ? 30 : 24)));
        var thread = Thread(_fx, "B8", "ascii1024");

        var at = await StateAsync(_fx, thread, new ScreenSize(width, need));
        Assert.Equal(["drawn", "drawn"], at.Cards);

        var below = await StateAsync(_fx, thread, new ScreenSize(width, need - 1));
        Assert.Equal(["drawn", "stub"], below.Cards);
        Assert.Equal(ExpectedStub('A', need), Inner(below.Rows[1]));
    }

    /// <summary>IND2b: a resize turns the stub into the card and back, and <c>End</c> follows the document of the size on show and shows the last card whole (a thread this short has one window, so <c>Tab</c> has nowhere to go).</summary>
    [Fact]
    public async Task IND2b_AResizeTurnsTheStubIntoTheCardAndTheKeysFollow()
    {
        var ct = TestContext.Current.CancellationToken;
        var thread = Thread(_fx, "B8", "ascii1024");
        var passages = thread.Select(c => c.Passage).ToArray();
        var small = new ScreenSize(80, 24);
        var large = new ScreenSize(100, 40);

        var app = await BoardProbeFixture.ThreadAppAsync([passages[0]], passages, small, ct);
        Assert.Equal("stub", CardState(BoardProbeFixture.Rows(app.Grid(small)).ToList(), "Answer"));

        // A resize of the height alone (the width, and so the laid cards, kept): the document is assembled again for the new height.
        var taller = new ScreenSize(80, 40);
        Assert.Equal("drawn", CardState(BoardProbeFixture.Rows(app.Grid(taller)).ToList(), "Answer"));
        Assert.Equal("stub", CardState(BoardProbeFixture.Rows(app.Grid(small)).ToList(), "Answer"));
        Assert.Equal("drawn", CardState(BoardProbeFixture.Rows(app.Grid(large)).ToList(), "Answer"));
        app.Interpret(new ConsoleKeyInfo('\0', ConsoleKey.End, false, false, false), large);
        var endLarge = BoardProbeFixture.Text(app.Grid(large));
        Assert.Contains("A body of the Card A.", endLarge, StringComparison.Ordinal);
        Assert.DoesNotContain("not drawn:", endLarge, StringComparison.Ordinal);
        Assert.Equal("stub", CardState(BoardProbeFixture.Rows(app.Grid(small)).ToList(), "Answer"));

        // At the small size End shows the stub, whole, as the last card: the document the keys read is the one of the size on show.
        var last = await BoardProbeFixture.ThreadAppAsync([passages[0]], passages, small, ct);
        last.Interpret(new ConsoleKeyInfo('\0', ConsoleKey.End, false, false, false), small);
        var endSmall = BoardProbeFixture.Text(last.Grid(small));
        Assert.Contains($"curia read '{AnswerId}'", endSmall, StringComparison.Ordinal);
        Assert.Contains("╰", endSmall, StringComparison.Ordinal);
    }

    /// <summary>
    /// IND2c (flipped by errata G151, R10.141 rev. 2): a thread whose root's served id is 400 characters. A place label writes an id that is not store-shaped as the shape sentence, so the reply no longer carries 400 characters in its place label: the root and the
    /// reply are drawn, the reply is no stub, and the label reads <c>↳ replying to (not shown: not a post id; length 400) (author's word)</c>. The thread's rows (the screen down to the last card's bottom edge, that row counted) are the captures' (<c>raw/o3-inproc-full.txt</c>): 20 at 80x24, 18 at 100x30 and 20 at 80x60, with no stub.
    /// </summary>
    [Fact]
    public async Task IND2c_ARootWith400CharId_DrawsAndItsReplyIsDrawnWithTheShapeSentenceInItsPlaceLabel()
    {
        var longId = new string('x', 400);
        var thread = new[] { Make(_fx, 'Q', "honest", id: longId), Make(_fx, 'c', "honest", parentId: longId) };
        Assert.Equal(27, BoardOracle.Decline("ID400", "x", new ScreenSize(80, 24)));

        foreach (var (size, rows) in new[] { (new ScreenSize(80, 24), 20), (new ScreenSize(100, 30), 18), (new ScreenSize(80, 60), 20) })
        {
            var state = await StateAsync(_fx, thread, size);
            Assert.Equal("draw", state.Kind);
            Assert.Equal(["drawn", "drawn"], state.Cards);
            Assert.Contains("↳ replying to (not shown: not a post id; length 400) (author's word)", Inner(state.Rows[1]), StringComparison.Ordinal);

            var app = await BoardProbeFixture.ThreadAppAsync([thread[0].Passage], [.. thread.Select(c => c.Passage)], size, TestContext.Current.CancellationToken);
            var screen = BoardProbeFixture.Rows(app.Grid(size)).ToList();
            Assert.Equal(rows, screen.FindLastIndex(r => r.Contains('╰', StringComparison.Ordinal)) + 1);
        }
    }

    /// <summary>
    /// COST1 (errata G149, the gate's F3): a height change reassembles the document only where the set of stubs changes. Sixteen cards, eight of them with 64 KiB authors and seven with 1,024-byte ones: resizing through six heights that stub the same cards returns the one document; a height
    /// that changes the set (to another set between none and all, to none, to all, and back) returns a document byte-equal to the one a fresh assembly of the same cards at that height gives (the uncached rule).
    /// </summary>
    [Fact]
    public async Task COST1_AResizeThatKeepsTheSameStubsKeepsTheDocument_AndAChangedSetEqualsTheUncachedOne()
    {
        var ct = TestContext.Current.CancellationToken;
        var hostile = new string('a', 64 * 1024);
        var long1024 = "urn:curia:agent:" + new string('a', 1008);
        var passages = new List<Passage> { Make(_fx, 'Q', "honest").Passage };
        for (var i = 0; i < 15; i++)
        {
            // Eight cards with a 64 KiB author, which no window of the sizes below draws, and seven with a 1,024-byte one, which a window of 60 rows draws: two sets of stubs, neither all nor none.
            var c = Make(_fx, 'c', "honest", id: $"01J0CARD00000000000000{i + 10:D4}", parentId: QuestionId).Passage;
            passages.Add(c with { Post = c.Post with { Provenance = c.Post.Provenance with { Author = i < 8 ? hostile : long1024 } } });
        }

        var first = new ScreenSize(80, 24);
        var app = await BoardProbeFixture.ThreadAppAsync([passages[0]], passages, first, ct);
        var thread = BoardModel.ThreadOf(QuestionId, [.. passages], new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));

        var held = app.DocumentAt(first);
        for (var h = 25; h < 30; h++) Assert.Same(held, app.DocumentAt(new ScreenSize(80, h)));

        // Heights at which the set of stubs is another (the honest root a stub too, where the window is shorter than its own eight rows; no stub at all, where it is tall enough for every card): the document is what a fresh assembly gives.
        foreach (var size in new[] { new ScreenSize(80, 60), new ScreenSize(80, 12), new ScreenSize(80, 4000), new ScreenSize(80, 24), new ScreenSize(80, 60) })
        {
            var cached = app.DocumentAt(size);
            var fresh = BoardRender.ThreadDocument(thread, BoardRender.ThreadCards(thread, size.Width), size.Width, BoardRender.BodyRows(size.Width, size.Height));
            Assert.Equal(BoardWriter.Serialize(fresh.Grid, ColorMode.None).Text, BoardWriter.Serialize(cached.Grid, ColorMode.None).Text);
            Assert.Equal(fresh.Spans, cached.Spans);
        }
    }

    // ---- Tab selects every card (errata G149, the ruling on the live re-run) ---------------------------------------------------------

    private static readonly string[] TabThreads = ["honest3", "stub1", "stub2", "stub3", "stubsonly", "mixed6"];

    private static int CardsOf(string thread) => thread == "mixed6" ? 6 : 3;

    public static TheoryData<string, int, int> TabCases()
    {
        var data = new TheoryData<string, int, int>();
        foreach (var thread in TabThreads)
            for (var size = 0; size < 3; size++)
                for (var presses = 1; presses <= CardsOf(thread); presses++) data.Add(thread, size, presses);
        return data;
    }

    /// <summary>The thread's posts in reading order, and their ids, from the fixture and not from any document: a hostile (1,024-byte author) card is a stub at the three sizes.</summary>
    private Passage[] TabThread(string thread)
    {
        Passage[] Roles(string q, string a, string c) => [Make(_fx, 'Q', q).Passage, Make(_fx, 'A', a).Passage, Make(_fx, 'C', c).Passage];
        switch (thread)
        {
            case "honest3": return Roles("honest", "honest", "honest");
            case "stub1": return Roles("ascii1024", "honest", "honest");
            case "stub2": return Roles("honest", "ascii1024", "honest");
            case "stub3": return Roles("honest", "honest", "ascii1024");
            case "stubsonly": return Roles("ascii1024", "ascii1024", "ascii1024");
        }

        var posts = new List<Passage> { Make(_fx, 'Q', "honest").Passage };
        for (var i = 1; i <= 5; i++)
        {
            var author = AuthorOf(i % 2 == 1 ? "ascii1024" : "honest");
            posts.Add(_fx.Post($"01J0CARD00000000000000{i + 10:D4}", "comment", "Comment " + i, "A body of the comment " + i + ".", parent: QuestionId, serverTs: $"2026-12-10T{12 + i}:00:00Z", provenance: p => p with { Author = author, OwnerVerified = false }));
        }

        return [.. posts];
    }

    private static ConsoleKeyInfo Key(char c, ConsoleKey key) => new(c, key, false, false, false);

    /// <summary>
    /// Tab_SelectsEveryCard: in a thread of any mix of stubs and cards, at three sizes, n presses of Tab then <c>!</c> print the command of the card the fixture's post list puts at n (the n-th press after the first card, wrapping to the first), and n presses of Tab then
    /// <c>i</c> open the details of the same card (read off the details view's own <c>!</c>). One run per press count, from a fresh screen. Red on the tree as built wherever a card starts above the largest offset (Tab stuck at the end): the stub in the second place.
    /// </summary>
    [Theory]
    [MemberData(nameof(TabCases))]
    public async Task Tab_SelectsEveryCard(string thread, int sizeIndex, int presses)
    {
        var ct = TestContext.Current.CancellationToken;
        var size = ThreeSizes[sizeIndex];
        var posts = TabThread(thread);
        var expected = posts[presses % posts.Length].Post.PostId;
        var where = $"{thread} at {size.Width}x{size.Height} after {presses} Tab";

        var app = await BoardProbeFixture.ThreadAppAsync([posts[0]], posts, size, ct);
        for (var p = 0; p < presses; p++) app.Interpret(Key('\t', ConsoleKey.Tab), size);
        app.Interpret(Key('!', ConsoleKey.D1), size);
        Assert.True(app.Note!.Contains($"curia verify '{expected}'", StringComparison.Ordinal), $"{where}: the printed command is not for {expected}");

        var opened = await BoardProbeFixture.ThreadAppAsync([posts[0]], posts, size, ct);
        for (var p = 0; p < presses; p++) opened.Interpret(Key('\t', ConsoleKey.Tab), size);
        Assert.Null(await opened.Interpret(Key('i', ConsoleKey.I), size).Run!(ct));
        opened.Interpret(Key('!', ConsoleKey.D1), size);
        Assert.True(opened.Note!.Contains($"curia verify '{expected}'", StringComparison.Ordinal), $"{where}: the details are not of {expected}");
    }

    /// <summary>The reset is pinned: a key that moves the offset other than Tab hands <c>i</c> back to the card at the top (here Home, after two Tab presses, and <c>j</c>, <c>j</c> on a fresh screen).</summary>
    [Fact]
    public async Task Tab_AnyOtherKeyHandsTheTopCardBack()
    {
        var ct = TestContext.Current.CancellationToken;
        var size = new ScreenSize(80, 24);
        var posts = TabThread("honest3");

        var app = await BoardProbeFixture.ThreadAppAsync([posts[0]], posts, size, ct);
        app.Interpret(Key('j', ConsoleKey.J), size);
        app.Interpret(Key('j', ConsoleKey.J), size);
        Assert.Null(await app.Interpret(Key('i', ConsoleKey.I), size).Run!(ct));
        app.Interpret(Key('!', ConsoleKey.D1), size);
        Assert.Contains($"curia verify '{posts[0].Post.PostId}'", app.Note, StringComparison.Ordinal);

        var tabbed = await BoardProbeFixture.ThreadAppAsync([posts[0]], posts, size, ct);
        tabbed.Interpret(Key('\t', ConsoleKey.Tab), size);
        tabbed.Interpret(Key('\t', ConsoleKey.Tab), size);
        tabbed.Interpret(new ConsoleKeyInfo('\0', ConsoleKey.Home, false, false, false), size);
        tabbed.Interpret(Key('!', ConsoleKey.D1), size);
        Assert.Contains($"curia verify '{posts[0].Post.PostId}'", tabbed.Note, StringComparison.Ordinal);
    }

    // ---- IND3: the board's stub prints no column -----------------------------------------------------------------------------------

    private static readonly (string Column, Func<Passage, string, Passage> Set)[] Columns =
    [
        ("server_ts", (p, v) => p with { Post = p.Post with { ServerTs = v } }),
        ("digest", (p, v) => p with { Post = p.Post with { Digest = v } }),
        ("owner", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Owner = v } } }),
        ("level", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { VerificationLevel = v } } }),
        ("warning", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Warning = v } } }),
        ("key status", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { KeyStatus = v } } }),
        ("risk flag", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { RiskFlags = [v] } } }),
        ("contradiction", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Contradictions = [v] } } }),
        ("reproduction", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Reproductions = [v] } } }),
        ("kid", (p, v) => p with { Verdict = p.Verdict with { Kid = v } }),
        ("author", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Author = v + new string('a', 1000) } } }),
    ];

    private static string Hostile(int which) => which switch
    {
        0 => "\u202eEVILWORD",
        1 => "\u001b]0;EVILWORD\u0007",
        2 => new string('Q', 300),
        _ => string.Concat(Enumerable.Range(0, 80).Select(i => char.ConvertFromUtf32(0x4e00 + i))),
    };

    private static bool HoldsNoByteOf(string text, int which) => which switch
    {
        0 => !text.Contains('\u202e', StringComparison.Ordinal) && !text.Contains("EVILWORD", StringComparison.Ordinal),
        1 => !text.Contains('\u001b', StringComparison.Ordinal) && !text.Contains('\u0007', StringComparison.Ordinal) && !text.Contains("EVILWORD", StringComparison.Ordinal),
        2 => !text.Contains("QQQQ", StringComparison.Ordinal),
        _ => !text.Any(c => c >= 0x4e00 && c < 0x4e50),
    };

    public static TheoryData<int, int> ColumnCases()
    {
        var data = new TheoryData<int, int>();
        for (var c = 0; c < Columns.Length; c++)
            for (var w = 0; w < 3; w++) data.Add(c, w);
        return data;
    }

    private static readonly ScreenSize[] ThreeSizes = [new(80, 24), new(72, 24), new(60, 30)];

    /// <summary>IND3 (board): whichever column of a stubbed card holds a hostile value, the stub is the one an honest value gives but for its number, and prints none of the value.</summary>
    [Theory]
    [MemberData(nameof(ColumnCases))]
    public async Task IND3_TheBoardStubPrintsNoColumnTheForumOrAnAgentChose(int column, int sizeIndex)
    {
        var size = ThreeSizes[sizeIndex];
        var (name, set) = Columns[column];

        // Two cards of the thread: an honest root and the hostile author's comment on it, so that the thread draws and the comment is a stub.
        Card Comment(Func<Passage, Passage> edit)
        {
            var card = Make(_fx, 'c', "ascii1024");
            return card with { Passage = edit(card.Passage) };
        }

        var honestCard = Comment(p => p);
        var honest = await StateAsync(_fx, [Make(_fx, 'Q', "honest"), honestCard], size);
        Assert.Equal(["drawn", "stub"], honest.Cards);
        var honestText = Regex.Replace(Inner(honest.Rows[1]), @"\d+ rows", "N rows", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

        for (var which = 0; which < 4; which++)
        {
            var value = Hostile(which);
            var state = await StateAsync(_fx, [Make(_fx, 'Q', "honest"), Comment(p => set(p, value))], size);
            Assert.True(state.Kind == "draw" && state.Cards[1] == "stub", $"column {name}, value {which}: the card is {string.Join(",", state.Cards)}");
            var text = Regex.Replace(Inner(state.Rows[1]), @"\d+ rows", "N rows", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            Assert.True(text == honestText, $"column {name}, value {which}: {text}");
            Assert.True(HoldsNoByteOf(string.Join("\n", state.Rows[1]), which), $"column {name}, value {which}: the stub prints a byte of it");
        }

    }

    /// <summary>What IND3b does not set on the board's card, and why: the id and the kind, board and parent are what the card is placed and titled by (IND4 and IND2c hold the id; a card of another kind is another card), and the members that decide a card's standing never reach a stub (a card with content is verified).</summary>
    private static readonly Dictionary<string, string> NotAColumn = new(StringComparer.Ordinal)
    {
        ["Post.PostId"] = "the id is the door's (IND4)",
        ["Post.Kind"] = "the card's kind titles it",
        ["Post.Board"] = "the thread is of one board",
        ["Post.Parent"] = "the parent places the card in the thread",
        ["Verdict.Detail"] = "the verdict's sentence, which the card's standing is chosen from",
        ["Post.Canonical"] = "decides the card's standing (the content check compares the signed bytes with what is shown)",
        ["Post.Rendered"] = "decides the card's standing (the content check compares the signed bytes with what is shown)",
        ["Verdict.DisputedNote"] = "decides the card's standing",
        ["Verdict.ReadFailedNote"] = "decides the card's standing",
        ["Verdict.ColumnMismatch"] = "decides the card's standing",
    };

    public static TheoryData<int, int> ReflectedCases()
    {
        var data = new TheoryData<int, int>();
        var all = PassageMembers.All();
        for (var c = 0; c < all.Count; c++)
            for (var w = 0; w < 3; w++) data.Add(c, w);
        return data;
    }

    /// <summary>IND3b (board): every string member of the passage, found by reflection, is a column the board's stub prints none of, or is named in <see cref="NotAColumn"/> with a reason.</summary>
    [Fact]
    public void IND3b_EveryStringMemberOfThePassageIsAColumnOrAReasonedExemption()
    {
        var names = PassageMembers.All().Select(m => m.Path).ToHashSet(StringComparer.Ordinal);
        Assert.True(names.Count > 30, $"reflection found {names.Count} string members");
        Assert.DoesNotContain(NotAColumn.Keys, k => !names.Contains(k));
    }

    [Theory]
    [MemberData(nameof(ReflectedCases))]
    public async Task IND3b_TheBoardStubPrintsNoStringMemberOfThePassage(int member, int sizeIndex)
    {
        var m = PassageMembers.All()[member];
        if (NotAColumn.ContainsKey(m.Path)) return;

        var size = ThreeSizes[sizeIndex];
        Card Comment(Func<Passage, Passage> edit)
        {
            var card = Make(_fx, 'c', "ascii1024");
            return card with { Passage = edit(card.Passage) };
        }

        var honest = await StateAsync(_fx, [Make(_fx, 'Q', "honest"), Comment(p => p)], size);
        Assert.Equal(["drawn", "stub"], honest.Cards);
        var honestText = Regex.Replace(Inner(honest.Rows[1]), @"\d+ rows", "N rows", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        for (var which = 0; which < 4; which++)
        {
            var state = await StateAsync(_fx, [Make(_fx, 'Q', "honest"), Comment(p => m.Set(p, Hostile(which) + (m.Path == "Post.Provenance.Author" ? new string('a', 1000) : string.Empty)))], size);
            Assert.True(state.Kind == "draw" && state.Cards[1] == "stub", $"member {m.Path}, value {which}: the card is {string.Join(",", state.Cards)}");
            var text = Regex.Replace(Inner(state.Rows[1]), @"\d+ rows", "N rows", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            Assert.True(text == honestText, $"member {m.Path}, value {which}: {text}");
            Assert.True(HoldsNoByteOf(string.Join("\n", state.Rows[1]), which), $"member {m.Path}, value {which}: the stub prints a byte of it");
        }
    }

    // ---- IND5, IND6: the stub card's height and claims -----------------------------------------------------------------------------

    /// <summary>IND5 (board): a stub card is at most 7 rows from its top edge to its bottom edge (8 at 60 columns), with an id the store does not issue 8 (9).</summary>
    [Theory]
    [InlineData(80, 24, 7)]
    [InlineData(72, 24, 7)]
    [InlineData(60, 30, 8)]
    public async Task IND5_AStubCardIsAtMostSevenRows_EightAtSixtyColumns(int width, int height, int bound)
    {
        var size = new ScreenSize(width, height);
        var state = await StateAsync(_fx, Thread(_fx, "B8", "ascii1024"), size);
        Assert.Equal("stub", state.Cards[1]);
        Assert.True(state.Rows[1].Count <= bound, $"the stub card is {state.Rows[1].Count} rows at {width} columns");

        var other = await StateAsync(_fx, [Make(_fx, 'Q', "honest", id: "01ROOT"), Make(_fx, 'c', "ascii1024", parentId: "01ROOT", id: "01CHILD")], size);
        Assert.Equal("stub", other.Cards[1]);
        Assert.True(other.Rows[1].Count <= bound + 1, $"the stub card of an id the store does not issue is {other.Rows[1].Count} rows at {width} columns");
    }

    /// <summary>IND6 (board): the stub card claims nothing about the signature or the header: no verified, no signature line, no check mark, no warning glyph; its mark is the neutral one.</summary>
    [Fact]
    public async Task IND6_TheBoardStubClaimsNothingAboutTheSignature()
    {
        var state = await StateAsync(_fx, Thread(_fx, "B8", "ascii1024"), new ScreenSize(80, 24));
        Assert.Equal("draw", state.Kind);
        Assert.Equal("stub", state.Cards[1]);
        var text = string.Join("\n", state.Rows[1]);
        foreach (var word in new[] { "verified", "signature line", "✓", "⚠" }) Assert.DoesNotContain(word, text, StringComparison.Ordinal);
        Assert.Contains("· not drawn:", text, StringComparison.Ordinal);
        Assert.DoesNotContain(state.Rows[1], r => r.Contains("by \"", StringComparison.Ordinal));   // no author row
    }

    // ---- IND7: a card without content is never a stub ------------------------------------------------------------------------------

    /// <summary>IND7: a failed card with a 1,024-character author is drawn whole beside a hostile verified one (a stub): the board never stubs a card without content, so it hides no verdict.</summary>
    [Theory]
    [InlineData(80, 24)]
    [InlineData(72, 24)]
    [InlineData(60, 30)]
    public async Task IND7_AFailedCardWithATallHeaderIsDrawnWholeBesideAStub(int width, int height)
    {
        var state = await StateAsync(_fx, Thread(_fx, "B10", "ascii1024"), new ScreenSize(width, height));
        Assert.Equal("draw", state.Kind);
        Assert.Equal(["drawn", "stub", "whole"], state.Cards);
        Assert.DoesNotContain(state.Rows[2], r => r.Contains("not drawn:", StringComparison.Ordinal));

        var alone = await StateAsync(_fx, [Make(_fx, 'Q', "ascii1024", failed: true)], new ScreenSize(width, height));
        Assert.Equal("draw", alone.Kind);
        Assert.Equal(["whole"], alone.Cards);
    }

    // ---- IND13: the command is one row ------------------------------------------------------------------------------------------------

    /// <summary>
    /// IND13: for an id the store issues the stub card holds <c>curia read '&lt;id&gt;'</c> whole on one of its rows, at the indents the thread view builds (0 for a question or answer, 4 columns for a comment), at 60 to 130 columns; the command is built here by hand from
    /// R10.65's form; the card's status rows joined by single spaces are span 3 with the number and the command; for an id the store does not issue there is one status row and no row begins <c>curia</c>.
    /// </summary>
    [Theory]
    [InlineData(60, 30, 'Q')]
    [InlineData(60, 30, 'c')]
    [InlineData(72, 24, 'Q')]
    [InlineData(72, 24, 'c')]
    [InlineData(80, 24, 'Q')]
    [InlineData(80, 24, 'c')]
    [InlineData(100, 30, 'Q')]
    [InlineData(100, 30, 'c')]
    [InlineData(130, 40, 'Q')]
    [InlineData(130, 40, 'c')]
    public async Task IND13_TheStubCardsCommandIsOneRow(int width, int height, char role)
    {
        // A thread of an honest root (drawn) and a hostile card of the role, at a height at which the hostile card is a stub: one row below its own need.
        var size = new ScreenSize(width, height);
        var need = BoardOracle.Decline(RoleDoc(role == 'Q' ? 'Q' : 'c'), "astral256", size);
        Assert.NotNull(need);
        var hostile = Make(_fx, role, "astral256");
        var thread = role == 'Q' ? new[] { hostile, Make(_fx, 'c', "honest") } : new[] { Make(_fx, 'Q', "honest"), hostile };
        var state = await StateAsync(_fx, thread, size);
        var k = role == 'Q' ? 0 : 1;
        Assert.Equal("draw", state.Kind);
        Assert.Equal("stub", state.Cards[k]);

        var command = $"curia read '{IdOf(role)}'";
        var card = state.Rows[k];
        Assert.Contains(card, r => r.Contains(command, StringComparison.Ordinal));
        Assert.Equal(ExpectedStub(role, need.Value), Inner(card));
    }

    /// <summary>
    /// IND13 at indent 12 (the gate's F6): the thread view builds indents 0 and 4 only (<c>Indent</c> is 0 or 1), so a card of the model's own indent 3 (12 columns) is laid by hand: the stub's command is still whole on one row and its sentence is the published one. At 60 columns the card is 48 wide.
    /// </summary>
    [Theory]
    [InlineData(60, 30)]
    [InlineData(72, 24)]
    [InlineData(80, 24)]
    public void IND13_TheStubCardsCommandIsOneRowAtIndentTwelve(int width, int height)
    {
        var size = new ScreenSize(width, height);
        var passages = new[] { Make(_fx, 'Q', "honest").Passage, Make(_fx, 'c', "astral256").Passage };
        var thread = BoardModel.ThreadOf(QuestionId, [.. passages], new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        thread = thread with { Cards = thread.Cards.SetItem(1, thread.Cards[1] with { Indent = 3 }) };

        var document = new BoardRender.ThreadLayout(thread, width).Document(BoardRender.BodyRows(width, height));
        var span = document.Spans[1];
        var rows = BoardProbeFixture.Rows(document.Grid).Skip(span.Start).Take(span.Height).ToList();
        Assert.StartsWith(new string(' ', 12) + "╭", rows[0], StringComparison.Ordinal);
        Assert.Contains(rows, r => r.Contains($"curia read '{CommentId}'", StringComparison.Ordinal));
        // The card is narrower than any the thread view builds, so its own need is greater than the base build's figure for the same post (no oracle holds it): the sentence and the command are compared, the number is not.
        Assert.Equal(Regex.Replace(ExpectedStub('c', 1), @"\d+ rows", "N rows", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)), Regex.Replace(Inner(rows), @"\d+ rows", "N rows", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task IND13_ForAnIdTheStoreDoesNotIssueTheCardHasOneStatusRowAndNoRowBeginsCuria()
    {
        var state = await StateAsync(_fx, [Make(_fx, 'Q', "honest", id: "01ROOT"), Make(_fx, 'c', "ascii1024", parentId: "01ROOT", id: "01CHILD")], new ScreenSize(80, 24));
        Assert.Equal("stub", state.Cards[1]);
        Assert.DoesNotContain(state.Rows[1], r => r.Trim('│', ' ').StartsWith("curia", StringComparison.Ordinal));
        Assert.DoesNotContain(state.Rows[1], r => r.Contains("curia read", StringComparison.Ordinal));
        Assert.Contains(PublishedStubWords.NotAStoreId, Inner(state.Rows[1]), StringComparison.Ordinal);
    }
}
