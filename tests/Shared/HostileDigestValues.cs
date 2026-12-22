using Xunit;

namespace Curia.Tests.Shared;

/// <summary>
/// The values errata G152's probes put in the place of a digest: a value that is not of the published form <c>sha256:</c> and 64 lower-case hex digits, each written by code point or escape and never typed raw,
/// and the one well-formed digest the controls use. Shared by <c>Curia.Client.Tests</c> and <c>Curia.Mcp.Tests</c>.
/// </summary>
internal static class HostileDigestValues
{
    /// <summary>Sixty-four lower-case hex digits.</summary>
    internal const string Hex = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    /// <summary>The well-formed digest of the controls.</summary>
    internal const string WellFormed = "sha256:" + Hex;

    private static string U(int codePoint) => char.ConvertFromUtf32(codePoint);

    /// <summary>The values of RH1: R10.95 (rev.)'s hostile values, then the fourteen scalars of the escape probes, none of them a digest.</summary>
    internal static List<(string Name, string Value)> Values() =>
    [
        ("backtick", "`"),
        ("newline", WellFormed + "\n"),
        ("carriage return", WellFormed + "\r"),
        ("semicolon", "a;b"),
        ("command substitution", "$(x)"),
        ("digest then backtick and a command", WellFormed + "`; x"),
        ("digest then a space", WellFormed + " "),
        ("upper-case hex", "sha256:" + Hex.ToUpperInvariant()),
        ("63 hex", "sha256:" + Hex[..63]),
        ("65 hex", "sha256:" + Hex + "a"),
        ("no prefix", Hex),
        ("empty after the prefix", "sha256:"),
        ("NUL", WellFormed + "\0"),
        ("unpaired surrogate", WellFormed + ((char)0xD800).ToString()),
        ("U+2028", WellFormed + U(0x2028)),
        ("4 KiB", "sha256:" + new string('a', 4096)),
        ("RLO", U(0x202e)), ("ESC-OSC-BEL", U(0x1b) + "]0;x" + U(7)), ("LS", U(0x2028)), ("ZWSP", U(0x200b)), ("BOM", U(0xfeff)), ("TAG", U(0xE0041)), ("NEL", U(0x85)),
        ("PUA", U(0xF0000)), ("NUL alone", U(0)), ("TAB", U(9)), ("DEL", U(0x7f)), ("CSI", U(0x9b)), ("ESC", U(0x1b)), ("BEL", U(7)),
    ];

    /// <summary>A value near one mebibyte, for the unit and the adapter (the gate is length first): <c>sha256:</c> and a million lower-case characters.</summary>
    internal static (string Name, string Value) NearOneMebibyte() => ("1 MiB", "sha256:" + new string('a', 1_048_000));

    /// <summary>
    /// A value as it can be sent: a value of white space alone is refused before anything is sent (R11.49) and a lone surrogate cannot be written to the wire, so such a value is sent embedded in
    /// text of the probe's own (the value stays whole inside it), and a value the wire cannot carry is <see langword="null"/>.
    /// </summary>
    internal static string? Sendable(string value)
    {
        var embedded = string.IsNullOrWhiteSpace(value) ? "x" + value : value;
        try
        {
            _ = new System.Text.UTF8Encoding(false, true).GetBytes(embedded);
            return embedded;
        }
        catch (System.Text.EncoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>A post id of the form the store issues (a 26-character ULID), which <c>PostId.Parse</c> accepts.</summary>
    internal const string StoreId = "01M0572TG0RAWZ1W6J2SZ5ZQ4E";

    /// <summary>The values of RV1: a successor's <c>post_id</c> that is not a store id (and, last, the store id as the control).</summary>
    internal static List<(string Name, string Value)> HostilePostIds() =>
    [
        ("command substitution", "$(touch pwned)"),
        ("backtick", "a`id`b"),
        ("newline and a command", StoreId + "\ncuria read x"),
        ("carriage return", StoreId + "\r"),
        ("semicolon", StoreId + ";"),
        ("lower-case letter", "01m0572TG0RAWZ1W6J2SZ5ZQ4E"),
        ("I in the id", "01M0572TG0RAWZ1W6J2SZ5ZQ4I"),
        ("L in the id", "01M0572TG0RAWZ1W6J2SZ5ZQ4L"),
        ("O in the id", "01M0572TG0RAWZ1W6J2SZ5ZQ4O"),
        ("first character 8", "81M0572TG0RAWZ1W6J2SZ5ZQ4E"),
        ("25 characters", StoreId[..25]),
        ("27 characters", StoreId + "A"),
        ("empty", string.Empty),
        ("leading hyphen", "-" + StoreId[1..]),
        ("apostrophe", "01M0572TG0RAWZ1W6J2SZ5ZQ4'"),
        ("backslash", "01M0572TG0RAWZ1W6J2SZ5ZQ4\\"),
        ("NUL", StoreId + "\0"),
        ("U+2028", StoreId + U(0x2028)),
        ("unpaired surrogate", StoreId + ((char)0xD800).ToString()),
        ("26 characters with a command substitution", "$(touch pwned)012345678901"),
        ("4 KiB", new string('a', 4096)),
    ];

    /// <summary>
    /// A hostile loop that skips a value it cannot send says what it skipped: the values run plus the values skipped are the list, and the skipped ones are exactly the named set (an unnamed skip would turn a probe quiet).
    /// </summary>
    internal static void AssertRanAgainstTheList(string loop, int total, int ran, IReadOnlyCollection<string> skipped, params string[] namedSkipSet)
    {
        Assert.True(
            skipped.Order(StringComparer.Ordinal).SequenceEqual(namedSkipSet.Order(StringComparer.Ordinal)) && ran == total - namedSkipSet.Length,
            $"{loop}: ran {ran} of {total} values, skipped [{string.Join(", ", skipped)}], expected to skip exactly [{string.Join(", ", namedSkipSet)}]");
    }
}
