using System.Collections.Immutable;
using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// What <c>curia keys</c>, <c>curia_keys</c> and the footnote after a refused token say of a compromise declaration that names this identity's keys (errata G111, R11.138, R10.112 words): the operator's act, said as
/// the Forum's key set states it, from one definition. The numbers are the key set's own (<c>curia_compromised_log_index</c>, <c>curia_disputed_from</c>) and are never typed here. The page does not say why the keys were
/// declared compromised (the declaration carries no reason this client can test) and does not say what to do beyond what <c>SIGNING KEY NOT LIVE</c> says.
/// </summary>
public static class DeclaredWording
{
    /// <summary>R10.112 words, the declaration line: <c>&lt;keys&gt;</c>, <c>&lt;from&gt;</c> and <c>&lt;index&gt;</c> are filled by <see cref="Line"/>.</summary>
    public const string LineTemplate = "COMPROMISE DECLARED: the Forum's operator declared <keys> compromised from log index <from>; the declaration is at log index <index>.";

    /// <summary>R10.112 words, the sentence <c>curia keys --help</c> and <c>curia_keys</c>'s description carry.</summary>
    public const string HelpSentence = "A COMPROMISE DECLARED line is the Forum's operator's declaration that keys of this identity are compromised: it is not an entry this profile made and not FOREIGN, and the page exits 6 while it names one.";

    /// <summary>R10.112 words, the keys named by one declaration: one, then several.</summary>
    public const string OneKey = "key <kid>";

    /// <summary>R10.112 words, several keys.</summary>
    public const string SeveralKeys = "keys <kid>, <kid>";

    /// <summary>R10.112 words, the start when the key set does not state it.</summary>
    public const string NotStated = "NOT STATED";

    /// <summary>R10.112 words, the consequence when the key set states the start.</summary>
    public const string Consequence = "A post signed under such a key from log index <from> up to the declaration is disputed: the Forum marks it, and the readers exit 9 on it (R6.57); a post before that index stands. The key set does not say why the keys were declared compromised, and this page does not.";

    /// <summary>R10.112 words, the consequence when the key set does not state the start.</summary>
    public const string ConsequenceNotStated = "The key set does not state the index the declaration starts from, so this page cannot say which posts are disputed; curia verify <post-id> says it for one post. The key set does not say why the keys were declared compromised, and this page does not.";

    /// <summary>R10.112 words, the keys the Forum still serves live.</summary>
    public const string LiveKeys = "The keys the Forum's key set still serves live for this identity: <kids>.";

    /// <summary>R10.112 words, no key served live.</summary>
    public const string NoLiveKey = "The Forum's key set serves no live key for this identity.";

    /// <summary>R10.112 words, a profile whose signing key is live.</summary>
    public const string CanSign = "This profile can still sign: it signs with key <kid>, which the Forum's key set serves live.";

    /// <summary>
    /// Writes the lines for each declaration in <paramref name="declared"/> (in log order), then which keys remain live and whether this profile can still sign. A profile whose signing key is not live is told so by
    /// <c>SIGNING KEY NOT LIVE</c>, written by the caller after these lines, and gets no <see cref="CanSign"/> sentence.
    /// </summary>
    public static void Append(FrameBuilder frame, AgentProfile profile, KeySetDocument keySet, IReadOnlyList<LifecycleFinding> declared)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);
        ArgumentNullException.ThrowIfNull(declared);

        foreach (var declaration in declared.Where(d => d.Declared).OrderBy(d => d.LogIndex))
        {
            var keys = SigningKeyStanding.Sorted(keySet).Select(KeyLifecycleMembers.WithReadableIndices).Where(k => k.CompromisedLogIndex == declaration.LogIndex).ToImmutableArray();
            var from = StartOf(keys);
            frame.Line($"{new OwnText(Line(keys, from, declaration.LogIndex))}");
            frame.Line($"{new OwnText(from is { } start ? Consequence.Replace("<from>", start.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) : ConsequenceNotStated)}");
        }

        if (declared.All(d => !d.Declared)) return;

        // Errata G154 (R6.84): a row that could not be read is left out of the live keys, and with none left the page does not say there is none.
        var live = SigningKeyStanding.Sorted(keySet).Where(k => !KeyLifecycleMembers.IsFlagged(k) && string.Equals(k.Status, "active", StringComparison.Ordinal)).ToList();
        if (live.Count > 0 || !keySet.Keys.Any(KeyLifecycleMembers.IsFlagged))
            frame.Line($"{new OwnText(live.Count == 0 ? NoLiveKey : LiveKeys.Replace("<kids>", string.Join(", ", live.Select(k => ServedValue.Kid(k.Kid).Text)), StringComparison.Ordinal))}");

        EndedIdentityWording.Append(frame, keySet);

        if (SigningKeyStanding.Read(profile, keySet) is null)
            frame.Line($"{new OwnText(CanSign.Replace("<kid>", ServedValue.Kid(profile.Kid).Text, StringComparison.Ordinal))}");
    }

    /// <summary>The declaration line for the keys it names, the start it states (null: the key set does not state it) and its index.</summary>
    public static string Line(ImmutableArray<ForumJwk> keys, long? from, long index) =>
        WordFill.Fill(
            LineTemplate,
            ("keys", keys.Length == 1
                ? WordFill.Fill(OneKey, ("kid", ServedValue.Kid(keys[0].Kid).Text))
                : "keys " + string.Join(", ", keys.Select(k => ServedValue.Kid(k.Kid).Text))),
            ("from", from is { } start ? start.ToString(CultureInfo.InvariantCulture) : NotStated),
            ("index", index.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// The index the declaration starts from, as every key it names states it; null when any does not state it or they do not agree (a declaration has one start, so a key set whose keys disagree is not read as
    /// stating one).
    /// </summary>
    private static long? StartOf(ImmutableArray<ForumJwk> keys)
    {
        if (keys.IsDefaultOrEmpty || keys.Any(k => k.DisputedFrom is null)) return null;
        var first = keys[0].DisputedFrom;
        return keys.All(k => k.DisputedFrom == first) ? first : null;
    }
}
