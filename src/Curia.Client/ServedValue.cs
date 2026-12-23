using System.Globalization;
using Curia.Canon.Json;
using Curia.Domain.Content;
using Curia.Domain.Screening;

namespace Curia.Client;

/// <summary>
/// Errata G143 (R10.136, second security read): a value the Forum served that this client did not compute and no checked signature covers is printed in the shape the store enforces for it,
/// or as a statement of its length and never as its bytes; a name the store gives no shape (an author, an owner, a key id) is capped at <see cref="NameCap"/> UTF-16 code units with the rest counted.
/// One definition of each shape and of the cap; a value that has its shape prints exactly as a display literal does, so an honest page does not change by a byte.
/// </summary>
public static class ServedValue
{
    /// <summary>The cap of a name on a frame whose signature is not verified, in UTF-16 code units.</summary>
    public const int NameCap = 80;

    /// <summary>The backstop on a whole signature-line detail, in UTF-16 code units.</summary>
    public const int DetailCap = 240;

    private static OwnText Statement(string what, int length) =>
        new(string.Create(CultureInfo.InvariantCulture, $"(not shown: not {what}; length {length})"));

    private static OwnText Literal(string value) => new(DisplayLiteral.Of(value));

    /// <summary>A post id or a parent, in the store's own shape (<see cref="Curia.Domain.Primitives.Boundary.PostId"/>: 26 bytes, a ULID that round-trips to the same text), so no sentence is a post id.</summary>
    public static OwnText PostId(string? value) =>
        value is not null && Curia.Domain.Primitives.Boundary.PostId.Parse(value).IsOk ? Literal(value) : Statement("a post id", value?.Length ?? 0);

    /// <summary>One of the seven wire kinds.</summary>
    public static OwnText Kind(string? value) =>
        value is not null && PostKinds.TryParse(value, out _) ? Literal(value) : Statement("a post kind", value?.Length ?? 0);

    /// <summary>A board R8.85's published classes accept: no separator, so no sentence is a board.</summary>
    public static OwnText Board(string? value) =>
        value is not null && Curia.Domain.Primitives.Boundary.BoardName.Parse(value, "board").IsOk && BoardRules.Classes(value).Count == 0
            ? Literal(value)
            : Statement("a board name", value?.Length ?? 0);

    /// <summary>An instant in the one grammar <see cref="ServedInstant"/> reads (errata G148: seconds, an optional fraction of one to seven digits and an offset, at most 33 ASCII characters); a general date parse would accept month names, day names and AM/PM.</summary>
    public static OwnText ServerTs(string? value) =>
        value is not null && ServedInstant.TryParse(value, out _)
            ? Literal(value)
            : Statement("a timestamp", value?.Length ?? 0);

    /// <summary>A digest in the wire's spelling: <c>sha256:</c> and 64 lowercase hex digits.</summary>
    public static OwnText Digest(string? value) =>
        value is { Length: 71 } && value.StartsWith("sha256:", StringComparison.Ordinal) && value[7..].All(c => char.IsAsciiHexDigitLower(c))
            ? Literal(value)
            : Statement("a sha256 digest", value?.Length ?? 0);

    /// <summary>One of the Domain's verification levels' wire names.</summary>
    public static OwnText Level(string? value) =>
        value is "V0" or "V1" or "V2" or "V-" ? Literal(value) : Statement("a verification level", value?.Length ?? 0);

    /// <summary>One of the statuses a key set's key has a word for (<see cref="KeyStatusWords"/>) (errata G143, gate B F6): the status on the key line is the Forum's word, so an honest page is unchanged (the word prints as the display literal the frame's handler wrote before) and anything else is its length.</summary>
    public static OwnText KeyStatus(string? value) =>
        KeyStatusWords.IsKnown(value) ? Literal(value!) : Statement("a key status", value?.Length ?? 0);

    /// <summary>One of the detector's closed list of risk categories.</summary>
    public static OwnText Category(string? value) =>
        value is not null && Enum.GetNames<RiskCategory>().Contains(value, StringComparer.Ordinal) ? Literal(value) : Statement("a risk category", value?.Length ?? 0);

    /// <summary>
    /// A name: whole where <paramref name="whole"/> (the signature is verified and the name is attested or copied by a reader), otherwise at most <see cref="NameCap"/> code units
    /// as a display literal followed by what was not shown.
    /// </summary>
    public static OwnText Name(string? value, bool whole)
    {
        if (value is null) return Literal(string.Empty);
        return whole || value.Length <= NameCap ? Literal(value) : new OwnText(Capped(value, NameCap));
    }

