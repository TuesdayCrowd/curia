using Curia.Domain.Serving;

namespace Curia.Client;

/// <summary>
/// Errata G154 (R11.172): whether a served post carries a dispute mark, decided here and nowhere else: a mark is present exactly where <c>disputed_by_log_index</c> parsed to a whole number, whatever
/// its sign and its relation to the post's log index or the head. <c>curia read</c> and <c>curia verify</c> both ask this, so they cannot define "present" differently.
/// </summary>
internal static class DisputeMark
{
    /// <summary>The served mark, or null where there is none.</summary>
    internal static long? Of(Provenance provenance)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        return provenance.DisputedByLogIndex;
    }
}
