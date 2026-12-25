using System.Globalization;
using Curia.Canon.Tests.Vectors;

namespace Curia.Canon.Tests.Unicode;

/// <summary>Errata G164: the Unicode 16.0.0 files under <c>conformance/ucd-16.0.0/</c>, a second source beside the tables the code embeds.</summary>
internal static class UnicodeDataFiles
{
    internal static string PathOf(string name) => Path.Combine(VectorLoader.ConformanceRoot, "ucd-16.0.0", name);

    /// <summary>Code point to the version that first assigned it, read from <c>DerivedAge.txt</c>.</summary>
    internal static readonly Lazy<Dictionary<int, Version>> Ages = new(() =>
    {
        var ages = new Dictionary<int, Version>();
        foreach (var line in File.ReadLines(PathOf("DerivedAge.txt")))
        {
            var data = line.Split('#')[0].Trim();
            if (data.Length == 0) continue;
            var parts = data.Split(';');
            var range = parts[0].Trim().Split("..");
            var version = Version.Parse(parts[1].Trim());
            for (var code = Hex(range[0]); code <= Hex(range[^1]); code++) ages[code] = version;
        }

        return ages;
    });

    /// <summary>The five columns of every test line of <c>NormalizationTest.txt</c>.</summary>
    internal static IEnumerable<string[]> NormalizationLines() =>
        File.ReadLines(PathOf("NormalizationTest.txt"))
            .Select(line => line.Split('#')[0].Trim())
            .Where(line => line.Length > 0 && line[0] != '@')
            .Select(line => line.Split(';')[..5].Select(Text).ToArray());

    internal static string Text(string codePoints) =>
        string.Concat(codePoints.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => char.ConvertFromUtf32(Hex(c))));

    private static int Hex(string value) => int.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
