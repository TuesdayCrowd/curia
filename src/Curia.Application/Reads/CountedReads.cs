using System.Text;

namespace Curia.Application.Reads;

/// <summary>
/// Errata G94, fourth part (R9.89, R9.90): the one figure past which a read that counts does not, and the one order the list of boards takes without its counts.
/// </summary>
public static class CountedReads
{
    /// <summary>
    /// The most named docs a request may have to decide for its counts to be stated: the unresolved questions its filters select that a moderation record names, for the inbox, and the discussion docs under its <c>board</c> filter that a
    /// record names, for the list of boards (a twin of a named post included). One constant, passed to the docs clauses on the request and read by nothing else (R9.89): no statement, no client and no document carries the figure as a literal.
    /// </summary>
    public const int NamedDocCountCeiling = 24;

    /// <summary>
    /// Code-point order, the order of the UTF-8 bytes of a name and of Postgres's <c>COLLATE "C"</c> in a UTF8 database (R9.90). It is not <see cref="string.CompareOrdinal(string, string)"/> (UTF-16 code units), which puts a supplementary
    /// character before U+E000 to U+FFFF; the stated order (R9.58) keeps ordinal order, and this one is the not-stated mode's. A name holds no unpaired surrogate (R11.34).
    /// </summary>
    public static int CompareCodePoints(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        var left = a.EnumerateRunes().GetEnumerator();
        var right = b.EnumerateRunes().GetEnumerator();
        while (true)
        {
            var more = left.MoveNext();
            if (more != right.MoveNext()) return more ? 1 : -1;
            if (!more) return 0;
            var order = left.Current.Value.CompareTo(right.Current.Value);
            if (order != 0) return order;
        }
    }

    /// <summary>The UTF-8 bytes of a name, the form a name cursor carries.</summary>
    public static byte[] NameBytes(string name) => new UTF8Encoding(false, true).GetBytes(name);
}
