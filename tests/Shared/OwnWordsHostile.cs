using System.Globalization;
using Curia.Canon.Json;
using Xunit;

namespace Curia.Tests.Shared;

/// <summary>
/// Errata G153 (R10.144): the values the eight hostile-value probes serve in the place of a closed word, and the one assertion they share. Every hostile value but the
/// empty one and the long one carries a marker no constant of the client holds (<see cref="Marker"/> and a number), so that "the value reached the page raw" is a
/// substring test and not a guess. Shared by <c>Curia.Client.Tests</c> and <c>Curia.Mcp.Tests</c>, as <see cref="HostileDigestValues"/> is.
/// </summary>
internal static class OwnWordsHostile
{
    /// <summary>The text no word of the client holds; each value that carries one carries it followed by a number of its own.</summary>
    internal const string Marker = "ZQMK";

    private static string U(int codePoint) => char.ConvertFromUtf32(codePoint);

    private static string Long(string marker) => new string('a', 4096) + marker;

    /// <summary>
    /// A value that is not one of <paramref name="known"/>, and not near it in a way that would be a different known one: a line break, a different case, a leading space, an escape sequence,
    /// a backtick, nothing at all and 4 KiB, each (but the empty one) carrying its marker. <paramref name="known"/>'s first word is the base the break and the space are made of.
    /// </summary>
    internal static List<(string Name, string Value)> NotOneOf(string baseWord) =>
    [
        ("trailing newline", baseWord + "\n" + Marker + "1"),
        ("upper-case first letter", char.ToUpperInvariant(baseWord[0]) + baseWord[1..] + Marker + "2"),
        ("leading space", " " + baseWord + Marker + "3"),
        ("trailing space", baseWord + " " + Marker + "4"),
        ("escape sequence", baseWord + U(0x1b) + "[31m" + Marker + "5"),
        ("clear screen", U(0x1b) + "[2J" + Marker + "6"),
        ("backtick", baseWord + "`" + Marker + "7"),
        ("line separator", baseWord + U(0x2028) + Marker + "8"),
        ("carriage return", baseWord + "\r" + Marker + "9"),
        ("right-to-left override", baseWord + U(0x202e) + Marker + "11"),
        ("next line", baseWord + U(0x85) + Marker + "12"),
        ("command substitution", baseWord + "$(x)" + Marker + "13"),
        ("double quote", baseWord + "\"" + Marker + "14"),
        ("a line imitating the client's sentence", baseWord + "\nNOT SENT: forged" + Marker + "15"),
        ("empty", string.Empty),
        ("4 KiB", Long(Marker + "10")),
    ];

    /// <summary>A value near one mebibyte (gate B, G6): a sink that cuts it, or a literal that is not whole, is red.</summary>
    internal static (string Name, string Value) OneMebibyte(string baseWord) => ("1 MiB", baseWord + new string('a', 1_048_000) + Marker + "16");

    /// <summary>The marker token a value carries (<see cref="Marker"/> and its number), or <see langword="null"/> for a value that has none.</summary>
    internal static string? MarkerOf(string value)
    {
        var at = value.IndexOf(Marker, StringComparison.Ordinal);
        if (at < 0) return null;
        var end = at + Marker.Length;
        while (end < value.Length && char.IsAsciiDigit(value[end])) end++;
        return value[at..end];
    }

