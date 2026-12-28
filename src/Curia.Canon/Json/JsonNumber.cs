using System.Globalization;

namespace Curia.Canon.Json;

/// <summary>
/// ECMAScript <c>Number::toString</c>, required by RFC 8785 §3.2.2.2. Implements the
/// specification's own digit-layout algorithm (ECMA-262 §6.1.6.1.20) directly, rather
/// than leaning on .NET's built-in fixed/exponential formatting, whose layout diverges
/// from ECMAScript's at several boundaries:
///
///   - "F0" prints a double's *exact binary expansion* in decimal, not the shortest
///     round-trip digit string, so it is only correct for round magnitudes
///     (e.g. 123456789012345680000.0 printed with "F0" gives ...683968, the exact
///     binary value, where ECMAScript's shortest form is ...680000).
///   - .NET's own fixed-vs-exponential threshold for small magnitudes is around 1e-5;
///     ECMAScript's is exactly n &lt;= -6 (roughly 1e-6), one order of magnitude off, so
///     values like 1e-5 and 1e-6 land on the wrong side of .NET's threshold even though
///     1e-7 happens to agree by coincidence.
///
/// The digits come from <see cref="ShortestDigitsAndExponent"/>, which checks that what it returns reads back as the
/// same double (R6.90, errata G166). .NET's "R" format was relied on for that and is not enough: on .NET 10 it prints
/// 2^-25 and 2^-958 with 16 digits that read back as another number.
/// </summary>
public static class JsonNumber
{
    /// <summary>Every double reads back from its nearest decimal of this many significant digits.</summary>
    private const int MaxSignificantDigits = 17;

    public static string Serialize(double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "JSON has no text for a non-finite number; every reader refuses one first.");
        if (value == 0) return "0";                       // ECMAScript renders -0 as "0"

        var negative = value < 0;
        var (digits, n) = ShortestDigitsAndExponent(Math.Abs(value));
        var formatted = Layout(digits, n);
        return negative ? "-" + formatted : formatted;
    }

    /// <summary>
    /// The shortest significant digits (no trailing zeros) that read back as <paramref name="absValue"/>, and the
    /// decimal exponent <c>n</c> such that <c>value == 0.&lt;digits&gt; * 10^n</c>.
    ///
    /// <para>For each length from 1 to 17, the nearest decimal of that length is tried first ("E" rounds the exact
    /// value, ties to even). At a power of two the gap below is half the gap above, so the nearest can lie below the
    /// value and not read back while its neighbour above does; that neighbour is the only other candidate.</para>
    /// </summary>
    private static (string Digits, int N) ShortestDigitsAndExponent(double absValue)
    {
        for (var length = 1; length <= MaxSignificantDigits; length++)
        {
            var text = absValue.ToString("E" + (length - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            var e = text.IndexOf('E', StringComparison.Ordinal);
            var nearest = long.Parse(text[..e].Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
            var scale = int.Parse(text[(e + 1)..], CultureInfo.InvariantCulture) - (length - 1);

            foreach (var candidate in (ReadOnlySpan<long>)[nearest, nearest + 1])
            {
                var digits = candidate.ToString(CultureInfo.InvariantCulture);
                if (double.Parse($"{digits}E{scale.ToString(CultureInfo.InvariantCulture)}", CultureInfo.InvariantCulture) == absValue)
                    return (digits.TrimEnd('0'), digits.Length + scale);
            }
        }

        throw new InvalidOperationException("17 significant digits always read back as the same double.");
    }

    /// <summary>ECMA-262 Number::toString digit layout, §6.1.6.1.20 steps 6-16.</summary>
    private static string Layout(string digits, int n)
    {
        var k = digits.Length;

        if (k <= n && n <= 21)
            return digits + new string('0', n - k);

        if (0 < n && n <= 21)
            return digits[..n] + "." + digits[n..];

        if (-6 < n && n <= 0)
            return "0." + new string('0', -n) + digits;

        var exponent = n - 1;
        var sign = exponent >= 0 ? "+" : "-";
        var exponentDigits = Math.Abs(exponent).ToString(CultureInfo.InvariantCulture);
        var exponentSuffix = $"e{sign}{exponentDigits}";

        return k == 1
            ? digits + exponentSuffix
            : digits[..1] + "." + digits[1..] + exponentSuffix;
    }
}
