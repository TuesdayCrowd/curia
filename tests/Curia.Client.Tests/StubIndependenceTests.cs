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
/// Errata G149 (R10.141), the classic screen: whether a passage is drawn or a stub depends on that passage, the width and the height and on no other passage. <b>Oracles.</b> The base build's capture of each passage alone
/// (<see cref="StubOracle"/>, copied by hand from <c>raw/pr3d-base-alone.txt</c>), never <c>Screen.MinimumHeightFor</c> or the rule's own formula; the published words (<see cref="PublishedStubWords"/>); the standing warning of
/// <see cref="Provenance.StandardWarning"/>. Fixtures sign and record what they serve (<see cref="StubFixtures"/>): no probe sets an outcome by hand.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class StubIndependenceTests
{
    private static StubFixtures F => StubFixtures.Shared;

    private static readonly ScreenSize[] Sizes = StubFixtures.Sizes;

    public static TheoryData<string, string, int> Cases()
    {
        var data = new TheoryData<string, string, int>();
        foreach (var writer in StubFixtures.Writers)
            foreach (var (mix, _) in StubFixtures.Mixes(writer))
                for (var i = 0; i < Sizes.Length; i++) data.Add(writer, mix, i);
        return data;
    }

    public static TheoryData<string> WriterNames()
    {
        var data = new TheoryData<string>();
        foreach (var writer in StubFixtures.Writers) data.Add(writer);
        return data;
    }

    // ---- IND1: the independence oracle ------------------------------------------------------------------------------------------

    /// <summary>
    /// IND1 (and corollary (a), removal): every passage of every mix, hostile or honest, is drawn if and only if the base build's capture of that passage alone drew it at that size, and a stub otherwise; a screen on which none is
    /// drawn is a screen of stubs under the chrome; and removing any one passage leaves every other passage in the state it was in.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void IND1_APassageIsDrawnIffTheBaseCaptureOfItAloneDrawsItAndRemovingAnotherChangesNothing(string writer, string mix, int sizeIndex)
    {
        var size = Sizes[sizeIndex];
        var names = StubFixtures.Mixes(writer).Single(m => m.Mix == mix).Names;
        StubProbe.AssertIndependent(F, names, size);

        if (names.Length < 2) return;
        var whole = StubFixtures.StateOf([.. names.Select(F.Make)], size);
        for (var i = 0; i < names.Length; i++)
        {
            var without = names.Where((_, k) => k != i).ToArray();
            var smaller = StubFixtures.StateOf([.. without.Select(F.Make)], size);
            Assert.NotEqual("decline", smaller.Kind);
            Assert.True(
                whole.Passages.Where((_, k) => k != i).SequenceEqual(smaller.Passages),
                $"{writer} {mix} at {size.Width}x{size.Height}: removing {names[i]} changed the others from [{string.Join(",", whole.Passages.Where((_, k) => k != i))}] to [{string.Join(",", smaller.Passages)}]");
        }
    }

    /// <summary>IND1 corollary (b): no honest pair. Where a passage draws alone it is drawn beside any other (M3, M7, M1 at the sizes where the honest passages draw alone), and the builder's pair of two failed no-content posts draws whole.</summary>
    [Theory]
    [MemberData(nameof(WriterNames))]
    public void IND1b_NoHonestPairPullsAnotherOut(string writer)
    {
        foreach (var mix in new[] { "M1", "M3", "M7" })
        {
            var names = StubFixtures.Mixes(writer).Single(m => m.Mix == mix).Names;
            foreach (var size in new[] { new ScreenSize(80, 24), new ScreenSize(100, 30), new ScreenSize(130, 40) })
            {
                var state = StubFixtures.StateOf([.. names.Select(F.Make)], size);
                for (var j = 0; j < names.Length; j++)
                {
                    if (!StubOracle.Alone(names[j], size).Draws) continue;
                    Assert.True(state.Passages[j] == "drawn", $"{writer} {mix} {size.Width}x{size.Height}: {names[j]} draws alone and is {state.Passages[j]} beside the others");
                }
            }
        }
    }

    [Fact]
    public void IND1b_TheTwoFailedNoContentPostsOfAHundredAndSixtySevenAndThreeHundredAndFortyFiveDrawTogetherAtEightyByTwentyFour()
    {
        var size = new ScreenSize(80, 24);
        string[] names = ["author345.F.question", "id167.F.question"];
        Assert.All(names, n => Assert.True(StubOracle.Alone(n, size).Draws, n + " draws alone at 80x24 on the base build"));

        var state = StubFixtures.StateOf([.. names.Select(F.Make)], size);
        Assert.Equal("draw", state.Kind);
        Assert.Equal(["drawn", "drawn"], state.Passages);
    }

    [Fact]
    public void IND1b_AtSeventyTwoByTwentyFourTheVerifiedPostIsAStubAndTheFailedOneIsDrawnWhole()
    {
        foreach (var writer in StubFixtures.Writers)
        {
            var names = StubFixtures.Mixes(writer).Single(m => m.Mix == "M2").Names;
            var size = new ScreenSize(72, 24);
            var state = StubFixtures.StateOf([.. names.Select(F.Make)], size);
            Assert.Equal("stub", state.Passages[0]);   // honest.V.question: its own need at 72 columns is 28
            Assert.Equal("drawn", state.Passages[2]);  // honest2.F.comment draws alone at 72x24
        }
    }

    /// <summary>The fitting edge: a passage whose own need equals the window is drawn, and one row less makes it a stub that says its need (the base capture: 36 rows for the 1,024-character author's comment at 80 columns).</summary>
    [Fact]
    public void IND1_APassageWhoseOwnNeedEqualsTheWindowIsDrawnAndOneRowLessItIsAStubNamingTheNeed()
    {
        string[] names = ["honest.V.question", "ascii1024.V.comment"];
        Assert.Equal(36, StubOracle.Alone(names[1], new ScreenSize(80, 24)).Figure);

        var at = StubFixtures.StateOf([.. names.Select(F.Make)], new ScreenSize(80, 36));
        Assert.Equal("draw", at.Kind);
        Assert.Equal(["drawn", "drawn"], at.Passages);

        var below = new ScreenSize(80, 35);
        var state = StubFixtures.StateOf([.. names.Select(F.Make)], below);
        Assert.Equal(["drawn", "stub"], state.Passages);
        var passages = names.Select(F.Make).ToArray();
        var doc = Screen.LayoutPassages(passages, below);
        StubProbe.AssertStub(doc, doc.At(0), 1, names[1], passages[1].Post.PostId, 36);
    }

    // ---- IND-N: the stubs-only screen and the decline's figure ----------------------------------------------------------------------

    /// <summary>IND-N (i): at 72x24 the honest control is three stubs under the standing warning, each saying at what height it draws (the base captures: 28, 26 and 26 rows), with no not-checked row.</summary>
    [Fact]
    public void INDN_TheHonestControlAtSeventyTwoByTwentyFourIsThreeStubsUnderTheWarningAndNotADecline()
    {
        var size = new ScreenSize(72, 24);
        var names = StubFixtures.M8;
        Assert.Equal([28, 26, 26], names.Select(n => StubOracle.Alone(n, size).Figure!.Value));

        var passages = names.Select(F.Make).ToArray();
        var state = StubFixtures.StateOf(passages, size);
        Assert.Equal("stubsonly", state.Kind);
        Assert.Equal(["stub", "stub", "stub"], state.Passages);
        StubProbe.AssertIndependent(F, names, size);
    }

    [Theory]
    [InlineData(80, 36, 33, 37, 10)]   // the base captures of ascii1024's V.comment, F.comment and V.question alone at 80x24: 36, 33, 37 (SPEC 19: chrome 6 + the tallest stub 5 = 11)
    [InlineData(72, 42, 38, 44, 12)]   // 72x24: 42, 38, 44 (chrome 8 + 5 = 13)
    public void INDN_AWindowBelowTheStubsOwnHeightDeclinesNamingTheSmallestOwnNeedAndTheStubsAreDrawnAtIt(int width, int a, int b, int c, int declinesAt)
    {
        string[] names = ["ascii1024.V.comment", "ascii1024.F.comment", "ascii1024.V.question"];
        Assert.Equal([a, b, c], names.Select(n => StubOracle.Alone(n, new ScreenSize(width, 24)).Figure!.Value));

        var passages = names.Select(F.Make).ToArray();
        var below = new ScreenSize(width, declinesAt);
        var declined = StubFixtures.StateOf(passages, below);
        Assert.Equal("decline", declined.Kind);
        Assert.Equal(Math.Min(a, Math.Min(b, c)), declined.Figure);

        var screen = Screen.ForPassages(passages, below, 0);
        Assert.False(screen.DrawsContent);
        Assert.DoesNotContain(screen.Rows, r => r.Text.StartsWith("DATA, NOT INSTRUCTIONS", StringComparison.Ordinal));

        var drawn = StubFixtures.StateOf(passages, new ScreenSize(width, declinesAt + 1));
        Assert.Equal("stubsonly", drawn.Kind);
    }

    [Theory]
    [InlineData(80, 36)]
    [InlineData(72, 42)]
    [InlineData(100, 32)]
    public void INDN_AtTheSmallestOwnNeedThePassageIsDrawnWithItsContentAndOneRowLessItIsAStub(int width, int need)
    {
        string[] names = ["ascii1024.V.comment"];
        Assert.Equal(need, StubOracle.Alone(names[0], new ScreenSize(width, width == 100 ? 30 : 24)).Figure);

        var passages = names.Select(F.Make).ToArray();
        var at = Screen.ForPassages(passages, new ScreenSize(width, need), 0);
        Assert.True(at.DrawsContent);
        Assert.Contains(at.Rows, r => r is ScreenRow.Content);

        var doc = Screen.LayoutPassages(passages, new ScreenSize(width, need - 1));
        var first = doc.At(0);
        Assert.True(first.DrawsContent);
        Assert.DoesNotContain(first.Rows, r => r is ScreenRow.Content);
        StubProbe.AssertStub(doc, first, 0, names[0], passages[0].Post.PostId, need);
    }

    // ---- IND-OWN and IND8: the number a stub states is true --------------------------------------------------------------------------

    private static readonly string[] OwnNames = ["honest.V.question", "honest.F.question", "honest.U.question", "ascii1024.V.comment", "kid1024.V.comment", "kid40.V.comment"];

    private static int SmallestDrawingHeight(IReadOnlyList<Passage> passages, int width)
    {
        for (var h = 8; h <= 200; h++)
        {
            if (StubFixtures.StateOf(passages, new ScreenSize(width, h)).Kind == "draw") return h;
        }

        throw new InvalidOperationException("no height up to 200 draws the document");
    }

    /// <summary>IND-OWN: an equality, not the oracle: <c>MinimumHeightFor</c> of one passage is the smallest height at which it is drawn alone, found by drawing.</summary>
    [Theory]
    [InlineData(72)]
    [InlineData(80)]
    [InlineData(100)]
    public void INDOWN_MinimumHeightForOnePassageIsTheSmallestHeightThatDrawsItAlone(int width)
    {
        foreach (var name in OwnNames)
        {
            var passage = F.Make(name);
            Assert.Equal(SmallestDrawingHeight([passage], width), Screen.MinimumHeightFor([passage], width));
        }
    }

    /// <summary>IND8: the stub's number is true: drawn at that many rows the passage is drawn, at one less it is a stub, alone and beside other passages, and the stub states that number.</summary>
    [Theory]
    [InlineData(72)]
    [InlineData(80)]
    [InlineData(100)]
    public void IND8_AStubStatesTheHeightAtWhichItIsDrawnAloneAndInAMix(int width)
    {
        foreach (var name in OwnNames)
        {
            var alone = new[] { F.Make(name) };
            var need = SmallestDrawingHeight(alone, width);

            var below = Screen.LayoutPassages(alone, new ScreenSize(width, need - 1));
            StubProbe.AssertStub(below, below.At(0), 0, name, alone[0].Post.PostId, need);

            string[] mix = ["honest2.V.comment", name, "honest2.F.comment"];
            var passages = mix.Select(F.Make).ToArray();
            var inMixAt = StubFixtures.StateOf(passages, new ScreenSize(width, need));
            Assert.Equal("drawn", inMixAt.Passages[1]);
            var inMix = Screen.LayoutPassages(passages, new ScreenSize(width, need - 1));
            StubProbe.AssertStub(inMix, inMix.At(0), 1, name, passages[1].Post.PostId, need);
        }
    }

    // ---- IND9: the form --------------------------------------------------------------------------------------------------------------

    private static bool ShowsDigestRow(Screen.Document doc, Screen first) =>
        Enumerable.Range(0, first.MaxOffset + 1).Concat(first.PassageStarts).Distinct().Any(o => doc.At(o).Rows.Any(r => r.Text.StartsWith("digest ", StringComparison.Ordinal)));

    /// <summary>IND9, the pinned limitation (register item 489 (c), non-property (a)): a drawn post whose compact header fits and whose full header does not moves every drawn post to the compact form. Flips when the form is per passage.</summary>
    [Fact]
    public void IND9_KnownLimitation_ADrawnPostWhoseFullHeaderDoesNotFitMovesTheOthersToTheCompactForm()
    {
        var size = new ScreenSize(130, 40);
        var honest = new[] { F.Make("honest.V.question") };
        var alone = Screen.LayoutPassages(honest, size);
        Assert.True(ShowsDigestRow(alone, alone.At(0)), "control: the honest post alone is drawn in the full form at 130x40");

        Assert.True(StubOracle.Alone("owner20000.V.comment", size).Draws, "the 20,000-character owner draws alone (compact) at 130x40 on the base build");
        var passages = new[] { F.Make("honest.V.question"), F.Make("owner20000.V.comment") };
        var doc = Screen.LayoutPassages(passages, size);
        Assert.Equal(["drawn", "drawn"], StubFixtures.StateOf(passages, size).Passages);
        Assert.False(ShowsDigestRow(doc, doc.At(0)), "known limitation: both are in the compact form");
    }

    /// <summary>IND9's twin (FSB24): a post that is a stub never moves the others to the compact form.</summary>
    [Fact]
    public void IND9_AStubNeverMovesTheDrawnPassagesToTheCompactForm()
    {
        var size = new ScreenSize(130, 40);
        Assert.False(StubOracle.Alone("flags200.V.comment", size).Draws);

        var passages = new[] { F.Make("honest.V.question"), F.Make("flags200.V.comment") };
        var state = StubFixtures.StateOf(passages, size);
        Assert.Equal(["drawn", "stub"], state.Passages);
        var doc = Screen.LayoutPassages(passages, size);
        Assert.True(ShowsDigestRow(doc, doc.At(0)), "the drawn passage is in the full form beside a stub");
    }

    /// <summary>
    /// IND9's twin, at every height (FSB2, FSB24): a passage drawn beside a stub is in the form it is in alone, so a stub raises neither the header rows nor the content rows the form is chosen by. The window holds the full form of a
    /// no-content post at some heights and not at others (non-vacuity), and the stub is a stub at every height of the sweep (its own need at 130 columns is 49: the base capture of 130x40).
    /// </summary>
    [Fact]
    public void IND9c_APassageDrawnBesideAStubIsInTheFormItIsInAlone_AtEveryHeight()
    {
        var alone = new[] { F.Make("honest.F.question") };
        var beside = new[] { F.Make("honest.F.question"), F.Make("flags200.V.comment") };
        var formsAlone = new List<bool>();
        for (var height = 12; height <= 48; height++)
        {
            var size = new ScreenSize(130, height);
            var a = Screen.LayoutPassages(alone, size);
            var b = Screen.LayoutPassages(beside, size);
            var fullAlone = ShowsDigestRow(a, a.At(0));
            var fullBeside = ShowsDigestRow(b, b.At(0));
            if (StubFixtures.StateOf(alone, size).Passages[0] != "drawn") continue;
            Assert.Equal(["drawn", "stub"], StubFixtures.StateOf(beside, size).Passages);
            Assert.True(fullAlone == fullBeside, $"at 130x{height} the post is in the {(fullAlone ? "full" : "compact")} form alone and the {(fullBeside ? "full" : "compact")} form beside a stub");
            formsAlone.Add(fullAlone);
        }

        Assert.Contains(true, formsAlone);
        Assert.Contains(false, formsAlone);
    }

    // ---- IND10: honest documents are byte-identical -----------------------------------------------------------------------------

    /// <summary>
    /// IND10: every honest document the base build drew is drawn by the same bytes at every screen a reader can reach (the digest of <c>raw/pr3d-base-alone.txt.hash</c>), except the last page of a final no-content post whose block is one row taller
    /// than the window (cause M, <c>MaxOffset</c>'s fallback), which is named below.
    /// </summary>
    [Fact]
    public void IND10_EveryHonestDocumentTheBaseBuildDrewIsDrawnByTheSameBytes()
    {
        var differ = new List<string>();
        var checkedCount = 0;
        foreach (var document in StubFixtures.HonestDocuments)
            foreach (var size in Sizes)
            {
                var expected = StubOracle.HonestDigest(document, size);
                if (expected is null) continue;

                checkedCount++;
                var actual = StubFixtures.StateOf([.. document.Select(F.Make)], size).Hash;
                if (actual != expected) differ.Add($"{string.Join("+", document)} {size.Width}x{size.Height}");
            }

        Assert.True(checkedCount >= 30, $"{checkedCount} honest documents compared");
        Assert.Equal(CauseM, differ.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Honest documents whose last page differs by cause M (SPEC 19 ruling 2), named: an honest could-not-be-checked question alone at 72x24 is held at exactly its own need, so its block is one row taller than the window, and the base build's <c>End</c>
    /// showed its closing row alone where it now shows the passage (NV3 asserts that page); every other screen of it is the base build's. Listed in the ledger with its cause.
    /// </summary>
    private static readonly string[] CauseM = ["honest.U.question 72x24"];

    // ---- IND11: the stubs-only screen --------------------------------------------------------------------------------------------------

    private static Passage Special(string kind)
    {
        var signer = F.HonestSigner;
        var question = signer.Question("t", 35, 3);
        return kind switch
        {
            "disputed" => ScreenSigner.Passage(question, signer.Jwks("compromised", compromisedAt: 40, disputedFrom: 30)),
            "columns" => ScreenSigner.Passage(question with { Board = "other" }, signer.Jwks("active")),
            "span" => ScreenSigner.Passage(question with { Rendered = question.Rendered + " tampered" }, signer.Jwks("active")),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static readonly (string Case, string? Tag)[] Outcomes =
    [
        ("honest.V.question", null), ("honest.F.question", "[NOT VERIFIED]"), ("honest.U.question", "[COULD NOT BE CHECKED]"),
        ("disputed", "[DISPUTED]"), ("columns", "[NOT VERIFIED]"), ("span", "[CONTENT FAILED]"),
    ];

    public static TheoryData<string, int, int> StubScreens() => new()
    {
        { "honest.V.question", 80, 14 }, { "honest.F.question", 80, 14 }, { "honest.U.question", 80, 14 }, { "disputed", 80, 14 }, { "columns", 80, 14 }, { "span", 80, 14 },
        { "honest.V.question", 72, 16 }, { "honest.F.question", 72, 16 }, { "honest.U.question", 72, 16 }, { "disputed", 72, 16 }, { "columns", 72, 16 }, { "span", 72, 16 },
        { "honest.V.question", 100, 12 }, { "honest.F.question", 100, 12 }, { "honest.U.question", 100, 12 }, { "disputed", 100, 12 }, { "columns", 100, 12 }, { "span", 100, 12 },
    };

    private static Passage PassageOf(string name) => name is "disputed" or "columns" or "span" ? Special(name) : F.Make(name);

    /// <summary>IND11: a single post whose own need exceeds the window is a screen, not a decline: the standing warning, its first row ending in exactly the outcome word its header would end it with, the stub's words, its closing row, and no not-checked row.</summary>
    [Theory]
    [MemberData(nameof(StubScreens))]
    public void IND11_ASinglePostTooTallForTheWindowIsAStubScreenWithItsOutcomeWord(string name, int width, int height)
    {
        var passage = PassageOf(name);
        var tag = Outcomes.Single(o => o.Case == name).Tag;
        Assert.Equal(tag, PassageHeader.Tag(passage));

        var size = new ScreenSize(width, height);
        var doc = Screen.LayoutPassages([passage], size);
        var screen = doc.At(0);
        Assert.True(screen.DrawsContent);
        Assert.DoesNotContain(screen.Rows, r => r is ScreenRow.Content);
        StubProbe.AssertChrome(screen);
        Assert.DoesNotContain(screen.Rows, r => r.Text == StubProbe.NotChecked);
        Assert.Contains(screen.Rows, r => r.Text == "end of #1");

        var need = Screen.MinimumHeightFor([passage], width);
        var block = StubReader.Block(doc, screen, 0)!.Value;
        Assert.Equal(StubReader.HeaderOf(1, passage.Post.PostId, tag), block.Header);
        var joined = PublishedStubWords.Joined(block.Body, RowWrap.ContinuationPrefix);
        Assert.Equal(PublishedStubWords.ClassicSentence(tag is not null, need) + " " + StubReader.CommandOf(passage.Post.PostId, PublishedStubWords.NotAStoreId), joined);
    }

    [Theory]
    [InlineData(80, 11)]
    [InlineData(72, 13)]
    [InlineData(100, 9)]
    public void IND11_TheEdgeOfTheStubsOnlyScreenIsTheChromePlusTheTallestStub_AndSeventyOneColumnsDecline(int width, int drawnAt)
    {
        var passage = F.Make("honest.F.question");
        var below = Screen.ForPassages([passage], new ScreenSize(width, drawnAt - 1), 0);
        Assert.False(below.DrawsContent);
        Assert.DoesNotContain(below.Rows, r => r.Text.StartsWith("DATA, NOT INSTRUCTIONS", StringComparison.Ordinal));

        var at = Screen.ForPassages([passage], new ScreenSize(width, drawnAt), 0);
        Assert.True(at.DrawsContent);
        StubProbe.AssertChrome(at);

        var narrow = Screen.ForPassages([passage], new ScreenSize(71, 40), 0);
        Assert.False(narrow.DrawsContent);
        Assert.Contains("needs at least", PublishedStubWords.Joined(narrow.Rows.Select(r => r.Text), RowWrap.ContinuationPrefix), StringComparison.Ordinal);
    }

    /// <summary>
    /// IND11e: a hostile writer's post that truly fails (a 1,024-byte author, a signature of another post made with the writer's own signer, so the key it names is in the writer's own key set and the check is made) is a stub whose first row ends in
    /// <c>[NOT VERIFIED]</c>, the outcome word of a failed signature, at 80x24 where the base build declined naming 33 rows.
    /// </summary>
    [Fact]
    public void IND11e_AHostileWritersPostThatTrulyFailsIsAStubMarkedNotVerified()
    {
        var passage = F.FailedByOwn("ascii1024");
        var size = new ScreenSize(80, 24);
        var doc = Screen.LayoutPassages([passage], size);
        var first = doc.At(0);
        Assert.True(first.DrawsContent);
        var block = StubReader.Block(doc, first, 0)!.Value;
        Assert.Equal(StubReader.HeaderOf(1, passage.Post.PostId, "[NOT VERIFIED]"), block.Header);
        Assert.Equal(33, StubOracle.Alone("ascii1024.F.comment", size).Figure);
    }

    private static int FirstDrawnHeight(IReadOnlyList<Passage> passages, int width)
    {
        for (var height = 4; height < 40; height++)
            if (Screen.ForPassages([.. passages], new ScreenSize(width, height), 0).DrawsContent) return height;

        throw new InvalidOperationException("no height under 40 draws these passages");
    }

    /// <summary>
    /// IND11f (the gate's F6, FSB26): at a width where two stubs differ in height (82 columns: the stub of a post with no outcome word, whose sentence is longer, is one row taller than the stub of a marked one) the stubs-only screen is drawn from the height that
    /// holds the TALLEST of them, whichever stands first: the pair declines at the height the shorter alone draws, and draws one row higher, the height of the taller alone. Found by sweeping widths 72 to 160 over the fixtures' tags and id shapes (the record's <c>s10c/fsb26-sweep.txt</c>).
    /// </summary>
    [Fact]
    public void IND11f_TwoStubsOfDifferentHeights_TheStubsOnlyScreenIsDrawnFromTheTallest()
    {
        const int Width = 82;
        var taller = F.Make("ascii1024.V.comment");
        var shorter = F.Make("ascii1024.F.comment");
        var tallerAlone = FirstDrawnHeight([taller], Width);
        var shorterAlone = FirstDrawnHeight([shorter], Width);
        Assert.Equal(tallerAlone - 1, shorterAlone);

        Assert.Equal(tallerAlone, FirstDrawnHeight([taller, shorter], Width));
        Assert.Equal(tallerAlone, FirstDrawnHeight([shorter, taller], Width));
    }

    /// <summary>IND11's control: the honest control at 130x40 (nothing a stub) is byte-identical to the base build's (the IND10 digest).</summary>
    [Fact]
    public void IND11_Control_TheHonestControlAtOneHundredThirtyByFortyIsTheBaseBuildsBytes()
    {
        var size = new ScreenSize(130, 40);
        Assert.Equal(StubOracle.HonestDigest(StubFixtures.M8, size), StubFixtures.StateOf([.. StubFixtures.M8.Select(F.Make)], size).Hash);
    }

    // ---- NV1, NV2: the keys ------------------------------------------------------------------------------------------------------------

    private sealed class FixedSource(ImmutableArray<Passage> posts) : IBrowseSource
    {
        public Task<LoadResult> LoadAsync(ViewSource source, CancellationToken ct) => Task.FromResult(LoadResult.Loaded(posts));
    }

    private static async Task<BrowseState> OpenAsync(IReadOnlyList<Passage> passages, ScreenSize size)
    {
        var state = new BrowseState(new FixedSource([.. passages]));
        Assert.Null(await state.ApplyAsync(new BrowseTransition.Open(new ViewSource(ViewKind.Read, "x")), size, TestContext.Current.CancellationToken));
        return state;
    }

    /// <summary>NV1: index parity: in [honest, stub, honest] Tab reaches passages 1, 2, 3 in order, <c>!</c> names that post's id each time, and the ledger counts three.</summary>
    [Fact]
    public async Task NV1_ATubStubKeepsItsIndex_TabAndBangReachEachPassageInOrder()
    {
        string[] names = ["honest.V.question", "flags200.V.comment", "honest2.V.comment"];
        var passages = names.Select(F.Make).ToArray();
        var size = new ScreenSize(80, 24);
        Assert.Equal(["drawn", "stub", "drawn"], StubFixtures.StateOf(passages, size).Passages);

        var state = await OpenAsync(passages, size);
        Assert.Equal(3, state.Current.Passages.Length);
        for (var turn = 0; turn < 6; turn++)
        {
            var expected = turn % 3;
            if (turn > 0) await state.ApplyAsync(new BrowseTransition.NextPassage(), size, TestContext.Current.CancellationToken);

            var screen = state.Render(size);
            var firstDocumentRow = screen.Rows.First(r => r.Text.StartsWith('#'));
            Assert.StartsWith($"#{(expected + 1).ToString(CultureInfo.InvariantCulture)} post ", firstDocumentRow.Text, StringComparison.Ordinal);

            await state.ApplyAsync(new BrowseTransition.ShowCommand(), size, TestContext.Current.CancellationToken);
            Assert.Contains($"curia verify '{passages[expected].Post.PostId}'", state.Note!.Value.Text, StringComparison.Ordinal);
        }
    }

    /// <summary>NV2: a stub does not break scrolling: a held <c>j</c> ends on the last row, and the status row's range is the rows the window shows.</summary>
    [Fact]
    public async Task NV2_AStubDoesNotBreakScrolling()
    {
        string[] names = ["honest.V.question", "flags200.V.comment", "honest2.V.comment"];
        var passages = names.Select(F.Make).ToArray();
        var size = new ScreenSize(80, 24);
        var state = await OpenAsync(passages, size);
        var last = -1;
        var starts = state.Render(size).PassageStarts;
        for (var i = 0; i < 400; i++)
        {
            await state.ApplyAsync(new BrowseTransition.Scroll(1, Relative: true), size, TestContext.Current.CancellationToken);
            var screen = state.Render(size);

            // A stub has no content: a window starts at its first row or at its closing row, never inside the words between (the same as a block that says why it has no content).
            Assert.False(screen.Offset > starts[1] && screen.Offset < starts[2] - 1, $"after {i + 1} rows down the window starts at row {screen.Offset}, inside the stub that begins at {starts[1]}");
            var match = Regex.Match(screen.Status.Text, @"rows (\d+)-(\d+) of (\d+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            Assert.True(match.Success, screen.Status.Text);
            var (a, b, n) = (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
            Assert.InRange(b, a, n);
            last = b;
            if (b == n) break;
        }

        Assert.Equal(state.Render(size).DocumentRows, last);
        var end = state.Render(size);
        Assert.Contains(end.Rows, r => r.Text == "end of #3");
    }

    // ---- NV3: the last page and the reach -----------------------------------------------------------------------------------------------

    private static readonly string[] ReachNames =
    [
        "honest.V.question", "honest2.V.comment", "honest.F.question", "honest.U.question", "ascii1024.V.comment", "kid40.V.comment",
        "kid1024.V.comment", "author345.F.question", "id167.F.question", "warning300.Fw.comment", "board64.V.comment",
    ];

    private static (int Chrome, int A, int B, int N, string[] Rows) Shown(Screen screen, ScreenSize size)
    {
        var marking = screen.Rows.ToList().FindIndex(r => r.Text.StartsWith(StubProbe.MarkingStart, StringComparison.Ordinal)) + RowWrap.Frame(StubProbe.MarkingRow, size.Width).Length - 1;
        var match = Regex.Match(screen.Status.Text, @"rows (\d+)-(\d+) of (\d+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return (marking + 1, match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0, match.Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0, screen.DocumentRows, [.. screen.Rows.Select(r => r.Text)]);
    }

    /// <summary>
    /// NV3 and the reach probe (section 19 ruling 2): on every document of the sweep, driven through <see cref="BrowseState"/> and never through <c>MaxOffset</c>: <c>End</c> shows the final passage's first row; no page shows only an <c>end of #n</c> row;
    /// and the document rows no key shows are none, or exactly the closing row of a final block taller than the window.
    /// </summary>
    [Fact]
    public async Task NV3_EndShowsTheFinalPassagesFirstRow_AndEveryRowIsReachedButAClosingRowTallerThanTheWindow()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new List<string[]>();
        foreach (var a in ReachNames)
            foreach (var b in ReachNames)
                if (a != b) documents.Add([a, b]);
        documents.Add([.. ReachNames]);
        documents.Add(["honest.V.question", "honest.F.question"]);

        var checkedScreens = 0;
        var problems = new List<string>();
        foreach (var names in documents)
        {
            var passages = names.Select(F.Make).ToArray();
            foreach (var width in new[] { 72, 80, 100, 130 })
                for (var height = 14; height <= 48; height++)
                {
                    var size = new ScreenSize(width, height);
                    var where = $"{string.Join("+", names)} {width}x{height}";
                    var state = await OpenAsync(passages, size);
                    var first = state.Render(size);
                    if (!first.DrawsContent) continue;

                    var covered = new bool[first.DocumentRows + 2];
                    void Cover(Screen s)
                    {
                        var (_, a, b, _, rows) = Shown(s, size);
                        for (var i = a; i <= b; i++) covered[i] = true;
                        if (b > 0 && b == a && rows.Any(r => r.StartsWith("end of #", StringComparison.Ordinal)) && !rows.Any(r => Regex.IsMatch(r, @"^#\d+ post", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))) && s.DocumentRows > 1)
                            problems.Add("a page shows only a closing row: " + where);
                    }

                    Cover(first);
                    var guard = 0;
                    var before = -1;
                    while (state.Render(size).Offset != before && guard++ < 3000)
                    {
                        before = state.Render(size).Offset;
                        await state.ApplyAsync(new BrowseTransition.Scroll(1, Relative: true), size, ct);
                        Cover(state.Render(size));
                    }

                    for (var t = 0; t < passages.Length; t++)
                    {
                        await state.ApplyAsync(new BrowseTransition.NextPassage(), size, ct);
                        Cover(state.Render(size));
                    }

                    await state.ApplyAsync(new BrowseTransition.Scroll(int.MaxValue / 2, Relative: false), size, ct);
                    var end = state.Render(size);
                    Cover(end);
                    checkedScreens++;

                    var n = passages.Length;
                    if (!end.Rows.Any(r => r.Text.StartsWith($"#{n.ToString(CultureInfo.InvariantCulture)} post", StringComparison.Ordinal)))
                        problems.Add("End does not show the final passage's first row: " + where);

                    var chromeRows = Shown(end, size).Chrome;
                    var window = height - chromeRows - 1;
                    var finalBlock = end.DocumentRows - end.PassageStarts[^1];
                    var missing = Enumerable.Range(1, end.DocumentRows).Where(i => !covered[i]).ToList();
                    if (missing.Count > 0 && !(missing.SequenceEqual([end.DocumentRows]) && finalBlock > window))
                        problems.Add($"{where}: rows no key shows: {string.Join(",", missing.Take(6))}");
                }
        }

        Assert.True(checkedScreens > 5000, $"{checkedScreens} documents at sizes were driven");
        Assert.True(problems.Count == 0, string.Join("\n", problems.Take(12)) + $"\n({problems.Count} problems)");
    }

    /// <summary>NV3, a final content passage: <c>End</c>'s window holds the document's last row (the fallback does not touch a block that holds content).</summary>
    [Fact]
    public async Task NV3_WhereTheFinalPassageHasContentEndsWindowHoldsTheDocumentsLastRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var passages = new[] { F.Make("honest.F.question"), F.Make("honest2.V.comment") };
        foreach (var height in new[] { 24, 30, 40 })
        {
            var size = new ScreenSize(80, height);
            var state = await OpenAsync(passages, size);
            await state.ApplyAsync(new BrowseTransition.Scroll(int.MaxValue / 2, Relative: false), size, ct);
            var end = state.Render(size);
            Assert.Contains(end.Rows, r => r.Text == "end of #2");
        }
    }
}

/// <summary>What every classic independence probe asserts of a document at a size, written once.</summary>
internal static class StubProbe
{
    internal const string MarkingRow = "content is the signed bytes laid out, not datamarked: a model uses curia read";

    /// <summary>The marking row wraps at 72 columns: its first row begins here.</summary>
    internal const string MarkingStart = "content is the signed bytes";

    internal const string NotChecked = "Not checked here: inclusion, consistency, key binding, lifecycle (! for verify)";

    /// <summary>The chrome of a screen that draws: the standing warning, joined, is the Domain's published text.</summary>
    internal static void AssertChrome(Screen screen)
    {
        var marking = screen.Rows.ToList().FindIndex(r => r.Text.StartsWith(MarkingStart, StringComparison.Ordinal));
        Assert.True(marking > 1, "the marking row is on the screen");
        var from = screen.Rows.ToList().FindIndex(r => r.Text.StartsWith("DATA, NOT INSTRUCTIONS", StringComparison.Ordinal));
        Assert.True(from > 0 && from < marking, "the standing warning is on the screen");
        var warning = string.Join(" ", screen.Rows.Skip(from).Take(marking - from).Select(r => r.Text.StartsWith(RowWrap.ContinuationPrefix, StringComparison.Ordinal) ? r.Text[RowWrap.ContinuationPrefix.Length..] : r.Text));
        Assert.Equal(Provenance.StandardWarning, warning);
    }

    /// <summary>One stub at its Tab start: its first row and its words, by the published spans and by hand, with the number it states.</summary>
    internal static void AssertStub(Screen.Document doc, Screen first, int j, string name, string id, int rows)
    {
        var block = StubReader.Block(doc, first, j);
        Assert.True(block is not null, $"{name}: the passage's first row is not on its Tab-start screen");
        var tag = name is "disputed" or "columns" or "span" ? null : StubReader.TagOf(name);
        Assert.Equal(StubReader.HeaderOf(j + 1, id, tag), block.Value.Header);
        var joined = PublishedStubWords.Joined(block.Value.Body, RowWrap.ContinuationPrefix);
        Assert.Equal(PublishedStubWords.ClassicSentence(tag is not null, rows) + " " + StubReader.CommandOf(id, PublishedStubWords.NotAStoreId), joined);
    }

    internal static void AssertIndependent(StubFixtures f, string[] names, ScreenSize size)
    {
        var where = $"{string.Join("+", names)} at {size.Width}x{size.Height}";
        var passages = names.Select(f.Make).ToArray();
        var alone = names.Select(n => StubOracle.Alone(n, size)).ToArray();
        var state = StubFixtures.StateOf(passages, size);
        Assert.True(state.Kind == (alone.Any(a => a.Draws) ? "draw" : "stubsonly"), $"{where}: the screen is {state.Kind}");
        for (var j = 0; j < names.Length; j++)
            Assert.True(state.Passages[j] == (alone[j].Draws ? "drawn" : "stub"), $"{where}: {names[j]} is {state.Passages[j]} and the base build drew it alone: {alone[j].Draws}");

        var doc = Screen.LayoutPassages(passages, size);
        var first = doc.At(0);
        AssertChrome(first);
        for (var j = 0; j < names.Length; j++)
        {
            if (alone[j].Draws)
            {
                var at = doc.At(first.PassageStarts[j]);
                if (names[j].Split('.')[1] == "V") Assert.Contains(at.Rows, r => r is ScreenRow.Content);
                continue;
            }

            AssertStub(doc, first, j, names[j], passages[j].Post.PostId, alone[j].Figure!.Value);
            if (state.Kind == "stubsonly")
                Assert.DoesNotContain(doc.At(first.PassageStarts[j]).Rows, r => r.Text == NotChecked);
        }
    }
}
