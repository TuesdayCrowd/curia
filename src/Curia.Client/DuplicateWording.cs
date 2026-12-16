using System.Collections.Immutable;
using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// What a duplicate refusal's page says of itself beyond the thread it shows (errata G135, R10.128 words, part b; register item C-5), in one place: <c>curia</c> and <c>curia-mcp</c> print these three lines from here and
/// from nowhere else. The page already knew each fact and left the reader to run <c>curia budget</c> and <c>curia thread</c> to find them.
///
/// <para><b>Recorded.</b> The refusal is of a write the Forum refused before it stored anything and before it counted a posting slot (<see cref="Refusal.NothingRecordedClause"/>, R11.81 (c), reused and not restated).
/// <b>Accepted.</b> From the Forum's served <c>accepted</c> flags on the document's own list of answers: the accepted one by id, or, where none of those read is accepted and an answer could not be read, <c>NOT STATED</c>
/// (the accepted one may be among the answers this client could not read: never a guess), or, where every served answer was read, none. <b>The other verb.</b> A comment adds to the thread without asking the
/// question again; the Forum's mechanism is stated, not advice against the override (R8.20).</para>
/// </summary>
public static class DuplicateWording
{
    /// <summary>R10.128 words: the line that says the call recorded nothing and used no posting slot. The first clause is <see cref="Refusal.NothingRecordedClause"/>'s own.</summary>
    public static readonly string Recorded = Refusal.NothingRecordedClause[..^1] + ", and no posting slot was used.";

    /// <summary>R10.128 words: the accepted line where an answer read is accepted, <c>&lt;id&gt;</c> its post id.</summary>
    public const string AcceptedOne = "<id> is the answer the thread's asker accepted (the Forum's word as of this read)";

    /// <summary>R10.128 words: the accepted line where none of the answers read is accepted and every served answer was read, <c>&lt;n&gt;</c> their number.</summary>
    public const string AcceptedNone = "none of the answers read is accepted (<n> read; the Forum's word as of this read)";

    /// <summary>R10.128 words: the accepted line where none read is accepted and <c>&lt;u&gt;</c> answers could not be read.</summary>
    public const string AcceptedNotStated = "NOT STATED: <u> answer(s) this client could not read may include the accepted one";

    /// <summary>R10.128 words: the line that names the verb that adds to the thread, <c>&lt;command&gt;</c> the client's own command for it.</summary>
    public const string AddTemplate = "to add to that thread without asking again, comment on it: <command>";

    /// <summary>The accepted line for <paramref name="duplicate"/>, from the Forum's served flags; the id is a display literal.</summary>
    public static OwnText Accepted(DuplicateRefusalDocument duplicate)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        if (duplicate.Answers.FirstOrDefault(a => a.Accepted) is { } accepted)
            return new OwnText(AcceptedOne.Replace("<id>", DisplayLiteral.Of(accepted.PostId), StringComparison.Ordinal));
        if (duplicate.UnreadableAnswers > 0)
            return new OwnText(AcceptedNotStated.Replace("<u>", duplicate.UnreadableAnswers.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        return new OwnText(AcceptedNone.Replace("<n>", duplicate.Answers.Length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    /// <summary>The add line with <paramref name="command"/> (the client's own command for a comment on the canonical post) filled in.</summary>
    public static OwnText Add(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new OwnText(AddTemplate.Replace("<command>", command, StringComparison.Ordinal));
    }

    /// <summary>The adapter's command for a comment on <paramref name="postId"/>: the tool name and the id as a display literal (a tool call, not a shell command).</summary>
    public static string ToolComment(string postId) => $"curia_comment with parentPostId {DisplayLiteral.Of(postId)}";
}
