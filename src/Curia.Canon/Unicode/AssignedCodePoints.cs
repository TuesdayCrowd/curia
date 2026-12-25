using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Curia.Canon.Json;
using Curia.Domain.Primitives;

namespace Curia.Canon.Unicode;

/// <summary>
/// Errata G164, R6.88 and R6.89: the two tables of Unicode 16.0 that <c>tools/unicode/generate.py</c> writes, and where in a parsed document one of their code points sits.
///
/// <para>Signed bytes are normalized, and normalization is stable across versions only for assigned characters. So a writer refuses a code point Unicode 16.0 does not assign (<see cref="Refusal"/>), and no
/// fold or verifier of stored bytes asks. curia-testis embeds the same first table.</para>
/// </summary>
public static class AssignedCodePoints
{
    private static readonly ImmutableArray<(int First, int Last)> Assigned = Table("Curia.Canon.Unicode.assigned-16.0.tsv");

    private static readonly ImmutableArray<(int First, int Last)> NormalizesSinceTen = Table("Curia.Canon.Unicode.normalizes-since-10.tsv");

    /// <summary>Whether Unicode 16.0 assigns <paramref name="codePoint"/>: surrogates, private use and noncharacters are assigned.</summary>
    public static bool IsAssigned(int codePoint) => Holds(Assigned, codePoint);

    /// <summary>Whether <paramref name="codePoint"/> was assigned after Unicode 10.0, by 16.0, and normalization acts on it: a normalizer older than 16.0 may not.</summary>
    public static bool ActsSince10(int codePoint) => Holds(NormalizesSinceTen, codePoint);

    /// <summary>The refusal of R6.88 for <paramref name="tree"/>, naming the member's path and never the value or the code point; null when every code point is assigned.</summary>
    public static Error? Refusal(JsonValue tree) => PathOfUnassigned(tree) is { } path ? CanonErrors.UnassignedCodePoint(path) : null;

    /// <summary>Where the first member name or string holding an unassigned code point is, or null.</summary>
    public static string? PathOfUnassigned(JsonValue tree) => Find(tree, static c => !IsAssigned(c), string.Empty);

    /// <summary>Where the first member name or string holding a code point of <see cref="ActsSince10"/> is, or null.</summary>
    public static string? PathOfActing(JsonValue tree) => Find(tree, static c => ActsSince10(c), string.Empty);

    private static string? Find(JsonValue value, Func<int, bool> found, string path)
    {
        switch (value)
        {
            case JsonValue.String text:
                return Any(text.Value, found) ? (path.Length == 0 ? "the document" : path) : null;
            case JsonValue.Array array:
                for (var i = 0; i < array.Items.Length; i++)
                {
                    if (Find(array.Items[i], found, path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]") is { } inItem) return inItem;
                }

                return null;
            case JsonValue.Object o:
                foreach (var (name, member) in o.Members)
                {
                    // The name itself is not written: it holds the code point.
                    if (Any(name, found)) return path.Length == 0 ? "a member name at the top level" : "a member name in " + path;

                    var shown = name.Length > 0 && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_') ? name : DisplayLiteral.Of(name);
                    if (Find(member, found, path.Length == 0 ? shown : path + "." + shown) is { } inMember) return inMember;
                }

                return null;
            default:
                return null;
        }
    }

    private static bool Any(string text, Func<int, bool> found)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (found(rune.Value)) return true;
        }

        return false;
    }

    private static bool Holds(ImmutableArray<(int First, int Last)> ranges, int codePoint)
    {
        var (low, high) = (0, ranges.Length - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (codePoint < ranges[middle].First) high = middle - 1;
            else if (codePoint > ranges[middle].Last) low = middle + 1;
            else return true;
        }

        return false;
    }

    private static ImmutableArray<(int First, int Last)> Table(string resource)
    {
        using var stream = typeof(AssignedCodePoints).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"the embedded table {resource} is missing");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var ranges = ImmutableArray.CreateBuilder<(int, int)>();
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#')) continue;
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            ranges.Add((int.Parse(line.AsSpan(0, tab), NumberStyles.HexNumber, CultureInfo.InvariantCulture), int.Parse(line.AsSpan(tab + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
        }

        return ranges.ToImmutable();
    }
}
