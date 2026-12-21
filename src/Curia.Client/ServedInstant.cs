using System.Globalization;

namespace Curia.Client;

/// <summary>
/// Errata G148 (R6.31 (rev. 2), R11.170): the one reader of a served instant that decides a verdict, an order or a printed line. It returns true exactly for
/// <c>YYYY-MM-DDThh:mm:ss</c>, an optional fraction of one to seven ASCII digits, and an offset (<c>Z</c>, <c>+hh:mm</c> or <c>-hh:mm</c>), in at most 33 characters and nothing else; the result carries its own offset and does not depend on the reader's time
/// zone or culture. No pattern is used (R10.69): a length cap before any character is read, a position-by-position shape check (the numeric and calendar ranges are <see cref="DateTimeOffset.TryParseExact(string, string[], IFormatProvider, DateTimeStyles, out DateTimeOffset)"/>'s,
/// each held by a probe row), <c>Z</c> rewritten to <c>+00:00</c> so that every format ends in <c>zzz</c> and no style is needed to give a string an offset, and <see cref="CultureInfo.InvariantCulture"/> because a culture's calendar
/// reads the year (the run: <c>th-TH</c> reads 2026 as 1483). Public because <c>Curia.Client.Cli</c> calls it and CS-5 allows <c>InternalsVisibleTo</c> only to the matching test assembly.
/// </summary>
public static class ServedInstant
{
    /// <summary>19 for the date and time, 1 for the dot, 7 for the fraction, 6 for <c>+hh:mm</c>.</summary>
    private const int MaxLength = 33;

    /// <summary>The shortest form: <c>YYYY-MM-DDThh:mm:ssZ</c>.</summary>
    private const int MinLength = 20;

    private static readonly string[] Formats =
    [
        "yyyy-MM-dd'T'HH:mm:sszzz",
        "yyyy-MM-dd'T'HH:mm:ss.fzzz",
        "yyyy-MM-dd'T'HH:mm:ss.ffzzz",
        "yyyy-MM-dd'T'HH:mm:ss.fffzzz",
        "yyyy-MM-dd'T'HH:mm:ss.ffffzzz",
        "yyyy-MM-dd'T'HH:mm:ss.fffffzzz",
        "yyyy-MM-dd'T'HH:mm:ss.ffffffzzz",
        "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz",
    ];

    /// <summary>Reads <paramref name="text"/> as a served instant; on false <paramref name="instant"/> is <c>default</c>.</summary>
    public static bool TryParse(string? text, out DateTimeOffset instant)
    {
        instant = default;
        if (text is null || text.Length < MinLength || text.Length > MaxLength) return false;
        if (!HasShape(text, out var normalized)) return false;

        return DateTimeOffset.TryParseExact(normalized, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out instant);
    }

    /// <summary>Positions, ASCII digits, separators and the offset's spelling; no numeric range. A final <c>Z</c> is returned as <c>+00:00</c>.</summary>
    private static bool HasShape(string text, out string normalized)
    {
        normalized = text;
        for (var i = 0; i < 19; i++)
        {
            var ok = i switch
            {
                4 or 7 => text[i] == '-',
                10 => text[i] == 'T',
                13 or 16 => text[i] == ':',
                _ => char.IsAsciiDigit(text[i]),
            };
            if (!ok) return false;
        }

        var at = 19;
        if (text[at] == '.')
        {
            at++;
            var digits = 0;
            while (at < text.Length && char.IsAsciiDigit(text[at]))
            {
                at++;
                digits++;
            }

            if (digits is < 1 or > 7) return false;
        }

        if (at >= text.Length) return false;

        if (text[at] == 'Z')
        {
            if (at != text.Length - 1) return false;
            normalized = string.Concat(text.AsSpan(0, at), "+00:00");
            return true;
        }

        return text.Length - at == 6
            && (text[at] == '+' || text[at] == '-')
            && char.IsAsciiDigit(text[at + 1])
            && char.IsAsciiDigit(text[at + 2])
            && text[at + 3] == ':'
            && char.IsAsciiDigit(text[at + 4])
            && char.IsAsciiDigit(text[at + 5]);
    }
}
