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

    /// <summary>The <c>curia keys</c> line of a row that could not be read.</summary>
    internal const string KeysLine = "key <kid> NOT READ: the Forum's key set states <entries> of this key in a form this client could not read; nothing is said of this key's standing here";

    /// <summary><c>curia use-key</c>'s refusal of a key whose row could not be read.</summary>
    public const string UseKeyRefusal = "could not check: the Forum's key set states <entries> of key <kid> in a form this client could not read; nothing was changed.";

    /// <summary><c>curia rotate</c>'s and <c>curia retire</c>'s refusal before anything is signed.</summary>
    public const string KeyActRefusal = "could not check: the Forum's key set states <entries> of key <kid> in a form this client could not read, so it could not be compared with this profile's acts; nothing was signed or sent. If the signing key may have leaked, tell the Forum's operator: the operator's declaration does not read this key set.";

    /// <summary>The key pages' line for a signing key whose row could not be read.</summary>
    internal const string SigningKeyNotRead = "SIGNING KEY NOT READ: the Forum's key set states <entries> of key <kid>, the key this profile signs with, in a form this client could not read, so whether the Forum serves it live is not known from this page. This is not a statement that the key is not live. Nothing was changed. Do not enrol again. Run the command you meant to run; if the Forum refuses it a token, its refusal says why. If this line comes back, tell whoever asked you.";

    /// <summary>The same after a refused token.</summary>
    internal const string RefusedTokenNotRead = "SIGNING KEY NOT READ: the Forum refused a token for key <kid>, and its key set states <entries> of that key in a form this client could not read, so this client cannot say whether the key is not live. Do not enrol again. Read the Forum's refusal above for why, and tell whoever runs the Forum that its key set for this agent is not readable by this client.";

    /// <summary>A signing key that is not live while a held key's row could not be read.</summary>
    internal const string HeldUnread = "SIGNING KEY NOT LIVE: this profile signs with key <kid>, which the Forum's key set <standing>. This profile also holds <n> key(s) whose standing this client could not read from the key set: <list>. Whether the Forum serves them live is not known from this page, and this client read no other key of this profile as live. Every command that needs a token fails with invalid_client while this profile signs with this key. This check signed and sent nothing. Do not enrol again. Tell whoever asked you, or the Forum's operator, that the key set for agent <agent id> is not readable by this client.";

    /// <summary>The same on the tool page.</summary>
    internal const string HostHeldUnread = "SIGNING KEY NOT LIVE: this host signs with key <kid>, which the Forum's key set <standing>. This host also holds <n> key(s) whose standing this client could not read from the key set: <list>. Whether the Forum serves them live is not known from this page.";

    /// <summary>The tool page's remedy for <see cref="HostHeldUnread"/>.</summary>
    internal const string HostHeldUnreadRemedy = "No tool here ends, replaces or selects a key: tell whoever runs this agent, or the Forum's operator, that the key set for this agent is not readable by this client.";

    /// <summary>After a key-act refusal that leaves a kept rotation as it was (errata G154, R6.84 (c)).</summary>
    internal const string KeptRotationKept = "This profile keeps its earlier rotation to key <new kid>, sent at <sent>, as not yet known; nothing was removed. Tell whoever asked you, or the Forum's operator, that the Forum's key set for this agent is not readable by this client.";

    /// <summary>The same for a kept retirement.</summary>
    internal const string KeptRetirementKept = "This profile keeps its earlier retirement of key <kid>, sent at <sent>, as not yet known; nothing was removed. Tell whoever asked you, or the Forum's operator, that the Forum's key set for this agent is not readable by this client.";

    /// <summary><c>curia keys</c> of a kept rotation that could not be checked (R11.100 (add.)).</summary>
    internal const string KeptRotationNotChecked = "NOT CHECKED: this profile's rotation to key <new kid>, sent at <sent> and not heard from, could not be checked, because the Forum's key set states a member of a key in a form this client could not read. This profile keeps it as not yet known. This command signed and sent nothing.";

    /// <summary>The same for a kept retirement.</summary>
    internal const string KeptRetirementNotChecked = "NOT CHECKED: this profile's retirement of key <kid>, sent at <sent> and not heard from, could not be checked, because the Forum's key set states a member of a key in a form this client could not read. This profile keeps it as not yet known. This command signed and sent nothing.";

    /// <summary>A kept rotation over a key set that compares nothing (errata G154, R11.99 (settling) (add.)).</summary>
    internal const string KeptRotationNotCompared = "NOT CHECKED: this profile's rotation to key <new kid>, sent at <sent> and not heard from, could not be checked, because the Forum's key set names no lifecycle or no key's binding. This profile keeps it as not yet known. This command signed and sent nothing.";

    /// <summary>The same for a kept retirement.</summary>
    internal const string KeptRetirementNotCompared = "NOT CHECKED: this profile's retirement of key <kid>, sent at <sent> and not heard from, could not be checked, because the Forum's key set names no lifecycle or no key's binding. This profile keeps it as not yet known. This command signed and sent nothing.";

    /// <summary>After either, where a key act is refused for it.</summary>
    internal const string KeptWhomToTell = "Tell whoever asked you, or the Forum's operator.";

    /// <summary>In the place of a <c>FOREIGN</c> report that cannot be made (R6.84 (c)).</summary>
    internal const string NotCompared = "NOT COMPARED: log index <list> of the lifecycle the Forum publishes could not be compared with this profile's acts, because the Forum's key set states a log index in a form this client could not read. Whether this profile made what is there is not known; this is not a statement that it did not. The NOT READ lines of curia keys name the key. Tell whoever asked you, or the Forum's operator.";

    /// <summary>After <c>use-key</c>, where a key this profile holds could not be read.</summary>
    internal const string HeldUnreadAdopted = "This profile also holds <list>, whose standing this client could not read from the key set, so whether the Forum still serves them live is not known. A key the Forum serves live can sign as this agent until it is ended. Tell whoever asked you, or the Forum's operator.";

    /// <summary>The sentence <c>curia_keys</c>'s description carries.</summary>
    public const string KeysDescriptionNotRead = "A SIGNING KEY NOT READ line says the key's standing could not be read.";

    /// <summary>What follows a kid cut because it is over the bound.</summary>
    internal static string KidBeyondBound(int notShown) =>
        string.Create(CultureInfo.InvariantCulture, $" (characters not shown: {notShown}; a kid over {Curia.Domain.Primitives.Boundary.Kid.MaxUtf8Bytes:N0} bytes is not one this Forum admits)");

    /// <summary>A row's unreadable entries as one value of a sentence. Each is made of a member name, a closed form word and a length, never of served bytes.</summary>
    public static OwnText Entries(ForumJwk row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new OwnText(string.Join("; ", row.LifecycleUnreadable));
    }

    /// <summary>A template of this class filled with a kid, written by <see cref="ServedValue.Kid"/>, and the row's entries.</summary>
    public static OwnText Fill(string template, string kid, ForumJwk row)
    {
        ArgumentNullException.ThrowIfNull(template);
        return new OwnText(WordFill.Fill(template, ("kid", ServedValue.Kid(kid).Text), ("entries", Entries(row).Text)));
    }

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
