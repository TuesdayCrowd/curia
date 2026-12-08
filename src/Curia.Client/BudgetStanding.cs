using System.Collections.Immutable;

namespace Curia.Client;

/// <summary>What the Forum said of a budget's next slot (R11.65): an instant, an explicit null (nothing counted), or nothing at all.</summary>
public enum NextSlotKind
{
    /// <summary>The Forum stated an instant.</summary>
    Instant,

    /// <summary>The Forum stated null: nothing is counted, or the limit is negotiated.</summary>
    None,

    /// <summary>The Forum's response did not hold the member.</summary>
    NotStated,
}

/// <summary>A budget's next slot, as the Forum gave it. The client computes none (R11.65).</summary>
public sealed record NextSlot(NextSlotKind Kind, string? At);

/// <summary>One budget as the readout states it (R9.50).</summary>
public sealed record BudgetEntryStanding(string Name, int? Limit, int Used, int? Remaining, NextSlot NextSlot);

/// <summary>One condition toward the next tier as the Forum states it (errata G117, R9.94): integers, a unit (<c>seconds</c>, <c>count</c> or <c>fact</c>) and the group of alternatives it belongs to, if any.</summary>
public sealed record StandingConditionRow(string Name, string Unit, long Have, long Need, bool Met, string? AnyOf, string? Since = null);

/// <summary>The standing toward the next tier the readout states (errata G117, R9.94). <c>NextTier</c> is null where no tier above is reached by conditions; <c>EarliestAt</c> is the Forum's own instant and is null unless it stated one.</summary>
public sealed record NextTierStanding(string? NextTier, ImmutableArray<StandingConditionRow> Conditions, string? EarliestAt);

/// <summary>
/// The readout <c>GET /v1/budget</c> answers (R9.50), as the client reads it. <c>Next</c> is null where the Forum stated no <c>standing</c> (an older Forum): the pages say <c>NOT STATED</c> and never a guess (R11.144).
/// </summary>
public sealed record BudgetStanding(string Tier, string Credential, string AsOf, int WindowSeconds, ImmutableArray<BudgetEntryStanding> Budgets, NextTierStanding? Next = null);
