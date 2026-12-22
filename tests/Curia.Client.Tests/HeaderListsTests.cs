using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// The passages and the readings of errata G150's probes (R10.142): real signed answers and a revision (the Forum's columns are the one hand edit), the header rows they draw, and the screens that lay them out. A probe observes
/// <see cref="PassageHeader.Rows"/> and <see cref="Screen"/> only; no probe calls a member the stage adds.
/// </summary>
internal static class HeaderListFixtures
{
    internal static readonly int[] Widths = [72, 80, 100, 130];

    internal static readonly string[] Variants = ["bare", "accepted", "revision", "grown"];

    private static readonly Lazy<ScreenSigner> SignerOnce = new(() =>
    {
        var signer = new ScreenSigner();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => signer.Dispose();
        return signer;
    });

    private static readonly ConcurrentDictionary<string, Passage> Made = new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<(int Start, int Count), ImmutableArray<string>> Lists = new();

    private static ScreenSigner Signer => SignerOnce.Value;

    /// <summary>The digest of the entry numbered <paramref name="i"/>: <c>sha256:</c> and 64 lower-case hex, the wire's spelling, computed here from the number (an entry no report made, so no probe can invent one the Forum could not serve in shape).</summary>
    internal static string Digest(int i) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes("entry " + i.ToString(CultureInfo.InvariantCulture))));

    /// <summary>A digest as the header writes it: between double quotes.</summary>
    internal static string Q(int i) => "\"" + Digest(i) + "\"";

    /// <summary>The first entry number of the reproductions' list; the contradictions' list starts at 0.</summary>
    internal const int ReproductionStart = 1_000_000;

    internal static ImmutableArray<string> Entries(int start, int count) =>
        Lists.GetOrAdd((start, count), key => [.. Enumerable.Range(key.Start, key.Count).Select(Digest)]);

    /// <summary>The contradictions and the reproductions of a list set: <c>c</c> contradictions, <c>r</c> reproductions, <c>b</c> both with the same count.</summary>
    internal static (ImmutableArray<string> Contradictions, ImmutableArray<string> Reproductions) ListsOf(string set, int n) => set switch
    {
        "c" => (Entries(0, n), []),
        "r" => ([], Entries(ReproductionStart, n)),
        "b" => (Entries(0, n), Entries(ReproductionStart, n)),
        _ => throw new ArgumentException("not a list set: " + set, nameof(set)),
    };

    internal static string LevelOf(ImmutableArray<string> c, ImmutableArray<string> r) => c.Length > 0 ? "V-" : r.Length > 0 ? "V2" : "V0";

    /// <summary>A verified answer (or revision) whose header without the two lists is the variant's: <c>bare</c>, an accepted answer, an accepted revision, or seven risk flags with a superseded entry and a disputed index.</summary>
    internal static Passage Base(string variant, int index = 1) => Made.GetOrAdd(variant + "/" + index.ToString(CultureInfo.InvariantCulture), _ =>
    {
        var kind = variant == "revision" ? "revision" : "answer";
        var post = Signer.Question("t", 77, index, kind: kind, board: "b", parent: ScreenSigner.DefaultParent);
        var passage = ScreenSigner.Passage(post, Signer.Jwks("active"));
        var provenance = passage.Post.Provenance with { VerificationLevel = "V0", Warning = Provenance.StandardWarning };
        post = passage.Post;
        switch (variant)
        {
            case "accepted" or "revision":
                post = post with { Accepted = true };
                break;
            case "grown":
                provenance = provenance with
                {
                    RiskFlags = [.. Enumerable.Range(0, 7).Select(i => "flag" + i.ToString(CultureInfo.InvariantCulture))],
                    SupersededBy = [new Successor(Digest(900), "01J0SCREENREVISION0000000001")],
                    DisputedByLogIndex = 33,
                };
                break;
        }

        return passage with { Post = post with { Provenance = provenance } };
    });

    /// <summary>The passage with the two lists and the level <paramref name="level"/> (the level the lists would give when it is not named).</summary>
    internal static Passage With(Passage passage, ImmutableArray<string> c, ImmutableArray<string> r, string? level = null) =>
        passage with { Post = passage.Post with { Provenance = passage.Post.Provenance with { Contradictions = c, Reproductions = r, VerificationLevel = level ?? LevelOf(c, r) } } };

    internal static string[] RowsOf(Passage passage, int width, bool compact = true, ContinuedRange? continued = null, int number = 1) =>
        [.. PassageHeader.Rows(passage, number, width, continued, compact).Select(row => row.Text)];

    /// <summary>The rows of H6: from the row that begins <c>forum says</c> to the end of the header.</summary>
    internal static string[] H6(string[] rows)
    {
        var at = Array.FindIndex(rows, row => row.StartsWith("forum says", StringComparison.Ordinal));
        return at < 0 ? throw new InvalidOperationException("no row begins forum says") : rows[at..];
    }

    /// <summary>Rows the lists add: the header with them, less the same header (same level) with both lists empty.</summary>
    internal static int RowsAdded(Passage passage, ImmutableArray<string> c, ImmutableArray<string> r, int width, bool compact, ContinuedRange? continued = null)
    {
        var level = LevelOf(c, r);
        return RowsOf(With(passage, c, r, level), width, compact, continued).Length - RowsOf(With(passage, [], [], level), width, compact, continued).Length;
    }

    /// <summary>The header rows' logical text: the rows with the continuation marker taken off, joined by single spaces.</summary>
    internal static string Joined(IEnumerable<string> rows) =>
        string.Join(" ", rows.Select((row, i) => i > 0 && row.StartsWith("  > ", StringComparison.Ordinal) ? row[4..] : row));

    // ---- reading a document's screens, by what they print -----------------------------------------------------------------------

    /// <summary>The rows of passage <paramref name="index"/> on the screen that begins at it, and whether it is drawn (not a stub); <c>Drawn</c> is false and the rows empty where the screen is a decline.</summary>
    internal static (bool Drawn, string[] Rows) Block(IReadOnlyList<Passage> passages, int index, ScreenSize size)
    {
        var doc = Screen.LayoutPassages(passages, size);
        var first = doc.At(0);
        if (!first.DrawsContent) return (false, []);

        var rows = doc.At(first.PassageStarts[index]).Rows.Select(row => row.Text).ToArray();
        var number = (index + 1).ToString(CultureInfo.InvariantCulture);
        var start = Array.FindIndex(rows, row => row == "#" + number + " post" || row.StartsWith("#" + number + " post ", StringComparison.Ordinal));
        if (start < 0) return (false, rows);

        var next = Array.FindIndex(rows, start + 1, row => row.StartsWith('#') && row.Contains(" post", StringComparison.Ordinal) && char.IsDigit(row[1]));
        var block = next < 0 ? rows[start..] : rows[start..next];
        return (!block.Any(row => row.StartsWith("not drawn:", StringComparison.Ordinal)), block);
    }

    /// <summary>The fewest rows at which the passages are drawn with content at <paramref name="width"/>.</summary>
    internal static int Need(IReadOnlyList<Passage> passages, int width) => Screen.MinimumHeightFor(passages, width);

    /// <summary>The first row of the full form's H3: <c>digest sha256:...</c>, or <c>digest</c> alone where the digest is wider than the room that is left (72 columns).</summary>
    internal static bool IsDigestRow(string row) => row == "digest" || row.StartsWith("digest sha256:", StringComparison.Ordinal);

    /// <summary>The smallest height, from the passages' need upward, at which the unreported passages are drawn in the full form (the row <c>digest sha256:</c> is on a screen).</summary>
    internal static int FullHeight(IReadOnlyList<Passage> passages, int width)
    {
        for (var height = Need(passages, width); height <= Need(passages, width) + 24; height++)
        {
            var (drawn, rows) = Block(passages, 0, new ScreenSize(width, height));
            if (drawn && rows.Any(IsDigestRow)) return height;
        }

        throw new InvalidOperationException("the passages are not drawn in the full form within 24 rows of their need at " + width.ToString(CultureInfo.InvariantCulture));
    }

    // ---- the expected rows of the bare answer's H6, by hand, from the captures ---------------------------------------------------

    /// <summary>
    /// H6 of the bare answer with <paramref name="c"/> contradictions (entries 0..) and <paramref name="r"/> reproductions (entries <see cref="ReproductionStart"/>..) at <paramref name="width"/> columns, written out by hand: a digest form where the
    /// lists add at most one row over the one row of H6 without them and at most the number of entries a header of the width could carry, the count form otherwise. The digest forms are the base client's captures (<c>raw/hl-L1-c1-80x24</c>,
    /// <c>hl-L1-c1-100x30</c>, <c>hl-L2-r1-100x30</c>, <c>hl-L1-c2-130x40</c>, <c>hl-L3-c1r1-130x40</c>, <c>hl-L2-r2-130x40</c>, all <c>-t1shift</c>); a one-entry list at 130 columns is the capture <c>hl-L1-c1-130x40</c> and, for a reproduction, the same row with the
    /// other label (derived by hand, not captured). The count form is one row at every width but one cell (65 cells with two clauses and one digit each; two rows at 72 with six digits in both).
    /// </summary>
    internal static string[] ExpectedBare(int width, int c, int r)
    {
        var level = c > 0 ? "V-" : r > 0 ? "V2" : "V0";
        var head = "forum says \"" + level + "\"";
        string C(int i) => Q(i);
        string R(int i) => Q(ReproductionStart + i);
        if (c == 0 && r == 0) return [head];

        return (width, c, r) switch
        {
            (80 or 100, 1, 0) => [head + "; CONTRADICTED by", "  > " + C(0)],
            (80 or 100, 0, 1) => [head + "; reproduced by", "  > " + R(0)],
            (130, 1, 0) => [head + "; CONTRADICTED by " + C(0)],
            (130, 0, 1) => [head + "; reproduced by " + R(0)],
            (130, 2, 0) => [head + "; CONTRADICTED by " + C(0) + ",", "  > " + C(1)],
            (130, 1, 1) => [head + "; CONTRADICTED by " + C(0) + "; reproduced by", "  > " + R(0)],
            (130, 0, 2) => [head + "; reproduced by " + R(0) + ",", "  > " + R(1)],
            // 200,000 in each list at 72 columns: 75 cells, so the last word wraps (the measuring patch's row (b): one row at 80, 100 and 130, two at 72).
            (72, 100_000, 100_000) => [head + "; CONTRADICTED by 100000 served; reproduced by 100000", "  > served"],
            _ => [head + (c > 0 ? "; CONTRADICTED by " + c.ToString(CultureInfo.InvariantCulture) + " served" : string.Empty) + (r > 0 ? "; reproduced by " + r.ToString(CultureInfo.InvariantCulture) + " served" : string.Empty)],
        };
    }

    /// <summary>The 12 hostile shapes of HL4 and the shapes of SIG5, by name: the entry a hostile Forum serves.</summary>
    internal static string Shape(string name) => name switch
    {
        "big4m" => new string('Q', 4 * 1024 * 1024),
        "len1000" => new string('Q', 1000),
        "empty" => string.Empty,
        "dup" => Digest(0),
        "valid" => Digest(0),
        "control" => "ZZ9" + ((char)0x01) + ((char)0x1b) + "[2J" + ((char)0x7f),
        "bidi" => "ZZ9" + char.ConvertFromUtf32(0x202E) + "evil" + char.ConvertFromUtf32(0x2066),
        "quote" => "ZZ9\"quoted\"\\back",
        "newline" => "ZZ9\nsecond\r\nline",
        "nonascii" => "ZZ9" + char.ConvertFromUtf32(0x00E9) + char.ConvertFromUtf32(0x4E2D) + char.ConvertFromUtf32(0x1F600),
        "lookalike" => Digest(0) + "x",
        "short" => "ZZ9",
        "upper" => "sha256:" + new string('A', 64),
        "wrongprefix" => "sha512:" + new string('a', 64),
        "long65" => "sha256:" + new string('a', 65),
        "short63" => "sha256:" + new string('a', 63),
        "nonhex" => "sha256:" + new string('g', 64),
        _ => throw new ArgumentException("not a shape: " + name, nameof(name)),
    };

    /// <summary>What a header drawn for the shape must not contain a byte of: its own marker, or a run of it; none for a valid digest, which is drawn where it fits, or for an empty one.</summary>
    internal static string? Needle(string name) => name switch
    {
        "big4m" or "len1000" => "QQQQ",
        "control" or "bidi" or "quote" or "newline" or "nonascii" or "short" => "ZZ9",
        "lookalike" => Digest(0)[7..27],
        "upper" => "AAAAAAAA",
        "wrongprefix" => "sha512:",
        "long65" or "short63" => "aaaaaaaa",
        "nonhex" => "gggggggg",
        _ => null,
    };
}

