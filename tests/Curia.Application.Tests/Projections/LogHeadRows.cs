using Curia.Canon.Json;
using Curia.Domain;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// Errata G120's probes of the prover: rows as a restore or a plant leaves them, which the store never writes. A row whose stored leaf is wrong or absent (the column a restore may lose), and a row whose payload
/// cannot be canonicalized (a leaf nobody can compute). The one type in this assembly that builds an <see cref="AppendedEvent"/> for them, so CS-15's list names one reasoned row. A test double, not a producer.
/// </summary>
internal static class LogHeadRows
{
    internal static AppendedEvent[] WithStoredLeaf(IReadOnlyList<AppendedEvent> rows, string? stored) =>
        [.. rows.Select(r => new AppendedEvent(r.Seq, r.AggregateId, r.ServerTimestamp, r.Event, stored, r.StoredSignalTarget))];

    internal static AppendedEvent[] WithPayload(IReadOnlyList<AppendedEvent> rows, int index, JsonValue payload)
    {
        var result = rows.ToArray();
        var old = result[index];
        result[index] = new AppendedEvent(old.Seq, old.AggregateId, old.ServerTimestamp, new DomainEvent(old.Event.Id, old.Event.Type, old.Event.Actor, payload));
        return result;
    }

    /// <summary>The row <paramref name="row"/> as another copy holds it at the sequence value of <paramref name="at"/>: the same event at a different position, which is what two sources that do not share a numbering look like.</summary>
    internal static AppendedEvent AtTheSeqOf(AppendedEvent row, AppendedEvent at) => new(at.Seq, row.AggregateId, row.ServerTimestamp, row.Event);
}
