using System.Collections.Immutable;
using Curia.Application.Ports;
using Curia.Domain;
using Curia.Domain.Moderation;

namespace Curia.Application.Projections;

/// <summary>
/// Errata G122, R10.60, R10.122: the flags a moderation record re-issued on the repaired log will name. <c>moderate</c> derives them (never typed): every flag of the record's category raised against the post, from the
/// log's flag rows joined with the private flag details. The repair prints this set beside the original one and says when they differ, because a flag raised or committed since, or one whose detail is no longer held,
/// changes it.
/// </summary>
public static class ModerationAdjudication
{
    /// <summary>The ids of the flags of <paramref name="category"/> (wire form) raised against <paramref name="postId"/>, in the order the log holds them.</summary>
    public static ImmutableArray<string> WillName(IReadOnlyList<AppendedEvent> rowsInSeqOrder, IReadOnlyList<FlagDetail> details, string postId, string category)
    {
        ArgumentNullException.ThrowIfNull(rowsInSeqOrder);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(postId);
        ArgumentNullException.ThrowIfNull(category);
        return
        [
            .. FlagDirectory.Join(rowsInSeqOrder, details).Flags
                .Where(f => string.Equals(f.PostId, postId, StringComparison.Ordinal) && string.Equals(FlagKinds.Wire(f.Kind), category, StringComparison.Ordinal))
                .Select(f => f.FlagId),
        ];
    }
}
