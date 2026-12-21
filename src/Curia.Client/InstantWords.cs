namespace Curia.Client;

/// <summary>
/// Errata G148 (R6.31 words): the sentences a key window that cannot be evaluated prints on a signature line, once. The errata's <c>R6.31 words</c> paragraph publishes the same four spans and the probes (<c>InstantWordsTests</c>) read them from it; no other file spells these
/// words. The words say what the client could not do, that nothing was decided, and that the same bytes give the same result on every machine; they accuse no one and say nothing of the key's validity, and they do not say a retry will not help (a Forum that serves other bytes can
/// change the result). Every value the Forum served is cut by <see cref="ServedValue.Bounded"/>, and a value that is not a string is never printed.
/// </summary>
internal static class InstantWords
{
    /// <summary>The key declares a window and the post's <c>server_ts</c> is not an instant this client can read.</summary>
    internal const string InstantTitle = "The key declares a validity window and this client could not read the post's server_ts as an instant with an offset, so the key's validity at that instant could not be evaluated. Nothing failed and nothing was verified, and the same bytes give the same result on every machine.";

    /// <summary>The key declares a bound this client cannot read, whatever the post's <c>server_ts</c>.</summary>
    internal const string BoundTitle = "The key declares a validity bound that this client could not read as an instant with an offset, so the key's validity at the post's server_ts could not be evaluated. Nothing failed and nothing was verified, and the same bytes give the same result on every machine.";

    /// <summary>The detail under <see cref="InstantTitle"/>: the key and its window, and the post's <c>server_ts</c> (absent where null or empty, otherwise between single quotes). A null bound is <c>(unbounded)</c>.</summary>
    internal static string InstantDetail(string kid, string? from, string? until, string? served) =>
        $"kid={ServedValue.Bounded(kid)} is valid from {ServedValue.Bounded(from ?? "(unbounded)")} to {ServedValue.Bounded(until ?? "(unbounded)")}, and the post's server_ts is "
        + (string.IsNullOrEmpty(served) ? "absent" : $"'{ServedValue.Bounded(served)}'");

    /// <summary>
    /// The detail under <see cref="BoundTitle"/>: the key, the member and what it was served as: <c>a member that is not a string</c> (<paramref name="notAString"/>; the value is never printed, an object may be a megabyte),
    /// <c>an empty string</c>, or the text between single quotes.
    /// </summary>
    internal static string BoundDetail(string kid, string member, string? text, bool notAString) =>
        $"kid={ServedValue.Bounded(kid)} declares {member} as "
        + (notAString ? "a member that is not a string" : string.IsNullOrEmpty(text) ? "an empty string" : $"'{ServedValue.Bounded(text)}'");

    /// <summary>
    /// The key line for a logged key whose window this client could not read (the log route of <c>ActaCheck</c>): Failed, because the log's record is the Forum's own, and said so without the could-not-be-checked title, which
    /// would say "Nothing failed" under a Failed line. <paramref name="quotedAuthor"/> is the author the log records, already quoted.
    /// </summary>
    internal static string LogRouteLine(string quotedAuthor, long leaf) =>
        $"the key the log bound to {quotedAuthor} at leaf {leaf.ToString(System.Globalization.CultureInfo.InvariantCulture)} declares a validity window this client could not read, and the log's own record is the Forum's; the post was not checked against it";
}
