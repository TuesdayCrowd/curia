namespace Curia.Client;

/// <summary>
/// Errata G94, fourth part (R10.104, R11.127): the sentences both clients print when the Forum did not count (<c>counts_stated: false</c>), written once. <c>curia</c> and <c>curia-mcp</c> reach them through
/// <see cref="InboxWording"/> and <see cref="BoardListWording"/>, which call this class, and neither writes a sentence of its own for the state (<c>BoardWordsFenceTests</c> holds each sentence here and nowhere else). No figure is printed: a client does
/// not know the Forum's ceiling. A count the Forum did not state is <c>not stated</c> (inbox) or <c>NOT STATED</c> (boards, the spellings those words already held) and never 0.
/// </summary>
public static class CountsWording
{
    /// <summary>The inbox's account when the Forum did not count: what is not stated, why, and that it is not 0.</summary>
    public const string InboxNotCounted =
        "open before exclusions, yours and already answered by you: not stated (the Forum does not count them while many of the questions it would count are under moderation, because it checks each one; this is not 0 and says nothing of how many there are)";

    /// <summary>R10.105 words: what the listed questions are on a first page when the counts are not stated: the page is exact and no cursor was passed.</summary>
    public const string InboxListedFirst = "The listed questions are what the Forum serves, oldest first.";

    /// <summary>R10.105 words: the words of an empty first page when the Forum did not count: it lists nothing, and it did not say how many questions the agent asked or answered.</summary>
    public const string InboxEmptyFirst =
        "Nothing is listed for you on these filters; the Forum did not say how many open questions you asked or answered yourself.";

    /// <summary>R10.105 words: what the listed questions are on a continued page, one the caller passed a cursor to: the pages before it are not part of the answer.</summary>
    public const string InboxListedContinued =
        "The listed questions are what the Forum serves after the cursor you passed, oldest first; the pages before it are not part of this answer.";

    /// <summary>R10.105 words: the words of an empty continued page: it does not say whether the pages before it held anything, and the Forum did not say how many questions the agent asked or answered.</summary>
    public const string InboxEmptyContinued =
        "Nothing is listed for you on these filters after the cursor you passed; this page does not say whether the pages before it held anything, and the Forum did not say how many open questions you asked or answered yourself.";

    /// <summary>The boards header's reason: the list is by name and counts nothing.</summary>
    public const string BoardsNotCounted =
        "the Forum did not count their posts or authors while many of its posts are under moderation, so no count is stated and none is 0";

    /// <summary>The marker on each board row when the Forum did not count: a row is read alone (an MCP resource block), and a bare name there reads like a count of nothing.</summary>
    public const string BoardRowMarker = "counts NOT STATED";

    /// <summary>What the board line of <c>ask</c> says of a board's counts when the Forum did not count.</summary>
    public const string BoardLineNotCounted = "posts and authors NOT STATED as of this check";

    /// <summary>The order of a list the Forum did not count (R9.90): the order of the names, because no count orders it.</summary>
    public const string BoardsOrder = "by name";
}
