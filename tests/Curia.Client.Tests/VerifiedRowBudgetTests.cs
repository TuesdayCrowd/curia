using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// UB14k (errata G151; replaces <c>ScreenVerifiedRowBudgetTests</c>, which asserted a hand-set figure and called 40 the kid limit): the rows a real signed passage's key row and signature row take on the classic page, for kids of 1 to 130 characters, at 72 and 80 columns and at four widths of log index
/// (none stated, 1, 2 and 4 digits). <b>Oracle.</b> (1) The table of the record's <c>raw/o4-model-table.csv</c> for the kids it names, and the live pty cells of <c>raw/o4-live-*</c> (log index 52; kids 1, 13, 40, 74, 130); (2) a plain greedy wrap written in this test from the sentences' words
/// (R10.72's rule: a continuation begins with the client's marker; a token wider than a row is cut across rows), with no call into <c>PassageHeader</c>, <c>Prepare</c> or <c>Assemble</c>. The real page is read from <c>Screen.LayoutPassages</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe names they enforce verbatim.")]
public sealed class VerifiedRowBudgetTests
{
    private const string Continuation = "  > ";

    /// <summary>The model table of the record (full form, key rows then signature rows, one digit each), by log-index digits (0: none stated), width, and kid:rows.</summary>
    private static readonly (string Digits, int Width, string Cells)[] Table =
    [
        ("0", 72, "1:22;2:22;4:22;5:22;6:22;8:22;10:22;12:22;13:22;14:22;16:22;22:22;23:23;24:23;30:23;39:23;40:23;41:23;53:23;54:24;65:34;66:44;73:44;74:44;75:44;100:44;130:55"),
        ("0", 80, "1:12;2:12;4:22;5:22;6:22;8:22;10:22;12:22;13:22;14:22;16:22;22:22;23:22;24:22;30:22;39:22;40:23;41:23;53:23;54:23;65:23;66:23;73:23;74:33;75:33;100:44;130:44"),
        ("1", 72, "1:12;2:12;4:12;5:22;6:22;8:22;10:22;12:22;13:22;14:22;16:22;22:22;23:23;24:23;30:23;39:23;40:23;41:23;53:23;54:24;65:24;66:34;73:44;74:44;75:44;100:44;130:45"),
        ("1", 80, "1:12;2:12;4:12;5:12;6:12;8:12;10:12;12:12;13:22;14:22;16:22;22:22;23:22;24:22;30:22;39:22;40:23;41:23;53:23;54:23;65:23;66:23;73:23;74:33;75:33;100:44;130:44"),
        ("2", 72, "1:12;2:12;4:22;5:22;6:22;8:22;10:22;12:22;13:22;14:22;16:22;22:22;23:23;24:23;30:23;39:23;40:23;41:23;53:23;54:24;65:24;66:34;73:44;74:44;75:44;100:44;130:45"),
        ("2", 80, "1:12;2:12;4:12;5:12;6:12;8:12;10:12;12:22;13:22;14:22;16:22;22:22;23:22;24:22;30:22;39:22;40:23;41:23;53:23;54:23;65:23;66:23;73:23;74:33;75:33;100:44;130:44"),
        ("4", 72, "1:12;2:22;4:22;5:22;6:22;8:22;10:22;12:22;13:22;14:22;16:22;22:22;23:23;24:23;30:23;39:23;40:23;41:23;53:23;54:24;65:24;66:34;73:44;74:44;75:44;100:44;130:45"),
        ("4", 80, "1:12;2:12;4:12;5:12;6:12;8:12;10:22;12:22;13:22;14:22;16:22;22:22;23:22;24:22;30:22;39:22;40:23;41:23;53:23;54:23;65:23;66:23;73:23;74:33;75:33;100:44;130:44"),
    ];

    private static long? IndexOf(string digits) => digits switch
    {
        "0" => null,
        "1" => 5,
        "2" => 52,
        _ => 1234,
    };

    private static int CellsOf(string s) => s.EnumerateRunes().Count();

