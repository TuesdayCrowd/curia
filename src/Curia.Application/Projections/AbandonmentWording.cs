namespace Curia.Application.Projections;

/// <summary>
/// The sentences <c>restore-obligations</c> and <c>abandon-agent</c> print about an operator's abandonment statement, typed once. Each is the span of the entry that records this stage; the probe that reads the
/// entry reads them (SAB9). The statement is the operator's signed word that a lost agent is let go: it closes nothing in the log and changes nothing the Forum serves.
/// </summary>
public static class AbandonmentWording
{
    /// <summary>An open agent-owed obligation the operator abandoned by a statement that verifies.</summary>
    public const string Abandoned = "abandoned by the operator, who signed that this agent is let go: the obligation is not done and the log is not changed, and removing the statement brings it back";

    /// <summary>An operator obligation that waits behind an abandoned one.</summary>
    public const string AbandonedWith = "abandoned with obligation {0}: it waits behind an obligation the operator let go, and is let go only while that statement stands";

    /// <summary>A statement that verifies for an obligation the log already says is done.</summary>
    public const string Unneeded = "unneeded: the obligation is done by the log; the abandonment has no effect";

    /// <summary>A statement that verifies and closes nothing; the slug says why.</summary>
    public const string Ignored = "statement ignored: {0}; it closes nothing";

    /// <summary>A statement that does not verify; the slug says which check failed.</summary>
    public const string Refused = "statement refused: {0}; the obligation stays open";

    /// <summary>Said when every obligation still open is abandoned: it keeps the base's own words first (the operator owes nothing more, nothing stops an announcement), then says the agents are let go and not found, so that an exit 0 reads neither as "no agent was lost" nor as a bar.</summary>
    public const string AllAbandoned =
        "the operator owes nothing more and nothing here stops an announcement; every obligation still open is abandoned by the operator's statement above: the agents are let go, not found, the log is not changed, and removing a statement brings its obligation back";
}
