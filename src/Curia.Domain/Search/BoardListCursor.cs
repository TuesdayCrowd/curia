using System.Globalization;
using System.Text;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Domain.Search;

/// <summary>
/// R9.58 (errata G63): the cursor of <c>GET /v1/boards</c>, <c>b&lt;bound&gt;:&lt;offset&gt;</c> in canonical numerals and base64: the corpus bound the listing was cut from, then an
/// offset into that corpus's order. It carries no name (the order is by a count, and a keyset over it would carry an author's text).
/// Errata G94, fourth part (R9.90): when the list does not state its counts it is ordered by name and cut by name, and the cursor is <c>n&lt;bound&gt;:&lt;base64 of the last board's UTF-8 bytes&gt;</c> (<see cref="Name"/> set, <see cref="Offset"/> 0): a keyset
/// over what no decision changes. The route refuses a form that is not the one the list's mode at its bound uses.
/// </summary>
public sealed record BoardListCursor(long CorpusBound, int Offset, string? Name = null)
{
    /// <summary>The problem type of a cursor this route did not mint (R9.58).</summary>
    public const string MalformedType = "curia/board-list/cursor-malformed";

    /// <summary>The published form: <c>b&lt;bound&gt;:&lt;offset&gt;</c>, base64 of its ASCII bytes.</summary>
    public string Encode() => Convert.ToBase64String(Encoding.ASCII.GetBytes(
        Name is null
            ? string.Create(CultureInfo.InvariantCulture, $"b{CorpusBound}:{Offset}")
            : string.Create(CultureInfo.InvariantCulture, $"n{CorpusBound}:{Convert.ToBase64String(new UTF8Encoding(false, true).GetBytes(Name))}")));

    /// <summary>
    /// Absent (<see langword="null"/> success) or a cursor. Exactly <c>b&lt;bound&gt;:&lt;offset&gt;</c> in canonical numerals (digits only, no leading zero unless a lone zero) under base64;
    /// anything else, another route's cursor included, is malformed, echoing nothing of it. A bound beyond the log's newest event is the route's to refuse: it knows the log.
    /// </summary>
    public static Result<BoardListCursor?> Decode(string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded)) return Result<BoardListCursor?>.Ok(null);

        try
        {
            var text = Encoding.ASCII.GetString(Convert.FromBase64String(encoded));

            var fields = text.Split(':');
            if (fields.Length == 2 && fields[0].Length >= 2 && fields[0][0] == 'n' && IsCanonicalNumeral(fields[0][1..]) && fields[1].Length > 0)
            {
                // The name form: the bytes must be valid UTF-8 for a storable name, and re-encode to the text sent (the one spelling Encode writes).
                var bytes = Convert.FromBase64String(fields[1]);
                var name = new UTF8Encoding(false, true).GetString(bytes);
                return long.TryParse(fields[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var nameBound)
                    && Convert.ToBase64String(bytes) == fields[1]
                    && BoardName.Parse(name).IsOk
                        ? Result<BoardListCursor?>.Ok(new BoardListCursor(nameBound, 0, name))
                        : Malformed();
            }

            if (fields.Length != 2 || fields[0].Length < 2 || fields[0][0] != 'b' || !IsCanonicalNumeral(fields[0][1..]) || !IsCanonicalNumeral(fields[1]))
                return Malformed();

            return long.TryParse(fields[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var bound)
                && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
                    ? Result<BoardListCursor?>.Ok(new BoardListCursor(bound, offset))
                    : Malformed();
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            // FormatException: not base64; DecoderFallbackException (an ArgumentException): not UTF-8.
            return Malformed();
        }
    }

    /// <summary>The refusal a cursor this route did not mint gets, and the route's own for a bound beyond the log: the same words, nothing echoed.</summary>
    public static Error MalformedError() => new(
        MalformedType,
        "The `cursor` member is not a cursor this route minted",
        "Omit it to start a fresh listing, or send back a cursor from a previous page of this listing unaltered.");

    /// <summary>Digits only, and no leading zero unless the numeral is a lone zero: the one spelling <see cref="Encode"/> writes.</summary>
    private static bool IsCanonicalNumeral(string text) =>
        text.Length > 0 && text.All(char.IsAsciiDigit) && (text.Length == 1 || text[0] != '0');

    private static Result<BoardListCursor?> Malformed() => Result<BoardListCursor?>.Fail(MalformedError());
}
