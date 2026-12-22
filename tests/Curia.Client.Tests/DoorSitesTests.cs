using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.ClipOracle;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G151 (R10.141 rev. 2), the door at the four sites and the place labels. <b>Oracle.</b> For an id the store issues the command is written by hand from <c>Hints</c>' published form (<c>curia read '&lt;id&gt;'</c>, <c>curia verify '&lt;id&gt;'</c>); for any other the sentence
/// is the errata's span read through <see cref="PublishedStubWords"/>, and no byte of the id is in the text of the door. The captured pages are <c>raw/o2-*</c> and <c>raw/o3-inproc-*</c> of the record.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe names they enforce verbatim.")]
public sealed class DoorSitesTests
{
    private static readonly string StoreId = "01J0" + new string('K', 22);

    /// <summary>ID1 to ID5's ids: a store id (26 bytes that round-trip), 25 and 27 bytes, the store id in lower case, 400 characters, and one carrying a quote, a newline, an escape and NUL.</summary>
    public static TheoryData<string, string> Ids() => new()
    {
        { "ID1 store id", StoreId },
        { "ID2 25 bytes", StoreId[..25] },
        { "ID2 27 bytes", StoreId + "K" },
        { "ID3 lower case", "01j0" + new string((char)107, 22) },
        { "ID4 400 characters", new string('x', 400) },
        { "ID5 quote newline escape nul", "ab'cd" + U(10) + "ef" + U(0x1b) + "gh" + U(0) + "ij" },
    };

    private static bool IsStore(string id) => id == StoreId;

    private static Passage Failed(string id)
    {
        var canonical = SpanCheckTests.Envelope("body of the door probe");
        var post = SpanCheckTests.Post(canonical, Datamarking.Render(canonical, MarkingMode.None), MarkingMode.None);
        post = post with { PostId = id, LogIndex = 7 };
        return new Passage(post, new SignatureVerdict(false, "alice-1", "the signature did not verify", "ab", "sha256:ab"));
    }

    private static Passage Verified(string id)
    {
        var canonical = SpanCheckTests.Envelope("body of the door probe");
        var post = SpanCheckTests.Post(canonical, Datamarking.Render(canonical, MarkingMode.None), MarkingMode.None);
        post = post with { PostId = id, LogIndex = 7 };
        return new Passage(post, new SignatureVerdict(true, "alice-1", "recanonicalized bytes are byte-identical to the served canonical form", "ab", "sha256:ab"));
    }

    private static void AssertDoor(string text, string id, string verb, string site)
    {
        if (IsStore(id))
        {
            Assert.Contains($"curia {verb} '{id}'", text, StringComparison.Ordinal);
            return;
        }

        Assert.Contains(PublishedStubWords.NotAStoreId, text, StringComparison.Ordinal);
        Assert.DoesNotContain("curia " + verb, text, StringComparison.Ordinal);
        Assert.False(id.Length >= 6 && text.Contains(id[..6], StringComparison.Ordinal) && !IsLiteralShared(id), $"{site}: the text of the door holds the start of the id");
    }

    /// <summary>An id whose first six characters are plain letters could also occur in the door's sentence; none of the probe's ids does, and this says so.</summary>
    private static bool IsLiteralShared(string id) => PublishedStubWords.NotAStoreId.Contains(id[..6], StringComparison.Ordinal);

    private sealed class Source(ImmutableArray<Passage> passages) : IBrowseSource
    {
        public Task<LoadResult> LoadAsync(ViewSource source, CancellationToken ct) => Task.FromResult(LoadResult.Loaded(passages));
    }

