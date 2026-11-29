using Curia.Application.Projections;
using Curia.Domain.Primitives;

namespace Curia.Application.Ports;

/// <summary>
/// The Acta's stored subtrees as the audit and the operator read them (errata G89, R11.120): every row of <c>acta_nodes</c>, read whole. Read-only by construction: the application role holds no UPDATE or DELETE on the
/// table, and the one writer is the append (and the backfill, which inserts absent nodes only).
/// </summary>
public interface IActaNodeStore
{
    /// <summary>Every stored node, in no particular order. A fault of the store is a failure and never an empty table.</summary>
    Task<Result<IReadOnlyList<StoredNodeRow>>> ReadAllAsync(CancellationToken cancellationToken = default);
}
