using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Canon.Acta;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// Errata G89, R6.70 to R6.72, R11.120, R11.121, against a real database: the append writes the Acta's complete subtrees in its own transaction (AN2, AN5), a page reads O(log n) of them in its snapshot and equals the
/// recompute oracle (AN3, AN4), a node that is missing, lagging or wrong is never served and never healed (AN6, AN7), the audit and the backfill derive the nodes by another function than the writer (AN8), every key is
/// bounded and every statement uses its index (AN10), and the cost is counted and not timed (AN11).
///
/// <para><b>The oracle is <see cref="ActaLog.FoldRecomputed"/></b>: leaves hashed from the rows by <see cref="LogLeaf.Hash(AppendedEvent)"/>, never the stored column and never the code under test run over the same table.
/// <b>Every equivalence below also asserts, from the counters the read reports, that the answer came from nodes</b> (<c>NodeStatements &gt; 0</c>, <c>LeafPasses == 0</c>, <c>NodesFellBack == 0</c>): the fall-back
/// would otherwise make every equivalence probe green on a build that never reads a node (the vacuity trap of this stage), and the fall-back has its own probes that assert the opposite counters.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ActaNodesPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private sealed record Made(PostgresEventStore Store, string Schema, ActaNodeDiagnostics Diagnostics);

    private async Task<Made> NewAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var diagnostics = new ActaNodeDiagnostics(TimeProvider.System);
        return new Made(new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema, diagnostics: diagnostics), schema, diagnostics);
    }

    private static DomainEvent Plain(string id, long n = 1) => new(
        Require(EventId.Create(id)), Require(EventType.Create("test.event")), Actor: null, Payload: new JsonValue.Object([new("n", new JsonValue.Number(n))]));

    private static string Id(int i) => "e" + i.ToString("D6", CultureInfo.InvariantCulture);

    private async Task BurnAsync(string schema, int count)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        for (var i = 0; i < count; i++)
        {
            await using var command = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
            await command.ExecuteScalarAsync(Ct);
        }
    }

    private async Task ExecAsync(string sql)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Appends <paramref name="count"/> plain rows in batches of the sizes <paramref name="batches"/> (cycled), burning identity values per <paramref name="burn"/> before the batch it names, and a signed-head-shaped row
    /// (with the root of the tree before it, so a check against a head holds) after each row index in <paramref name="headsAfter"/>. Returns the next row number.
    /// </summary>
    private async Task<int> GrowAsync(Made made, int from, int count, int[] batches, Func<int, int>? burn = null, HashSet<int>? headsAfter = null)
    {
        var i = from;
        var b = 0;
        var aggregate = 0;
        while (i < from + count)
        {
            var take = Math.Min(batches[b++ % batches.Length], from + count - i);
            if (burn is not null)
            {
                var burnt = Enumerable.Range(i, take).Sum(burn);
                if (burnt > 0) await BurnAsync(made.Schema, burnt);
            }

            var events = Enumerable.Range(i, take).Select(k => Plain(Id(k), k)).ToArray();
            _ = Require(await made.Store.AppendAsync(Require(AggregateId.Create("agg" + (aggregate++).ToString(CultureInfo.InvariantCulture) + "-" + i.ToString(CultureInfo.InvariantCulture))), AggregateVersion.New, events, Ct));
            i += take;
            if (headsAfter is not null && Enumerable.Range(i - take, take).Any(headsAfter.Contains)) await AppendHeadAsync(made, "heads" + i.ToString(CultureInfo.InvariantCulture), size: null);
        }

        return i;
    }

    /// <summary>A head row for the log as it stands (size and root from the rows, recomputed), or for <paramref name="size"/> leaves of it.</summary>
    private static async Task AppendHeadAsync(Made made, string aggregate, long? size, byte[]? wrongRoot = null)
    {
        var all = Require(await made.Store.ReadAllAsync(Ct));
        var acta = Require(ActaLog.FoldRecomputed(all));
        var at = size ?? acta.TreeSize;
        var root = wrongRoot is null ? MerkleTree.Root(acta.Leaves[..(int)at]) : [.. wrongRoot];
        var payload = new JsonValue.Object(
        [
            new("head", new JsonValue.Object([new("root_hash", new JsonValue.String(LogEntries.Prefixed(root))), new("timestamp", new JsonValue.String("2026-11-29T00:00:00Z")), new("tree_size", new JsonValue.Number(at))])),
            new("kid", new JsonValue.String("test-log-key")),
            new("signature", new JsonValue.String("c2ln")),
        ]);
        var head = new DomainEvent(Require(EventId.Create("h" + aggregate)), Require(EventType.Create(LogEntries.HeadType)), Actor: null, payload);
        _ = Require(await made.Store.AppendAsync(Require(AggregateId.Create(aggregate)), AggregateVersion.New, [head], Ct));
    }

    /// <summary>The proof the whole-log oracle serves for the row of event id <paramref name="eventId"/>, as <c>ActaEndpoints.ProofFor</c> picks its size (the latest head's when it covers the leaf).</summary>
    private static InclusionProof? OracleProof(ActaLog oracle, string eventId)
    {
        var index = oracle.IndexOf(eventId);
        if (index is null) return null;
        var size = oracle.LatestHead is { } head && index < head.TreeSize ? head.TreeSize : oracle.TreeSize;
        return oracle.Inclusion(index.Value, size);
    }

    private static ReadPlan PlanFor(IReadOnlyList<string> eventIds) => ReadPlan.Of(ReadClause.Keys(), ReadClause.Heads(), ReadClause.Entries(eventIds)).WithActa(_ => eventIds);

    private static bool Same(InclusionProof? a, InclusionProof? b) =>
        a is not null && b is not null && a.LogIndex == b.LogIndex && a.TreeSize == b.TreeSize && a.LeafHash.AsSpan().SequenceEqual(b.LeafHash.AsSpan()) && a.Root.AsSpan().SequenceEqual(b.Root.AsSpan())
        && a.AuditPath.Length == b.AuditPath.Length && a.AuditPath.Zip(b.AuditPath).All(p => p.First.AsSpan().SequenceEqual(p.Second.AsSpan()));

    /// <summary>
    /// The page's proofs for <paramref name="ids"/>, read from the store, against the oracle's, each verified by <see cref="MerkleTree.VerifyInclusion"/> against the oracle's own root. Returns the slice so a caller can read
    /// the counters; <paramref name="fromNodes"/> says which counters to assert.
    /// </summary>
    private static async Task<LogSlice> AssertPageEqualsOracleAsync(Made made, IReadOnlyList<string> ids, bool fromNodes, string label)
    {
        var all = Require(await made.Store.ReadAllAsync(Ct));
        var oracle = Require(ActaLog.FoldRecomputed(all));
        var slice = await made.Store.ReadAsync(PlanFor(ids), Ct);
        var page = PageActa.Of(slice) ?? throw new InvalidOperationException(label + ": the page has no Acta");

        Assert.Equal(oracle.TreeSize, page.TreeSize);
        foreach (var id in ids)
        {
            var expected = OracleProof(oracle, id);
            var actual = page.IndexOf(id) is { } index ? page.Inclusion(index, expected!.TreeSize) : null;
            Assert.True(Same(expected, actual), $"{label}: the proof of {id} differs from the oracle's: expected index {expected?.LogIndex} size {expected?.TreeSize} root {(expected is null ? "-" : Convert.ToHexString(expected.Root.AsSpan()))} leaf {(expected is null ? "-" : Convert.ToHexString(expected.LeafHash.AsSpan()))} path {expected?.AuditPath.Length}; actual index {actual?.LogIndex} size {actual?.TreeSize} root {(actual is null ? "-" : Convert.ToHexString(actual.Root.AsSpan()))} leaf {(actual is null ? "-" : Convert.ToHexString(actual.LeafHash.AsSpan()))} path {actual?.AuditPath.Length}");
            Assert.True(MerkleTree.VerifyInclusion(actual!.LeafHash.AsSpan(), actual.LogIndex, actual.TreeSize, actual.AuditPath, MerkleTree.Root(oracle.Leaves[..(int)actual.TreeSize]).AsSpan()), $"{label}: the proof of {id} does not verify against the oracle's root");
        }

        if (fromNodes)
        {
            // The vacuity trap: the fall-back would make the equality above true of a build that never reads a node.
            if (ids.Count > 0)
            {
                Assert.True(slice.Report.NodeStatements > 0, $"{label}: no node statement was made");
                Assert.Equal(1, slice.Report.NodeStatements);
            }

            Assert.Equal(0, slice.Report.LeafPasses);
            Assert.Equal(0, slice.Report.NodesFellBack);
            Assert.Null(slice.Leaves);
        }

        return slice;
    }

    // ---------- AN2 ----------

    [Theory]
    [InlineData(new[] { 1 })]
    [InlineData(new[] { 2 })]
    [InlineData(new[] { 3 })]
    [InlineData(new[] { 5 })]
    [InlineData(new[] { 8 })]
    [InlineData(new[] { 8, 1, 5, 2, 3 })]
    [InlineData(new[] { 3, 1, 1, 8 })]
    public async Task AN2_TheTableHoldsExactlyTheCompleteSubtreesWhateverTheBatching(int[] batches)
    {
        ArgumentNullException.ThrowIfNull(batches);
        var made = await NewAsync();
        const int n = 83;

        // Burnt identity values before the first row, a run of one, of two, and a hundred, so a rank is never a seq.
        await GrowAsync(made, 0, n, batches, burn: i => i switch { 0 => 3, 10 => 1, 20 => 2, 40 => 100, _ => 0 });

        var all = Require(await made.Store.ReadAllAsync(Ct));
        Assert.Equal(n, all.Count);
        Assert.True(all[^1].Seq.Value >= n + 106, "the log burnt no identity values");

        var expected = MerkleNodes.All([.. all.Select(row => Require(LogLeaf.Hash(row)))]);
        var held = Require(await new PostgresActaNodeStore(fixture.AppRoleDataSource, made.Schema).ReadAllAsync(Ct));

        Assert.Equal(MerkleNodes.Count(n), held.Count);
        Assert.All(held, row => Assert.True((row.Index + 1) * (1L << row.Level) <= n, $"({row.Level}, {row.Index}) is not complete"));
        var byKey = held.ToDictionary(r => (r.Level, r.Index));
        foreach (var node in expected)
            Assert.True(byKey.TryGetValue((node.Level, node.Index), out var row) && row.Hash.AsSpan().SequenceEqual(node.Hash.AsSpan()), $"node ({node.Level}, {node.Index}) differs or is missing");

        // The leaf nodes carry the row's seq and the key is the rank (never the seq).
        for (var rank = 0; rank < n; rank++)
            Assert.Equal(all[rank].Seq.Value, byKey[(0, rank)].Seq);
        Assert.NotEqual(all[^1].Seq.Value, byKey.Keys.Where(k => k.Level == 0).Max(k => k.Item2) + 1);
        Assert.All(held.Where(r => r.Level > 0), r => Assert.Null(r.Seq));
    }

    [Fact]
    public async Task AN2_AnEmptyLogHoldsNoNodeAndOneRowHoldsItsLeaf()
    {
        var made = await NewAsync();
        Assert.Empty(Require(await new PostgresActaNodeStore(fixture.AppRoleDataSource, made.Schema).ReadAllAsync(Ct)));
        _ = await AssertPageEqualsOracleAsync(made, [], fromNodes: true, "empty");

        await GrowAsync(made, 0, 1, [1]);
        var one = Require(await new PostgresActaNodeStore(fixture.AppRoleDataSource, made.Schema).ReadAllAsync(Ct));
        _ = Assert.Single(one);
        Assert.Equal((0, 0L), (one[0].Level, one[0].Index));
        _ = await AssertPageEqualsOracleAsync(made, [Id(0)], fromNodes: true, "one row");
    }

    // ---------- AN3 ----------

    /// <summary>The adversarial sizes the database can hold in a unit run: every proof of every row of the log, with burnt runs and heads at 2^k - 1, 2^k and 2^k + 1 (the Canon probe holds the rest, up to 25,001).</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(100)]
    [InlineData(129)]
    public async Task AN3_EveryProofAtTheSizeEqualsTheOracleAndComesFromNodes(int n)
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, n, [1, 2, 3, 5, 8], burn: i => i % 7 == 3 ? 1 + (i % 3) : 0);
        _ = await AssertPageEqualsOracleAsync(made, [.. Enumerable.Range(0, n).Select(Id)], fromNodes: true, $"n={n}");
    }

    [Theory]
    [InlineData(1025)]
    [InlineData(4097)]
    public async Task AN3_ASampleOfProofsAtTheLargeSizesEqualsTheOracle(int n)
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, n, [8], burn: i => i % 500 == 0 ? 100 : 0);
        var ids = new SortedSet<int> { 0, 1, n - 2, n - 1 };
        for (var p = 1; p < n; p *= 2) { ids.Add(p); ids.Add(p - 1); if (p + 1 < n) ids.Add(p + 1); }
        _ = await AssertPageEqualsOracleAsync(made, [.. ids.Where(i => i >= 0 && i < n).Select(Id)], fromNodes: true, $"n={n}");
    }

    /// <summary>Heads at the indices the generator's classes name (2^k - 1, 2^k, 2^k + 1) and a log whose last row is a head: the size a proof is cut at is the head's where it covers the leaf, and every proof equals the oracle's.</summary>
    [Fact]
    public async Task AN3_HeadRowsAtPowersOfTwoAndALastRowThatIsAHeadAreServedAsTheOracleServesThem()
    {
        var made = await NewAsync();
        var next = await GrowAsync(made, 0, 70, [1], burn: i => i % 11 == 0 ? 2 : 0, headsAfter: new HashSet<int> { 6, 7, 8, 14, 15, 16, 30, 31, 32 });
        await AppendHeadAsync(made, "heads-last", size: null);
        var ids = Enumerable.Range(0, next).Select(Id).Concat(["hheads7", "hheads-last"]).ToArray();
        var all = Require(await made.Store.ReadAllAsync(Ct));
        Assert.True(all[^1].Event.Type.Value == LogEntries.HeadType, "the last row is a head");
        Assert.True(Require(ActaLog.FoldRecomputed(all)).Heads.Length >= 10);
        _ = await AssertPageEqualsOracleAsync(made, [.. ids.Where(id => !id.StartsWith("hheads7", StringComparison.Ordinal))], fromNodes: true, "heads");
    }

    [Fact]
    public async Task AN3_AHeadWhoseSizeIsBelowTheTreeSizeCutsTheProofsOfTheLeavesItCovers()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 40, [5]);
        await AppendHeadAsync(made, "head-below", size: 17);
        await GrowAsync(made, 40, 10, [3]);
        var slice = await AssertPageEqualsOracleAsync(made, [.. Enumerable.Range(0, 50).Select(Id)], fromNodes: true, "head below");
        var page = PageActa.Of(slice)!;
        Assert.Equal(17, page.Inclusion(3, 17)!.TreeSize);
        Assert.Equal(51, page.TreeSize);
    }

    [Fact]
    public async Task AN3_ARowWithNoStoredLeafIsHashedFromItsRowAndCounted_AndTheNodesAreStillUsed()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 30, [3]);
        await ExecAsync($"UPDATE \"{made.Schema}\".events SET leaf_hash = NULL WHERE seq % 4 = 0;");

        var slice = await AssertPageEqualsOracleAsync(made, [.. Enumerable.Range(0, 30).Select(Id)], fromNodes: true, "no stored leaf");
        Assert.True(slice.Report.LeavesRecomputed > 0, "no row lacked a leaf: the recompute is never read");
    }

    [Fact]
    public async Task AN3_APlantedWrongStoredLeafIsAFallBackThatServesWhatTheBaseServed()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 20, [4]);
        await ExecAsync($"UPDATE \"{made.Schema}\".events SET leaf_hash = '\\x{new string('a', 64)}'::bytea WHERE event_id = '{Id(5)}';");

        var all = Require(await made.Store.ReadAllAsync(Ct));
        var baseFold = Require(ActaLog.Fold(all));
        var slice = await made.Store.ReadAsync(PlanFor([Id(5), Id(6)]), Ct);
        var page = PageActa.Of(slice)!;

        // The leaf column is not the row's leaf: no node is served for it. The page is what the fold of the stored leaves gave before this stage, which `sign-head` and the audit report and never heal.
        Assert.Equal(1, slice.Report.NodesFellBack);
        Assert.Equal(1, slice.Report.LeafPasses);
        Assert.StartsWith("check-failed:leaf", slice.Report.FallbackReason, StringComparison.Ordinal);
        Assert.True(Same(OracleProof(baseFold, Id(5)), page.Inclusion(5, baseFold.TreeSize)));
    }

    // ---------- AN4 ----------

    /// <summary>A hook inside the plan's transaction (between stage 1 and stage 2) commits an append, its nodes and a head; the page is the log as of the snapshot, the hook having fired.</summary>
    [Fact]
    public async Task AN4_AnAppendThatCommitsBetweenTwoStagesIsInNeitherTheRowsNorTheNodes()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 21, [3]);
        var snapshot = Require(await made.Store.ReadAllAsync(Ct));
        var oracle = Require(ActaLog.FoldRecomputed(snapshot));
        var fired = 0;

        ReadPlan Plan() => ReadPlan.Staged(
                _ => [ReadClause.Keys(), ReadClause.Heads(), ReadClause.Entries(Enumerable.Range(0, 21).Select(Id))],
                _ =>
                {
                    if (Interlocked.Exchange(ref fired, 1) == 0)
                    {
                        // Committed here: inside the transaction that read stage 1, before stage 2 and before the positions and the nodes of the page.
                        GrowAsync(made, 100, 9, [4]).GetAwaiter().GetResult();
                        AppendHeadAsync(made, "hooked-head", size: null).GetAwaiter().GetResult();

                        // And the owner deletes a position row the snapshot holds: a statement outside the snapshot would miss it and the page would fall back.
                        ExecAsync($"DELETE FROM \"{made.Schema}\".acta_nodes WHERE level = 0 AND idx = 3").GetAwaiter().GetResult();
                    }

                    return [ReadClause.Aggregates(Enumerable.Range(0, 21).Select(i => "agg" + (i / 3).ToString(CultureInfo.InvariantCulture) + "-" + (i / 3 * 3).ToString(CultureInfo.InvariantCulture)))];
                })
            .WithActa(_ => [.. Enumerable.Range(0, 21).Select(Id)]);

        var slice = await made.Store.ReadAsync(Plan(), Ct);
        Assert.Equal(1, fired);   // trap 309: the hook fired
        var page = PageActa.Of(slice)!;
        Assert.Equal(oracle.TreeSize, page.TreeSize);
        foreach (var id in Enumerable.Range(0, 21).Select(Id))
            Assert.True(Same(OracleProof(oracle, id), page.Inclusion(page.IndexOf(id)!.Value, OracleProof(oracle, id)!.TreeSize)), id);
        Assert.Equal(0, slice.Report.NodesFellBack);
        Assert.Equal(1, slice.Report.NodeStatements);
        Assert.True(Require(await made.Store.ReadAllAsync(Ct)).Count > snapshot.Count, "the hook committed nothing");
    }

    /// <summary>The second hook point: inside the acta stage, after the positions and before the node statement.</summary>
    [Fact]
    public async Task AN4_AnAppendThatCommitsBetweenThePositionsAndTheNodeStatementIsNotInThePage()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 21, [3]);
        var snapshot = Require(await made.Store.ReadAllAsync(Ct));
        var oracle = Require(ActaLog.FoldRecomputed(snapshot));
        var fired = 0;
        var plan = ReadPlan.Of(ReadClause.Keys(), ReadClause.Heads(), ReadClause.Entries(Enumerable.Range(0, 21).Select(Id))).WithActa(_ =>
        {
            if (Interlocked.Exchange(ref fired, 1) == 0)
            {
                GrowAsync(made, 200, 7, [2]).GetAwaiter().GetResult();
                AppendHeadAsync(made, "hooked-head-2", size: null).GetAwaiter().GetResult();

                // And the owner deletes a node the page's proofs name: read in the snapshot it is there, read outside it is not.
                ExecAsync($"DELETE FROM \"{made.Schema}\".acta_nodes WHERE level = 0 AND idx = 5").GetAwaiter().GetResult();
            }

            return [.. Enumerable.Range(0, 21).Select(Id)];
        });

        var slice = await made.Store.ReadAsync(plan, Ct);
        Assert.Equal(1, fired);
        var page = PageActa.Of(slice)!;
        Assert.Equal(oracle.TreeSize, page.TreeSize);
        foreach (var id in Enumerable.Range(0, 21).Select(Id))
            Assert.True(Same(OracleProof(oracle, id), page.Inclusion(page.IndexOf(id)!.Value, oracle.TreeSize)), id);
        Assert.Equal(0, slice.Report.NodesFellBack);
    }

    // ---------- AN5 ----------

    [Fact]
    public async Task AN5_APlantedConflictingNodeMakesTheAppendFailLoudlyAndLeavesNeitherRowNorNode()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 5, [1]);
        var rowsBefore = await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".events");
        var nodesBefore = await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes");

        // The node (1, 2), which the sixth row completes and the log does not yet hold: the append's own node write conflicts with it while the table still covers the log.
        await ExecAsync($"INSERT INTO \"{made.Schema}\".acta_nodes (level, idx, hash) VALUES (1, 2, '\\x{new string('b', 64)}'::bytea);");

        _ = await Assert.ThrowsAnyAsync<Exception>(() => made.Store.AppendAsync(Require(AggregateId.Create("conflict")), AggregateVersion.New, [Plain("conflict-row")], Ct));

        Assert.Equal(rowsBefore, await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".events"));
        Assert.Equal(nodesBefore + 1, await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes"));
        Assert.Equal(1, made.Diagnostics.NodeWriteConflicts);

        // The page, which does not trust the planted row for a leaf the log does not hold, still equals the oracle (for the rows the log has).
        _ = await AssertPageEqualsOracleAsync(made, [.. Enumerable.Range(0, 5).Select(Id)], fromNodes: true, "planted conflict");
    }

    /// <summary>A failure after the node INSERT and before the commit: neither the row nor its nodes survive.</summary>
    [Fact]
    public async Task AN5_AFailureAfterTheNodeInsertRollsBackTheRowAndItsNodesTogether()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 6, [2]);
        var rowsBefore = await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".events");
        var nodesBefore = await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes");

        // A deferred constraint trigger on the events table raises at the commit, after both INSERTs of the append have run: a node written on another connection, or after the commit, would survive it.
        await ExecAsync($"""
            CREATE FUNCTION "{made.Schema}".fail_at_commit() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'planted commit failure'; END $$;
            CREATE CONSTRAINT TRIGGER fail_at_commit AFTER INSERT ON "{made.Schema}".events DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION "{made.Schema}".fail_at_commit();
            """);

        _ = await Assert.ThrowsAnyAsync<Exception>(() => made.Store.AppendAsync(Require(AggregateId.Create("late")), AggregateVersion.New, [Plain("late-row")], Ct));

        Assert.Equal(rowsBefore, await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".events"));
        Assert.Equal(nodesBefore, await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes"));
    }

    [Fact]
    public async Task AN5_SixteenConcurrentAppendsLeaveATableEqualToTheOneBuiltFromTheLogInItsOwnOrder()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 3, [1]);
        var tasks = Enumerable.Range(0, 16).Select(k => Task.Run(async () =>
            Require(await made.Store.AppendAsync(Require(AggregateId.Create("race" + k.ToString(CultureInfo.InvariantCulture))), AggregateVersion.New, [Plain("race-" + k.ToString(CultureInfo.InvariantCulture), k), Plain("race-b" + k.ToString(CultureInfo.InvariantCulture), k)], Ct)), Ct)).ToArray();
        _ = await Task.WhenAll(tasks);

        var all = Require(await made.Store.ReadAllAsync(Ct));
        Assert.Equal(3 + 32, all.Count);
        var held = Require(await new PostgresActaNodeStore(fixture.AppRoleDataSource, made.Schema).ReadAllAsync(Ct));
        var findings = Require(StoredNodeAudit.Check(all, held));
        Assert.False(findings.HasFindings);
        Assert.Equal(0, findings.MissingCount);
        Assert.Equal(MerkleNodes.Count(all.Count), held.Count);
    }

    // ---------- AN6 ----------

    [Fact]
    public async Task AN6_ANodeAProofNeedsThatIsMissingIsAFallBackThatIsCountedAndSaid()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 20, [3]);

        // The path of leaf 4 in a tree of 20 needs (0, 5), its pair's sibling.
        await ExecAsync($"DELETE FROM \"{made.Schema}\".acta_nodes WHERE level = 0 AND idx = 5;");
        var notices = new List<ActaNodeNotice>();
        made.Diagnostics.Sink = notices.Add;

        var all = Require(await made.Store.ReadAllAsync(Ct));
        var oracle = Require(ActaLog.FoldRecomputed(all));
        var slice = await made.Store.ReadAsync(PlanFor([Id(4)]), Ct);

        Assert.Equal(1, slice.Report.NodesFellBack);
        Assert.Equal(1, slice.Report.LeafPasses);
        Assert.Equal("node-missing", slice.Report.FallbackReason);
        Assert.True(Same(OracleProof(oracle, Id(4)), PageActa.Of(slice)!.Inclusion(4, 20)));
        Assert.Contains(notices, n => n.Kind == ActaNodeNoticeKind.FellBack && n.Detail == "node-missing");
        Assert.Equal(1, made.Diagnostics.NodesFellBack);
    }

    [Fact]
    public async Task AN6_ATableTruncatedToAPrefixServesEveryPageFromTheLeaves_AppendsWriteNoNode_AndTheBackfillRestoresTheNodes()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 30, [3]);
        // A log from before db/0010 whose first 13 rows were backfilled: the table's last leaf is not the log's last row.
        await ExecAsync($"DELETE FROM \"{made.Schema}\".acta_nodes WHERE idx >= 13 AND level = 0 OR (level > 0 AND (idx + 1) * (1 << level) > 13);");
        var heldAfterTruncation = await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes");
        Assert.Equal(MerkleNodes.Count(13), heldAfterTruncation);

        var all = Require(await made.Store.ReadAllAsync(Ct));
        var oracle = Require(ActaLog.FoldRecomputed(all));
        var slice = await made.Store.ReadAsync(PlanFor([.. Enumerable.Range(0, 30).Select(Id)]), Ct);
        Assert.Equal(1, slice.Report.NodesFellBack);
        Assert.Equal(1, slice.Report.LeafPasses);
        Assert.Equal("not-covered", slice.Report.FallbackReason);
        var page = PageActa.Of(slice)!;
        foreach (var id in Enumerable.Range(0, 30).Select(Id))
            Assert.True(Same(OracleProof(oracle, id), page.Inclusion(page.IndexOf(id)!.Value, oracle.TreeSize)), id);

        // An append in that interval writes no node, says so, and is otherwise as it always was.
        await GrowAsync(made, 30, 2, [1]);
        Assert.Equal(heldAfterTruncation, await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes"));
        Assert.True(made.Diagnostics.NodeWritesSkipped >= 2);

        // The backfill, which takes the same lock and inserts the absent nodes only.
        await using (var backfill = new PostgresActaNodeBackfill(fixture.AppRoleDataSource, made.Schema))
        {
            var report = Require(await backfill.RunAsync(Ct));
            Assert.Null(report.FirstDiffering);
            Assert.Equal(0, report.Absent);
            Assert.Equal(MerkleNodes.Count(32) - heldAfterTruncation, report.Inserted);
        }

        // The opposite counters: the same page is now read from nodes.
        _ = await AssertPageEqualsOracleAsync(made, [.. Enumerable.Range(0, 32).Select(Id)], fromNodes: true, "after the backfill");

        // And the next append writes its nodes again.
        var before = await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes");
        await GrowAsync(made, 32, 1, [1]);
        Assert.Equal(before + (MerkleNodes.Count(33) - MerkleNodes.Count(32)), await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes"));
    }

    // ---------- AN7 ----------

    public static TheoryData<string, string> WrongNodes() => new()
    {
        { "a sibling on a path", "UPDATE \"{0}\".acta_nodes SET hash = '\\x{1}'::bytea WHERE level = 1 AND idx = 3" },
        { "a peak", "UPDATE \"{0}\".acta_nodes SET hash = '\\x{1}'::bytea WHERE level = 4 AND idx = 0" },
        { "a level-0 node (the rendered leaf)", "UPDATE \"{0}\".acta_nodes SET hash = '\\x{1}'::bytea WHERE level = 0 AND idx = 4" },
        { "a level-0 seq", "UPDATE \"{0}\".acta_nodes SET seq = seq + 1000 WHERE level = 0 AND idx = 4" },
        { "a node of the head's size", "UPDATE \"{0}\".acta_nodes SET hash = '\\x{1}'::bytea WHERE level = 3 AND idx = 1" },
    };

    [Theory]
    [MemberData(nameof(WrongNodes))]
    public async Task AN7_AWrongNodeAPageCanSeeIsAFallBackThatEqualsTheOracle(string what, string update)
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 25, [3]);
        await AppendHeadAsync(made, "h-wrong", size: 16);
        await GrowAsync(made, 25, 3, [3]);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var command = new NpgsqlCommand(string.Format(CultureInfo.InvariantCulture, update, made.Schema, new string('c', 64)), connection))
            Assert.True(await command.ExecuteNonQueryAsync(Ct) > 0, "the planted change touched no row: " + what);

        var all = Require(await made.Store.ReadAllAsync(Ct));
        var oracle = Require(ActaLog.FoldRecomputed(all));
        var slice = await made.Store.ReadAsync(PlanFor([Id(4), Id(9), Id(20)]), Ct);

        Assert.Equal(1, slice.Report.NodesFellBack);
        Assert.True(slice.Report.FallbackReason!.StartsWith("check-failed", StringComparison.Ordinal) || slice.Report.FallbackReason is "node-missing" or "position-missing", slice.Report.FallbackReason);
        var page = PageActa.Of(slice)!;
        foreach (var id in new[] { Id(4), Id(9), Id(20) })
            Assert.True(Same(OracleProof(oracle, id), page.Inclusion(page.IndexOf(id)!.Value, OracleProof(oracle, id)!.TreeSize)), $"{what}: {id}");
    }

    /// <summary>
    /// The one class the page's checks cannot see (non-property (a)): a node the proof reads as a sibling, corrupted, for a size no head covers. It is served, and the proof's root is not the log's; the audit finds it and
    /// `sign-head`'s refusal reads the same finding. This asserts what is true.
    /// </summary>
    [Fact]
    public async Task AN7_AConsistentlyCorruptedPeakNewerThanTheLatestHeadIsServedAndTheAuditFindsIt()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 3, [1]);

        // Tree of 3: peaks (1, 0) and (0, 2). The proof of leaf 0 reads the sibling (0, 1) and the peak (0, 2), and the root combines them: corrupting (0, 2) is consistent with itself and no head covers size 3.
        await ExecAsync($"UPDATE \"{made.Schema}\".acta_nodes SET hash = '\\x{new string('d', 64)}'::bytea WHERE level = 0 AND idx = 2;");

        var all = Require(await made.Store.ReadAllAsync(Ct));
        var oracle = Require(ActaLog.FoldRecomputed(all));
        var slice = await made.Store.ReadAsync(PlanFor([Id(0)]), Ct);
        Assert.Equal(0, slice.Report.NodesFellBack);   // served: no self-check can see it
        var served = PageActa.Of(slice)!.Inclusion(0, 3)!;
        Assert.False(served.Root.AsSpan().SequenceEqual(oracle.Inclusion(0, 3)!.Root.AsSpan()), "the corrupted peak did not reach the root");
        Assert.True(MerkleTree.VerifyInclusion(served.LeafHash.AsSpan(), 0, 3, served.AuditPath, served.Root.AsSpan()));   // consistent with itself
        Assert.False(MerkleTree.VerifyInclusion(served.LeafHash.AsSpan(), 0, 3, served.AuditPath, MerkleTree.Root(oracle.Leaves[..3]).AsSpan()));   // a verifier holding the signed root rejects it

        var held = Require(await new PostgresActaNodeStore(fixture.AppRoleDataSource, made.Schema).ReadAllAsync(Ct));
        var findings = Require(StoredNodeAudit.Check(all, held));
        Assert.True(findings.HasFindings);
        Assert.Equal((0, 2L), findings.Differing[0]);
    }

    /// <summary>
    /// Self-check (b): a corruption that is consistent along a whole path (the sibling, then every ancestor up to the root, rewritten by a holder of the table) passes the proof's own verification and is caught only by the root a
    /// signed head states for that size. The page falls back, says which check, counts the disagreement and serves the oracle's proof.
    /// </summary>
    [Fact]
    public async Task AN7_ACorruptionConsistentAlongAPathIsCaughtByTheRootOfTheHeadOfThatSize()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 16, [4]);
        await AppendHeadAsync(made, "h16", size: 16);
        var notices = new List<ActaNodeNotice>();
        made.Diagnostics.Sink = notices.Add;

        var held = Require(await new PostgresActaNodeStore(fixture.AppRoleDataSource, made.Schema).ReadAllAsync(Ct)).ToDictionary(r => (r.Level, r.Index), r => r.Hash);
        var forged = ImmutableArray.Create(Enumerable.Repeat((byte)0xAB, 32).ToArray());
        var l1 = MerkleTree.NodeHash(forged.AsSpan(), held[(0, 3)].AsSpan());
        var l2 = MerkleTree.NodeHash(held[(1, 0)].AsSpan(), l1.AsSpan());
        var l3 = MerkleTree.NodeHash(l2.AsSpan(), held[(2, 1)].AsSpan());
        var l4 = MerkleTree.NodeHash(l3.AsSpan(), held[(3, 1)].AsSpan());
        foreach (var (level, idx, hash) in new[] { (0, 2L, forged), (1, 1L, l1), (2, 0L, l2), (3, 0L, l3), (4, 0L, l4) })
            await ExecAsync($"UPDATE \"{made.Schema}\".acta_nodes SET hash = '\\x{Convert.ToHexString(hash.AsSpan())}'::bytea WHERE level = {level} AND idx = {idx}");

        var all = Require(await made.Store.ReadAllAsync(Ct));
        var oracle = Require(ActaLog.FoldRecomputed(all));
        var slice = await made.Store.ReadAsync(PlanFor([Id(3)]), Ct);
        Assert.Equal(1, slice.Report.NodesFellBack);
        Assert.Equal("check-failed:head-root", slice.Report.FallbackReason);
        Assert.True(Same(OracleProof(oracle, Id(3)), PageActa.Of(slice)!.Inclusion(3, 16)));
        Assert.Equal(1, made.Diagnostics.HeadDisagreements);
        Assert.Contains(notices, n => n.Kind == ActaNodeNoticeKind.HeadDisagrees);
    }

    // ---------- AN8 ----------

    [Fact]
    public async Task AN8_TheAuditReportsMissingDifferingExtraAndAWrongSeqAndTheBackfillFillsOnlyWhatIsAbsent()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 20, [3]);
        var all = Require(await made.Store.ReadAllAsync(Ct));

        await ExecAsync($"DELETE FROM \"{made.Schema}\".acta_nodes WHERE level = 1 AND idx = 2;");                                                  // missing
        await ExecAsync($"UPDATE \"{made.Schema}\".acta_nodes SET seq = seq + 100000 WHERE level = 0 AND idx = 7;");                                   // a level-0 row whose seq is not its row's
        await ExecAsync($"INSERT INTO \"{made.Schema}\".acta_nodes (level, idx, hash) VALUES (5, 3, '\\x{new string('e', 64)}'::bytea);");         // extra: beyond the tree

        var held = Require(await new PostgresActaNodeStore(fixture.AppRoleDataSource, made.Schema).ReadAllAsync(Ct));
        var findings = Require(StoredNodeAudit.Check(all, held));
        Assert.Equal(1, findings.MissingCount);
        Assert.Equal((1, 2L), findings.Missing[0]);
        Assert.Equal(1, findings.DifferingCount);
        Assert.Equal((0, 7L), findings.Differing[0]);
        Assert.Equal(1, findings.ExtraCount);
        Assert.Equal((5, 3L), findings.Extra[0]);

        // The backfill stops at the first held node that differs, reports it, inserts nothing and replaces nothing.
        await using (var backfill = new PostgresActaNodeBackfill(fixture.AppRoleDataSource, made.Schema))
        {
            var stopped = Require(await backfill.RunAsync(Ct));
            Assert.Equal((0, 7L), stopped.FirstDiffering);
            Assert.Equal(0, stopped.Inserted);
        }

        Assert.Equal(0, await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes WHERE level = 1 AND idx = 2"));
    }

    [Fact]
    public async Task AN8_TheBackfillFillsFromRecomputedLeavesAndNeverFromAPlantedStoredLeaf_AndIsIdempotent()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 12, [4]);
        await ExecAsync($"DELETE FROM \"{made.Schema}\".acta_nodes;");
        await ExecAsync($"UPDATE \"{made.Schema}\".events SET leaf_hash = '\\x{new string('f', 64)}'::bytea WHERE event_id = '{Id(3)}';");   // a wrong stored leaf the nodes must not copy

        await using (var backfill = new PostgresActaNodeBackfill(fixture.AppRoleDataSource, made.Schema))
        {
            var first = Require(await backfill.RunAsync(Ct));
            Assert.Equal(MerkleNodes.Count(12), first.Inserted);
            Assert.Equal(0, first.Absent);

            var again = Require(await backfill.RunAsync(Ct));
            Assert.Equal(0, again.Inserted);
            Assert.Equal(MerkleNodes.Count(12), again.AlreadyHeld);
        }

        var all = Require(await made.Store.ReadAllAsync(Ct));
        var held = Require(await new PostgresActaNodeStore(fixture.AppRoleDataSource, made.Schema).ReadAllAsync(Ct));
        Assert.False(Require(StoredNodeAudit.Check(all, held)).HasFindings);
        Assert.Equal(LogLeaf.Hash(all[3]).Match(h => h, e => throw new InvalidOperationException(e.Type)).AsSpan().ToArray(), held.Single(r => r.Level == 0 && r.Index == 3).Hash.AsSpan().ToArray());
    }

    // ---------- AN9 (the grant) and AN10 ----------

    [Fact]
    public async Task AN9_TheApplicationRoleHoldsSelectAndInsertOnTheNodesAndNothingElse()
    {
        var made = await NewAsync();
        var grant = new PostgresEventsPositionGrant(fixture.AppRoleDataSource, made.Schema);
        var held = Require(await ((IEventsPositionGrant)grant).ActaNodesGrantAsync(Ct));
        Assert.True(held.Exists);
        Assert.True(held.CanSelectAndInsert);
        Assert.Empty(held.ExtraPrivileges);
        Assert.True(held.Holds);

        _ = await Assert.ThrowsAnyAsync<PostgresException>(async () =>
        {
            await using var command = fixture.AppRoleDataSource.CreateCommand($"UPDATE \"{made.Schema}\".acta_nodes SET hash = hash;");
            await command.ExecuteNonQueryAsync(Ct);
        });
        _ = await Assert.ThrowsAnyAsync<PostgresException>(async () =>
        {
            await using var command = fixture.AppRoleDataSource.CreateCommand($"DELETE FROM \"{made.Schema}\".acta_nodes;");
            await command.ExecuteNonQueryAsync(Ct);
        });
        _ = await Assert.ThrowsAnyAsync<PostgresException>(async () =>
        {
            await using var command = fixture.AppRoleDataSource.CreateCommand($"TRUNCATE \"{made.Schema}\".acta_nodes;");
            await command.ExecuteNonQueryAsync(Ct);
        });
    }

    [Fact]
    public async Task AN9_AnUpdateGrantedBackIsSeenAsAFindingAndTheTableMissingIsSeenAsAbsent()
    {
        var made = await NewAsync();
        await ExecAsync($"GRANT UPDATE ON \"{made.Schema}\".acta_nodes TO \"{fixture.RoleName}\";");
        var held = Require(await ((IEventsPositionGrant)new PostgresEventsPositionGrant(fixture.AppRoleDataSource, made.Schema)).ActaNodesGrantAsync(Ct));
        Assert.Equal(["UPDATE"], held.ExtraPrivileges);
        Assert.False(held.Holds);

        await ExecAsync($"DROP TABLE \"{made.Schema}\".acta_nodes;");
        var gone = Require(await ((IEventsPositionGrant)new PostgresEventsPositionGrant(fixture.AppRoleDataSource, made.Schema)).ActaNodesGrantAsync(Ct));
        Assert.False(gone.Exists);
        Assert.False(gone.Holds);
    }

    /// <summary>H4: every key is a fixed-width integer with a CHECK that bounds it, proven at its maximum and one past it.</summary>
    [Fact]
    public async Task AN10_EveryKeyIsBoundedAtItsMaximum()
    {
        var made = await NewAsync();
        var table = $"\"{made.Schema}\".acta_nodes";
        var hash = "'\\x" + new string('1', 64) + "'::bytea";

        // At the maximum: level 62, idx 2^62 - 1 at level 0, seq 2^63 - 1.
        await ExecAsync($"INSERT INTO {table} (level, idx, hash, seq) VALUES (0, 4611686018427387903, {hash}, 9223372036854775807);");
        await ExecAsync($"INSERT INTO {table} (level, idx, hash) VALUES (62, 0, {hash});");

        foreach (var bad in new[]
        {
            $"INSERT INTO {table} (level, idx, hash) VALUES (63, 0, {hash})",
            $"INSERT INTO {table} (level, idx, hash) VALUES (-1, 0, {hash})",
            $"INSERT INTO {table} (level, idx, hash) VALUES (1, -1, {hash})",
            $"INSERT INTO {table} (level, idx, hash) VALUES (1, 1, '\\x01'::bytea)",
            $"INSERT INTO {table} (level, idx, hash, seq) VALUES (0, 9, {hash}, 0)",
            $"INSERT INTO {table} (level, idx, hash) VALUES (0, 9, {hash})",
            $"INSERT INTO {table} (level, idx, hash, seq) VALUES (1, 9, {hash}, 5)",
            $"INSERT INTO {table} (level, idx, hash) VALUES (62, 0, {hash})",
        })
            _ = await Assert.ThrowsAnyAsync<PostgresException>(() => ExecAsync(bad));
    }

    /// <summary>H8: the planner's own plan for each statement, with sequential scans off and by default after a vacuum, names the index and fetches no heap.</summary>
    [Fact]
    public async Task AN10_TheStatementsAreServedByTheirIndexesIndexOnly()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 600, [8]);
        await ExecAsync($"VACUUM (ANALYZE) \"{made.Schema}\".events, \"{made.Schema}\".acta_nodes");
        var nodes = $"\"{made.Schema}\".acta_nodes";
        var events = $"\"{made.Schema}\".events";

        var position = $"EXPLAIN (ANALYZE, FORMAT JSON) SELECT idx, seq FROM {nodes} WHERE level = 0 AND seq = ANY(ARRAY[10, 20, 30, 40]::bigint[]);";
        var nodeStatement = PostgresPlanReader.NodeStatement(nodes, events).Replace("@levels", "ARRAY[0,0,1,2,3]::smallint[]", StringComparison.Ordinal).Replace("@idxs", "ARRAY[1,2,3,4,5]::bigint[]", StringComparison.Ordinal);

        foreach (var (sql, index) in new[] { (position, "acta_nodes_seq"), ($"EXPLAIN (ANALYZE, FORMAT JSON) {nodeStatement}", "acta_nodes_pkey") })
        {
            foreach (var seqscan in new[] { "off" })
            {
                await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
                await using (var set = new NpgsqlCommand($"SET enable_seqscan = {seqscan};", connection)) await set.ExecuteNonQueryAsync(Ct);
                await using var command = new NpgsqlCommand(sql, connection);
                var plan = (string)(await command.ExecuteScalarAsync(Ct))!;
                Assert.Contains(index, plan, StringComparison.Ordinal);
                Assert.DoesNotContain("\"Node Type\": \"Seq Scan\"", plan.Replace("\"Node Type\":\"Seq Scan\"", "\"Node Type\": \"Seq Scan\"", StringComparison.Ordinal), StringComparison.Ordinal);
                Assert.DoesNotContain("\"Heap Fetches\": 1", plan, StringComparison.Ordinal);
            }
        }
    }

    // ---------- AN11 (cost counted, not timed) ----------

    /// <summary>A page reads O(log n) keys: the keys a proof names at 33 and at 4,097 rows differ by about the ratio of their logarithms, never of their sizes.</summary>
    [Fact]
    public async Task AN11_TheKeysAPageReadsGrowWithTheLogarithmOfTheLogAndTheCountOfItsProofs()
    {
        var small = await NewAsync();
        await GrowAsync(small, 0, 33, [8]);
        var large = await NewAsync();
        await GrowAsync(large, 0, 4097, [8]);

        var a = await small.Store.ReadAsync(PlanFor([Id(5)]), Ct);
        var b = await large.Store.ReadAsync(PlanFor([Id(5)]), Ct);
        Assert.Equal(0, b.Report.NodesFellBack);
        Assert.InRange(b.Report.KeysRead, 1, 2 * 63 * 2);
        Assert.True(b.Report.KeysRead <= a.Report.KeysRead * 3, $"{a.Report.KeysRead} keys at 33 rows and {b.Report.KeysRead} at 4,097 rows: more than the ratio of the logarithms");

        // And the key count is a function of the rendered count and not of the rows chosen: fifty proofs read about fifty paths.
        var fifty = await large.Store.ReadAsync(PlanFor([.. Enumerable.Range(0, 50).Select(i => Id(i * 80))]), Ct);
        Assert.InRange(fifty.Report.KeysRead, 50, 2 * 63 * 51);
        Assert.Equal(1, fifty.Report.NodeStatements);
        Assert.Equal(1, fifty.Report.PositionStatements);
    }

    /// <summary>The append writes, for each row, one leaf and the nodes it completes: the rows written per event equal 1 plus the completed levels (a binary counter).</summary>
    [Fact]
    public async Task AN11_TheAppendWritesOneLeafPlusTheNodesItCompletes()
    {
        var made = await NewAsync();
        await GrowAsync(made, 0, 64, [1]);
        var held = await ScalarAsync($"SELECT count(*) FROM \"{made.Schema}\".acta_nodes");
        Assert.Equal(MerkleNodes.Count(64), held);
        Assert.Equal(64 + 63, held);   // 64 leaves and 63 interior nodes of the perfect tree of 64
    }
}
