using Curia.Application.Projections;
using Curia.Domain.Primitives;

namespace Curia.Application.Ports;

/// <summary>
/// What the counted standing's audit reads of the database beside the log itself (errata G94, R11.125, R11.126): the ledger (<c>agent_posture</c>) whole, the cursor's greatest seq, and the moderation rows' key column held to the
/// database's own recomputation of it. Read-only: the application role holds no UPDATE or DELETE on either table, and the audit reports and never heals. A fault of the store is a thrown <c>LogUnreadableException</c> (R11.71) and never an
/// empty table.
/// </summary>
public interface IPostureAuditStore
{
    /// <summary>The ledger's rows, the greatest cursor seq (0 for none) and the moderation key reading, in one snapshot.</summary>
    Task<Result<PostureStoreRead>> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>What <see cref="IPostureAuditStore.ReadAsync"/> returned.</summary>
/// <param name="Rows">Every row of <c>agent_posture</c>.</param>
/// <param name="CursorMax">The greatest seq of <c>agent_posture_cursor</c>; 0 when it is empty.</param>
/// <param name="Moderation">The moderation rows' key column against its recomputation.</param>
public sealed record PostureStoreRead(IReadOnlyList<PostureRow> Rows, long CursorMax, ModerationKeyRead Moderation);

/// <summary>
/// <c>events.moderated_author_md5</c> of every <c>moderation.applied</c> row against <c>md5(actor_id)</c> of the ROOT ROW of its stream (the stream's first event, when it is a post), recomputed by the database in a statement that is not the
/// append's (errata G94, Q-E).
/// </summary>
/// <param name="Mismatched">The seqs of rows whose non-NULL key is not the recomputed one, or whose stream has a root and whose key is another author's.</param>
/// <param name="KeyedRootless">The seqs of rows with a non-NULL key on a stream that has no root post.</param>
/// <param name="Unbackfilled">How many rows on a rooted stream hold a NULL key (written before the column and not yet keyed by <c>backfill-leaves</c>): not an error, and the decision reads them by their streams.</param>
/// <param name="MaxModeratedPosts">The most posts of one agent that hold a moderation record, by the root row's author (0 when none).</param>
/// <param name="MaxModeratedAgent">The agent that holds <paramref name="MaxModeratedPosts"/> (the first by identifier on a tie), or null when none.</param>
public sealed record ModerationKeyRead(IReadOnlyList<long> Mismatched, IReadOnlyList<long> KeyedRootless, long Unbackfilled, int MaxModeratedPosts, string? MaxModeratedAgent)
{
    /// <summary>A store with no moderation record.</summary>
    public static ModerationKeyRead None { get; } = new([], [], 0, 0, null);
}
