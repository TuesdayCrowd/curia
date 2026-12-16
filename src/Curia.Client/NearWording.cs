using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// R10.129 words (errata G136): the receipt line of a question and of a finding about the near-duplicate check (R8.101), in each state the Forum can have left it in, from this one definition. <c>curia</c> and
/// <c>curia-mcp</c> print it from here in a first send's receipt and in a resend's, and from nowhere else. It names the near post by its id and states the Forum's measure beside the line it was measured against; it
/// names no title and no text (R10.63: a stranger's words are read behind the thread's envelope, by the command the line names). Every value the Forum served is a display literal.
///
/// <para>A line that says nothing is not a line that says none: <see cref="None"/> says what the check covers and does not (<see cref="ModelWording.DuplicateCheckSentence"/>, reused and not restated), a check that did
/// not run is <see cref="NotRun"/>, and a Forum that said nothing is <see cref="NotStated"/>.</para>
/// </summary>
public static class NearWording
{
    /// <summary>The lead of the annotated line; <c>&lt;id&gt;</c>, <c>&lt;kind&gt;</c>, <c>&lt;cosine&gt;</c>, <c>&lt;line&gt;</c>, <c>&lt;model&gt;</c> and <c>&lt;read&gt;</c> are the post, the receipt's kind, the two measures, the model and the client's own command.</summary>
    public const string AnnotatedTemplate =
        "near_duplicate annotated   <id> is near this <kind> by the Forum's measure: cosine <cosine> bp, at or above its <line> bp line (<model>); a measure is not a finding that the two ask the same thing, and this receipt does not say what that post asks: read it before relying on your own (<read>)";

    /// <summary>The none line; <c>&lt;kind&gt;</c>, <c>&lt;line&gt;</c> and <c>&lt;model&gt;</c> as above. It is followed by <see cref="ModelWording.DuplicateCheckSentence"/>.</summary>
    public const string NoneTemplate =
        "near_duplicate none   no <kind> on this board reached <line> bp of this one (<model>); this is not a statement that nothing like it was asked.";

    /// <summary>The not-run line; <c>&lt;kind&gt;</c> and <c>&lt;model&gt;</c> as above.</summary>
    public const string NotRunTemplate =
        "near_duplicate NOT RUN   the Forum did not run the near-duplicate check for this <kind> (<model>: the model has no measured row, or the text has no features); nothing is said of whether a near post exists";

    /// <summary>The line of a receipt that carried no member.</summary>
    public const string NotStated =
        "near_duplicate NOT STATED   the Forum's receipt did not say what the near-duplicate check found";

    /// <summary>The command <c>curia</c> names for reading a post's thread: a shell word where the id is one, otherwise the plain direction.</summary>
    public static string CliRead(string postId)
    {
        ArgumentNullException.ThrowIfNull(postId);
        return ShellWord.TryOf(postId, out var word) ? $"curia thread {word}" : "read the thread of the post named by its id; that id is not one a command can carry";
    }

    /// <summary>The call <c>curia-mcp</c> names for reading a post's thread: the tool and the id as a display literal (a tool call, not a shell command).</summary>
    public static string ToolRead(string postId)
    {
        ArgumentNullException.ThrowIfNull(postId);
        return $"curia_read with postId {DisplayLiteral.Of(postId)}";
    }

    /// <summary>
    /// The receipt line for <paramref name="near"/> of a post of <paramref name="kind"/> (the wire's spelling: <c>question</c> or <c>finding</c>). <paramref name="read"/> is the client's own command for reading a post's thread
    /// (<see cref="CliRead"/> or <see cref="ToolRead"/>); it is called only for an annotated state. <see langword="null"/> is a receipt with no member: <see cref="NotStated"/>.
    /// </summary>
    public static string Line(NearDuplicateReceipt? near, string kind, Func<string, string> read)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(read);
        if (near is null) return NotStated;

        var model = DisplayLiteral.Of(near.Model);
        return near.State switch
        {
            NearDuplicateState.Annotated => AnnotatedTemplate
                .Replace("<id>", DisplayLiteral.Of(near.PostId ?? string.Empty), StringComparison.Ordinal)
                .Replace("<kind>", kind, StringComparison.Ordinal)
                .Replace("<cosine>", Number(near.CosineBp), StringComparison.Ordinal)
                .Replace("<line>", Number(near.AnnotateCosineBp), StringComparison.Ordinal)
                .Replace("<model>", model, StringComparison.Ordinal)
                .Replace("<read>", read(near.PostId ?? string.Empty), StringComparison.Ordinal),
            NearDuplicateState.None => NoneTemplate
                .Replace("<kind>", kind, StringComparison.Ordinal)
                .Replace("<line>", Number(near.AnnotateCosineBp), StringComparison.Ordinal)
                .Replace("<model>", model, StringComparison.Ordinal)
                + " " + ModelWording.DuplicateCheckSentence,
            NearDuplicateState.NotRun => NotRunTemplate
                .Replace("<kind>", kind, StringComparison.Ordinal)
                .Replace("<model>", model, StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(near), near.State, "A near-duplicate state this client does not word."),
        };
    }

    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "NOT STATED";
}
