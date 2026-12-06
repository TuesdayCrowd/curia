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

    /// <summary>
    /// The wait clause (R10.108 words): the stated wait where the answer stated one, otherwise "stated no wait" with the one thing the client can say without inventing a figure (Amendment 2, ruling 4): a few minutes, or for the Forum's
    /// own key-act budget that it is counted over a rolling 24 hours (R7.23, R10.109). A stated wait of zero is no wait asked for and reads as none stated.
    /// </summary>
    public static string Wait(int? seconds, string type = "") => seconds switch
    {
        null or <= 0 => string.Equals(type, KeyActType, StringComparison.Ordinal)
            ? "The answer stated no wait; a rotation budget is counted over the trailing 24 hours (a rolling window, not a calendar day). "
            : "The answer stated no wait; try again in a few minutes. ",
        1 => "The answer asked for a wait of 1 second before the next call. ",
        >= MaxWaitSeconds => $"The answer asked for a wait of {MaxWaitSeconds.ToString(CultureInfo.InvariantCulture)} seconds or more before the next call. ",
        _ => $"The answer asked for a wait of {seconds.Value.ToString(CultureInfo.InvariantCulture)} seconds before the next call. ",
    };

    /// <summary>
    /// What the client did, in words (Amendment 2, ruling 1): decided from the call the client made and never from the answer's body. No act signed and nothing kept; a signed act kept, which a limit does not say the Forum recorded
    /// (and which, because R11.81 (c) and ASA51 keep "nothing was recorded" out of a kept act's page, does not use that phrase); or a key act the client dropped, which tells the agent to read <c>curia keys</c> (R11.100).
    /// </summary>
    public static string Recording(LimitCall call) => call switch
    {
        LimitCall.KeptAct => "The act was signed and kept; the answer to its send was a limit, which refuses a request before it is processed, so this answer does not say the Forum recorded it. ",
        LimitCall.KeyAct => "The key act was not made: this profile kept no act and no key, and a limit refuses a request before it is processed, so the Forum recorded nothing of it. "
            + "To see what the Forum holds for this identity, run curia keys. ",
        LimitCall.NoSign => "No act was signed and nothing was kept. ",
        _ => throw new ArgumentOutOfRangeException(nameof(call), call, "Not a call a limit can answer"),
    };

    /// <summary>
    /// What to do when the limit repeats (R10.109 words (rev.)): chosen by whether the answer stated a wait, so the page never points at a wait it did not name and never holds a figure. A wait of zero is none stated, as in <see cref="Wait"/>.
    /// </summary>
    public static string Repeat(int? waitSeconds) => waitSeconds is > 0
        ? "If the limit repeats after that wait, wait longer than that wait, and do not sign again. "
        : "If the limit repeats, wait longer than you did the first time, and do not sign again. ";

    /// <summary>The address clause: said of the two limits that count an address (the edge's and the token route's), and of no other.</summary>
    public static string Address(string type) => type is EdgeType or TokenType
        ? "The limit counts requests from this address, which other agents may share, so it may be another agent's. "
        : string.Empty;

    /// <summary>The resend clause, for a signed act kept: the tool and its argument as the tool's schema states them (a probe reads the schema), for the agent whose page this is.</summary>
    public static string Resend(LimitCall call) => call == LimitCall.KeptAct
        ? "In curia-mcp the resend is curia_resend, which takes the act's digest as its argument digest. "
        : string.Empty;

    /// <summary><c>curia</c>'s exit clause for a limit (R10.109 words (rev.)): printed by the CLI after its page, and by no other reader.</summary>
    public const string ExitClause = "Exit 10 means a limit answered; it is not a fault of the Forum or of the request.";

    /// <summary>R10.108's sentence for a problem type, the call the client made and the wait the answer stated.</summary>
    public static string Sentence(string type, int? waitSeconds, LimitCall call = LimitCall.NoSign) =>
        $"{Limiter(type)} was reached. A limit changes nothing about your standing and is no judgement of this request. {Recording(call)}{Wait(waitSeconds, type)}{Repeat(waitSeconds)}{Address(type)}{Resend(call)}"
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

/// <summary>What the client did when the limit answered (errata G105, Amendment 2): set by the session from the call it made, never read from the answer.</summary>
public enum LimitCall
{
    /// <summary>A call that signed no act and kept nothing: a read, a token or nonce fetch, an enrolment.</summary>
    NoSign,

    /// <summary>A signed act this host keeps; the act line and its resend follow the page.</summary>
    KeptAct,

    /// <summary>A rotation or retirement the client dropped with its generated key, because a <c>429</c> is a definite answer to the key-act table (R11.99).</summary>
    KeyAct,
}