/// <summary>
/// Errata G150 (R10.142): the classic header's two lists add at most one row. <b>Oracles.</b> The base client's captures, written out by hand in <see cref="HeaderListFixtures.ExpectedBare"/> (the file beside each); rows added counted as the header
/// with the lists less the same header without them, both from <see cref="PassageHeader.Rows"/>; HL5's second function (the rule without its threshold) frames a logical row with <see cref="RowWrap"/> as the unchanged base wraps it; the literal
/// words <c>CONTRADICTED</c> and <c>reproduced</c> typed in the test. No probe reads the stage's words constant.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class HeaderListsTests
{
    // ---- HL1: the rows table, bytes where a <= 1 and the count form where not ----------------------------------------------------

    public static TheoryData<int, int, int, bool> Hl1Cells()
    {
        var data = new TheoryData<int, int, int, bool>();
        foreach (var width in HeaderListFixtures.Widths)
        {
            foreach (var (c, r) in new[] { (0, 0), (1, 0), (0, 1), (2, 0), (1, 1), (0, 2) })
            {
                foreach (var compact in new[] { true, false }) data.Add(width, c, r, compact);
            }
        }

        return data;
    }

    /// <summary>HL1: H6 of the bare answer is the hand-written table at every width and in both forms: the base capture's bytes where the lists add at most one row, the count form where they add more.</summary>
    [Theory]
    [MemberData(nameof(Hl1Cells))]
    public void HL1_H6IsTheCapturedDigestFormWhereTheListsAddAtMostOneRowAndTheCountFormWhereTheyAddMore(int width, int c, int r, bool compact)
    {
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), HeaderListFixtures.Entries(0, c), HeaderListFixtures.Entries(HeaderListFixtures.ReproductionStart, r));
        var rows = HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width, compact));
        Assert.Equal(HeaderListFixtures.ExpectedBare(width, c, r), rows);
    }

    // ---- HL2: the ceiling --------------------------------------------------------------------------------------------------------

    public static TheoryData<string, int, string, int, bool> Hl2Cells()
    {
        var data = new TheoryData<string, int, string, int, bool>();
        foreach (var variant in HeaderListFixtures.Variants)
        {
            foreach (var width in HeaderListFixtures.Widths)
            {
                foreach (var set in new[] { "c", "r", "b" })
                {
                    foreach (var n in new[] { 1, 2, 3, 10, 100, 1000, 200_000 })
                    {
                        foreach (var compact in new[] { true, false }) data.Add(variant, width, set, n, compact);
                    }
                }
            }
        }

        return data;
    }

    /// <summary>HL2: the lists add at most one row to the header without them, whatever the number of entries, at every width, in both forms, over four headers without the lists (672 cells).</summary>
    [Theory]
    [MemberData(nameof(Hl2Cells))]
    public void HL2_TheListsAddAtMostOneRowWhateverTheNumberOfEntries(string variant, int width, string set, int n, bool compact)
    {
        var (c, r) = HeaderListFixtures.ListsOf(set, n);
        var added = HeaderListFixtures.RowsAdded(HeaderListFixtures.Base(variant), c, r, width, compact);
        Assert.True(added <= 1, $"{variant} {width} columns, list set {set}, {n} entries, compact {compact}: the lists add {added} rows");
    }

    // ---- HL3 and HL4: an entry no header can carry -------------------------------------------------------------------------------

    public static TheoryData<string, string, int> Hl3Cells()
    {
        var data = new TheoryData<string, string, int>();
        foreach (var shape in new[] { "big4m", "len1000" })
        {
            foreach (var set in new[] { "c", "r" })
            {
                foreach (var width in HeaderListFixtures.Widths) data.Add(shape, set, width);
            }
        }

        return data;
    }

    /// <summary>HL3: one 4 MiB entry, or one of 1,000 characters, in either list is stated as a count of one and no byte of it reaches the header.</summary>
    [Theory]
    [MemberData(nameof(Hl3Cells))]
    public void HL3_OneHostileEntryIsTheCountOfOneAndNoByteOfItReachesTheHeader(string shape, string set, int width)
    {
        ImmutableArray<string> one = [HeaderListFixtures.Shape(shape)];
        var (c, r) = set == "c" ? (one, ImmutableArray<string>.Empty) : (ImmutableArray<string>.Empty, one);
        var rows = HeaderListFixtures.RowsOf(HeaderListFixtures.With(HeaderListFixtures.Base("bare"), c, r), width);
        Assert.DoesNotContain("QQQQ", string.Join("\n", rows), StringComparison.Ordinal);
        Assert.Equal(set == "c" ? ["forum says \"V-\"; CONTRADICTED by 1 served"] : ["forum says \"V2\"; reproduced by 1 served"], HeaderListFixtures.H6(rows));
    }

    private static readonly string[] HostileShapes = ["big4m", "len1000", "empty", "dup", "valid", "control", "bidi", "quote", "newline", "nonascii", "lookalike", "short"];

    public static TheoryData<string, string, int> Hl4Cells()
    {
        var data = new TheoryData<string, string, int>();
        foreach (var shape in HostileShapes)
        {
            foreach (var set in new[] { "c", "r" })
            {
                foreach (var width in HeaderListFixtures.Widths) data.Add(shape, set, width);
            }
        }

        return data;
    }

    /// <summary>HL4: each of 12 hostile shapes in either list, at every width: no row over the width, every character a printable ASCII one (no control character, no bidi mark, no byte of the entry), none of the entry's own bytes in the header, rows added at most one.</summary>
    [Theory]
    [MemberData(nameof(Hl4Cells))]
    public void HL4_NoHostileEntryReachesAHeader(string shape, string set, int width)
    {
        var entries = shape == "dup" ? ImmutableArray.Create(HeaderListFixtures.Digest(0), HeaderListFixtures.Digest(0)) : [HeaderListFixtures.Shape(shape)];
        var (c, r) = set == "c" ? (entries, ImmutableArray<string>.Empty) : (ImmutableArray<string>.Empty, entries);
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), c, r);
        var rows = HeaderListFixtures.RowsOf(passage, width);

        Assert.All(rows, row => Assert.True(row.Length <= width, $"{shape} in {set} at {width}: a row is {row.Length} characters"));
        Assert.All(rows, row => Assert.True(row.All(ch => ch is >= ' ' and <= '~'), $"{shape} in {set} at {width}: a row holds a character that is not printable ASCII"));
        if (HeaderListFixtures.Needle(shape) is { } needle) Assert.DoesNotContain(needle, string.Join("\n", rows), StringComparison.Ordinal);
        Assert.True(HeaderListFixtures.RowsAdded(HeaderListFixtures.Base("bare"), c, r, width, compact: true) <= 1, $"{shape} in {set} at {width}: the lists add more than one row");
    }

    /// <summary>
    /// NP2 (a stated limit, green by design): the count form is not framed, so a level the Forum serves wider than about <c>w - 13</c> cells makes the count form add rows. A level of <c>w - 13</c> characters at 72 columns with two contradictions
    /// draws 3 rows where the same header without the lists draws 1 (<c>forum says "aaaa..."</c> fills the row, the glued <c>;</c> pushes the token down and the count text wraps again). It pins a limit the errata states (argument 7): it goes red the day
    /// the count form is framed against the row it ends, or the header prints a level only of the Forum's own spelling (<c>ServedValue.Level</c>), and that stage must edit it by name. The digest form is framed and has no such case.
    /// </summary>
    [Fact]
    public void NP2_ALevelWiderThanTheRowMakesTheCountFormAddTwoRows()
    {
        const int width = 72;
        var level = new string('a', width - 13);
        var passage = HeaderListFixtures.Base("bare");
        var with = HeaderListFixtures.RowsOf(HeaderListFixtures.With(passage, HeaderListFixtures.Entries(0, 2), [], level), width);
        var without = HeaderListFixtures.RowsOf(HeaderListFixtures.With(passage, [], [], level), width);
        Assert.Equal(3, HeaderListFixtures.H6(with).Length);
        Assert.Single(HeaderListFixtures.H6(without));
        Assert.Equal(without.Length + 2, with.Length);
    }

    // ---- HL5: the threshold loses no honest header -------------------------------------------------------------------------------

    /// <summary>
    /// The rule without its threshold, as a second function: the logical row of H6 as the unchanged base builds it (the header's own rows without the lists, read off <see cref="PassageHeader.Rows"/> with both lists empty, which this stage does not
    /// change), the two clauses inserted where the base writes them (after the answer's own clauses, before the risk flags and the dispute mark), framed twice by <see cref="RowWrap"/> as the base wraps. The digests are drawn iff the lists add at most one row.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex CountClause = new(@" by \d+ served", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    private static (int Disagreements, int Drawn, int Pairs) NecessityFor(string variant)
    {
        var disagreements = 0;
        var drawn = 0;
        var pairs = 0;
        var basePassage = HeaderListFixtures.Base(variant);
        var zeroCache = new Dictionary<(string Level, int Width), string>();
        for (var width = 72; width <= 400; width++)
        {
            for (var total = 1; total <= 40; total++)
            {
                for (var c = 0; c <= total; c++)
                {
                    var r = total - c;
                    var level = c > 0 ? "V-" : "V2";
                    if (!zeroCache.TryGetValue((level, width), out var zero))
                    {
                        zero = HeaderListFixtures.Joined(HeaderListFixtures.H6(HeaderListFixtures.RowsOf(HeaderListFixtures.With(basePassage, [], [], level), width)));
                        zeroCache[(level, width)] = zero;
                    }

                    var clauses = (c > 0 ? "; CONTRADICTED by " + string.Join(", ", Enumerable.Range(0, c).Select(HeaderListFixtures.Q)) : string.Empty)
                        + (r > 0 ? "; reproduced by " + string.Join(", ", Enumerable.Range(0, r).Select(i => HeaderListFixtures.Q(HeaderListFixtures.ReproductionStart + i))) : string.Empty);
                    var at = zero.IndexOf("; risk ", StringComparison.Ordinal);
                    if (at < 0) at = zero.IndexOf("; marked disputed by", StringComparison.Ordinal);
                    if (at < 0) at = zero.Length;
                    var full = zero[..at] + clauses + zero[at..];
                    var expectDigests = RowWrap.Frame(full, width).Length - RowWrap.Frame(zero, width).Length <= 1;

                    var passage = HeaderListFixtures.With(basePassage, HeaderListFixtures.Entries(0, c), HeaderListFixtures.Entries(HeaderListFixtures.ReproductionStart, r), level);
                    var h6 = HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width));
                    var gotDigests = !CountClause.IsMatch(HeaderListFixtures.Joined(h6));
                    pairs++;
                    if (gotDigests) drawn++;
                    if (gotDigests != expectDigests) disagreements++;
                }
            }
        }

        return (disagreements, drawn, pairs);
    }

    [Theory]
    [InlineData("bare")]
    [InlineData("accepted")]
    [InlineData("revision")]
    [InlineData("grown")]
    public void HL5_TheDigestFormIsDrawnExactlyWhereTheRuleWithoutItsThresholdDrawsIt(string variant)
    {
        var (disagreements, drawn, pairs) = NecessityFor(variant);
        Assert.Equal(282_940, pairs);

        // The figures of the measuring patch's row (h) (the fourth is this fixture's own: its seven flags and its superseded entry are not the patch's, so 4,243 and not 4,021): the pairs the second function draws as digests (the tip draws exactly those, or the next assertion fails), so the probe is not vacuous.
        var digestsByFraming = variant switch { "bare" => 7110, "accepted" => 4380, "revision" => 3815, _ => 4243 };
        Assert.True(drawn == digestsByFraming || disagreements > 0, $"{variant}: {drawn} pairs drawn as digests, the measured figure is {digestsByFraming}");
        Assert.True(disagreements == 0, $"{variant}: {disagreements} of {pairs} pairs disagree with the rule framed in full ({drawn} drawn as digests by framing alone)");
    }

    // ---- HL6: no entry is read above the threshold -------------------------------------------------------------------------------

    public static TheoryData<int, string, bool> Hl6Cells()
    {
        var data = new TheoryData<int, string, bool>();
        foreach (var width in HeaderListFixtures.Widths)
        {
            foreach (var arrangement in new[] { "c", "r", "split" })
            {
                foreach (var big in new[] { false, true }) data.Add(width, arrangement, big);
            }
        }

        return data;
    }

    /// <summary>HL6: more entries than a header of the width could carry, every one of them <c>null</c> (an instrument that is no wire value and throws if it is read): the count form, with the right integers, and no exception.</summary>
    [Theory]
    [MemberData(nameof(Hl6Cells))]
    public void HL6_NoEntryIsReadAboveTheNumberAHeaderCouldCarry(int width, string arrangement, bool big)
    {
        var k = big ? 200_000 : (2 * width / 74) + 1;
        var (cn, rn) = arrangement switch { "c" => (k, 0), "r" => (0, k), _ => (k / 2, k - (k / 2)) };
        ImmutableArray<string> Nulls(int n) => [.. new string[n]];
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), Nulls(cn), Nulls(rn), cn > 0 ? "V-" : "V2");
        var rows = HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width));
        Assert.Equal(HeaderListFixtures.ExpectedBare(width, cn, rn), rows);
    }

    // ---- SIG: the signal is never dropped ----------------------------------------------------------------------------------------

    public static TheoryData<int, bool> WidthsAndForms()
    {
        var data = new TheoryData<int, bool>();
        foreach (var width in HeaderListFixtures.Widths)
        {
            foreach (var compact in new[] { true, false }) data.Add(width, compact);
        }

        return data;
    }

    /// <summary>SIG1: 500 reproductions and one contradiction state both, the contradiction first, each with its own count.</summary>
    [Theory]
    [MemberData(nameof(WidthsAndForms))]
    public void SIG1_AReproductionFloodDoesNotHideAContradiction(int width, bool compact)
    {
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), HeaderListFixtures.Entries(0, 1), HeaderListFixtures.Entries(HeaderListFixtures.ReproductionStart, 500));
        Assert.Equal(["forum says \"V-\"; CONTRADICTED by 1 served; reproduced by 500 served"], HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width, compact)));
    }

    /// <summary>SIG2: 500 contradictions and one reproduction state both, with their counts.</summary>
    [Theory]
    [MemberData(nameof(WidthsAndForms))]
    public void SIG2_AContradictionFloodDoesNotHideAReproduction(int width, bool compact)
    {
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), HeaderListFixtures.Entries(0, 500), HeaderListFixtures.Entries(HeaderListFixtures.ReproductionStart, 1));
        Assert.Equal(["forum says \"V-\"; CONTRADICTED by 500 served; reproduced by 1 served"], HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width, compact)));
    }

    public static TheoryData<string, int> LevelsAndWidths()
    {
        var data = new TheoryData<string, int>();
        foreach (var level in new[] { "V-", "V2", "V1", "V0" })
        {
            foreach (var width in HeaderListFixtures.Widths) data.Add(level, width);
        }

        return data;
    }

    /// <summary>SIG3: the Forum's level is printed as served, before the clauses, whatever the counts.</summary>
    [Theory]
    [MemberData(nameof(LevelsAndWidths))]
    public void SIG3_TheLevelTheForumServedIsPrintedAsServedBeforeTheClauses(string level, int width)
    {
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), HeaderListFixtures.Entries(0, 3), HeaderListFixtures.Entries(HeaderListFixtures.ReproductionStart, 3), level);
        Assert.Equal(["forum says \"" + level + "\"; CONTRADICTED by 3 served; reproduced by 3 served"], HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width)));
    }

    /// <summary>SIG4: an empty list draws no clause: three contradictions alone say nothing of reproductions, and three reproductions alone nothing of contradictions.</summary>
    [Theory]
    [MemberData(nameof(WidthsAndForms))]
    public void SIG4_AnEmptyListDrawsNoClause(int width, bool compact)
    {
        var basePassage = HeaderListFixtures.Base("bare");
        Assert.Equal(["forum says \"V-\"; CONTRADICTED by 3 served"], HeaderListFixtures.H6(HeaderListFixtures.RowsOf(HeaderListFixtures.With(basePassage, HeaderListFixtures.Entries(0, 3), []), width, compact)));
        Assert.Equal(["forum says \"V2\"; reproduced by 3 served"], HeaderListFixtures.H6(HeaderListFixtures.RowsOf(HeaderListFixtures.With(basePassage, [], HeaderListFixtures.Entries(HeaderListFixtures.ReproductionStart, 3)), width, compact)));
    }

    private static readonly string[] Sig5Shapes = ["empty", "big4m", "control", "bidi", "quote", "newline", "nonascii", "lookalike", "short", "upper", "wrongprefix", "long65", "short63", "nonhex"];

    public static TheoryData<string, int> Sig5Cells()
    {
        var data = new TheoryData<string, int>();
        foreach (var shape in Sig5Shapes)
        {
            foreach (var width in HeaderListFixtures.Widths) data.Add(shape, width);
        }

        return data;
    }

    /// <summary>SIG5: the count never reads an entry's content: a digest and a second entry of any of ten shapes are two entries, stated as two served, whatever the second holds.</summary>
    [Theory]
    [MemberData(nameof(Sig5Cells))]
    public void SIG5_TheCountDoesNotDependOnWhatAnEntryHolds(string shape, int width)
    {
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), [HeaderListFixtures.Digest(0), HeaderListFixtures.Shape(shape)], []);
        Assert.Equal(["forum says \"V-\"; CONTRADICTED by 2 served"], HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width)));
    }

    private static readonly string[] DigestShapeCells = [.. Sig5Shapes, "valid"];

    public static TheoryData<string> DigestShapes()
    {
        var data = new TheoryData<string>();
        foreach (var shape in DigestShapeCells) data.Add(shape);
        return data;
    }

    /// <summary>
    /// SIG5b (a control, green on the unchanged client): the header's predicate for "an entry is a digest" (<c>PassageHeader.IsDigest</c>, private) and the line pages' (<c>ServedValue.Digest</c>) are two definitions of one thing, so they are tied by what they
    /// print: for every shape and the valid digest, <c>ServedValue.Digest(s)</c> is a quoted literal if and only if a header with that one entry alone, at 130 columns, draws the entry and not "1 served". Both are the same test (length 71, the prefix
    /// <c>sha256:</c>, then 64 lower-case hex digits), and the one is not nullable where the other takes a null; neither may drift from the other.
    /// </summary>
    [Theory]
    [MemberData(nameof(DigestShapes))]
    public void SIG5b_TheHeadersDigestAndTheServedValuesDigestAreTheSameDefinition(string shape)
    {
        var entry = HeaderListFixtures.Shape(shape);
        var served = Curia.Client.ServedValue.Digest(entry).Text.StartsWith('"');
        var h6 = string.Join("\n", HeaderListFixtures.H6(HeaderListFixtures.RowsOf(HeaderListFixtures.With(HeaderListFixtures.Base("bare"), [entry], []), 130)));
        var drawn = !h6.Contains("1 served", StringComparison.Ordinal);
        Assert.Equal(served, drawn);
        Assert.Equal(shape == "valid", drawn);
    }

    // ---- SIG6: a drawn passage whose list is not empty has the word --------------------------------------------------------------

    public static TheoryData<string, string, int, int> Sig6Cells()
    {
        var data = new TheoryData<string, string, int, int>();
        foreach (var form in new[] { "compact", "full", "pinned", "flip" })
        {
            foreach (var set in new[] { "c", "b" })
            {
                foreach (var width in HeaderListFixtures.Widths)
                {
                    foreach (var n in new[] { 1, 2, 3, 200_000 }) data.Add(form, set, width, n);
                }
            }
        }

        return data;
    }

    /// <summary>
    /// SIG6: in every form (compact, full, the pinned header, and the form flip) a passage that draws, under a window one row taller than the same post draws in unreported, has a row with the word <c>CONTRADICTED</c> for a
    /// contradictions list (and <c>reproduced</c> for a reproductions list). Each cell first asserts that the passage draws (a stub would satisfy the rest vacuously). The words are typed here, never read from the code.
    /// </summary>
    [Theory]
    [MemberData(nameof(Sig6Cells))]
    public void SIG6_ADrawnContradictedPassageHasTheWordInEveryForm(string form, string set, int width, int n)
    {
        var (c, r) = HeaderListFixtures.ListsOf(set, n);
        var reported = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), c, r);
        var unreported = HeaderListFixtures.Base("bare");
        string[] rows;
        switch (form)
        {
            case "compact" or "pinned":
            {
                var size = new ScreenSize(width, HeaderListFixtures.Need([unreported], width) + 1);
                var (drawn, block) = HeaderListFixtures.Block([reported], 0, size);
                Assert.True(drawn, $"{form} {set} {n} at {size}: the reported passage is a stub");
                rows = form == "compact" ? block : HeaderListFixtures.RowsOf(reported, width, compact: true, new ContinuedRange(3, 10, 40));
                break;
            }

            case "full":
            {
                var size = new ScreenSize(width, HeaderListFixtures.FullHeight([unreported], width) + 1);
                var (drawn, block) = HeaderListFixtures.Block([reported], 0, size);
                Assert.True(drawn, $"full {set} {n} at {size}: the reported passage is a stub");
                rows = block;
                break;
            }

            default:
            {
                var other = HeaderListFixtures.Base("bare", 2);
                var size = new ScreenSize(width, HeaderListFixtures.FullHeight([other, unreported], width));
                var (drawn, block) = HeaderListFixtures.Block([other, reported], 1, size);
                Assert.True(drawn, $"flip {set} {n} at {size}: the reported passage is a stub");
                rows = block;
                break;
            }
        }

        Assert.Contains(rows, row => row.Contains("CONTRADICTED", StringComparison.Ordinal));
        if (set == "b") Assert.Contains(rows, row => row.Contains("reproduced", StringComparison.Ordinal));
    }

    // ---- PIN: the pinned header takes the same decision --------------------------------------------------------------------------

    public static TheoryData<int, string, int> PinCells()
    {
        var data = new TheoryData<int, string, int>();
        foreach (var width in HeaderListFixtures.Widths)
        {
            foreach (var (set, n) in new[] { ("b", 3), ("c", 300), ("r", 5) }) data.Add(width, set, n);
        }

        return data;
    }

    /// <summary>PIN1: the pinned header and the unpinned take the same decision and write the same clause bytes (the count form, as the table gives it).</summary>
    [Theory]
    [MemberData(nameof(PinCells))]
    public void PIN1_ThePinnedHeaderWritesTheSameClauseBytes(int width, string set, int n)
    {
        var (c, r) = HeaderListFixtures.ListsOf(set, n);
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), c, r);
        var unpinned = HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width, compact: true));
        var pinned = HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width, compact: true, new ContinuedRange(3, 10, 40)));
        Assert.Equal(HeaderListFixtures.ExpectedBare(width, c.Length, r.Length), unpinned);
        Assert.Equal(unpinned, pinned);
    }

    /// <summary>PIN2: a pinned header is the unpinned plus at most the continued-numbers row, and neither is more than one row over the header without the lists.</summary>
    [Theory]
    [MemberData(nameof(PinCells))]
    public void PIN2_ThePinnedNeedIsTheUnpinnedPlusTheContinuedNumbersRowOnly(int width, string set, int n)
    {
        var (c, r) = HeaderListFixtures.ListsOf(set, n);
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), c, r);
        var unpinned = HeaderListFixtures.RowsOf(passage, width, compact: true).Length;
        var pinned = HeaderListFixtures.RowsOf(passage, width, compact: true, new ContinuedRange(3, 10, 40)).Length;
        var without = HeaderListFixtures.RowsOf(HeaderListFixtures.With(HeaderListFixtures.Base("bare"), [], [], HeaderListFixtures.LevelOf(c, r)), width, compact: true).Length;
        Assert.InRange(pinned - unpinned, 0, 1);
        Assert.True(unpinned - without <= 1, $"{set} {n} at {width}: the unpinned header is {unpinned - without} rows over the header without the lists");
    }

    // ---- FORM1 and IND1: what a report does to the document and to the others --------------------------------------------------

    private static readonly ScreenSize[] FormSizes = [new(80, 30), new(100, 30)];

    public static TheoryData<int, int> FormCells()
    {
        var data = new TheoryData<int, int>();
        foreach (var size in FormSizes) data.Add(size.Width, size.Height);
        return data;
    }

    private static bool IsFull(IReadOnlyList<Passage> passages, int index, ScreenSize size) =>
        HeaderListFixtures.Block(passages, index, size).Rows.Any(HeaderListFixtures.IsDigestRow);

    /// <summary>FORM1: a document of an honest post and a post with a thousand reports is drawn, the reported post with its content, in the form the same document without the reports has, and the honest post's rows are the same.</summary>
    [Theory]
    [MemberData(nameof(FormCells))]
    public void FORM1_AThousandReportsDoNotMoveTheDocumentToAnotherFormAtTheseWindows(int width, int height)
    {
        var size = new ScreenSize(width, height);
        var honest = StubFixtures.Shared.Make("honest.V.question");
        var unreported = HeaderListFixtures.Base("bare");
        var reported = HeaderListFixtures.With(unreported, HeaderListFixtures.Entries(0, 1000), []);
        var (drawn, block) = HeaderListFixtures.Block([honest, reported], 1, size);
        Assert.True(drawn, $"{size}: the reported post is a stub");
        Assert.Equal(IsFull([honest, unreported], 0, size), IsFull([honest, reported], 0, size));
        Assert.Equal(HeaderListFixtures.Block([honest, unreported], 0, size).Rows, HeaderListFixtures.Block([honest, reported], 0, size).Rows);
        Assert.Contains(block, row => row.Contains("CONTRADICTED by 1000 served", StringComparison.Ordinal));
    }

    public static TheoryData<int, int> IndependenceCells()
    {
        var data = new TheoryData<int, int>();
        foreach (var width in HeaderListFixtures.Widths)
        {
            for (var height = 20; height <= 48; height += 2) data.Add(width, height);
        }

        return data;
    }

    /// <summary>IND1: a passage's state is the same whatever the number of reports another passage holds (0 or 1,000), and a passage with a thousand reports draws wherever the same passage with one report draws.</summary>
    [Theory]
    [MemberData(nameof(IndependenceCells))]
    public void IND1_APassagesStateDoesNotDependOnTheNumberOfReportsAnotherHoldsOrItsOwnBeyondTheFirst(int width, int height)
    {
        var size = new ScreenSize(width, height);
        var honest = StubFixtures.Shared.Make("honest.V.question");
        var answer = HeaderListFixtures.Base("bare");
        var none = HeaderListFixtures.With(answer, [], []);
        var one = HeaderListFixtures.With(answer, HeaderListFixtures.Entries(0, 1), []);
        var many = HeaderListFixtures.With(answer, HeaderListFixtures.Entries(0, 1000), []);

        Assert.Equal(HeaderListFixtures.Block([honest, none], 0, size).Drawn, HeaderListFixtures.Block([honest, many], 0, size).Drawn);
        var oneDrawn = HeaderListFixtures.Block([honest, one], 1, size).Drawn;
        var manyDrawn = HeaderListFixtures.Block([honest, many], 1, size).Drawn;
        Assert.True(manyDrawn || !oneDrawn, $"{size}: the passage draws with one report and is a stub with a thousand");
    }

    // ---- GROW1: nothing else the log grows moves a row ---------------------------------------------------------------------------

    public static TheoryData<string, int, int, int> GrowCells()
    {
        var data = new TheoryData<string, int, int, int>();
        foreach (var width in new[] { 80, 72 })
        {
            foreach (var number in new[] { 1, 99, 9999 })
            {
                foreach (var answers in new[] { 1, 999, 99_999 }) data.Add("question", width, number, answers);
                data.Add("answer", width, number, 0);
            }
        }

        return data;
    }

    /// <summary>GROW1 (a control, green on the unchanged client by design): the post number's digits and a question's answer count's digits move no row of the header at 80 or 72 columns.</summary>
    [Theory]
    [MemberData(nameof(GrowCells))]
    public void GROW1_TheDigitsOfThePostNumberAndOfTheAnswerCountMoveNoRow(string kind, int width, int number, int answers)
    {
        Passage Build(int count)
        {
            var post = HeaderListFixtures.Base("bare", 3);
            if (kind == "answer") return post;
            var signer = StubFixtures.Shared.HonestSigner;
            var question = ScreenSigner.Passage(signer.Question("t", 77, 4), signer.Jwks("active"));
            return question with { Post = question.Post with { Provenance = question.Post.Provenance with { Warning = Provenance.StandardWarning, AcceptedAnswer = AcceptedAnswerMember.None, Answers = new AnswersMember(count) } } };
        }

        var control = HeaderListFixtures.RowsOf(Build(1), width, number: 1).Length;
        var grown = HeaderListFixtures.RowsOf(Build(answers), width, number: number).Length;
        Assert.True(control == grown, $"{kind} at {width}: number {number}, answers {answers}: {grown} rows against {control}");
    }
}