    /// <summary>How many times <paramref name="part"/> occurs in <paramref name="text"/> (non-overlapping); 0 for an empty part.</summary>
    internal static int Occurrences(string text, string part)
    {
        if (part.Length == 0) return 0;
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    /// <summary>
    /// The one assertion of the probes: remove every occurrence of <see cref="DisplayLiteral.Of(string?)"/> of <paramref name="value"/> from <paramref name="output"/>; what remains holds
    /// neither the value's marker nor any raw control character, line or paragraph separator, escape or (unless <paramref name="allowBacktick"/>) backtick the value holds. A page that does not print
    /// the value at all passes unless <paramref name="mustAppearAsLiteral"/> says the literal has to be there (the count of the removed literals is then at least one). Returns the number removed.
    /// </summary>
    internal static int AssertOnlyAsLiteral(string output, string value, string label, bool mustAppearAsLiteral = false, bool allowBacktick = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(value);
        var literal = DisplayLiteral.Of(value);
        var removed = Occurrences(output, literal);
        if (mustAppearAsLiteral) Assert.True(removed > 0, $"{label}: the value does not appear as a display literal, so this check proves nothing about it; output: {Shorten(output)}");

        var remainder = output.Replace(literal, string.Empty, StringComparison.Ordinal);
        if (MarkerOf(value) is { } marker)
            Assert.False(remainder.Contains(marker, StringComparison.Ordinal), $"{label}: the value's marker {marker} is in the output outside a display literal: {Shorten(remainder)}");

        foreach (var c in value.Distinct())
            if (IsHostile(c, allowBacktick))
                Assert.False(remainder.Contains(c, StringComparison.Ordinal), $"{label}: the character U+{((int)c).ToString("X4", CultureInfo.InvariantCulture)} of the value is in the output outside a display literal: {Shorten(remainder)}");

        // Whole, not cut (G6): where the value appears in any quoted form, no fragment of its literal is left over once the whole literals are gone.
        if (literal.Length >= 10)
        {
            var fragment = literal[..Math.Min(16, literal.Length)];
            Assert.False(remainder.Contains(fragment, StringComparison.Ordinal), $"{label}: a fragment of the value's literal is in the output outside a whole literal (a sink that cuts the value): {Shorten(remainder)}");
        }

        return removed;
    }

    /// <summary>The same assertion, for an output that is the words of several members of a refusal (a type, a title and a detail): the literal of each is removed in turn.</summary>
    internal static void AssertEachOnlyAsLiteral(string output, string label, bool allowBacktick, params string[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var remainder = output;
        foreach (var value in values) remainder = remainder.Replace(DisplayLiteral.Of(value), string.Empty, StringComparison.Ordinal);
        foreach (var value in values)
            if (MarkerOf(value) is { } marker)
                Assert.False(remainder.Contains(marker, StringComparison.Ordinal), $"{label}: the marker {marker} is in the output outside a display literal: {Shorten(remainder)}");
        foreach (var c in string.Concat(values).Distinct())
        {
            if (IsHostile(c, allowBacktick)) Assert.False(remainder.Contains(c, StringComparison.Ordinal), $"{label}: the character U+{((int)c).ToString("X4", CultureInfo.InvariantCulture)} is in the output outside a display literal: {Shorten(remainder)}");
        }
    }

    private static bool IsHostile(char c, bool allowBacktick) =>
        (char.IsControl(c) && c is not ('\n' or '\r')) || c is '\u2028' or '\u2029' or '\u0085' || char.GetUnicodeCategory(c) == UnicodeCategory.Format || (c == '`' && !allowBacktick);

    internal static string Shorten(string text) => text.Length <= 240 ? text : text[..240] + "...";

    /// <summary>The 64 lower-case hex digits of a digest.</summary>
    internal const string Hex = HostileDigestValues.Hex;

    /// <summary>Digest values of the header of a kept act (probe 7): each is not of the published form <c>sha256:</c> and 64 lower-case hex digits.</summary>
    internal static List<(string Name, string Value)> HeaderDigests() =>
    [
        ("63 hex", "sha256:" + Hex[..63] + Marker + "21"),
        ("upper-case hex", "sha256:" + Hex.ToUpperInvariant()),
        ("digest then backtick", "sha256:" + Hex + "`" + Marker + "22"),
        ("no prefix", Hex),
        ("digest then newline", "sha256:" + Hex + "\n" + Marker + "23"),
        ("empty", string.Empty),
        ("prefix only", "sha256:"),
    ];

    /// <summary>File stems of a damaged kept file (probe 8): names a filesystem allows (no NUL, no slash), each hostile in its own way and none a published digest.</summary>
    internal static List<(string Name, string Stem)> Stems() =>
    [
        ("backtick", "a`" + Marker + "31"),
        ("space", "a b" + Marker + "32"),
        ("semicolon", "a;b" + Marker + "33"),
        ("command substitution", "$(x)" + Marker + "34"),
        ("line separator", "a" + U(0x2028) + "b" + Marker + "35"),
        ("upper-case hex", Hex.ToUpperInvariant()),
        ("63 hex", Hex[..63]),
        ("64 hex then marker", Hex + Marker + "36"),
    ];
}
