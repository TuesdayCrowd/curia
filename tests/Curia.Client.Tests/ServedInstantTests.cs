using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G148 (R6.31 (rev. 2), R11.170): <see cref="ServedInstant.TryParse"/>, the one reader of a served instant, and what each caller does with a value it refuses. Every accepted instant is written by hand
/// from the SPEC's table in UTC and never through the parser; every refused spelling is a named row. Hostile and non-ASCII characters are built with <c>char.ConvertFromUtf32</c> and <c>new string</c>, never typed as an escape.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedInstantTests
{
    private static readonly DateTimeOffset Base = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    /// <summary>The offset spellings of the SPEC's matrix: the text, and the offset the instant carries (the expected UTC instant is the local reading minus it).</summary>
    private static readonly (string Text, TimeSpan Offset)[] Offsets =
    [
        ("Z", TimeSpan.Zero),
        ("+00:00", TimeSpan.Zero),
        ("+05:30", new TimeSpan(5, 30, 0)),
        ("-05:30", new TimeSpan(-5, -30, 0)),
        ("+14:00", new TimeSpan(14, 0, 0)),
        ("-12:00", new TimeSpan(-12, 0, 0)),
    ];

    /// <summary>The fractions of the matrix: the digits, and the ticks they stand for (hand-computed: 0.1 s is 1,000,000 ticks).</summary>
    private static readonly (string Digits, long Ticks)[] Fractions =
    [
        (string.Empty, 0),
        ("1", 1_000_000),
        ("1234567", 1_234_567),
    ];

    private static string Digit(int codePoint) => char.ConvertFromUtf32(codePoint);

    /// <summary>The accept matrix: 18 rows (every offset by no fraction, one digit and seven), the 6-digit rows for <c>Z</c> and <c>+00:00</c> (the log's own form), and the boundary rows. Each carries its expected instant.</summary>
    internal static List<(string Name, string Text, DateTimeOffset Expected, TimeSpan Offset)> Accepted()
    {
        var rows = new List<(string, string, DateTimeOffset, TimeSpan)>();
        foreach (var (offsetText, offset) in Offsets)
        {
            foreach (var (digits, ticks) in Fractions)
            {
                var text = "2026-03-04T05:06:07" + (digits.Length == 0 ? string.Empty : "." + digits) + offsetText;
                rows.Add(($"{offsetText} fraction {(digits.Length == 0 ? "none" : digits)}", text, (Base - offset).AddTicks(ticks), offset));
            }
        }

        foreach (var (offsetText, offset) in Offsets.Take(2))
            rows.Add(($"{offsetText} fraction 123456", "2026-03-04T05:06:07.123456" + offsetText, (Base - offset).AddTicks(1_234_560), offset));

        rows.Add(("year 0001 lower bound", "0001-01-01T00:00:00Z", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero), TimeSpan.Zero));
        rows.Add(("year 9999 upper bound", "9999-12-31T23:59:59.9999999Z", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(9_999_999), TimeSpan.Zero));
        rows.Add(("leap day", "2024-02-29T00:00:00Z", new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.Zero), TimeSpan.Zero));
        rows.Add(("UTC range control, +14:00 on 0001-01-02", "0001-01-02T00:00:00+14:00", new DateTimeOffset(1, 1, 1, 10, 0, 0, TimeSpan.Zero), new TimeSpan(14, 0, 0)));
        rows.Add(("the 33-character form", "2026-03-04T05:06:07.1234567+05:30", (Base - new TimeSpan(5, 30, 0)).AddTicks(1_234_567), new TimeSpan(5, 30, 0)));
        rows.Add(("the Forum's own form", "2026-12-21T03:19:55.2523940+00:00", new DateTimeOffset(2026, 12, 21, 3, 19, 55, TimeSpan.Zero).AddTicks(2_523_940), TimeSpan.Zero));
        return [.. rows];
    }

    /// <summary>Every refused spelling of the SPEC's table, named. The hostile characters are built here.</summary>
    internal static List<(string Name, string? Text)> Refused()
    {
        const string Ok = "2026-03-04T05:06:07Z";
        var ok7 = "2026-03-04T05:06:07.1234567+05:30";
        var rows = new List<(string, string?)>
        {
            ("null", null),
            ("empty", string.Empty),
            ("Z alone", "Z"),
            ("19 characters, no offset", "2026-03-04T05:06:07"),
            ("34 characters (the 33-character form and a trailing space)", ok7 + " "),
            ("65 characters", new string('2', 65)),
            ("1,048,576 characters", new string('2', 1_048_576)),
            ("offset-less, no fraction", "2026-03-04T05:06:07"),
            ("offset-less, 1-digit fraction", "2026-03-04T05:06:07.1"),
            ("offset-less, 7-digit fraction", "2026-03-04T05:06:07.1234567"),
            ("offset-less, 6-digit fraction", "2026-03-04T05:06:07.123456"),
            ("offset without colon", "2026-03-04T05:06:07+0530"),
            ("offset without colon after a fraction", "2026-03-04T05:06:07.1+0530"),
            ("offset +0000 after seven digits", "2026-03-04T05:06:07.1234567+0000"),
            ("offset hours only", "2026-03-04T05:06:07+05"),
            ("offset minutes of three digits", "2026-03-04T05:06:07+05:300"),
            ("lower-case z", "2026-03-04T05:06:07z"),
            ("lower-case t", "2026-03-04t05:06:07Z"),
            ("space for T", "2026-03-04 05:06:07Z"),
            ("leading space", " " + Ok),
            ("trailing space", Ok + " "),
            ("embedded space before the offset", "2026-03-04T05:06:07 Z"),
            ("trailing line feed", Ok + "\n"),
            ("trailing NUL", Ok + new string((char)0, 1)),
            ("Arabic-Indic digit in the year", "2026-03-04T05:06:07Z".Replace("2026", Digit(0x0662) + "026", StringComparison.Ordinal)),
            ("fullwidth digit in the day", "2026-03-04T05:06:07Z".Replace("-04T", "-" + "0" + Digit(0xFF12) + "T", StringComparison.Ordinal)),
            ("fullwidth digit in the second", "2026-03-04T05:06:0" + Digit(0xFF17) + "Z"),
            ("date only", "2026-03-04"),
            ("month name", "Mar 4 2026 05:06:07 AM"),
            ("month name, long", "4 March 2026"),
            ("day name", "Wed, 04 Mar 2026 05:06:07 GMT"),
            ("slash dates", "03/04/2026 05:06:07 +00:00"),
            ("AM and PM", "2026-03-04T05:06:07 PM"),
            ("hour 24", "2026-03-04T24:00:00Z"),
            ("second 60", "2026-03-04T05:06:60Z"),
            ("month 13", "2026-13-01T00:00:00Z"),
            ("month 00", "2026-00-01T00:00:00Z"),
            ("day 00", "2026-03-00T00:00:00Z"),
            ("31 February", "2026-02-30T00:00:00Z"),
            ("29 February of a non-leap year", "2025-02-29T00:00:00Z"),
            ("year 0000", "0000-01-01T00:00:00Z"),
            ("UTC year 0 after the offset", "0001-01-01T00:00:00+01:00"),
            ("UTC year 10000 after the offset", "9999-12-31T23:59:59-01:00"),
            ("offset +14:01", "2026-03-04T05:06:07+14:01"),
            ("offset -14:01", "2026-03-04T05:06:07-14:01"),
            ("offset +15:00", "2026-03-04T05:06:07+15:00"),
            ("offset +23:59", "2026-03-04T05:06:07+23:59"),
            ("offset +24:00", "2026-03-04T05:06:07+24:00"),
            ("offset minutes 60", "2026-03-04T05:06:07+05:60"),
            ("eight fraction digits", "2026-03-04T05:06:07.12345678Z"),
            ("a dot with no digit", "2026-03-04T05:06:07.Z"),
            ("a comma for the dot", "2026-03-04T05:06:07,5Z"),
            ("two offsets, Z then +00:00", "2026-03-04T05:06:07Z+00:00"),
            ("two offsets, +00:00 then Z", "2026-03-04T05:06:07+00:00Z"),
            ("two offsets, ZZ", "2026-03-04T05:06:07ZZ"),
        };
        return rows;
    }

    /// <summary>The whole table; every row that goes wrong is named in one message (so that a falsification names the rows it turned red, not only the first).</summary>
    private static void AssertTable()
    {
        var wrong = new List<string>();
        foreach (var (name, text, expected, offset) in Accepted())
        {
            if (!ServedInstant.TryParse(text, out var instant)) wrong.Add($"accepted row refused: {name}");
            else if (expected != instant || instant.Offset != offset) wrong.Add($"accepted row misread: {name}: expected {expected:o}, read {instant:o}");
        }

        foreach (var (name, text) in Refused())
        {
            if (ServedInstant.TryParse(text, out var instant) || instant != default) wrong.Add($"refused row accepted: {name}");
        }

        Assert.True(wrong.Count == 0, string.Join(" | ", wrong));
    }

    [Fact]
    public void IS2_EveryAcceptedSpellingIsReadAsTheInstantItNames_AndEveryRefusedOneIsRefused() => AssertTable();

    [Fact]
    public void IS2_TheAcceptMatrixHoldsEighteenRowsAndTheSixDigitRows()
    {
        var matrix = Accepted().Where(r => r.Name.Contains("fraction", StringComparison.Ordinal)).ToList();

        Assert.Equal(18 + 2, matrix.Count);
    }

    [Theory]
    [InlineData(19, false)]
    [InlineData(20, true)]
    [InlineData(33, true)]
    [InlineData(34, false)]
    public void IS2_TheLengthBoundsAreBothSidesOfTheLimit(int length, bool accepted)
    {
        // 20 characters is the shortest form (a 7-digit-less, Z-ended instant); 33 is the longest (seven digits and a +hh:mm offset).
        var text = length switch
        {
            19 => "2026-03-04T05:06:07Z"[..19],
            20 => "2026-03-04T05:06:07Z",
            33 => "2026-03-04T05:06:07.1234567+05:30",
            _ => "2026-03-04T05:06:07.1234567+05:30" + "0",
        };

        Assert.Equal(length, text.Length);
        Assert.Equal(accepted, ServedInstant.TryParse(text, out _));
    }

    /// <summary>
    /// IS2c: the whole table again under a culture whose calendar is not the Gregorian one. The run (errata G148) showed a culture's calendar, and not its separators, is what moves a year: <c>th-TH</c> reads
    /// <c>2026-03-04T05:06:07+00:00</c> as year 1483 and <c>fa-IR</c> as 2647 under the current culture. The vacuity guard asserts the culture bites before any row, so a host with invariant globalization fails by name
    /// and does not go quiet. The test is synchronous and restores the culture in <c>finally</c>: the current culture belongs to the thread (the execution context) that runs this body, so no parallel test formats with it, unlike the machine's zone,
    /// which is process-wide and is why IS1 uses a child process.
    /// </summary>
    [Theory]
    [InlineData("th-TH", 1483)]
    [InlineData("fa-IR", 2647)]
    public void IS2c_TheTableIsTheSameUnderACulturesOwnCalendar(string culture, int yearTheCultureReads)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var bites = DateTimeOffset.ParseExact("2026-03-04T05:06:07+00:00", "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.CurrentCulture, DateTimeStyles.None).Year;
            Assert.True(yearTheCultureReads == bites, $"the culture {culture} does not bite on this host (reads year {bites}, expected {yearTheCultureReads}): the probe would be quiet");

            AssertTable();
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    // ---- IS7: one row per caller, each alone, against 2026-01-01T00:30:00 (offset-less) ----

    private const string OffsetLess = "2026-01-01T00:30:00";

    [Fact]
    public void IS7b_BoardModelReadsAnOffsetLessInstantAsUnreadable_ItsAgeIsAQuestionMarkAndItIsTheOldest()
    {
        var now = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal("?", BoardModel.Age(OffsetLess, now));
        Assert.Equal("23h ago", BoardModel.Age("2026-01-01T00:30:00Z", now));

        using var signer = new ScreenSigner();
        var root = signer.Question("root", index: 0) with { PostId = "01ROOT" };
        var offsetLess = signer.Question("c1", kind: "comment", parent: "01ROOT", index: 1) with { PostId = "01C1", ServerTs = OffsetLess };
        var readable = signer.Question("c2", kind: "comment", parent: "01ROOT", index: 2) with { PostId = "01C2", ServerTs = "2026-01-01T00:20:00Z" };
        ImmutableArray<Passage> passages = [.. new[] { root, offsetLess, readable }.Select(p => ScreenSigner.Passage(p, signer.Jwks()))];

        var thread = BoardModel.ThreadOf("01ROOT", passages, now);

        Assert.Equal(["01ROOT", "01C1", "01C2"], thread.Cards.Select(c => c.PostId));
    }

    [Fact]
    public void IS7c_AnOffsetLessInstantIsADifferenceFromAnyInstantInBothOrders()
    {
        Assert.False(ServedColumns.SameInstant(OffsetLess, "2026-01-01T00:30:00.000000Z"));
        Assert.False(ServedColumns.SameInstant("2026-01-01T00:30:00.000000Z", OffsetLess));
        Assert.True(ServedColumns.SameInstant("2026-01-01T00:30:00.0000000+00:00", "2026-01-01T00:30:00.000000Z"));
    }

    [Fact]
    public void IS7d_ServerTsIsATimestampOnlyInTheGrammar()
    {
        Assert.Equal(PublishedUnshownWords.ShapeStatementOf("a timestamp", 27), ServedValue.ServerTs("2026-01-01T00:30:00.0000000").Text);
        Assert.Equal("\"2026-01-01T00:30:00Z\"", ServedValue.ServerTs("2026-01-01T00:30:00Z").Text);
        Assert.Equal("\"2026-12-21T03:19:55.2523940+00:00\"", ServedValue.ServerTs("2026-12-21T03:19:55.2523940+00:00").Text);
    }

    // ---- IS6 (control): honest forms unchanged ----

    private static readonly (string Spelling, string Z, string Offset)[] Spellings =
    [
        ("Z", "2026-08-16T12:00:00Z", "+00:00"),
        ("+00:00", "2026-08-16T12:00:00+00:00", "+00:00"),
        ("-05:30", "2026-08-16T12:00:00-05:30", "-05:30"),
    ];

    [Fact]
    public void IS6_AnInWindowAndAnOutOfWindowPostAndBothBoundariesReadAsTheyDid()
    {
        using var signer = new ScreenSigner();
        var post = signer.Question("t");
        var key = signer.Jwks()[0];

        foreach (var (spelling, instant, offset) in Spellings)
        {
            var at = Instant(instant);
            var before = At(at.AddTicks(-1), spelling);
            var after = At(at.AddTicks(1), spelling);

            // NotAfter is exclusive: at exactly NotAfter the key is no longer valid.
            var until = key with { NotAfter = instant };
            Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(post with { ServerTs = before }, [until]).Outcome);
            var late = SignatureCheck.Verify(post with { ServerTs = instant }, [until]);
            Assert.Equal(CheckOutcome.Failed, late.Outcome);
            Assert.Contains($"kid=alice-1 was no longer valid at server_ts 2026-08-16T12:00:00.0000000{offset}", late.Detail, StringComparison.Ordinal);
            Assert.Equal(CheckOutcome.Failed, SignatureCheck.Verify(post with { ServerTs = after }, [until]).Outcome);

            // NotBefore is inclusive: at exactly NotBefore the key is valid, one tick before it is not yet.
            var from = key with { NotBefore = instant };
            Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(post with { ServerTs = instant }, [from]).Outcome);
            var early = SignatureCheck.Verify(post with { ServerTs = before }, [from]);
            Assert.Equal(CheckOutcome.Failed, early.Outcome);
            Assert.Contains("kid=alice-1 was not yet valid at server_ts 2026-08-16T11:59:59.9999999", early.Detail, StringComparison.Ordinal);
        }
    }

    private static DateTimeOffset Instant(string z) => new(2026, 8, 16, 12, 0, 0, z.EndsWith("-05:30", StringComparison.Ordinal) ? new TimeSpan(-5, -30, 0) : TimeSpan.Zero);

    /// <summary>The text of <paramref name="at"/> in the given spelling, written by hand with seven digits.</summary>
    private static string At(DateTimeOffset at, string spelling) =>
        at.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + (spelling == "Z" ? "Z" : spelling);
}
