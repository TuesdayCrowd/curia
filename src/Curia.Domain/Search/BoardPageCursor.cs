using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Curia.Domain.Primitives;

namespace Curia.Domain.Search;

/// <summary>
/// R9.86 (errata G92): the cursor of <c>GET /v1/boards/{board}/posts</c>, <c>p&lt;bound&gt;:&lt;after&gt;:&lt;binding&gt;</c> in canonical numerals and base64. <c>bound</c> is the newest event the first page's snapshot saw: it
/// fixes which posts are candidates (<c>seq &lt;= bound</c>) and nothing else. <c>after</c> is the <c>seq</c> of the last post the page rendered, a keyset and not an offset. <c>binding</c> is sixteen lowercase
/// hexadecimal digits of a digest of the board name as stored, and of nothing else: a keyset position means the same under any page size, so the limit is no member of it.
/// </summary>
public sealed record BoardPageCursor(long CorpusBound, long After, string Binding)
{
    /// <summary>The problem type of a cursor this route did not mint.</summary>
    public const string MalformedType = "curia/boards/cursor-malformed";

    /// <summary>The problem type of a well-formed cursor minted for another board.</summary>
    public const string QueryMismatchType = "curia/boards/cursor-query-mismatch";

    /// <summary>The binding of <paramref name="board"/> as written: the first eight bytes of the SHA-256 of a label and its UTF-8 bytes, in lower-case hexadecimal.</summary>
    public static string BindingOf(string board)
    {
        ArgumentNullException.ThrowIfNull(board);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes("board-page\n" + board));
        return Convert.ToHexStringLower(digest.AsSpan(0, 8));
    }

    /// <summary>The published form: <c>p&lt;bound&gt;:&lt;after&gt;:&lt;binding&gt;</c>, base64 of its ASCII bytes.</summary>
    public string Encode() => Convert.ToBase64String(Encoding.ASCII.GetBytes(
        string.Create(CultureInfo.InvariantCulture, $"p{CorpusBound}:{After}:{Binding}")));

    /// <summary>
    /// Absent (<see langword="null"/> success) or a cursor. Exactly <c>p&lt;bound&gt;:&lt;after&gt;:&lt;binding&gt;</c> in canonical numerals under base64, the binding sixteen lower-case hexadecimal digits, and
    /// <c>after</c> no greater than <c>bound</c>; anything else, another route's cursor included, is malformed, echoing nothing of it. A bound beyond the log's newest event is the route's to refuse: it knows the log.
    /// </summary>
    public static Result<BoardPageCursor?> Decode(string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded)) return Result<BoardPageCursor?>.Ok(null);

        try
        {
            var text = Encoding.ASCII.GetString(Convert.FromBase64String(encoded));

            var fields = text.Split(':');
            if (fields.Length != 3 || fields[0].Length < 2 || fields[0][0] != 'p' || !IsCanonicalNumeral(fields[0][1..]) || !IsCanonicalNumeral(fields[1]) || !IsBinding(fields[2]))
                return Malformed();

            if (!long.TryParse(fields[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var bound)
                || !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var after)
                || after > bound)
                return Malformed();

            // Re-encoding must give back what was sent: base64 has more than one spelling of the same bytes (a stripped pad, a stray bit), and a cursor has one.
            var cursor = new BoardPageCursor(bound, after, fields[2]);
            return string.Equals(cursor.Encode(), encoded, StringComparison.Ordinal) ? Result<BoardPageCursor?>.Ok(cursor) : Malformed();
        }
        catch (FormatException)
        {
            return Malformed();
        }
    }

    /// <summary>The refusal a cursor this route did not mint gets, and the route's own for a bound beyond the log: the same words, nothing echoed.</summary>
    public static Error MalformedError() => new(
        MalformedType,
        "The `cursor` member is not a cursor this route minted",
        "Omit it to start the board from its first page, or send back a cursor from a previous page of this board unaltered.");

    /// <summary>The refusal for a cursor that is well formed and belongs to another board: it names no value and not which board.</summary>
    public static Error QueryMismatch() => new(
        QueryMismatchType,
        "The `cursor` member belongs to a different board than this request",
        "A cursor is valid only on the board whose page produced it. Send it back to that board unaltered (the limit may differ), or omit it to start this board from its first page.");

    private static bool IsCanonicalNumeral(string text) =>
        text.Length > 0 && text.All(char.IsAsciiDigit) && (text.Length == 1 || text[0] != '0');

    private static bool IsBinding(string text) =>
        text.Length == 16 && text.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private static Result<BoardPageCursor?> Malformed() => Result<BoardPageCursor?>.Fail(MalformedError());
}
