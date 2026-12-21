using System.Buffers.Text;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;
using Curia.Client;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Serving;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G147 / R10.140: the board layout's top row writes a name the Forum chose only through the escaping writer, and a name too long for its
/// room is cut with a marker and does not push the view's name out. Every expected string is written here by hand from the hostile input and
/// never computed by <c>ContentLayout.Escape</c>, which is the thing under test. The tests read grids and bytes and set no console.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardTopRowTests : IDisposable
{
    private const string Bidi = "ev\u202eil";

    private static readonly int[] Widths = [60, 72, 80, 100, 130];

    private readonly BoardProbeFixture _fixture = new();
    private readonly string _root = Directory.CreateTempSubdirectory("curia-top-").FullName;
    private readonly EnrolledAgent _agent;
    private readonly ForumJwk _jwk;
    private int _sequence;

    public BoardTopRowTests()
    {
        Assert.True(new ProfileStore(_root).Create("top", "https://agents.example/alice", "top-1", new Uri("http://forum.test")).TryGetValue(out var agent, out _));
        _agent = agent!;
        using var key = _agent.ExportPublicKey();
        var p = key.ExportParameters(includePrivateParameters: false);
        _jwk = new ForumJwk("EC", "P-256", "ES256", "top-1", Base64Url.EncodeToString(p.Q.X!), Base64Url.EncodeToString(p.Q.Y!), null, null, Status: "active");
    }

    public void Dispose()
    {
        _fixture.Dispose();
        _agent.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static ConsoleKeyInfo Key(char c) => new(c, char.IsLetter(c) ? Enum.Parse<ConsoleKey>(char.ToUpperInvariant(c).ToString()) : ConsoleKey.Oem2, false, false, false);

    /// <summary>The board layout opened on a list that holds only <paramref name="name"/>, onto the thread of its first question; <paramref name="details"/> opens the details view.</summary>
    private async Task<(BoardApp App, ScreenSize Size)> OpenAsync(string name, int width, string view, Passage? post = null, int height = 40, string? latest = null, Passage? threadPost = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var question = post ?? _fixture.Post("01Q", "question", "A question", "A plain body.");
        var source = new BoardProbeFixture.FakeBoardSource([question], [threadPost ?? question]) { Boards = [new BoardListRow(name, 1, 1, latest)] };
        var size = new ScreenSize(width, height);
        var app = new BoardApp(source, new Uri(BoardProbeFixture.Origin), ColorMode.None, new BoardProbeFixture.FixedTime(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero)));
        Assert.Null(await app.StartAsync(name, size, ct));
        if (view == "list") return (app, size);
        Assert.Null(await app.Interpret(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false), size).Run!(ct));
        if (view == "details") Assert.Null(await app.Interpret(Key('i'), size).Run!(ct));
        if (view == "keys") app.Interpret(Key('?'), size);
        return (app, size);
    }

    private static string Row0(CellGrid grid)
    {
        var row = grid.Text(0).TrimEnd();
        Assert.StartsWith(" Cūria", row, StringComparison.Ordinal);
        return row;
    }

    /// <summary>The column of the last "›" in row 0, in cells.</summary>
    private static int ArrowColumn(CellGrid grid)
    {
        for (var x = grid.Width - 1; x >= 0; x--)
            if (grid.At(x, 0).Glyph == "›") return x;
        return -1;
    }

    private static IEnumerable<string> Views => ["thread", "details"];

    // ---- RP1: no cell holds a bidi override; the row says it as text ---------------------------------------------------------

    [Theory]
    [InlineData(60, "thread")]
    [InlineData(80, "thread")]
    [InlineData(130, "thread")]
    [InlineData(60, "details")]
    [InlineData(80, "details")]
    [InlineData(130, "details")]
    public async Task RP1_ABidiOverrideInABoardNameIsPrintedAsText_AndNoCellHoldsIt(int width, string view)
    {
        var (app, size) = await OpenAsync(Bidi, width, view);
        var grid = app.Grid(size);

        Assert.EndsWith(@"ev\u202eil › " + view, Row0(grid), StringComparison.Ordinal);
        for (var y = 0; y < grid.Height; y++)
            Assert.DoesNotContain('\u202e', grid.Text(y));
    }

    // ---- RP2: a control character in a board name does not end the screen ----------------------------------------------------

    [Theory]
    [InlineData("ev\u001b[2Jil", @"ev\u001b[2Jil", "thread")]
    [InlineData("ev\u001b[2Jil", @"ev\u001b[2Jil", "details")]
    [InlineData("ev\u0007il", @"ev\u0007il", "thread")]
    [InlineData("ev\u0000il", @"ev\u0000il", "thread")]
    [InlineData("ev\u0085il", @"ev\u0085il", "details")]
    [InlineData("ev\u001fil", @"ev\u001fil", "thread")]
    public async Task RP2_AControlCharacterInABoardNameIsPrintedAsText_AndTheScreenDraws(string name, string printed, string view)
    {
        var (app, size) = await OpenAsync(name, 80, view);

        var grid = app.Grid(size);
        Assert.StartsWith(" Cūria", grid.Text(0), StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(BoardWriter.Serialize(grid, ColorMode.None).Text), "the screen drew and did not throw");

        var row = Row0(grid);
        Assert.EndsWith(printed + " › " + view, row, StringComparison.Ordinal);
        Assert.DoesNotContain(name, row, StringComparison.Ordinal);
    }

    // ---- RP3: a long name is cut with a marker and the view's name stays in the row ---------------------------------------------

    public static TheoryData<string, int, string> LongNames()
    {
        var data = new TheoryData<string, int, string>();
        foreach (var width in Widths)
            foreach (var view in Views)
            {
                data.Add("L300", width, view);
                data.Add("CJK300", width, view);
                data.Add("ASTRAL300", width, view);
            }

        data.Add("L262144", 80, "thread");
        data.Add("L262144", 60, "details");
        return data;
    }

    private static string LongName(string kind) => kind switch
    {
        "L300" => new string('L', 300),
        "CJK300" => string.Concat(Enumerable.Range(0, 300).Select(i => char.ConvertFromUtf32(0x4e00 + i))),
        "ASTRAL300" => string.Concat(Enumerable.Range(0, 300).Select(i => char.ConvertFromUtf32(0x10400 + (i % 40)))),
        "L262144" => new string('L', 262144),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [MemberData(nameof(LongNames))]
    public async Task RP3_ALongNameIsCutWithAMarker_AndTheViewStaysInTheRow(string kind, int width, string view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var (app, size) = await OpenAsync(LongName(kind), width, view);

        var clock = Stopwatch.StartNew();
        var grid = app.Grid(size);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), "the draw took " + clock.Elapsed);

        var row = Row0(grid);
        Assert.EndsWith("… › " + view, row, StringComparison.Ordinal);
        // the view's name is whole and one column is spare: the last cell of the view is at width - 2 at most
        Assert.True(ArrowColumn(grid) <= width - view.Length - 3, $"the view's name is not whole: › at {ArrowColumn(grid)} of {width}");
    }

    // A window narrower than the layout's minimum (60) reaches the cards screen through `curia browse thread` or a resize: the screen says it is too small, and does not draw a row 0 whose view is clipped out.
    [Theory]
    [InlineData(40, "thread")]
    [InlineData(40, "details")]
    [InlineData(30, "thread")]
    [InlineData(30, "details")]
    [InlineData(59, "thread")]
    public async Task RP3_Narrow_AWindowBelowTheMinimumIsTheTooSmallNotice_NotARowWhoseViewIsClippedOut(int width, string view)
    {
        var (app, size) = await OpenAsync(new string('L', 300), width, view);
        var grid = app.Grid(size);

        Assert.DoesNotContain(" Cūria", grid.Text(0), StringComparison.Ordinal);
        // the notice's first line is cut at the window's width, as it always is
        const string says = "window too small for the board layout";
        var expected = says[..Math.Min(width, says.Length)];
        Assert.Contains(Enumerable.Range(0, grid.Height).Select(grid.Text), row => row.StartsWith(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(60, "thread")]
    [InlineData(60, "details")]
    public async Task RP3_Narrow_Control_TheMinimumWidthStillDrawsTheCardsScreen(int width, string view)
    {
        var (app, size) = await OpenAsync("b", width, view);

        Assert.EndsWith(" · b › " + view, Row0(app.Grid(size)), StringComparison.Ordinal);
    }

    // ---- RP4: a cut is marked, and a name that fits is not cut ---------------------------------------------------------------------

    /// <summary>The room, derived by hand from the row's shape: " Cūria · " is 9 cells, the origin "localhost:8120" is 14, then " · " is 3, then the board, " › ", the view and one spare column.</summary>
    private static int Room(int width, string view) => width - (1 + 5 + 3 + 14 + 3) - 3 - view.Length - 1;

    [Theory]
    [InlineData(60, "thread")]
    [InlineData(72, "details")]
    [InlineData(80, "thread")]
    [InlineData(100, "details")]
    [InlineData(130, "thread")]
    public async Task RP4_Control_ANameThatFitsIsWholeAndUnmarked(int width, string view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var room = Room(width, view);

        var (twelve, size12) = await OpenAsync("abcdefghijkl", width, view);
        Assert.EndsWith(" · abcdefghijkl › " + view, Row0(twelve.Grid(size12)), StringComparison.Ordinal);

        var (exact, sizeExact) = await OpenAsync(new string('a', room), width, view);
        Assert.EndsWith(" · " + new string('a', room) + " › " + view, Row0(exact.Grid(sizeExact)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(60, "thread")]
    [InlineData(72, "details")]
    [InlineData(80, "thread")]
    [InlineData(100, "details")]
    [InlineData(130, "thread")]
    public async Task RP4_ANameOneColumnOverItsRoomIsCutAndMarked(int width, string view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var room = Room(width, view);

        var (over, sizeOver) = await OpenAsync(new string('a', room + 1), width, view);
        var row = Row0(over.Grid(sizeOver));
        Assert.EndsWith(" · " + new string('a', room - 1) + "… › " + view, row, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('a', room), row, StringComparison.Ordinal);
    }

    // ---- RP5: no column the Forum chooses reaches a cell raw, in any view -----------------------------------------------------------

    private static readonly string[] Hostile =
    [
        "ev\u202eil", "ev\u001b]0;x\u0007il", "\u2028", "\ud800",
        "ev\u200bil", "ev\ufeffil", "ev\U000E0041il", "\u0301ev", "ev\u0085il", "ev\U000F0000il", "\ufe0fev",
    ];

    private static readonly string[] Columns =
    [
        "board-list-name", "Author", "Owner", "Parent", "Board", "PostId", "ServerTs", "Digest", "VerificationLevel", "Warning",
        "RiskFlags", "Contradictions", "Reproductions", "KeyStatus", "SupersededBy.PostId", "AcceptedAnswer.PostId", "AcceptedAnswer.AcceptedAt",
        "Title", "Body", "Tags", "Kind", "Verdict.Kid", "Verdict.KeyStatus", "Verdict.Detail", "board-list-LatestPostAt",
    ];

    public static TheoryData<string, int> Sweep()
    {
        var data = new TheoryData<string, int>();
        foreach (var column in Columns)
            foreach (var width in new[] { 80, 100 })
                data.Add(column, width);
        return data;
    }

    /// <summary>A signed question whose title, body and tags are the given text: signed by this class's own agent, replaced after the client's own ADMIT, which would refuse a hostile one (a hostile Forum serves what a hostile signer signed).</summary>
    private Passage Signed(string title, string body, ImmutableArray<string> tags)
    {
        var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "A question", Body = "A plain body." };
        Assert.True(SubmissionBuilder.Build(_agent, draft, DateTimeOffset.UnixEpoch.AddSeconds(++_sequence)).TryGetValue(out var signed, out var error), error?.Type);
        signed = Curia.Tests.Shared.Resigner.Replace(_agent, signed!,
            ("title", new JsonValue.String(title)), ("body", new JsonValue.String(body)), ("tags", new JsonValue.Array([.. tags.Select(t => (JsonValue)new JsonValue.String(t))])));
        var canonical = Encoding.UTF8.GetString(signed.Canonical.Span);
        var post = SpanCheckTests.Post(canonical, Datamarking.Render(canonical, MarkingMode.None), MarkingMode.None) with
        {
            PostId = "01Q",
            Kind = "question",
            ServerTs = "2026-12-10T12:00:00Z",
            Signature = signed.Signature,
            Digest = signed.PrefixedDigest,
            LogIndex = 40 + _sequence,
        };
        return new Passage(post, SignatureCheck.Verify(post, [_jwk]));
    }

    private Passage Question(string column, string value)
    {
        var passage = column switch
        {
            "Title" => Signed(value, "A plain body.", []),
            "Body" => Signed("A question", value, []),
            "Tags" => Signed("A question", "A plain body.", [value]),
            _ => _fixture.Post("01Q", "question", "A question", "A plain body.", provenance: p => column switch
            {
                "Author" => p with { Author = value },
                "Owner" => p with { Owner = value },
                "VerificationLevel" => p with { VerificationLevel = value },
                "Warning" => p with { Warning = value },
                "RiskFlags" => p with { RiskFlags = [value] },
                "Contradictions" => p with { Contradictions = [value] },
                "Reproductions" => p with { Reproductions = [value] },
                "KeyStatus" => p with { KeyStatus = value },
                "SupersededBy.PostId" => p with { SupersededBy = [new Successor("sha256:" + new string('a', 64), value)] },
                "AcceptedAnswer.PostId" => p with { AcceptedAnswer = new AcceptedAnswerMember("sha256:" + new string('a', 64), value, [], "answer", "2026-12-11T10:00:00Z") },
                "AcceptedAnswer.AcceptedAt" => p with { AcceptedAnswer = new AcceptedAnswerMember("sha256:" + new string('a', 64), "01A", [], "answer", value) },
                _ => p,
            }),
        };
        return column switch
        {
            "Parent" => passage with { Post = passage.Post with { Parent = value } },
            "Board" => passage with { Post = passage.Post with { Board = value } },
            "PostId" => passage with { Post = passage.Post with { PostId = value } },
            "ServerTs" => passage with { Post = passage.Post with { ServerTs = value } },
            "Digest" => passage with { Post = passage.Post with { Digest = value } },
            "Kind" => passage with { Post = passage.Post with { Kind = value } },
            "Verdict.Kid" => passage with { Verdict = passage.Verdict with { Kid = value } },
            "Verdict.KeyStatus" => passage with { Verdict = passage.Verdict with { KeyStatus = value } },
            "Verdict.Detail" => passage with { Verdict = passage.Verdict with { Detail = value } },
            _ => passage,
        };
    }

    /// <summary>Categories no cell of a screen may hold: control, format, line and paragraph separator, private use, unassigned and a lone surrogate.</summary>
    private static string? RawCell(CellGrid grid)
    {
        for (var y = 0; y < grid.Height; y++)
            for (var x = 0; x < grid.Width; x++)
            {
                var glyph = grid.At(x, y).Glyph;
                for (var i = 0; i < glyph.Length; i++)
                {
                    var pair = char.IsHighSurrogate(glyph[i]) && i + 1 < glyph.Length && char.IsLowSurrogate(glyph[i + 1]);
                    var category = CharUnicodeInfo.GetUnicodeCategory(glyph, i);
                    if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                        or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate)
                        return $"U+{(int)glyph[i]:X4} ({category}) at {x},{y}";
                    if (pair) i++;
                }

                if (glyph.Length > 0 && CharUnicodeInfo.GetUnicodeCategory(glyph, 0) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark)
                    return $"a cell begins with a combining mark at {x},{y}";
            }

        return null;
    }

    private async Task AssertViewsAreClean(string column, string value, int width)
    {
        foreach (var view in new[] { "list", "thread", "details", "keys" })
        {
            if (await OpenColumnAsync(column, value, width, view) is not { } open) return;
            var grid = open.App.Grid(open.Size);
            Assert.Null(RawCell(grid));
            // the writer does not throw, and no raw hostile value is in the bytes
            var bytes = BoardWriter.Serialize(grid, ColorMode.None).Text;
            Assert.DoesNotContain(value, bytes, StringComparison.Ordinal);
            // and no fragment of it: its first three characters, which a partial leak would carry
            Assert.DoesNotContain(value[..Math.Min(3, value.Length)], bytes, StringComparison.Ordinal);
        }
    }

    /// <summary>Columns no view of the layout draws, asserted: a column that is drawn and is listed here fails, so a column cannot hide in this list.</summary>
    // BoardListRow.LatestPostAt is not drawn either (the list row and the sidebar draw the name and the post count only).
    // Provenance.KeyStatus is not drawn by any view: the key row reads the verdict's own KeyStatus (the column Verdict.KeyStatus), measured by the reach arm.
    private static readonly string[] NotDrawn = ["KeyStatus", "board-list-LatestPostAt"];

    /// <summary>A window tall enough that no view scrolls a column out of sight.</summary>
    private const int Tall = 120;

    /// <summary>The app with <paramref name="column"/> set to <paramref name="value"/>, opened on <paramref name="view"/>; null when the value cannot be signed at all (the canonicalizer refuses it, so no such post exists).</summary>
    private async Task<(BoardApp App, ScreenSize Size)?> OpenColumnAsync(string column, string value, int width, string view)
    {
        Passage? post = null;
        if (column != "board-list-name")
        {
            try { post = Question(column, value); }
            catch (InvalidOperationException) when (column is "Title" or "Body" or "Tags") { return null; }
        }

        var name = column == "board-list-name" ? value : "b";
        // a post of another kind is not openable from the list: the list holds an honest question and the thread is the hostile one
        var onlyThread = column == "Kind";
        return await OpenAsync(name, width, view, onlyThread ? null : post, Tall, column == "board-list-LatestPostAt" ? value : null, onlyThread ? post : null);
    }

    private static async Task<string> AllViews(BoardTopRowTests self, string column, string value, int width)
    {
        var text = new StringBuilder();
        foreach (var view in new[] { "list", "thread", "details", "keys" })
        {
            if (await self.OpenColumnAsync(column, value, width, view) is not { } open) return string.Empty;
            text.Append(BoardProbeFixture.Text(open.App.Grid(open.Size))).Append('\n');
        }

        return text.ToString();
    }

    [Theory]
    [MemberData(nameof(Sweep))]
    public async Task RP5_Reach_EveryColumnIsDrawnInAViewOrIsListedNotDrawn(string column, int width)
    {
        var sentinel = "ZZ" + column + "ZZ";
        var drawn = (await AllViews(this, column, sentinel, width)).Contains(sentinel, StringComparison.Ordinal);
        if (NotDrawn.Contains(column)) Assert.False(drawn, column + " is listed as not drawn and is drawn: remove it from NotDrawn");
        else Assert.True(drawn, column + " is drawn in none of the four views: the hostile arm over it proves nothing (list it in NotDrawn, with the reason)");
    }

    // ---- RP5's coverage: every text-carrying member of the passage is a swept column or an excluded one with its reason ---------------------------

    /// <summary>The types whose members the layout reads: a served post, its provenance, the verdict this client reached, the signed envelope, a board-list row.</summary>
    private static readonly Type[] PassageTypes = [typeof(ProvenancePost), typeof(Provenance), typeof(SignatureVerdict), typeof(PostEnvelope), typeof(BoardListRow)];

    private static bool CarriesText(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return !(type == typeof(bool) || type == typeof(int) || type == typeof(long) || type == typeof(DateTimeOffset) || type.IsEnum);
    }

    /// <summary>Every text-carrying member, as Type.Member, mapped to the swept column that sets it (a name in <see cref="Columns"/>) or to "excluded: why".</summary>
    private static readonly Dictionary<string, string> Members = new(StringComparer.Ordinal)
    {
        ["BoardListRow.Board"] = "board-list-name",
        ["BoardListRow.LatestPostAt"] = "board-list-LatestPostAt",
        ["PostEnvelope.Title"] = "Title",
        ["PostEnvelope.Body"] = "Body",
        ["PostEnvelope.Tags"] = "Tags",
        ["PostEnvelope.CodeBlocks"] = "excluded: drawn as one ContentLine of the details' content card, which BoardCards writes through PutUntrusted; not swept",
        ["PostEnvelope.ContentType"] = "excluded: drawn as one ContentLine of the details' content card (PutUntrusted); not swept",
        ["PostEnvelope.ModelHint"] = "excluded: drawn as one ContentLine of the details' content card (PutUntrusted); not swept",
        ["PostEnvelope.Nonce"] = "excluded: drawn as one ContentLine of the details' content card (PutUntrusted); not swept",
        ["PostEnvelope.Refs"] = "excluded: drawn as ref lines of a card's content (PutUntrusted); not swept",
        ["PostEnvelope.ArtifactDigest"] = "excluded: not drawn by the board layout (BoardDetail.ContentLines lists tags, code_blocks, content_type, model_hint, nonce and v only)",
        ["PostEnvelope.Author"] = "excluded: not drawn by the board layout; the served author is the column Author, compared with this one by the verdict",
        ["PostEnvelope.Board"] = "excluded: not drawn by the board layout; the served board is the column Board, compared with this one by the verdict",
        ["PostEnvelope.Parent"] = "excluded: not drawn by the board layout; the served parent is the column Parent, compared with this one by the verdict",
        ["PostEnvelope.DuplicateRationale"] = "excluded: not drawn by the board layout (not in BoardDetail.ContentLines)",
        ["PostEnvelope.Method"] = "excluded: not drawn by the board layout (not in BoardDetail.ContentLines)",
        ["PostEnvelope.Prev"] = "excluded: not drawn by the board layout (not in BoardDetail.ContentLines)",
        ["PostEnvelope.Target"] = "excluded: not drawn by the board layout (not in BoardDetail.ContentLines)",
        ["Provenance.AcceptedAnswer"] = "AcceptedAnswer.PostId|AcceptedAnswer.AcceptedAt",
        ["Provenance.Answers"] = "excluded: AnswersMember carries a count, an integer, and no text",
        ["Provenance.Author"] = "Author",
        ["Provenance.Contradictions"] = "Contradictions",
        ["Provenance.KeyStatus"] = "KeyStatus",
        ["Provenance.Owner"] = "Owner",
        ["Provenance.Reproductions"] = "Reproductions",
        ["Provenance.RiskFlags"] = "RiskFlags",
        ["Provenance.SupersededBy"] = "SupersededBy.PostId",
        ["Provenance.VerificationLevel"] = "VerificationLevel",
        ["Provenance.Warning"] = "Warning",
        ["Provenance.ContentType"] = "excluded: not drawn by the board layout (BoardDetail.Cards prints no row for it)",
        ["Provenance.MarkingCaveat"] = "excluded: not drawn by the board layout (BoardDetail.Cards prints no row for it)",
        ["Provenance.MarkingToken"] = "excluded: not drawn by the board layout (BoardDetail.Cards prints no row for it)",
        ["Provenance.ReaderContract"] = "excluded: not drawn by the board layout (BoardDetail.Cards prints no row for it)",
        ["Provenance.QuestionRevised"] = "excluded: drawn only on a revised question's card; no such card is built here, a coverage gap the entry names",
        ["Provenance.Revises"] = "excluded: drawn only as a revision card's place label, written through the status text (PutUntrusted); no revision card is built here, a coverage gap the entry names",
        ["ProvenancePost.Board"] = "Board",
        ["ProvenancePost.Digest"] = "Digest",
        ["ProvenancePost.Kind"] = "Kind",
        ["ProvenancePost.Parent"] = "Parent",
        ["ProvenancePost.PostId"] = "PostId",
        ["ProvenancePost.ServerTs"] = "ServerTs",
        ["ProvenancePost.Provenance"] = "excluded: the nested provenance, whose members are the rows of Provenance above",
        ["ProvenancePost.Canonical"] = "excluded: the signed bytes, drawn only as the verified content (Title, Body, Tags and the content lines)",
        ["ProvenancePost.Rendered"] = "excluded: the Forum's own rendering, never drawn (the screen lays out the signed bytes)",
        ["ProvenancePost.Signature"] = "excluded: a compact signature, never drawn by the board layout",
        ["ProvenancePost.EntityTag"] = "excluded: an HTTP validator, never drawn",
        ["ProvenancePost.InclusionProof"] = "excluded: an audit path, never drawn by the board layout",
        ["SignatureVerdict.Detail"] = "Verdict.Detail",
        ["SignatureVerdict.KeyStatus"] = "Verdict.KeyStatus",
        ["SignatureVerdict.Kid"] = "Verdict.Kid",
        ["SignatureVerdict.Describe"] = "excluded: the client's own sentence, derived from Detail, Kid and KeyStatus",
        ["SignatureVerdict.DescribeRead"] = "excluded: the client's own sentence, derived from Detail, Kid and KeyStatus",
        ["SignatureVerdict.DescribeScreen"] = "excluded: the client's own sentence, derived from Detail, Kid and KeyStatus",
        ["SignatureVerdict.Digest"] = "excluded: computed here from the signed bytes, a hash and not a served string",
        ["SignatureVerdict.PrefixedDigest"] = "excluded: computed here from the signed bytes, a hash and not a served string",
        ["SignatureVerdict.DisputedNote"] = "excluded: the client's own sentence, set by a lifecycle read, never by SignatureCheck.Verify as built here",
        ["SignatureVerdict.ReadFailedNote"] = "excluded: the client's own sentence, set by a failed key read, never by SignatureCheck.Verify as built here",
        ["SignatureVerdict.ColumnMismatch"] = "excluded: the client's own comparison of served and signed columns, a derived sentence",
        ["SignatureVerdict.SignedAsLine"] = "excluded: the client's own sentence about the signed author, derived",
        ["SignatureVerdict.SignedAuthor"] = "excluded: the signed author, set at the mismatch return only (G144); the served author is the column Author",
    };

    [Fact]
    public void RP5_EveryTextCarryingMemberOfThePassageIsSweptOrExcludedWithAReason()
    {
        var reflected = PassageTypes.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => CarriesText(p.PropertyType)).Select(p => t.Name + "." + p.Name))
            .OrderBy(x => x, StringComparer.Ordinal).ToList();

        Assert.False(reflected.Except(Members.Keys).Any(), "members that are neither swept nor excluded (add a column to the sweep, or an exclusion with its reason): " + string.Join(", ", reflected.Except(Members.Keys)));
        Assert.False(Members.Keys.Except(reflected).Any(), "rows that name no member: " + string.Join(", ", Members.Keys.Except(reflected)));

        var swept = Members.Values.Where(v => !v.StartsWith("excluded: ", StringComparison.Ordinal)).SelectMany(v => v.Split('|')).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(Columns.OrderBy(x => x, StringComparer.Ordinal), swept);
        Assert.All(Members.Where(m => m.Value.StartsWith("excluded: ", StringComparison.Ordinal)), m => Assert.True(m.Value.Length > "excluded: ".Length + 10, m.Key));
    }

    [Fact]
    public void RP5_OnlyALoneSurrogateCannotBeSignedIntoATitleABodyOrATag()
    {
        foreach (var column in new[] { "Title", "Body", "Tags" })
            foreach (var value in Hostile)
            {
                var signable = true;
                try { Question(column, value); }
                catch (InvalidOperationException) { signable = false; }
                Assert.Equal(value != "\ud800", signable);
            }
    }

    [Theory]
    [MemberData(nameof(Sweep))]
    public async Task RP5_NoColumnTheForumChoosesReachesACellRaw(string column, int width)
    {
        // a lone surrogate is never raw in a cell; "ev" + ESC would be found in the bytes as the whole value, which an escape never writes
        foreach (var value in Hostile) await AssertViewsAreClean(column, value, width);
    }

    [Theory]
    [InlineData(80)]
    [InlineData(100)]
    public async Task RP5_Control_EveryViewOfHonestColumnsPassesTheSameCheck(int width)
    {
        foreach (var view in new[] { "list", "thread", "details", "keys" })
        {
            var (app, size) = await OpenAsync("b", width, view);
            var grid = app.Grid(size);
            Assert.Null(RawCell(grid));
            Assert.Contains("Cūria", grid.Text(0), StringComparison.Ordinal);
            Assert.NotEmpty(BoardWriter.Serialize(grid, ColorMode.None).Text);
        }
    }

    // ---- RP7 (control): an honest row is the bytes it was ------------------------------------------------------------------------------

    [Theory]
    [InlineData("b")]
    [InlineData("a-board-of-20-chars")]
    public async Task RP7_Control_AnHonestNameIsWrittenAsItWas(string name)
    {
        var (thread, size) = await OpenAsync(name, 100, "thread");
        Assert.Equal(" Cūria · localhost:8120 · " + name + " › thread", Row0(thread.Grid(size)));

        var (details, sizeDetails) = await OpenAsync(name, 100, "details");
        Assert.Equal(" Cūria · localhost:8120 · " + name + " › details", Row0(details.Grid(sizeDetails)));

        var (list, sizeList) = await OpenAsync(name, 100, "list");
        Assert.Equal(" Cūria · localhost:8120", Row0(list.Grid(sizeList)));

        var (keys, sizeKeys) = await OpenAsync(name, 100, "keys");
        Assert.Equal(" Cūria · localhost:8120 · keys", Row0(keys.Grid(sizeKeys)));
    }
}
