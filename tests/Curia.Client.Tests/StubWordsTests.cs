using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G149 (R10.141), the stub's words, height and door. <b>Oracles.</b> The errata's six spans read through <see cref="PublishedStubWords"/>; R10.65's command form written out by hand; the stub's rows counted off a screen. A probe never
/// reads the code's constants for what the words are: WP reads them only to compare them with the spans.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class StubWordsTests
{
    private static StubFixtures F => StubFixtures.Shared;

    private const string StoreId = "01J0SCREEN0000000000000001";

    // ---- WP: the words are the errata's ----------------------------------------------------------------------------------------

    [Fact]
    public void WP_TheCodesWordsAreTheErratasSixSpans_AndEachSentenceHasOneDefinition()
    {
        SameBytes(PublishedStubWords.ClassicAccepted, UnshownWords.BrowseStubAccepted, "BrowseStubAccepted");
        SameBytes(PublishedStubWords.ClassicMarked, UnshownWords.BrowseStubMarked, "BrowseStubMarked");
        SameBytes(PublishedStubWords.WindowRows, UnshownWords.BrowseStubWindow, "BrowseStubWindow");
        SameBytes(PublishedStubWords.WindowOver, UnshownWords.BrowseStubWindowOver, "BrowseStubWindowOver");
        SameBytes(PublishedStubWords.NotAStoreId, UnshownWords.StubIdNotAStoreId, "StubIdNotAStoreId");
        SameBytes(PublishedStubWords.BoardSentence(27), BoardLayoutWording.StubSentence(27), "StubSentence(27)");
        SameBytes(PublishedStubWords.BoardSentence(1001), BoardLayoutWording.StubSentence(1001), "StubSentence(1001)");
    }

    /// <summary>The errata's span is the oracle: the code's constant is compared with it, never the reverse.</summary>
    private static void SameBytes(string span, string constant, string what) =>
        Assert.True(string.Equals(span, constant, StringComparison.Ordinal), $"{what} is [{constant}] and the errata publishes [{span}]");

    [Fact]
    public void WP_TheStubsSentenceIsWrittenInTwoPlacesOnly_TheClassicConstantsAndTheBoardsOne()
    {
        var root = Root();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("this window is too small to draw this post under its header", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["BoardLayoutWording.cs", "UnshownWords.cs"], files);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Curia.sln not found above " + AppContext.BaseDirectory);
    }

    // ---- IND3: no served value in a stub ----------------------------------------------------------------------------------------

    private static readonly (string Column, Func<Passage, string, Passage> Set)[] Columns =
    [
        ("board", (p, v) => p with { Post = p.Post with { Board = v } }),
        ("parent", (p, v) => p with { Post = p.Post with { Parent = v } }),
        ("kind", (p, v) => p with { Post = p.Post with { Kind = v } }),
        ("server_ts", (p, v) => p with { Post = p.Post with { ServerTs = v } }),
        ("digest", (p, v) => p with { Post = p.Post with { Digest = v } }),
        ("author", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Author = v } } }),
        ("owner", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Owner = v } } }),
        ("level", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { VerificationLevel = v } } }),
        ("warning", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Warning = v } } }),
        ("key status", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { KeyStatus = v } } }),
        ("risk flag", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { RiskFlags = [v] } } }),
        ("contradiction", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Contradictions = [v] } } }),
        ("reproduction", (p, v) => p with { Post = p.Post with { Provenance = p.Post.Provenance with { Reproductions = [v] } } }),
        ("kid", (p, v) => p with { Verdict = p.Verdict with { Kid = v } }),
        ("key status of the verdict", (p, v) => p with { Verdict = p.Verdict with { KeyStatus = v } }),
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
            foreach (var width in new[] { 72, 80, 100 }) data.Add(c, width);
        return data;
    }

    private static (string Header, string Body) StubText(Passage passage, int width)
    {
        var size = new ScreenSize(width, width == 72 ? 16 : width == 80 ? 14 : 12);
        var doc = Screen.LayoutPassages([passage], size);
        var first = doc.At(0);
        Assert.True(first.DrawsContent, "the screen is a stub screen");
        var block = StubReader.Block(doc, first, 0)!.Value;
        return (block.Header, Regex.Replace(PublishedStubWords.Joined(block.Body, RowWrap.ContinuationPrefix), @"\d+ rows", "N rows", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
    }

    /// <summary>IND3: whichever column of a passage holds a hostile value (a bidi override, a title-setting escape, 300 plain characters, 80 wide characters), its stub is the stub of the same passage with an honest value, but for the number of rows, and prints none of the value.</summary>
    [Theory]
    [MemberData(nameof(ColumnCases))]
    public void IND3_TheStubPrintsNoColumnTheForumOrAnAgentChose(int column, int width)
    {
        var (name, set) = Columns[column];
        var honest = F.Make("honest.F.comment");
        var (honestHeader, honestBody) = StubText(honest, width);
        Assert.StartsWith("not drawn:", honestBody, StringComparison.Ordinal);

        for (var which = 0; which < 4; which++)
        {
            var hostile = set(honest, Hostile(which));
            var (header, body) = StubText(hostile, width);
            Assert.True(header == honestHeader, $"column {name}, value {which}: first row {header}");
            Assert.True(body == honestBody, $"column {name}, value {which}: stub body differs: {body}");
            Assert.True(HoldsNoByteOf(header + body, which), $"column {name}, value {which}: the stub prints a byte of it");
        }
    }

    /// <summary>
    /// What the reflected members below do not test, and why (IND3b): the id is the door's and IND4 holds it; a member that decides a post's outcome word changes the stub's first row by design (IND12 and the tag probes hold those); a post's board, kind
    /// and parent are in the column list of IND3 already and need no second reading here.
    /// </summary>
    private static readonly Dictionary<string, string> NotAColumn = new(StringComparer.Ordinal)
    {
        ["Post.PostId"] = "the id is the door's (IND4)",
        ["Verdict.Detail"] = "the verdict's sentence, which the outcome word is chosen from (the tag probes)",
        ["Post.Canonical"] = "decides the outcome word (the content check compares the signed bytes with what is shown)",
        ["Post.Rendered"] = "decides the outcome word (the content check compares the signed bytes with what is shown)",
        ["Verdict.DisputedNote"] = "decides the outcome word",
        ["Verdict.ReadFailedNote"] = "decides the outcome word",
        ["Verdict.ColumnMismatch"] = "decides the outcome word",
    };

    public static TheoryData<int, int> ReflectedCases()
    {
        var data = new TheoryData<int, int>();
        var all = PassageMembers.All();
        for (var c = 0; c < all.Count; c++)
            foreach (var width in new[] { 72, 80, 100 }) data.Add(c, width);
        return data;
    }

    /// <summary>IND3b: every string member of the passage, found by reflection and not by a list written here, is a column the stub prints none of, or is named in <see cref="NotAColumn"/> with a reason (and each name there is a member).</summary>
    [Fact]
    public void IND3b_EveryStringMemberOfThePassageIsAColumnOrAReasonedExemption()
    {
        var names = PassageMembers.All().Select(m => m.Path).ToHashSet(StringComparer.Ordinal);
        Assert.True(names.Count > 30, $"reflection found {names.Count} string members");
        Assert.DoesNotContain(NotAColumn.Keys, k => !names.Contains(k));
    }

    [Theory]
    [MemberData(nameof(ReflectedCases))]
    public void IND3b_TheStubPrintsNoStringMemberOfThePassage(int member, int width)
    {
        var (name, set) = PassageMembers.All()[member] is { } m ? (m.Path, m.Set) : default;
        if (NotAColumn.ContainsKey(name)) return;

        var honest = F.Make("honest.F.comment");
        var (honestHeader, honestBody) = StubText(honest, width);
        for (var which = 0; which < 4; which++)
        {
            var (header, body) = StubText(set(honest, Hostile(which)), width);
            Assert.True(header == honestHeader, $"member {name}, value {which}: first row {header}");
            Assert.True(body == honestBody, $"member {name}, value {which}: stub body differs: {body}");
            Assert.True(HoldsNoByteOf(header + body, which), $"member {name}, value {which}: the stub prints a byte of it");
        }
    }

    // ---- IND4, DR1: a hostile id never reaches a command --------------------------------------------------------------------------

    public static TheoryData<string> HostileIds() => new()
    {
        new string('x', 400), "$(x)", "it's", "abcdefghijklmnopqrstuvwxyz", "0123456789ABCDEFGHJKMNPQR", "0123456789ABCDEFGHJKMNPQRST", string.Empty,
    };

    [Theory]
    [MemberData(nameof(HostileIds))]
    public void IND4_AnIdTheStoreDoesNotIssueNeverReachesACommand(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        foreach (var text in new[] { ScreenCommand.Read(id).Text, ScreenCommand.Verify(id).Text })
        {
            Assert.Equal(PublishedStubWords.NotAStoreId, text);
            if (id.Length > 0) Assert.DoesNotContain(id, text, StringComparison.Ordinal);
            Assert.DoesNotContain("curia", text, StringComparison.Ordinal);
        }
    }

    /// <summary>IND4's control, green on base: for an id the store issues, <c>Hints</c> writes the command R10.65 prints.</summary>
    [Fact]
    public void IND4_Control_HintsWritesTheCommandForAnIdTheStoreIssues()
    {
        Assert.Equal($"curia read '{StoreId}'", Hints.Read(StoreId).Text);
        Assert.Equal($"curia verify '{StoreId}'", Hints.Verify(StoreId).Text);
    }

    /// <summary>DR1: the door gives, for a store id, exactly the command <c>Hints</c> writes, so no screen writes a second form.</summary>
    [Fact]
    public void DR1_TheDoorWritesTheCommandForAStoreIdAsHintsDoes()
    {
        Assert.Equal($"curia read '{StoreId}'", ScreenCommand.Read(StoreId).Text);
        Assert.Equal($"curia verify '{StoreId}'", ScreenCommand.Verify(StoreId).Text);
        Assert.Equal(Hints.Read(StoreId).Text, ScreenCommand.Read(StoreId).Text);
    }

    [Fact]
    public void IND4_AStubOfAnIdTheStoreDoesNotIssueStatesItsLengthAndWritesNoCommand()
    {
        var passage = F.Make("id400.F.comment");
        var doc = Screen.LayoutPassages([passage], new ScreenSize(80, 14));
        var block = StubReader.Block(doc, doc.At(0), 0)!.Value;
        Assert.Equal("#1 post (not shown: not a post id; length 400)  [NOT VERIFIED]", block.Header);
        Assert.EndsWith("Read it whole with: " + PublishedStubWords.NotAStoreId, PublishedStubWords.Joined(block.Body, RowWrap.ContinuationPrefix), StringComparison.Ordinal);
        Assert.DoesNotContain(block.Body, r => r.Contains("curia read", StringComparison.Ordinal));
    }

    /// <summary>DR2: a screen reaches <c>Hints.Read</c> or <c>Hints.Verify</c> only through the door (errata G151: the four sites are converted, so the scan over <c>Screen/</c> finds nothing).</summary>
    [Fact]
    public void DR2_NoScreenFileCallsHintsReadOrVerifyOutsideTheDoor()
    {
        Assert.Empty(ScanForHintsCalls(Path.Combine(Root(), "src", "Curia.Client.Cli", "Screen")));
    }

    /// <summary>DR2's canary: the same scan function over a temporary directory holding one planted <c>Hints.Verify(x).Text</c> finds exactly that one, so an empty answer over <c>Screen/</c> is not an answer from a scan that finds nothing.</summary>
    [Fact]
    public void DR2_Canary_TheScanFindsExactlyOnePlantedCall()
    {
        var dir = Path.Combine(Path.GetTempPath(), "curia-dr2-canary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Planted.cs"), "class P { string M(string x) => Hints.Verify(x).Text; }\n");
            File.WriteAllText(Path.Combine(dir, "ScreenCommand.cs"), "class D { string M(string x) => Hints.Verify(x).Text; }\n");
            Assert.Equal([("Planted.cs", 1)], ScanForHintsCalls(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DR2_Control_TheScanFlagsASampleThatCallsHintsRead()
    {
        Assert.Equal(1, CallsOfHintsReadOrVerify("var c = Hints.Read(post.PostId).Text;"));
        Assert.Equal(1, CallsOfHintsReadOrVerify("x = $\"{Hints.Verify(id)}\";"));
        Assert.Equal(1, CallsOfHintsReadOrVerify("var c = Hints . Read (post.PostId).Text;"));
        Assert.Equal(1, CallsOfHintsReadOrVerify("using static Curia.Client.Hints;"));
        Assert.Equal(0, CallsOfHintsReadOrVerify("var c = ScreenCommand.Read(post.PostId).Text; // Hints.Withheld"));
    }

    private static (string File, int Count)[] ScanForHintsCalls(string directory) =>
        [.. Directory.EnumerateFiles(directory, "*.cs")
            .Where(f => Path.GetFileName(f) != "ScreenCommand.cs")
            .Select(f => (File: Path.GetFileName(f), Count: CallsOfHintsReadOrVerify(File.ReadAllText(f))))
            .Where(x => x.Count > 0)
            .OrderBy(x => x.File, StringComparer.Ordinal)];

    private static int CallsOfHintsReadOrVerify(string source) =>
        Regex.Count(source, @"\bHints\s*\.\s*(Read|Verify)\s*\(", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))
        + Regex.Count(source, @"\busing\s+static\s+[\w.]*\bHints\s*;", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    // ---- IND5: the stub's height --------------------------------------------------------------------------------------------------

    private static Passage Special(string kind)
    {
        var signer = F.HonestSigner;
        var question = signer.Question("t", 35, 3);
        return kind switch
        {
            "disputed" => ScreenSigner.Passage(question, signer.Jwks("compromised", compromisedAt: 40, disputedFrom: 30)),
            "columns" => ScreenSigner.Passage(question with { Board = "other" }, signer.Jwks("active")),
            "span" => ScreenSigner.Passage(question with { Rendered = question.Rendered + " tampered" }, signer.Jwks("active")),
            _ => F.Make(kind),
        };
    }

    public static TheoryData<string, int> BlockCases()
    {
        var data = new TheoryData<string, int>();
        foreach (var name in new[] { "honest.V.question", "honest.F.question", "honest.U.question", "disputed", "columns", "span", "id400.V.comment", "id400.F.comment" })
            foreach (var width in new[] { 72, 80, 100 }) data.Add(name, width);
        return data;
    }

    /// <summary>IND5: the whole block of a stub (first row, words, closing row) is at most 7 rows at 72, 80 and 100 columns, 9 for an id the store does not issue, for every outcome word.</summary>
    [Theory]
    [MemberData(nameof(BlockCases))]
    public void IND5_AStubsBlockIsAtMostSevenRows_NineForAnIdTheStoreDoesNotIssue(string name, int width)
    {
        var passage = Special(name);
        var size = new ScreenSize(width, width == 72 ? 16 : width == 80 ? 14 : 12);
        var doc = Screen.LayoutPassages([passage], size);
        var rows = doc.At(0).Rows.Select(r => r.Text).ToArray();
        var start = Array.FindIndex(rows, r => r.StartsWith("#1 post", StringComparison.Ordinal));
        var end = Array.FindIndex(rows, r => r == "end of #1");
        Assert.True(start >= 0 && end > start, "the block is on the screen");
        var height = end - start + 1;
        var bound = StubReader.IsStoreId(passage.Post.PostId) ? 7 : 9;
        Assert.True(height <= bound, $"{name} at {width} columns: the block is {height} rows");
        Assert.All(rows, r => Assert.True(CellWidth.Of(r) <= width, r));
    }

    // ---- IND6: a stub says nothing it did not establish ------------------------------------------------------------------------------

    [Fact]
    public void IND6_AnUntaggedStubSaysWhatItsHeaderHoldsAndNeverThatTheSignatureVerified()
    {
        var passage = F.Make("honest.V.question");
        var doc = Screen.LayoutPassages([passage], new ScreenSize(80, 14));
        var rows = doc.At(0).Rows.Select(r => r.Text).ToArray();
        var block = StubReader.Block(doc, doc.At(0), 0)!.Value;
        var body = PublishedStubWords.Joined(block.Body, RowWrap.ContinuationPrefix);
        Assert.Contains("signature line", body, StringComparison.Ordinal);
        Assert.Contains("what the Forum says of it", body, StringComparison.Ordinal);
        Assert.DoesNotContain("verified", body, StringComparison.Ordinal);
        Assert.DoesNotContain("verifies", body, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, r => r.Contains('✓', StringComparison.Ordinal) || r.StartsWith("signature ", StringComparison.Ordinal) || r.Contains("verified locally", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r == StubProbe.NotChecked);
    }

    [Theory]
    [InlineData("honest.F.question", "[NOT VERIFIED]")]
    [InlineData("honest.U.question", "[COULD NOT BE CHECKED]")]
    [InlineData("disputed", "[DISPUTED]")]
    [InlineData("columns", "[NOT VERIFIED]")]
    [InlineData("span", "[CONTENT FAILED]")]
    public void IND6_AMarkedStubEndsItsFirstRowWithTheWordTheHeaderWouldAndPointsAtTheHeaderForTheReason(string name, string tag)
    {
        var passage = Special(name);
        Assert.Equal(tag, PassageHeader.Tag(passage));

        var doc = Screen.LayoutPassages([passage], new ScreenSize(80, 14));
        var block = StubReader.Block(doc, doc.At(0), 0)!.Value;
        Assert.EndsWith(tag, block.Header, StringComparison.Ordinal);
        var body = PublishedStubWords.Joined(block.Body, RowWrap.ContinuationPrefix);
        Assert.Contains("The reason it is marked above is in that header", body, StringComparison.Ordinal);
        Assert.DoesNotContain("signature line", body, StringComparison.Ordinal);
        Assert.DoesNotContain("verified", body, StringComparison.Ordinal);
    }

    /// <summary>IND6: the exit code and the ledger of a document are the document's, with or without a stub (the same posts at a window that draws them all).</summary>
    [Fact]
    public async Task IND6_TheLedgerAndTheExitCodeAreTheSameWithAndWithoutAStub()
    {
        string[] names = ["honest.V.question", "flags200.F.comment", "honest2.V.comment"];
        var passages = names.Select(F.Make).ToImmutableArray();
        var ct = TestContext.Current.CancellationToken;

        var withStub = new BrowseState(new Source(passages));
        Assert.Null(await withStub.ApplyAsync(new BrowseTransition.Open(new ViewSource(ViewKind.Read, "x")), new ScreenSize(80, 24), ct));
        Assert.Equal(["drawn", "stub", "drawn"], StubFixtures.StateOf(passages, new ScreenSize(80, 24)).Passages);
        var without = new BrowseState(new Source(passages));
        Assert.Null(await without.ApplyAsync(new BrowseTransition.Open(new ViewSource(ViewKind.Read, "x")), new ScreenSize(130, 150), ct));
        Assert.Equal(["drawn", "drawn", "drawn"], StubFixtures.StateOf(passages, new ScreenSize(130, 150)).Passages);

        Assert.Equal(ExitCode.Unverified, withStub.Ledger.Exit);
        Assert.Equal(without.Ledger.Exit, withStub.Ledger.Exit);
    }

    private sealed class Source(ImmutableArray<Passage> posts) : IBrowseSource
    {
        public Task<LoadResult> LoadAsync(ViewSource source, CancellationToken ct) => Task.FromResult(LoadResult.Loaded(posts));
    }

    // ---- IND12: the rows clause ----------------------------------------------------------------------------------------------------

    // Errata G150 (R10.142): no count of list entries grows a header any more, so the tall header of this probe is a served warning of `length` characters, a column the stage does not bound.
    private static Passage WithWarning(int length)
    {
        var passage = F.Make("honest.V.question");
        return passage with { Post = passage.Post with { Provenance = passage.Post.Provenance with { Warning = new string('w', length) } } };
    }

    private static bool StubAtThousand(int count) =>
        StubFixtures.StateOf([WithWarning(count)], new ScreenSize(80, 1000)).Kind == "stubsonly";

    /// <summary>IND12: a stub whose header is over a thousand rows prints the over-a-thousand clause and no number of four digits or more; one just under it prints its number.</summary>
    [Fact]
    public void IND12_TheRowsClauseIsTheOverAThousandSpanWhereTheHeaderIsTallerThanAThousandRows()
    {
        var low = 20_000;
        var high = 400_000;
        Assert.False(StubAtThousand(low));
        Assert.True(StubAtThousand(high));
        while (high - low > 1)
        {
            var mid = (low + high) / 2;
            if (StubAtThousand(mid)) high = mid;
            else low = mid;
        }

        // `high` is the smallest count whose header does not fit a window of 1000 rows; `low` is the largest that does.
        var over = WithWarning(high);
        var doc = Screen.LayoutPassages([over], new ScreenSize(80, 1000));
        var block = StubReader.Block(doc, doc.At(0), 0)!.Value;
        var text = PublishedStubWords.Joined(block.Body, RowWrap.ContinuationPrefix);
        Assert.Equal(PublishedStubWords.ClassicSentence(false, 1001) + " " + $"curia read '{over.Post.PostId}'", text);
        Assert.DoesNotMatch(new Regex(@"\d{4,}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)), text.Replace(over.Post.PostId, string.Empty, StringComparison.Ordinal).Replace(PublishedStubWords.WindowOver, string.Empty, StringComparison.Ordinal));

        var under = WithWarning(low);
        var need = 1000;
        while (StubFixtures.StateOf([under], new ScreenSize(80, need - 1)).Kind == "draw") need--;
        var below = Screen.LayoutPassages([under], new ScreenSize(80, need - 1));
        var underBlock = StubReader.Block(below, below.At(0), 0)!.Value;
        Assert.InRange(need, 900, 1000);
        Assert.Equal(PublishedStubWords.ClassicSentence(false, need) + " " + $"curia read '{under.Post.PostId}'", PublishedStubWords.Joined(underBlock.Body, RowWrap.ContinuationPrefix));
    }

    /// <summary>IND12: each of the four outcome words and the untagged form use their span (spans 1 and 2), and an id the store does not issue ends a stub with span 6 alone.</summary>
    [Theory]
    [InlineData("honest.V.question", false)]
    [InlineData("honest.F.question", true)]
    [InlineData("honest.U.question", true)]
    [InlineData("disputed", true)]
    [InlineData("span", true)]
    public void IND12_ATaggedStubUsesTheMarkedSpanAndAnUntaggedOneTheOther(string name, bool marked)
    {
        var passage = Special(name);
        var doc = Screen.LayoutPassages([passage], new ScreenSize(80, 14));
        var block = StubReader.Block(doc, doc.At(0), 0)!.Value;
        var need = Screen.MinimumHeightFor([passage], 80);
        Assert.StartsWith(PublishedStubWords.ClassicSentence(marked, need), PublishedStubWords.Joined(block.Body, RowWrap.ContinuationPrefix), StringComparison.Ordinal);
    }
}
