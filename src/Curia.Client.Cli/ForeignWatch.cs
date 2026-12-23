using Curia.Client;

namespace Curia.Client.Cli;

/// <summary>
/// A read that is watching one identity's lifecycle (R4.39): the key set of that identity, read for verifying the
/// posts it authored, is also compared with the acts its profile recorded, and each entry the profile did not make
/// is kept here for the read to report after its passages.
///
/// <para>Only the identity named by <c>--agent</c> is watched; a post by anyone else reads that author's key set as
/// it always did, because a profile holds no record of another identity's acts to compare with.</para>
/// </summary>
internal sealed class ForeignWatch(AgentProfile profile)
{
    /// <summary>The identity being watched.</summary>
    internal AgentProfile Profile { get; } = profile;

    /// <summary>The entries the Forum published for that identity that its profile did not make, as read so far.</summary>
    internal List<LifecycleFinding> Foreign { get; } = [];

    /// <summary>The compromise declarations the key set named (errata G111): the operator's act, never foreign, and said with the key set they were read from.</summary>
    internal List<LifecycleFinding> Declared { get; } = [];

    /// <summary>The entries that could not be compared (errata G154, R6.84 (c)): said wherever a foreign entry would be.</summary>
    internal List<LifecycleFinding> Unmatched { get; } = [];

    /// <summary>The key set the declarations were read from, kept so the lines name the key set's own numbers.</summary>
    internal KeySetDocument? DeclaredFrom { get; private set; }

    /// <summary>Compares a key set just read for the watched identity, once: a second read of it adds nothing a first did not.</summary>
    internal void Observe(KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(keySet);

        // An entry not compared does not end the watch: a later key set may still show a finding.
        if (Foreign.Count > 0 || Declared.Count > 0) return;
        var findings = LifecycleWatch.Compare(Profile, keySet);
        Foreign.AddRange(findings.Where(f => f.Foreign));
        Declared.AddRange(findings.Where(f => f.Declared));
        if (Unmatched.Count == 0) Unmatched.AddRange(findings.Where(f => f.Unmatched));
        if (Declared.Count > 0) DeclaredFrom = keySet;
    }
}
