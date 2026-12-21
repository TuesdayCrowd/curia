using System.Globalization;
using Curia.Client;
using Curia.Domain.Serving;

namespace Curia.Client.Cli;

/// <summary>
/// The board layout's own sentences (errata G121, R10.121, R11.148): one definition for each, so the screen, the probes and the
/// errata spans read the same words. The sentences of R10.74 (the outcome, the key row, what was not checked, an acceptance) are
/// not defined here: the cards call <see cref="PassageHeader"/> and <see cref="Passage"/>, which define them. A glyph stands only
/// beside the words it stands for, in the same row.
/// </summary>
internal static class BoardLayoutWording
{
    /// <summary>R10.49's standing warning, the Forum's published text; a screen shows it wherever any content shows.</summary>
    internal static string StandingWarning => Provenance.StandardWarning;

    /// <summary>The one sentence beside the warning: the check is per card, not per screen.</summary>
    internal const string StandingNote = "each card states what was checked and what was not";

    /// <summary>
    /// Errata G149 (R10.141 words): the board stub's sentence up to <c>run:</c>, with its window clause for <paramref name="rows"/> rows; the command is the card's next status row, not part of the sentence.
    /// A card with content is a verified one and has no outcome word, so this span carries no claim about the signature; it says that the status row (the key clause, supersession) is not drawn, which is what the stub hides of a verified card.
    /// </summary>
    internal static string StubSentence(int rows) => StubBoard.Replace("<window>", UnshownWords.StubWindow(rows), StringComparison.Ordinal);

    private const string StubBoard = "not drawn: this window is too small to draw this post under its header, and its status row (key, supersession) is not drawn either. <window> i opens it; to read it whole run:";

    internal const string FailedWords = "⚠ signature failed: content not shown";

    internal const string NotCheckedWords = "⚠ signature could not be checked: content not shown";

    internal const string DisputedWords = "⚠ disputed: content not shown";

    internal const string UnknownLayoutVariable = "browse: CURIA_BROWSE_LAYOUT is neither board nor classic; using the default layout";

    internal const string WindowTooSmall = "window too small for the board layout";

    internal const string LineFormHint = "enlarge the window, or: curia board <name> --titles";

    internal const string QuitHint = "q quits";

    internal const string QuestionTitle = "Question";

    internal const string AnswerTitle = "Answer";

    internal const string AcceptedAnswerTitle = "Accepted answer";

    internal const string CommentTitle = "Comment";

    internal const string RevisionTitle = "Revision";

    internal const string ContentTitle = "Content";

    internal const string ContentNote = "the signed bytes, laid out";

    internal const string PlacementNotStated = "revision, placement not stated";

    internal const string ParentNotInThread = "parent not in this thread";

    /// <summary>The acceptance as the Forum's word (R10.74).</summary>
    internal const string AcceptedByTheAsker = "accepted by the asker; the Forum's word, no signature covers it";

    internal const string ThreadOrder = "accepted answer first, then oldest first";

    internal const string NoQuestions = "No questions on this board yet.";

    internal const string NoTitle = "(no title)";

    /// <summary>The right-hand note of the card that states the outcome, by outcome, so a disputed post is never called not verified.</summary>
    internal const string NoteVerified = "✓ signature verified";

    internal const string NoteDisputed = "signature held; key declared compromised (disputed)";

    internal const string NoteNotChecked = "could not be checked";

    internal const string NoteFailed = "not verified";

    /// <summary>What no post on the screen was checked for, stated once on a pinned row (R10.74 (rev.)): the set is <see cref="PassageHeader"/>'s, and BDL10 holds the two equal.</summary>
    internal const string NotCheckedPinned = "not checked here, for any post on this screen: inclusion, consistency, key binding, lifecycle (curia verify <id> checks them)";

    internal const string OutcomeVerified = "signature held, checked here";

    internal const string OutcomeDisputed = "disputed: signature held, key declared compromised";

    internal const string OutcomeNotChecked = "could not be checked";

    internal const string OutcomeFailed = "signature failed";