    /// <summary>A greedy wrap by spaces to <paramref name="width"/> cells; a continuation begins with the client's marker; a word wider than a whole row is cut across rows with all of it kept.</summary>
    private static int PlainRows(string text, int width)
    {
        var words = text.Split(' ');
        var rows = 1;
        var used = 0;
        var fresh = true;
        foreach (var word in words)
        {
            var w = CellsOf(word);
            var gap = fresh ? 0 : 1;
            if (!fresh && used + gap + w > width)
            {
                rows++;
                used = Continuation.Length;
                fresh = true;
                gap = 0;
            }

            if (used + gap + w <= width)
            {
                used += gap + w;
                fresh = false;
                continue;
            }

            // wider than a whole row: its cells in order across rows
            used += gap;
            var placed = false;
            for (var i = 0; i < w; i++)
            {
                if (placed && used + 1 > width)
                {
                    rows++;
                    used = Continuation.Length;
                }

                used++;
                placed = true;
            }

            fresh = false;
        }

        return rows;
    }

    private static string KeyText(string kid, long? index) =>
        $"key \"{kid}\": active (as the Forum's key set says); this post: log index {(index is { } i ? i.ToString(CultureInfo.InvariantCulture) : "not stated")}";

    private static string SigText(string kid, long? index) =>
        $"signature verified locally against kid=\"{kid}\" ({(index is null ? PublishedColumnWords.ScreenNoIndex : PublishedColumnWords.ScreenIndexServed)})";

    /// <summary>The logical row that begins with <paramref name="start"/>: its first row and the continuation rows after it.</summary>
    private static (string Joined, int Rows) Logical(string[] rows, string start)
    {
        var at = Array.FindIndex(rows, r => r == start || r.StartsWith(start + " ", StringComparison.Ordinal));
        Assert.True(at >= 0, "the row that begins " + start + " is on the page");
        var sb = new StringBuilder(rows[at]);
        var n = 1;
        while (at + n < rows.Length && rows[at + n].StartsWith(Continuation, StringComparison.Ordinal))
        {
            sb.Append(' ').Append(rows[at + n][Continuation.Length..]);
            n++;
        }

        return (sb.ToString(), n);
    }

