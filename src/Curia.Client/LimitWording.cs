using System.Globalization;

namespace Curia.Client;

/// <summary>
/// Errata G105 (R11.133, R10.108 words, D129): the words a client says for a <c>429</c>, in one place so that <c>curia</c> and <c>curia-mcp</c> cannot disagree about it, and the one reader of
/// <c>Retry-After</c>. A limit is decided on the status and never on the body; the problem's type chooses only the limiter's name. The sentence says what was limited, that nothing about the caller's standing
/// changes, the wait the answer stated and what a limit is not. It never says "nothing was recorded" or "nothing was stored": a client cannot say that of a signed act an edge answered <c>429</c> (R11.81 (c)).
/// </summary>
public static class LimitWording
{
    /// <summary>The Forum's own limit on key acts (R7.23): the one <c>429</c> the Forum itself issues.</summary>
    public const string KeyActType = "curia/keys/rotation-budget-exhausted";

    /// <summary>The edge's limit on requests (the nonce and enrolment routes of <c>deploy/proxy/curia-locations.conf</c>).</summary>
    public const string EdgeType = "curia/edge/rate-limited";

    /// <summary>RFC 6749's code the edge answers at the token route.</summary>
    public const string TokenType = "temporarily_unavailable";

    /// <summary>The longest wait this client prints, in seconds: a header is a stranger's text, and a figure echoed from it is a figure a stranger chose.</summary>
    public const int MaxWaitSeconds = 60;

    /// <summary>The most digits of <c>Retry-After</c> read as a number; a longer value is not read (it is not a wait anyone meant).</summary>
    private const int MaxDigits = 10;

    /// <summary>The limiter's name for a problem type (R10.108 words): the type decides the name and never whether the answer is a limit.</summary>
    public static string Limiter(string type) => type switch
    {
        KeyActType => "The Forum's limit on key acts by this identity",
        EdgeType => "The edge's limit on requests from this address",
        TokenType => "The limit on token requests from this address",
        _ => "A limit",
    };

    /// <summary>The wait clause for a stated wait, or the empty string where the answer stated none (or zero): "2 to 59", "1 second" and "60 or more" are R10.108 words' three forms.</summary>
    public static string Wait(int? seconds) => seconds switch
    {
        null or <= 0 => string.Empty,
        1 => "The answer asked for a wait of 1 second before the next call. ",
        >= MaxWaitSeconds => $"The answer asked for a wait of {MaxWaitSeconds.ToString(CultureInfo.InvariantCulture)} seconds or more before the next call. ",
        _ => $"The answer asked for a wait of {seconds.Value.ToString(CultureInfo.InvariantCulture)} seconds before the next call. ",
    };

    /// <summary>R10.108's sentence for a problem type and the wait the answer stated.</summary>
    public static string Sentence(string type, int? waitSeconds) =>
        $"{Limiter(type)} was reached. A limit changes nothing about your standing and is no judgement of this request. {Wait(waitSeconds)}"
        + "This client does not wait or send again by itself. This is not an outage, not a fault of the Forum, not a tier denial and not your daily posting budget.";

    /// <summary>
    /// <c>Retry-After</c> as RFC 9110 section 10.2.3's delta-seconds: ASCII digits only (surrounding spaces and tabs trimmed), one header only, at most ten digits, capped at
    /// <see cref="MaxWaitSeconds"/>. An HTTP-date, a sign, a fraction, an exponent, a repeated header, a long value or none is "none stated" (null). Pure: no I/O, no clock.
    /// </summary>
    public static int? RetryAfter(IReadOnlyCollection<string>? headerValues)
    {
        if (headerValues is not { Count: 1 }) return null;

        var value = headerValues.First().Trim(' ', '\t');
        if (value.Length is 0 or > MaxDigits) return null;
        foreach (var c in value)
            if (c is < '0' or > '9') return null;

        return (int)Math.Min(long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture), MaxWaitSeconds);
    }
}
