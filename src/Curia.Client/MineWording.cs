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
        "This lists the posts this identity wrote that the Forum serves, newest first, as of the log position shown. It lists questions, answers, comments and findings; a revision is listed only when the kind asked for is revision, and a revision named by \"superseded by\" is by the same author as the post it replaces. "
        + "A post the Forum does not serve is not listed, so this is not every post you wrote. A count is the Forum's word as of this page and not a judgement of any answer; comments on this post counts the comments the Forum serves directly on the post and is not a count of answers. "
        + "An acceptance names the answer it was made on and not any later revision of it.";

    /// <summary>R10.110 words, the empty page.</summary>
    public const string Empty = "No post of this identity that the Forum serves matches.";

    /// <summary>R10.110 words, an older Forum (<c>404</c> at the route).</summary>
    public const string OlderForum = "This Forum does not serve the list of your own posts (an older Forum). Nothing was changed. Meanwhile curia search --author <your agent id> (curia_search with author) lists your questions, answers and revisions; the full page waits on the Forum being upgraded.";

    /// <summary>
    /// Whether <paramref name="refusal"/> is an older Forum's answer to the route (errata G113, R11.140): a <c>404</c> of the not-found kind, which both clients meet with <see cref="OlderForum"/> before the refusal's own words.
    /// One test for both, so <c>curia mine</c> and <c>curia_mine</c> cannot disagree about which refusal is an older Forum.
    /// </summary>
    public static bool IsOlderForum(Refusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.Status == 404 && refusal.Kind == RefusalKind.NotFound;
    }

    /// <summary>R10.110 words, the cursor line's label.</summary>
    public const string MoreLabel = "more      ";

    /// <summary>R10.110 words, the standing line's lead.</summary>
    private const string StandingLead = "   standing   ";

    /// <summary>
    /// The standing line of a row (R10.110 words): <c>replies &lt;n&gt;</c> and, for an answer an acceptance names, <c>accepted at &lt;instant&gt;</c>, joined with <c>; </c>; where the Forum served no standing, <c>replies NOT STATED (not 0)</c>.
    /// The instant is a value the Forum served: the caller writes it as a display literal.
    /// </summary>
    public static OwnText StandingLine(MineStanding? standing, ProvenancePost post, string readCommand)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(readCommand);
        return new(StandingLead + (standing is null
            ? "comments on this post NOT STATED (not 0)"
            : string.Create(CultureInfo.InvariantCulture, $"comments on this post {standing.Replies}") + AnswersOnQuestion(standing, post.Kind) + (standing.AcceptedAt is { } at ? "; accepted at " + DisplayLiteral.Of(at) : string.Empty))
            + ThreadPointer(post.Kind, post.Parent, readCommand));
    }

    /// <summary>
    /// The count an answer's row carries of the answers its question has (errata G133): <see cref="AnswersOnQuestionWords"/> with the number, this answer included, so that a rival exists where it is 2 or more; where the Forum served none
    /// (an older Forum) it says <see cref="AnswersOnQuestionNotStated"/> and never 0. A post of another kind carries none. Where the Forum served no standing at all the line says <c>comments on this post NOT STATED (not 0)</c> alone.
    /// </summary>
    private static string AnswersOnQuestion(MineStanding standing, string kind) =>
        !string.Equals(kind, "answer", StringComparison.Ordinal)
            ? string.Empty
            : "; " + (standing.AnswersOnQuestion is { } n ? AnswersOnQuestionWords.Replace("<n>", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) : AnswersOnQuestionNotStated);

    /// <summary>The count's words (errata G133): the Forum's own sentence, with the number filled in; the count is of the answers the Forum serves to the question, this one included.</summary>
    public const string AnswersOnQuestionWords = "answers on the question <n> (this one included)";

    /// <summary>Where the Forum served no count for an answer (errata G133): said, never read as 0.</summary>
    public const string AnswersOnQuestionNotStated = "answers on the question NOT STATED (not 0)";

    /// <summary>
    /// The pointer an answer's row carries to the thread its question holds (errata G130, the thread pointer): the count above is of comments, so where the other answers are is said. A post of another kind carries none; an answer
    /// whose parent the Forum served is pointed at that id, written as a display literal (the parent is the author's word, R9.48, and the thread read is the check).
    /// </summary>
    private static string ThreadPointer(string kind, string? parent, string readCommand)
    {
        if (!string.Equals(kind, "answer", StringComparison.Ordinal) || parent is not { Length: > 0 }) return string.Empty;

        // R10.125 (rev.): the thread is named only for a parent that is a post id of the store's form, on the command line (a shell word, `curia thread '<id>'`) and on the tool (`curia_read "<id>"`, a tool call no shell reads);
        // any other value gets one sentence, with the value as a capped display literal and no command or tool call.
        if (!Supersession.TryPostIdWord(parent, out var word))
            return "; others' answers are in the thread of the post " + ServedValue.Capped(parent, ServedValue.NameCap) + " " + AuthorWording.AuthorsWord + ", which is not a post id of the form this Forum issues, so no command is printed for it";

        var id = readCommand.StartsWith("curia ", StringComparison.Ordinal) ? word.ToString() : DisplayLiteral.Of(parent);
        return "; " + ThreadPointerWords.Replace("<command>", readCommand, StringComparison.Ordinal).Replace("<id>", id, StringComparison.Ordinal);
    }

    /// <summary>The thread pointer's words (errata G130): the Forum's own sentence, with the reader's command and the question's id filled in.</summary>
    public const string ThreadPointerWords = "others' answers are in the thread: <command> <id> " + AuthorWording.AuthorsWord;

    /// <summary>R10.109's position label with its statement, as the page's own line: where the page was decided from.</summary>
    public static string PositionLine(long corpusBound) => SearchWording.PositionLabel(corpusBound) + ". " + SearchWording.PositionStatement;
}
