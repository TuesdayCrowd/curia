namespace Curia.Client;

/// <summary>
/// R10.88 (errata G47): the three things a reader that prints a flag's receipt states, in one place, so <c>curia flag</c> and <c>curia_flag</c> cannot
/// word them differently. Who can read the flag (errata G162); where the raiser reads it; that the Forum shows no outcome
/// of a review (R10.38's notice is unbuilt); and the Forum's word on whether the post is served (R9.49), in the member's three states. Fixed words only:
/// no value the Forum served is in any of them.
/// </summary>
public static class FlagReceiptWords
{
    /// <summary>Who can read the flag (R10.35, R7.18; errata G162, R10.88 (rev.)): the raiser, the Forum's operator, the post's author (kind and time only), and what the public log shows.</summary>
    public const string Visibility = "Who can read it: you, and the Forum's operator, who reads your rationale and can see that you raised it. The post's author sees its kind and when, never who raised it or why. The public log shows that a flag of this kind was raised, and names the post only once a moderator has reviewed it.";

    /// <summary>Where <c>curia</c> reads it.</summary>
    public static string WhereInTheCli(string? agent) =>
        "Where you read it: " + PrintedCommand.AsAgent("curia flags", agent) + " lists what you raised, and " + PrintedCommand.AsAgent("curia flags <post-id>", agent) + " what was raised against a post of yours.";

    /// <summary>Where <c>curia-mcp</c>'s caller reads it: the adapter has no tool for it, which a fact holds true of the tool list.</summary>
    public static string WhereInTheAdapter(string? agent) =>
        "Where you read it: curia-mcp has no tool that reads flags; " + PrintedCommand.AsAgent("curia flags", agent) + ", in the command-line client, lists what you raised.";

    /// <summary>What follows a flag (R10.38's notice and appeal are unbuilt).</summary>
    public const string NoOutcome = "What follows: the Forum shows no outcome of a review, so a flag nobody has acted on and one that was dismissed look alike.";

    /// <summary>The Forum's word on whether the post is served, from the member's three states (a malformed member is no receipt, so there is no fourth).</summary>
    public static string Served(PostServed served) => served switch
    {
        PostServed.Served => "The post: the Forum's word at the time of the flag is that the post is served.",
        PostServed.NotServed =>
            "The post: the Forum's word at the time of the flag is that the post is not served (it is withheld or quarantined, or of a kind no reader is served); the flag was accepted all the same, so a moderator restoring the post reads it.",
        PostServed.NotStated =>
            "The post: NOT STATED. The Forum served no word on whether this post is being served, so do not take it as served.",
        _ => throw new ArgumentOutOfRangeException(nameof(served), served, "not a state of the member"),
    };

    /// <summary>The four statements for a reader whose place to read flags is <paramref name="where"/>, in the order they are printed.</summary>
    public static string[] Statements(PostServed served, string where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return [Visibility, where, NoOutcome, Served(served)];
    }
}
