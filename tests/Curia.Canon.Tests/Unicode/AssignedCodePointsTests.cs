using System.Globalization;
using System.Text;
using Curia.Canon.Json;
using Curia.Canon.Unicode;
using Xunit;

namespace Curia.Canon.Tests.Unicode;

/// <summary>Errata G164, R6.88 and R6.89: the two committed tables, each held to a source that is not the file it was generated into.</summary>
public sealed class AssignedCodePointsTests
{
    private static readonly Version Ten = new(10, 0);

    private static bool Noncharacter(int code) => (code is >= 0xFDD0 and <= 0xFDEF) || (code & 0xFFFE) == 0xFFFE;

    private static IEnumerable<int> Scalars() => Enumerable.Range(0, 0x110000).Where(c => c is < 0xD800 or > 0xDFFF);

    [Fact]
    public void T3TheAssignedTableIsWhatTheRuntimeCallsAssigned()
    {
        // .NET 10's own categories are Unicode 16.0; a runtime with later tables turns this red, and the table is then regenerated or the pin moved.
        var differences = Scalars()
            .Where(c => AssignedCodePoints.IsAssigned(c) != (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.OtherNotAssigned || Noncharacter(c)))
            .Take(5).Select(c => c.ToString("X4", CultureInfo.InvariantCulture));
        Assert.Empty(differences);
        Assert.False(AssignedCodePoints.IsAssigned(0x1ACF));
        Assert.True(AssignedCodePoints.IsAssigned(0xD800));
        Assert.False(AssignedCodePoints.IsAssigned(0x110000));
    }

    [Fact]
    public void TheHostProbesMarkIsOfUnicodeTen() => Assert.Equal(Ten, UnicodeDataFiles.Ages.Value[0x1DF9]);

    [Fact]
    public void T9EveryLineNormalizationChangesHoldsOnlyOldCharactersOrAListedOne()
    {
        var ages = UnicodeDataFiles.Ages.Value;
        var checkedLines = 0;
        var newer = 0;
        foreach (var line in UnicodeDataFiles.NormalizationLines())
        {
            var (source, nfc) = (line[0], line[1]);
            if (string.Equals(source, nfc, StringComparison.Ordinal)) continue;
            checkedLines++;
            if (source.EnumerateRunes().All(r => ages[r.Value] <= Ten)) continue;
            newer++;
            Assert.True(source.EnumerateRunes().Concat(nfc.EnumerateRunes()).Any(r => AssignedCodePoints.ActsSince10(r.Value)),
                "no listed character in " + string.Join(' ', source.EnumerateRunes().Select(r => r.Value.ToString("X4", CultureInfo.InvariantCulture))));
        }

        Assert.True(checkedLines > 1000 && newer > 0, $"{checkedLines} lines, {newer} newer than 10.0");
    }

    /// <summary>Driven by the host's normalizer and not by the table: what acts on it must be listed, and what is listed must be newer than 10.0.</summary>
    [Fact]
    public void T9bEveryNewerCharacterTheRuntimeSeesNormalizationActOnIsListed()
    {
        Assert.True(HostNormalization.ComposesUnicode16(), "this test needs a normalizer of Unicode 16.0 or later (ICU 76+)");
        var ages = UnicodeDataFiles.Ages.Value;
        var newer = Scalars().Where(c => AssignedCodePoints.IsAssigned(c) && !Noncharacter(c) && ages[c] > Ten && ages[c] <= new Version(16, 0)).ToList();

        var insideADecomposition = new HashSet<int>();
        foreach (var code in Scalars().Where(c => AssignedCodePoints.IsAssigned(c) && !Noncharacter(c)))
        {
            var text = char.ConvertFromUtf32(code);
            var decomposed = text.Normalize(NormalizationForm.FormD);
            if (!string.Equals(text, decomposed, StringComparison.Ordinal))
                insideADecomposition.UnionWith(decomposed.EnumerateRunes().Select(r => r.Value));
        }

        var missing = new List<string>();
        var reorder = 0;
        foreach (var code in newer)
        {
            var c = char.ConvertFromUtf32(code);

            // U+0345 is of combining class 240 and U+0334 of class 1: a mark of any other class moves against one of them.
            var reorders = !Kept("a" + (char)0x0345 + c) || !Kept("a" + c + (char)0x0334);
            var decomposes = !string.Equals(c, c.Normalize(NormalizationForm.FormD), StringComparison.Ordinal);
            if (reorders) reorder++;
            if ((reorders || decomposes || insideADecomposition.Contains(code)) && !AssignedCodePoints.ActsSince10(code))
                missing.Add(code.ToString("X4", CultureInfo.InvariantCulture));
        }

        Assert.True(newer.Count > 10_000 && reorder > 50, $"{newer.Count} newer, {reorder} reorder");
        Assert.Empty(missing);
        Assert.All(Enumerable.Range(0, 0x110000).Where(AssignedCodePoints.ActsSince10), c => Assert.True(ages[c] > Ten));

        static bool Kept(string text) => string.Equals(text, text.Normalize(NormalizationForm.FormD), StringComparison.Ordinal);
    }

