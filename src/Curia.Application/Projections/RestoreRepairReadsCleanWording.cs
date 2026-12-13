namespace Curia.Application.Projections;

/// <summary>
/// Errata G126, R10.123 words: the sentences <c>restore-obligations</c> and <c>lifecycle-audit --obligations</c> print about who owes an obligation and which skipped rows a repair explains, typed once. A class of
/// its own, as <see cref="RestoreRepairMootWording"/> is, so that R10.122's paragraph and the probe that reads it are not edited; each sentence is a span of R10.123's paragraph.
/// </summary>
public static class RestoreRepairReadsCleanWording
{
    /// <summary>Errata G126, R12.25, R10.123 words: an open obligation only an agent can discharge. It does not stop an announcement, and the agent is named beside it.</summary>
    public const string OwedByAgent = "owed by an agent: no operator verb writes this row, so nothing the operator signs discharges it";

    /// <summary>An operator act whose antecedent is an open obligation owed by an agent: the operator cannot record it yet.</summary>
    public const string WaitsOnAgent = "waits on obligation {0}, owed by an agent: the operator cannot record this until that agent has";

    /// <summary>The line that replaces <see cref="DoNotAnnounce"/> when the operator owes nothing and only agents do.</summary>
    public const string AgentOwedNotBlocking =
        "the operator owes nothing more; {0} obligation(s) owed by an agent stay open and do not stop an announcement: tell each agent named above to enrol again under a new identifier, readiness reads exit 9 until one has";

    /// <summary>The operator-owed obligation the lifecycle guard keeps from being done: a declaration of compromise.</summary>
    public const string GuardOwed =
        "owed by the operator; the verb is refused while the lifecycle guard is on (the owner lifts it); a key the owner declared compromised reads as in force until it is re-issued";

    /// <summary>Errata G126, R6.79 words: said once after the audit's superseded lines.</summary>
    public const string Superseded =
        "superseded: the Forum skips each row above for good, and an honoured row of the same act now stands, re-issued by the obligation named; the row stays in the log because the log is append-only";

    /// <summary>Errata G126, R6.79 words: said once after the audit's orphaned lines.</summary>
    public const string Orphaned =
        "orphaned: the identity's enrolment root was lost, so the Forum skips each row above for good and nothing re-issues it; the agent enrols again under a new identifier, which the obligation named carries";
}
