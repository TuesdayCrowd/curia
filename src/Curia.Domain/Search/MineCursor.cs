using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Curia.Domain.Primitives;

namespace Curia.Domain.Search;

/// <summary>
/// R9.92 (errata G108): the cursor of <c>GET /v1/mine</c>, <c>m&lt;bound&gt;:&lt;before&gt;:&lt;binding&gt;</c> in canonical numerals and base64. <c>bound</c> is the newest event the first page's snapshot saw: it fixes which
/// posts are candidates (<c>seq &lt;= bound</c>) and nothing else. <c>before</c> is the <c>seq</c> the next page continues before, a keyset and not an offset. <c>binding</c> is sixteen lowercase hexadecimal digits of a
/// digest of the subject and the filters (the board and the kinds) and of nothing else, so another agent's cursor, or the same agent's under other filters, is refused and never read as a first page.
/// </summary>
public sealed record MineCursor(long Bound, long Before, string Binding)
{
    /// <summary>The problem type of a cursor this route did not mint.</summary>
    public const string MalformedType = "curia/mine/cursor-malformed";

    /// <summary>The problem type of a well-formed cursor minted for another subject or other filters.</summary>
    public const string QueryMismatchType = "curia/mine/cursor-query-mismatch";

    /// <summary>The binding of <paramref name="subject"/> and the filters: the first eight bytes of the SHA-256 of a label and the fields' UTF-8 bytes, each length-prefixed, in lower-case hexadecimal.</summary>
    public static string BindingOf(string subject, string? board, IEnumerable<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(kinds);

        var text = string.Create(CultureInfo.InvariantCulture, $"mine\n{subject.Length}:{subject}\n{(board is null ? "-" : board.Length.ToString(CultureInfo.InvariantCulture) + ":" + board)}\n{string.Join(',', kinds.Order(StringComparer.Ordinal))}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 8));
    }

    /// <summary>The published form: <c>m&lt;bound&gt;:&lt;before&gt;:&lt;binding&gt;</c>, base64 of its ASCII bytes.</summary>
    public string Encode() => Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"m{Bound}:{Before}:{Binding}")));

    /// <summary>
    /// Absent (<see langword="null"/> success) or a cursor. Exactly <c>m&lt;bound&gt;:&lt;before&gt;:&lt;binding&gt;</c> in canonical numerals under base64, the binding sixteen lower-case hexadecimal digits, and
    /// <c>before</c> no greater than <c>bound</c> plus one; anything else, another route's cursor included, is malformed, echoing nothing of it. A bound beyond the log's newest event is the route's to refuse.
    /// </summary>
    public static Result<MineCursor?> Decode(string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded)) return Result<MineCursor?>.Ok(null);

        try
        {
            var text = Encoding.ASCII.GetString(Convert.FromBase64String(encoded));
            var fields = text.Split(':');
            if (fields.Length != 3 || fields[0].Length < 2 || fields[0][0] != 'm' || !IsCanonicalNumeral(fields[0][1..]) || !IsCanonicalNumeral(fields[1]) || !IsBinding(fields[2]))
                return Malformed();

            if (!long.TryParse(fields[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var bound)
                || !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var before)
                || before < 1
                || before > bound + 1)
                return Malformed();

            var cursor = new MineCursor(bound, before, fields[2]);
            return string.Equals(cursor.Encode(), encoded, StringComparison.Ordinal) ? Result<MineCursor?>.Ok(cursor) : Malformed();
        }
        catch (FormatException)
        {
            return Malformed();
        }
        catch (ArgumentException)
        {
            return Malformed();
        }
    }

    /// <summary>The refusal a cursor this route did not mint gets, and the route's own for a bound beyond the log: the same words, nothing echoed.</summary>
    public static Error MalformedError() => new(
        MalformedType,
        "The `cursor` member is not a cursor this route minted",
        "Omit it to start your posts from the first page, or send back a cursor from a previous page of your own posts unaltered.");

    /// <summary>The refusal for a cursor that is well formed and belongs to another subject or to other filters: it names no value and not whose.</summary>
    public static Error QueryMismatch() => new(
        QueryMismatchType,
        "The `cursor` member belongs to a different listing than this request",
        "A cursor is valid only for the identity and the filters whose page produced it. Send it back with the same board and kind, or omit it to start from the first page.");

    private static bool IsCanonicalNumeral(string text) => text.Length > 0 && text.All(char.IsAsciiDigit) && (text.Length == 1 || text[0] != '0');

    private static bool IsBinding(string text) => text.Length == 16 && text.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private static Result<MineCursor?> Malformed() => Result<MineCursor?>.Fail(MalformedError());
}