    public static TheoryData<int> Unassigned => [0x1ACF, 0x0378, 0x16EA0];

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    private static string Escaped(string s) => string.Concat(s.Select(c => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture)));

    [Theory]
    [MemberData(nameof(Unassigned))]
    public void T4AnUnassignedCodePointIsRefusedAsValueAndAsMemberNameLiteralAndEscaped(int code)
    {
        var literal = char.ConvertFromUtf32(code);
        foreach (var spelled in new[] { literal, Escaped(literal) })
        {
            foreach (var (wire, path) in new[]
            {
                ("{'envelope':{'refs':['x','a~']}}", "envelope.refs[1]"),
                ("{'envelope':{'~':1}}", "a member name in envelope"),
                ("{'~b':1}", "a member name at the top level"),
                ("['~']", "[0]"),
                ("{'a b':'~'}", "\"a b\""),
            }.Select(c => (c.Item1.Replace('\'', '"').Replace("~", spelled, StringComparison.Ordinal), c.Item2)))
            {
                var result = JsonReader.ParseAuthored(Json(wire), AdmitLimits.Default);
                Assert.False(result.TryGetValue(out _, out var error), wire);
                Assert.Equal("curia/admit/unassigned-code-point", error!.Type);
                Assert.Equal(path, error.Detail);
                var said = error.Title + error.Detail;
                Assert.DoesNotContain(literal, said, StringComparison.Ordinal);
                Assert.DoesNotContain(code.ToString("x4", CultureInfo.InvariantCulture), said, StringComparison.OrdinalIgnoreCase);

                // Parse is unchanged: a stored or served document holding one still reads.
                Assert.True(JsonReader.Parse(Json(wire), AdmitLimits.Default).IsOk, wire);
            }
        }
    }

    [Theory]
    [InlineData(0x0897)]
    [InlineData(0x16D67)]
    [InlineData(0xE000)]
    [InlineData(0x10FFFD)]
    public void T4AnAssignedOrPrivateUseCodePointIsAccepted(int code)
    {
        var literal = char.ConvertFromUtf32(code);
        Assert.True(JsonReader.ParseAuthored(Json("{\"" + literal + "\":\"" + Escaped(literal) + "\"}"), AdmitLimits.Default).IsOk);
    }

    [Fact]
    public void T4EveryOtherRefusalComesBeforeThisOne()
    {
        var wire = $$"""{"a":"{{Escaped(char.ConvertFromUtf32(0x0378))}}","b":1.5}""";
        Assert.False(JsonReader.ParseAuthored(Json(wire), AdmitLimits.Default).TryGetValue(out _, out var error));
        Assert.Equal("curia/admit/non-integer-number", error!.Type);
    }

    /// <summary>The post submission's own door applies the rule, and <see cref="JsonReader.Parse"/> does not: it reads stored bytes, a page and a fold (errata G164).</summary>
    [Fact]
    public void T4ASubmissionIsRefusedAndTheReaderOfStoredBytesIsNot()
    {
        var wire = Json("{\"envelope\":{\"body\":\"" + Escaped(char.ConvertFromUtf32(0x1ACF)) + "\"},\"signature\":\"a..b\"}");

        Assert.False(Curia.Canon.Envelope.EnvelopeParser.Parse(wire, AdmitLimits.Default).TryGetValue(out _, out var error));
        Assert.Equal("curia/admit/unassigned-code-point", error!.Type);
        Assert.Equal("envelope.body", error.Detail);
        Assert.True(JsonReader.Parse(wire, AdmitLimits.Default).IsOk);
    }
}