    /// <summary>
    /// UB14k: for every kid of 1 to 130 characters, at 72 and 80 columns and at four widths of log index, the real page's key row and signature row take the rows the plain wrap gives, the logical text the page prints (spaces aside, since a token cut across rows is rejoined without one) is the sentence the wrap was given, and where the record's table names the kid the
    /// page takes the table's rows. The first kid at which each row gains a row is the capture's: at 80 columns the key row's second row at kid 13 (one digit), 12 (two), 10 (four) and 4 (not stated), at 72 at 5, 4, 2 and from kid 1; the signature row's third row at 40 (80) and 23 (72) at every width of index. The probe fails if it is run on one width of index only.
    /// </summary>
    [Fact]
    public void UB14k_TheRowsOfTheKeyRowAndTheSignatureRowAreTheCapturesAtEveryKidAndEveryWidthOfIndex()
    {
        var bad = new List<string>();
        var firstKey2 = new Dictionary<(string, int), int>();
        var firstSig3 = new Dictionary<(string, int), int>();
        foreach (var digits in new[] { "0", "1", "2", "4" })
        {
            var index = IndexOf(digits);
            foreach (var width in new[] { 72, 80 })
            {
                var table = Table.Single(t => t.Digits == digits && t.Width == width).Cells.Split(';').ToDictionary(c => int.Parse(c.Split(':')[0], CultureInfo.InvariantCulture), c => c.Split(':')[1]);
                for (var kidLength = 1; kidLength <= 130; kidLength++)
                {
                    var kid = new string('k', kidLength);
                    using var signer = new ScreenSigner(kid);
                    var passage = ScreenSigner.Passage(signer.Question("t", index), signer.Jwks("active"));
                    var rows = Screen.LayoutPassages([passage], new ScreenSize(width, 300)).At(0).Rows.Select(r => r.Text).ToArray();
                    var key = Logical(rows, "key");
                    var sig = Logical(rows, "signature verified locally");
                    var keyPlain = PlainRows(KeyText(kid, index), width);
                    var sigPlain = PlainRows(SigText(kid, index), width);
                    if (key.Rows != keyPlain || sig.Rows != sigPlain) bad.Add($"digits {digits} width {width} kid {kidLength}: page key {key.Rows} sig {sig.Rows}, plain wrap key {keyPlain} sig {sigPlain}");
                    if (key.Joined.Replace(" ", string.Empty, StringComparison.Ordinal) != KeyText(kid, index).Replace(" ", string.Empty, StringComparison.Ordinal)) bad.Add($"digits {digits} width {width} kid {kidLength}: the key row prints |{key.Joined}|");
                    if (sig.Joined.Replace(" ", string.Empty, StringComparison.Ordinal) != SigText(kid, index).Replace(" ", string.Empty, StringComparison.Ordinal)) bad.Add($"digits {digits} width {width} kid {kidLength}: the signature row prints |{sig.Joined}|");
                    if (table.TryGetValue(kidLength, out var cells) && cells != key.Rows.ToString(CultureInfo.InvariantCulture) + sig.Rows.ToString(CultureInfo.InvariantCulture)) bad.Add($"digits {digits} width {width} kid {kidLength}: the table has {cells}, the page {key.Rows}{sig.Rows}");
                    if (key.Rows >= 2) firstKey2.TryAdd((digits, width), kidLength);
                    if (sig.Rows >= 3) firstSig3.TryAdd((digits, width), kidLength);
                }
            }
        }

        Assert.True(bad.Count == 0, $"{bad.Count} cells differ: {string.Join(" || ", bad.Take(5))}");
        Assert.Equal(13, firstKey2[("1", 80)]);
        Assert.Equal(12, firstKey2[("2", 80)]);
        Assert.Equal(10, firstKey2[("4", 80)]);
        Assert.Equal(4, firstKey2[("0", 80)]);
        Assert.Equal(5, firstKey2[("1", 72)]);
        Assert.Equal(4, firstKey2[("2", 72)]);
        Assert.Equal(2, firstKey2[("4", 72)]);
        Assert.Equal(1, firstKey2[("0", 72)]);
        foreach (var digits in new[] { "0", "1", "2", "4" })
        {
            Assert.Equal(40, firstSig3[(digits, 80)]);
            Assert.Equal(23, firstSig3[(digits, 72)]);
        }
    }

    /// <summary>UB14k, the live cells: a real post at log index 52 read on a pty (kids 1, 13, 40, 74, 130): signature rows 2, 2, 3, 4, 5 at 72 and 2, 2, 3, 3, 4 at 80; key rows 1, 2, 2, 4, 4 at 72 and 1, 2, 2, 3, 4 at 80.</summary>
    [Theory]
    [InlineData(72, "2,2,3,4,5", "1,2,2,4,4")]
    [InlineData(80, "2,2,3,3,4", "1,2,2,3,4")]
    public void UB14k_TheLivePtyCellsAreTheRealPagesAtIndex52(int width, string sigRows, string keyRows)
    {
        var sigs = new List<int>();
        var keys = new List<int>();
        foreach (var kidLength in new[] { 1, 13, 40, 74, 130 })
        {
            var kid = new string('k', kidLength);
            using var signer = new ScreenSigner(kid);
            var passage = ScreenSigner.Passage(signer.Question("t", 52), signer.Jwks("active"));
            var rows = Screen.LayoutPassages([passage], new ScreenSize(width, 300)).At(0).Rows.Select(r => r.Text).ToArray();
            keys.Add(Logical(rows, "key").Rows);
            sigs.Add(Logical(rows, "signature verified locally").Rows);
        }

        Assert.Equal(sigRows, string.Join(',', sigs));
        Assert.Equal(keyRows, string.Join(',', keys));
    }
}
