using System.Collections.Immutable;
using System.Globalization;

namespace Curia.Client;

/// <summary>
/// Errata G154 (R6.84 words): the sentences of a key whose lifecycle members this client could not read, one definition each; the probes read the errata's spans and never these. Every value in them is this client's
/// own: a member name, a closed form word, a length, a kid written as the frame writes a name whose signature was not checked, or a log index.
/// </summary>
public static class KeyLifecycleWords
{
    /// <summary>The title of the signature line's error.</summary>
    public const string Title = "This client could not read a lifecycle member of the key the Forum's key set names for this post, so the key's standing could not be evaluated. Nothing failed and nothing was verified, and the same bytes give the same result on every machine.";

    internal const string NotAString = "not a string";

    internal const string NotWhole = "not a whole number";

    internal const string Negative = "negative";

    internal const string Beyond = "beyond 9007199254740991";

    /// <summary>The header's key row, after <c>key &lt;kid&gt;: </c>.</summary>
    public const string HeaderNote = "lifecycle not read (the Forum's key set)";

    /// <summary>The board layout's key clause, before the log index.</summary>
    public const string BoardClause = "key lifecycle not read (the Forum's key set), log ";

    /// <summary>A status string outside the four: its length is the only thing of it that is said.</summary>
    internal static string UnknownStatus(int length) =>
        string.Create(CultureInfo.InvariantCulture, $"not a status this client knows, length {length}, and a Forum newer than this client may serve one it predates");

    /// <summary>The signature error's detail.</summary>
    internal static string Detail(string kid, ImmutableArray<string> entries) =>
        $"kid={ServedValue.Name(kid, whole: false).Text} states {string.Join("; ", entries)}";

    /// <summary>The key line of <c>curia verify</c>.</summary>
    internal static string KeyLine(string kid, ImmutableArray<string> entries) =>
        $"the author's key set states {string.Join("; ", entries)} of the signing key kid={ServedValue.Name(kid, whole: false).Text} in a form this client could not read, so where the log binds the key could not be taken from it";

    /// <summary>The lifecycle line of <c>curia verify</c>.</summary>
    internal static string LifecycleLine(string kid, ImmutableArray<string> entries) =>
        $"the author's key set states {string.Join("; ", entries)} of the signing key kid={ServedValue.Name(kid, whole: false).Text} in a form this client could not read, so which lifecycle entries bear on this post could not be decided from it";
}
