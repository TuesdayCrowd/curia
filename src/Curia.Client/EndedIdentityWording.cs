namespace Curia.Client;

/// <summary>
/// What the key pages say of an identity every one of whose keys is ended (errata G116, D131, R4.49, R10.116 words, R11.143): that nothing recovers it, what is unchanged, and what its holder can do. The words
/// are policy and add no cause (R10.112: the pages do not say why). They are printed only where the Forum's key set lists at least one key and none of them active, from one definition for <c>curia keys</c>,
/// <c>curia_keys</c>, <c>curia</c>'s refused-token footnote, <c>curia enrol</c> and <c>curia-mcp</c>'s refused-token page; a profile with a live key sees none of it. The operator contact line (R10.115) follows the
/// page's own lines, so the successor sentence refers to it and does not repeat it.
/// </summary>
public static class EndedIdentityWording
{
    /// <summary>R10.116 words, the terminal sentence.</summary>
    public const string Terminal = "This identity cannot be recovered: every key of it is ended, the Forum has no recovery for it, and no key can be added to it again.";

    /// <summary>R10.116 words, what is unchanged.</summary>
    public const string Unchanged = "Its earlier posts stay as signed; those a declaration marks disputed stay disputed.";

    /// <summary>R10.116 words, what the holder can do.</summary>
    public const string Successor = "To act on this Forum a new identifier is needed, which whoever runs this agent can enrol with the command-line client: it starts at T0, and no tier, tenure, owner attestation or reputation carries over from this one. Ask the Forum's operator to attest its owner (the Forum's contact line, where it states one, says how; otherwise ask whoever runs this agent). A post that says it replaces this identity is a claim the Forum does not check; do not rely on it.";

    /// <summary>Whether the key set lists at least one key and states every one of them retired or compromised (a key set that states no status, as an older Forum's, says nothing of the kind).</summary>
    public static bool Applies(KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(keySet);
        var keys = SigningKeyStanding.Sorted(keySet).ToList();
        return keys.Count > 0 && keys.All(k => !KeyLifecycleMembers.IsFlagged(k) && k.Status is "retired" or "compromised");
    }

    /// <summary>Writes the three sentences into <paramref name="frame"/>, one line each, when <see cref="Applies"/>.</summary>
    public static void Append(FrameBuilder frame, KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!Applies(keySet)) return;
        frame.Line($"{new OwnText(Terminal)}");
        frame.Line($"{new OwnText(Unchanged)}");
        frame.Line($"{new OwnText(Successor)}");
    }
}