    /// <summary>
    /// <paramref name="value"/> cut to <paramref name="cap"/> code units (never inside a surrogate pair) and shown as a display literal, then <c>(characters not shown: n)</c>;
    /// a value within the cap is returned as a display literal alone.
    /// </summary>
    public static string Capped(string value, int cap)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length <= cap) return DisplayLiteral.Of(value);
        var keep = cap;
        if (char.IsHighSurrogate(value[keep - 1])) keep--;
        return DisplayLiteral.Of(value[..keep]) + string.Create(CultureInfo.InvariantCulture, $" (characters not shown: {value.Length - keep})");
    }

    /// <summary>Whether a kid is within the bytes a Forum admits one at (<see cref="Curia.Domain.Primitives.Boundary.Kid.MaxUtf8Bytes"/>).</summary>
    public static bool WithinKidBound(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return System.Text.Encoding.UTF8.GetByteCount(value) <= Curia.Domain.Primitives.Boundary.Kid.MaxUtf8Bytes;
    }

    /// <summary>A kid on a key page or a key act: whole as a display literal up to the bound, and beyond it cut to <see cref="NameCap"/> code units with the rest counted.</summary>
    public static OwnText Kid(string? value)
    {
        if (value is null) return Literal(string.Empty);
        if (WithinKidBound(value)) return Literal(value);

        var keep = NameCap;
        if (char.IsHighSurrogate(value[keep - 1])) keep--;
        return new OwnText(DisplayLiteral.Of(value[..keep]) + KeyLifecycleWords.KidBeyondBound(value.Length - keep));
    }

    /// <summary><see cref="Kid"/> without the quoting, for a row its own writer escapes.</summary>
    public static string KidBounded(string? value)
    {
        if (value is null) return string.Empty;
        if (WithinKidBound(value)) return value;

        var keep = NameCap;
        if (char.IsHighSurrogate(value[keep - 1])) keep--;
        return value[..keep] + KeyLifecycleWords.KidBeyondBound(value.Length - keep);
    }

    /// <summary>A value composed into a signature line's detail, at <see cref="NameCap"/> and without display-literal quoting (the detail is quoted whole by its writer).</summary>
    public static string Bounded(string? value)
    {
        if (value is null) return string.Empty;
        if (value.Length <= NameCap) return value;
        var keep = NameCap;
        if (char.IsHighSurrogate(value[keep - 1])) keep--;
        return value[..keep] + string.Create(CultureInfo.InvariantCulture, $" (characters not shown: {value.Length - keep})");
    }

    /// <summary>
    /// Errata G144 (R10.137, R11.165): another program's words that a line quotes (the independent verifier's stderr, lines already joined by one space): the first <see cref="DetailCap"/> UTF-16 code units as a display literal
    /// and, when there are more, one space and the count of the rest (the cut and the words of R10.136's whole-detail bound, <see cref="Capped"/>); within the cap, the display literal alone, exactly what a string printed before.
    /// </summary>
    public static OwnText Detail(string? value)
    {
        return new OwnText(Capped(value ?? string.Empty, DetailCap));
    }

    /// <summary>The statement that replaces text a line does not quote because no checked signature covers it: its length and nothing of its bytes (R10.137's output-withheld sentence).</summary>
    public static OwnText NotShown(int length) =>
        new(string.Create(CultureInfo.InvariantCulture, $"The verifier's own output is not shown here because this client did not verify the post ({length} characters not shown)."));

    /// <summary>A list of values, each in its own shape, joined by commas; a failing element is replaced by its statement and the others stay.</summary>
    public static OwnText List(IEnumerable<string> values, Func<string?, OwnText> shape) =>
        new(string.Join(", ", values.Select(v => shape(v).Text)));

    /// <summary>The line's clause for a served warning or marking caveat that is not the published text: counted, never quoted.</summary>
    public static OwnText Differs(OwnText what, string served)
    {
        ArgumentNullException.ThrowIfNull(served);
        return new(string.Create(CultureInfo.InvariantCulture, $"the Forum served a {what.Text} that is not the published text (not shown; length {served.Length})"));
    }

    /// <summary>The line's clause for a marking caveat the Forum served where the published text has none: counted, never quoted (one definition, read from the errata by the probes).</summary>
    public static OwnText DifferesWhereNone(string served)
    {
        ArgumentNullException.ThrowIfNull(served);
        return new(string.Create(CultureInfo.InvariantCulture, $"the Forum served a marking caveat where the published text has none (not shown; length {served.Length})"));
    }
}