    /// <summary>Site 1, the classic no-content row (`Screen.NoContentRows`): a failed post in a window that holds it prints `curia read '&lt;id&gt;'` for a store id and the door's sentence otherwise.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public void ID_ClassicNoContentRow(string name, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var doc = Screen.LayoutPassages([Failed(id)], new ScreenSize(200, 80));
        var rows = doc.At(0).Rows.Select(r => r.Text).ToArray();
        var at = Array.FindIndex(rows, r => r.Contains("no content is shown", StringComparison.Ordinal));
        Assert.True(at >= 0, name + ": the no-content row is on the screen");
        AssertDoor(string.Join(" ", rows.Skip(at).Take(3)), id, "read", name);
    }

    /// <summary>Site 2, the classic `!` note (`BrowseState`): the note's command is `curia verify '&lt;id&gt;'` for a store id and the door's sentence otherwise.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public async Task ID_ClassicBangNote(string name, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var ct = TestContext.Current.CancellationToken;
        var size = new ScreenSize(300, 40);
        var state = new BrowseState(new Source([Verified(id)]));
        await state.ApplyAsync(new BrowseTransition.Open(new ViewSource(ViewKind.Read, "p")), size, ct);
        await state.ApplyAsync(new BrowseTransition.ShowCommand(), size, ct);
        AssertDoor(state.Render(size).Status.Text, id, "verify", name);
    }

    /// <summary>Site 3, the board's `!` note (`BoardApp`), in a window wide enough that the footer does not cut it.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public async Task ID_BoardBangNote(string name, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using var fx = new BoardProbeFixture();
        var size = new ScreenSize(300, 40);
        var question = fx.Post(id, "question", "t", "b");
        var app = await BoardProbeFixture.ThreadAppAsync([question], [question], size, TestContext.Current.CancellationToken);
        var meaning = app.Interpret(new ConsoleKeyInfo('!', ConsoleKey.Oem1, true, false, false), size);
        if (meaning.Run is not null) await meaning.Run(TestContext.Current.CancellationToken);
        var footer = app.Grid(size).Text(size.Height - 1);
        AssertDoor(footer, id, "verify", name);
    }

    /// <summary>Site 4, the details view's integrity row (`BoardDetail`): `run curia verify '&lt;id&gt;'` for a store id, and for any other id the door's sentence with no `run` before it.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public async Task ID_DetailsIntegrityRow(string name, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using var fx = new BoardProbeFixture();
        var size = new ScreenSize(200, 80);
        var question = fx.Post(id, "question", "t", "b");
        var app = await BoardProbeFixture.ThreadAppAsync([question], [question], size, TestContext.Current.CancellationToken);
        var meaning = app.Interpret(new ConsoleKeyInfo('i', ConsoleKey.I, false, false, false), size);
        if (meaning.Run is not null) await meaning.Run(TestContext.Current.CancellationToken);
        var rows = BoardProbeFixture.Rows(app.Grid(size)).ToArray();
        var card = Array.FindIndex(rows, r => r.Contains("╭─ Integrity", StringComparison.Ordinal));
        Assert.True(card >= 0, name + ": the integrity card is on the screen");
        var at = Array.FindIndex(rows, card, r => r.Contains('○', StringComparison.Ordinal));
        Assert.True(at >= 0, name + ": the integrity row is on the screen");
        var text = string.Join(" ", rows.Skip(at).Take(3).Select(r => r.Trim('│', ' ')));
        AssertDoor(text, id, "verify", name);
        if (!IsStore(id)) Assert.DoesNotContain(": run ", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// ID6: a place label writes a store id bare, as `main` did, and any other id as the shape sentence of <c>ServedValue.PostId</c>; the index's `post &lt;id&gt;` of an item that is not verified the same (cap 40). The expected strings are the
    /// captures' (<c>raw/o3-inproc-full.txt</c>: `↳ replying to (not shown: not a post id; length 400) (author's word)`).
    /// </summary>
    [Fact]
    public void ID6_APlaceLabelAndTheIndexsPostIdGoThroughTheDoor()
    {
        Assert.Equal("↳ replying to " + StoreId + " (author's word)", BoardLayoutWording.ReplyingTo(DoorId(StoreId)));
        Assert.Equal("↳ replying to (not shown: not a post id; length 400) (author's word)", BoardLayoutWording.ReplyingTo(DoorId(new string('x', 400))));
        Assert.Equal("↳ replying to (not shown: not a post id; length 25) (author's word)", BoardLayoutWording.ReplyingTo(DoorId(StoreId[..25])));

        var item = new BoardModel.Item(new string('z', 400), BoardModel.Standing.NotChecked, null, "urn:curia:agent:honest", false, 0, false, false, "now", DateTimeOffset.UnixEpoch);
        var screen = new BoardScreen("localhost:8120", [new BoardListRow("rust", 3, 2, null)], 0, [item], 0, 0, false, null);
        var text = string.Join("\n", BoardProbeFixture.Rows(BoardRender.Board(screen, 100, 30)));
        Assert.Contains("post (not shown: not a post id; length 400)", text, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('z', 20), text, StringComparison.Ordinal);
    }

    private static string DoorId(string id) => Seams.Id(id);
}
