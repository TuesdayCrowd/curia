namespace Curia.Application.Projections;

/// <summary>A verified head and the source it came from: a restored copy's position from 1, or 0 for a head kept off the host.</summary>
public sealed record PooledHead(int Source, SignedHead Head);

/// <summary>Two verified heads of one size with different roots: two histories the log key signed (errata G120, R12.23).</summary>
public sealed record HeadFork(PooledHead A, PooledHead B);

/// <summary>Heads pooled from several sources and retained files. The caller passes only heads that verified under the announced key.</summary>
public static class HeadPool
{
    /// <summary>The first pair of verified heads of one size whose roots differ, or null. A head of another size never forks with it, and neither is picked.</summary>
    public static HeadFork? FindFork(IEnumerable<PooledHead> verified)
    {
        ArgumentNullException.ThrowIfNull(verified);

        var seen = new Dictionary<long, PooledHead>();
        foreach (var pooled in verified)
        {
            if (!seen.TryGetValue(pooled.Head.TreeSize, out var first)) { seen[pooled.Head.TreeSize] = pooled; continue; }
            if (!first.Head.Root.AsSpan().SequenceEqual(pooled.Head.Root.AsSpan()))
                return new HeadFork(first, pooled);
        }

        return null;
    }
}