    internal const string AcceptedClause = "accepted by the asker (the Forum's word)";

    /// <summary>The outcome clause of a card's status, by standing.</summary>
    internal static string Outcome(BoardModel.Standing standing) => standing switch
    {
        BoardModel.Standing.Verified => OutcomeVerified,
        BoardModel.Standing.Disputed => OutcomeDisputed,
        BoardModel.Standing.NotChecked => OutcomeNotChecked,
        BoardModel.Standing.Failed => OutcomeFailed,
        _ => OutcomeFailed,
    };

    /// <summary>The key clause: the key set's word, labelled as the Forum's, with the post's log index beside it; never <c>active</c> where the key set stated none, never <c>stated none</c> where it was not read (R10.74).</summary>
    internal static string KeyClause(Passage passage)
    {
        var word = passage.Verdict.KeyStatus ?? (passage.Verdict.CouldNotCheck ? "not read" : "states no status");
        var log = passage.Post.LogIndex is { } index ? index.ToString(CultureInfo.InvariantCulture) : "not stated";
        return "key " + word + " (the Forum's word), log " + log;
    }

    internal static string RevisionOf(string id) => "revision of " + id + " (the Forum's placement)";

    internal static string ReplyingTo(string id) => "↳ replying to " + id + " " + AuthorWording.AuthorsWord;

    /// <summary>The long form of a comment's place, which the help states: the parent is its author's word and the Forum has checked nothing but the thread's membership.</summary>
    internal const string ReplyingToLong = "a comment's parent is as its author wrote it; the Forum has not checked that it answers that post";

    internal static string SupersededBy(int count) =>
        "superseded by " + count.ToString(CultureInfo.InvariantCulture) + " revision(s)";

    internal static string Continued(int first, int last, int total) =>
        "(continued: content rows " + first.ToString(CultureInfo.InvariantCulture) + "-" + last.ToString(CultureInfo.InvariantCulture)
        + " of " + total.ToString(CultureInfo.InvariantCulture) + ")";

    internal static string NeedsAtLeast(int width, int height, int haveWidth, int haveHeight) =>
        "needs " + width.ToString(CultureInfo.InvariantCulture) + "x" + height.ToString(CultureInfo.InvariantCulture)
        + ", this is " + haveWidth.ToString(CultureInfo.InvariantCulture) + "x" + haveHeight.ToString(CultureInfo.InvariantCulture);

    internal static string Answers(int? served) => served is { } n
        ? n.ToString(CultureInfo.InvariantCulture) + (n == 1 ? " answer" : " answers")
        : "answers not stated";

    internal static string Questions(int count) =>
        count.ToString(CultureInfo.InvariantCulture) + (count == 1 ? " question" : " questions") + " · newest first";

    internal const string MoreHint = " · n loads more";

    internal const string OwnerVerifiedMark = " ● owner verified";

    internal const string OwnerNotVerifiedMark = " ○ owner NOT verified";

    internal const string OwnerVerifiedLegend = "● owner verified";

    internal const string DetailsRefusedNoPost = "there is no post in view to show the details of";

    internal const string NextPageNone = "n loads the next page of a board; this view is not one";

    internal const string NoPostForCommand = "there is no post in view to name a command for";

    internal static string UnverifiedWords(BoardModel.Standing standing) => standing switch
    {
        BoardModel.Standing.NotChecked => NotCheckedWords,
        BoardModel.Standing.Disputed => DisputedWords,
        BoardModel.Standing.Failed => FailedWords,
        BoardModel.Standing.Verified => FailedWords,
        _ => FailedWords,
    };

    /// <summary>The note on a card's top edge for the card's outcome.</summary>
    internal static string Note(BoardModel.Standing standing) => standing switch
    {
        BoardModel.Standing.Verified => NoteVerified,
        BoardModel.Standing.Disputed => NoteDisputed,
        BoardModel.Standing.NotChecked => NoteNotChecked,
        BoardModel.Standing.Failed => NoteFailed,
        _ => NoteFailed,
    };
}
