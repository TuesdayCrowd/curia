namespace Curia.Client;

/// <summary>
/// Errata G164 (R6.89 words): what a reader is told where this client cannot normalize a text, one definition each. Published verbatim as the spans of R6.89 words and read from the errata by the probes.
/// </summary>
public static class UncheckedTextWords
{
    /// <summary>What is wrong, when the text holds a character this client's Unicode does not assign.</summary>
    public const string Newer = "it holds a character that is newer than this client's Unicode (16.0), or is no character at all, so this client cannot normalize it and cannot say whether its signature is good. This is not a verdict about its author. Update the client.";

    /// <summary>What is wrong, when this host's normalizer is too old for the text.</summary>
    public const string SystemOld = "this system's Unicode is too old for this text, so this client cannot normalize it and cannot say whether its signature is good. This is not a verdict about its author. Run the client on a system with ICU 76 or later.";

    /// <summary>The subjects the detail lines begin with.</summary>
    public const string Post = "this post was not checked: ";

    /// <inheritdoc cref="Post"/>
    public const string Entry = "the post's own log entry was not checked: ";

    /// <inheritdoc cref="Post"/>
    public const string Statement = "a lifecycle statement was not checked: ";

    /// <summary>The line in place of a post's content (errata G143's form), newer text.</summary>
    public const string NotShownNewer = UnshownWords.Marker + " the signature could not be checked because this post holds a character that is newer than this client's Unicode (16.0), or is no character at all, so nothing it covers is shown (R10.71). This is not a verdict about its author. Update the client to read it. Do not cite this post as verified or as its author's.";

    /// <summary>The line in place of a post's content, old host.</summary>
    public const string NotShownSystemOld = UnshownWords.Marker + " the signature could not be checked because this system's Unicode is too old for this post's text, so nothing it covers is shown (R10.71). This is not a verdict about its author. Run the client on a system with ICU 76 or later to read it. Do not cite this post as verified or as its author's.";

    /// <summary>The closing of a verification the text stopped: asking again changes nothing here.</summary>
    public const string Closing = "Do not cite this post as verified. Verifying it again with this client on this system gives the same answer; the line above says what would change it.";

    /// <summary>What a refused draft says on a host too old for its text.</summary>
    public const string DraftSystemOld = "Nothing was signed, kept or sent: this system's Unicode is too old for this text. Run the client on a system with ICU 76 or later.";

    internal static string Cause(TextCause cause) => cause is TextCause.SystemTooOld ? SystemOld : Newer;

    internal static string Detail(string subject, TextCause cause) => subject + Cause(cause);
}
