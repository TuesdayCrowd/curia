namespace Curia.Application.Projections;

/// <summary>Who can discharge a restore obligation (errata G126, R12.25).</summary>
public enum ObligationOwner
{
    /// <summary>An operator verb writes the row. Every type nobody classified is this: the blocking direction.</summary>
    Operator,

    /// <summary>Only the agent's own key can sign the row; no operator verb writes it.</summary>
    Agent,
}

/// <summary>
/// Errata G126, R12.25: the closed positive list of the obligation types only an agent can discharge, and the default for every other type. A type nobody classified is operator-owed, because the
/// opposite default lets a missing row pass for a considered one (an unclassified type must never read as agent-owed). Classified by type alone, as <see cref="ObligationSigner.Agent"/> is.
/// </summary>
public static class ObligationOwners
{
    private static readonly string[] AgentTypes = ["agent.enrolled", "agent.key-bound", "agent.key-retired"];

    private const string Declaration = "agent.key-compromised";

    /// <summary>The owner of an obligation of <paramref name="type"/>: the agent for the three types an agent's key signs, the operator for everything else.</summary>
    public static ObligationOwner Of(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Array.IndexOf(AgentTypes, type) >= 0 ? ObligationOwner.Agent : ObligationOwner.Operator;
    }

    /// <summary>Whether the verb that re-issues an obligation of <paramref name="type"/> is refused while the lifecycle guard is on (a declaration of compromise).</summary>
    public static bool IsGuardOwed(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return string.Equals(type, Declaration, StringComparison.Ordinal);
    }
}
