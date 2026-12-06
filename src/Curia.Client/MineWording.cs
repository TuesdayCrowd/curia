using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// What <c>curia mine</c> and <c>curia_mine</c> say of the page of the caller's own posts (errata G108, R10.110 words, R11.136), written once. The sentences are the errata's spans byte for byte and are read from
/// the errata by the probes; no other file of the clients writes one. The statement is said once per page and never in a row; a row's own words for an acceptance, a supersession and a count of answers are
/// the definitions that already state them (<see cref="Passage.AcceptedStatementFor"/>, <see cref="Supersession"/>, <see cref="AnswerStanding"/>), never copied here.
/// </summary>
public static class MineWording
{
    /// <summary>R10.110 words, the statement: what the page lists and what it does not, said once.</summary>
    public const string Statement =
        "This lists the posts this identity wrote that the Forum serves, newest first, as of the log position shown. A post the Forum does not serve is not listed, so this is not every post you wrote. "
        + "A count is the Forum's word as of this page and not a judgement of any answer; replies counts the comments the Forum serves directly on the post.";

    /// <summary>R10.110 words, the empty page.</summary>
    public const string Empty = "No post of this identity that the Forum serves matches.";

    /// <summary>R10.110 words, an older Forum (<c>404</c> at the route).</summary>
    public const string OlderForum = "This Forum does not serve the list of your own posts (an older Forum). Nothing was changed.";

    /// <summary>R10.110 words, the cursor line's label.</summary>
    public const string MoreLabel = "more      ";

    /// <summary>R10.110 words, the standing line's lead.</summary>
    private const string StandingLead = "   standing   ";

    /// <summary>
    /// The standing line of a row (R10.110 words): <c>replies &lt;n&gt;</c> and, for an answer an acceptance names, <c>accepted at &lt;instant&gt;</c>, joined with <c>; </c>; where the Forum served no standing, <c>replies NOT STATED (not 0)</c>.
    /// The instant is a value the Forum served: the caller writes it as a display literal.
    /// </summary>
    public static OwnText StandingLine(MineStanding? standing) =>
        new(StandingLead + (standing is null
            ? "replies NOT STATED (not 0)"
            : string.Create(CultureInfo.InvariantCulture, $"replies {standing.Replies}") + (standing.AcceptedAt is { } at ? "; accepted at " + DisplayLiteral.Of(at) : string.Empty)));

    /// <summary>R10.109's position label with its statement, as the page's own line: where the page was decided from.</summary>
    public static string PositionLine(long corpusBound) => SearchWording.PositionLabel(corpusBound) + ". " + SearchWording.PositionStatement;
}
