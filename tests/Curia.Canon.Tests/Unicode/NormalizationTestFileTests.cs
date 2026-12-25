using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Xunit;

namespace Curia.Canon.Tests.Unicode;

/// <summary>Errata G164, T10: Unicode 16.0's own conformance file through the path signed bytes are normalized by.</summary>
public sealed class NormalizationTestFileTests
{
    private static string Nfc(string value) =>
        CanonicalJson.CanonicalizeWithNfc(new JsonValue.String(value)).Match(
            b => ((JsonValue.String)JsonReader.ParseUnrestricted(b.Span).Match(v => v, e => throw new InvalidOperationException(e.Type))).Value,
            e => throw new InvalidOperationException(e.Type));

    [Fact]
    public void T10EveryLineNormalizesAsUnicode16Says()
    {
        var lines = 0;
        foreach (var c in UnicodeDataFiles.NormalizationLines())
        {
            lines++;
            Assert.Equal(c[1], Nfc(c[0]));
            Assert.Equal(c[1], Nfc(c[1]));
            Assert.Equal(c[1], Nfc(c[2]));
            Assert.Equal(c[3], Nfc(c[3]));
            Assert.Equal(c[3], Nfc(c[4]));
        }

        Assert.True(lines > 19_000, $"{lines} lines");
    }
}
