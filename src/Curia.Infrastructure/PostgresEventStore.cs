using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Retrieval;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Curia.Domain.Search;
using Curia.Infrastructure.Search;
using Npgsql;
using NpgsqlTypes;

namespace Curia.Infrastructure;

/// <summary>
/// The Stage 2 <see cref="IEventStore"/> adapter: Npgsql over the <c>events</c> table
/// db/0001_create_events.sql creates. Held to the identical
/// <c>Curia.Application.Tests.EventStorePortContractTests</c> suite
/// <c>Curia.Application.Tests.InMemory.InMemoryEventStore</c> is (see
/// Curia.Infrastructure.Tests), and mirrors that adapter's shape: a constructor-injected
/// <see cref="TimeProvider"/> (CS-9) is the only source of <c>server_ts</c>, read exactly once
/// per <see cref="AppendAsync"/> call so every event in one batch shares the instant a single
/// batched Postgres transaction would see for one <c>now()</c> read.
///
/// Unlike the in-memory adapter's single in-process <c>lock</c>, concurrency control here has
/// to be real across processes: a Postgres advisory lock (transaction-scoped, released
/// automatically on commit or rollback) serializes concurrent appenders, mirroring the
/// advisory-lock idiom the scoping doc's "Infrastructure notes" section already establishes for
/// epoch sealing. It was keyed on the aggregate id until Stage 4, so appenders of different
/// aggregates never waited for each other; it is keyed on the log now (R6.47), because the Acta
/// needs seq order to be commit order and a per-aggregate lock cannot promise that -- see the
/// comment at the lock in <see cref="AppendAsync"/>.
/// </summary>
public sealed class PostgresEventStore : IEventStore
{
    /// <summary>
    /// The log is the rows at positions above zero: a position is a leaf index (R6.47), the identity starts at 1, and every whole-log read, proof and head is keyed on <c>seq &gt; cursor</c>.
    /// A statement that decides or returns an aggregate's events says so here, so that a version, a read by aggregate and a forward read are of one set of rows (errata G68, R6.65).
    /// A row at <c>seq</c> 0 or below is not in the log; it is not counted, read or honoured (G69 non-property (b) and (c): it is inert, not detected).
    /// </summary>
    internal const string InTheLog = "seq > 0";

    internal const string SelectColumns = "seq, event_id, event_type, aggregate_id, actor_id, payload, server_ts, leaf_hash, signal_target";

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider _clock;
    private readonly ILifecycleAppendGate _gate;
    private readonly string _schema;
    private readonly string _qualifiedTable;
    private readonly SearchIndexRules _searchRules;
    private readonly ActaNodeDiagnostics? _diagnostics;

    /// <summary>
    /// <paramref name="schema"/> defaults to Postgres's own default, "public" -- where
    /// db/0001_create_events.sql creates <c>events</c> in every real deployment. The
    /// parameter exists for Curia.Infrastructure.Tests: <c>EventStorePortContractTests</c>'
    /// contract requires <c>CreateStore()</c> to return "a fresh, empty store" on every call,
    /// including "once per generated case" of its CsCheck property test -- and that property
    /// test runs its generated cases with real, CsCheck-internal concurrency (confirmed by
    /// falsification: a single-append minimal case failed with a spurious
    /// curia/domain/concurrency-conflict against a shared, TRUNCATE-between-calls table,
    /// because a concurrently running case's rows were visible in between). A schema is an
    /// inexpensive, genuinely isolated Postgres relation namespace -- unlike a fresh database
    /// per call (correct but far more expensive) or a shared table (cheap but, as measured,
    /// not actually isolated under concurrent callers) -- so the test fixture provisions one
    /// schema per <c>CreateStore()</c> call and this parameter is how it is threaded through
    /// without changing anything about the production, single-schema shape.
    /// </summary>
    /// <summary>
    /// The advisory-lock key every append takes (R6.47), exposed so a test can hold it and
    /// observe that an append waits. One log, one key, per schema.
    /// </summary>
    public static string SerializationLockKey(string schema) => schema + ":acta";

    /// <summary>
    /// <paramref name="gate"/> is R4.38 (add.)'s lifecycle guard: required, with no default, so no
    /// composition builds a store that forgot it. Every append is classified against it before anything
    /// is written (spec section 4.13).
    /// </summary>
    /// <param name="diagnostics">
    /// Errata G89: where the node path's counters and bounded notices go (an append that wrote no node, a conflict, a read that fell back). One instance is shared by every store the composition makes (<see cref="PostgresAdapters"/>); null drops them.
    /// </param>
    /// <param name="searchRules">
    /// Errata G88: the rules the keyword channel's index rows are written under, which the append writes in its own transaction (R9.75, R11.115). <see cref="ShippedSearchIndexRules.Shipped"/> where omitted;
    /// a test passes its own to see the append write what the rules say.
    /// </param>
    public PostgresEventStore(NpgsqlDataSource dataSource, TimeProvider clock, ILifecycleAppendGate gate, string schema = "public", SearchIndexRules? searchRules = null, ActaNodeDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        _dataSource = dataSource;
        _clock = clock;
        _gate = gate;
        _schema = schema;
        _qualifiedTable = SqlIdentifier.Quote(schema) + ".events";
        _searchRules = searchRules ?? ShippedSearchIndexRules.Shipped;
        _diagnostics = diagnostics;
    }

    public Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(
        AggregateId aggregateId,
        AggregateVersion expectedVersion,
        IReadOnlyList<DomainEvent> events,
        CancellationToken cancellationToken = default) =>
        AppendCoreAsync(aggregateId, expectedVersion, events, condition: null, cancellationToken);

    public Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(
        AggregateId aggregateId,
        AggregateVersion expectedVersion,
        IReadOnlyList<DomainEvent> events,
        StreamCondition condition,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return AppendCoreAsync(aggregateId, expectedVersion, events, condition, cancellationToken);
    }

    // R6.60 (errata G57): the guard is counted, read and evaluated inside AppendCoreAsync, under the log's lock.
    public Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(
        AggregateId aggregateId,
        AggregateVersion expectedVersion,
        IReadOnlyList<DomainEvent> events,
        StreamCondition? condition,
        AppendGuard guard,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return AppendCoreAsync(aggregateId, expectedVersion, events, condition, cancellationToken, guard);
    }

    /// <summary>
    /// The one core every INSERT into <c>events</c> passes (R4.38 (add.)): the lifecycle gate is asked
    /// after the batch is admitted and before a connection is opened, so a refused append costs no round
    /// trip and writes nothing.
    ///
    /// Three round trips inside one transaction -- advisory lock, version check, batched
    /// insert -- not one. The scoping doc's "single batched insert returning seq" describes
    /// the *insert* of however many events a single call carries (one INSERT, many VALUES
    /// rows, never N separate INSERTs); it is not a claim that optimistic-concurrency
    /// checking has to be folded into that same statement. Cramming the version check into
    /// the INSERT itself (a WHERE-gated CTE) was tried and rejected: correctness there
    /// depends on the advisory lock being taken strictly before the version is read, and
    /// Postgres does not guarantee evaluation order across sibling CTEs -- a real hazard for
    /// a check that exists specifically to be safe under concurrent access, not a
    /// micro-optimization worth risking that on.
    /// </summary>
    [SuppressMessage(
        "Reliability",
        "CA2007:Consider calling ConfigureAwait on the awaited task",
        Justification = "Every explicit await below already calls ConfigureAwait(false) (matches " +
            "Curia.AuthN's convention). The remaining, unfixable flags are the compiler-generated " +
            "DisposeAsync() awaits `await using` inserts at scope exit, which offer no ConfigureAwait " +
            "call site to attach to; this project has no SynchronizationContext to avoid resuming on " +
            "(a server-side data adapter, not UI or a library shared with one), so there is nothing for " +
            "ConfigureAwait to protect here even if it were expressible.")]
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The only interpolated text is _qualifiedTable, computed once in the " +
            "constructor from QuoteIdentifier(schema) -- never caller-supplied per call -- and every " +
            "per-call value (aggregateId, the lock key) is bound through a parameterized " +
            "NpgsqlParameter, never concatenated into CommandText.")]
    private async Task<Result<IReadOnlyList<AppendedEvent>>> AppendCoreAsync(
        AggregateId aggregateId,
        AggregateVersion expectedVersion,
        IReadOnlyList<DomainEvent> events,
        StreamCondition? condition,
        CancellationToken cancellationToken,
        AppendGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(events);

        if (events.Count == 0)
            return Result<IReadOnlyList<AppendedEvent>>.Fail(DomainErrors.EmptyAppendBatch());

        // Serialized before the connection is opened, not inside BuildInsertCommand, because
        // this step can now refuse the batch (see SerializePayload): a refusal has to happen
        // before any transaction exists, so a batch this store will not accept costs no
        // round trip and leaves no rolled-back work behind.
        var payloads = new string[events.Count];
        for (var i = 0; i < events.Count; i++)
        {
            if (!SerializePayload(events[i].Payload).TryGetValue(out var payloadText, out var payloadError))
                return Result<IReadOnlyList<AppendedEvent>>.Fail(payloadError!);
            payloads[i] = payloadText;
        }

        if (LifecycleAppendGuard.Check(_gate, expectedVersion, events) is { } refused)
            return Result<IReadOnlyList<AppendedEvent>>.Fail(refused);

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var lockCommand = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@lockkey, 0));", connection, transaction))
        {
            // One lock for the whole log, not one per aggregate -- R6.47. The Acta's leaf order
            // is ascending seq, and a leaf index is a position, so the order in which events
            // become *visible* must be the order of their seq values. IDENTITY does not give
            // that on its own: two transactions can take seq 10 and 11 and commit in the other
            // order, and a tree folded between the two commits puts the event with seq 11 at
            // leaf 9 -- then, once seq 10 lands, at leaf 10. A head signed over the first tree
            // is a head no consistency proof can ever reach from the second: the log would fork
            // under its own operator with nobody having done anything wrong. Holding one
            // transaction-scoped lock from before the INSERT until commit makes seq order and
            // commit order the same order. The per-aggregate version check below still runs
            // under it, so the optimistic-concurrency contract is unchanged; what changed is
            // that appends to different aggregates now wait for each other for the length of
            // one insert. Stated as the cost it is: append throughput is bounded by one
            // round trip's lock hold, and does not grow with the length of the log.
            //
            // Keyed on the schema, not a constant: two isolated per-test schemas (see the schema
            // parameter's remarks) are two logs, and must not serialize against each other.
            lockCommand.Parameters.Add(new NpgsqlParameter("lockkey", NpgsqlDbType.Text) { Value = SerializationLockKey(_schema) });
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        long actualVersionValue;
        await using (var countCommand = new NpgsqlCommand(
            $"SELECT count(*) FROM {_qualifiedTable} WHERE aggregate_id = @agg AND {InTheLog};", connection, transaction))
        {
            countCommand.Parameters.Add(new NpgsqlParameter("agg", NpgsqlDbType.Text) { Value = aggregateId.Value });
            actualVersionValue = (long)(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }

        if (actualVersionValue != expectedVersion.Value)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            var actualVersion = AggregateVersion.From(actualVersionValue)
                .Match(v => v, e => throw new InvalidOperationException($"Impossible negative version from count(*): {e.Title}"));
            return Result<IReadOnlyList<AppendedEvent>>.Fail(
                DomainErrors.ConcurrencyConflict(aggregateId, expectedVersion, actualVersion));
        }

        // R6.56: the condition stream's version is read here, under the lock taken above and in the same
        // transaction as the insert, so the decision the caller made on it and this append are one act.
        if (condition is not null)
        {
            long conditionVersionValue;
            await using (var conditionCommand = new NpgsqlCommand(
                $"SELECT count(*) FROM {_qualifiedTable} WHERE aggregate_id = @agg AND {InTheLog};", connection, transaction))
            {
                conditionCommand.Parameters.Add(new NpgsqlParameter("agg", NpgsqlDbType.Text) { Value = condition.Aggregate.Value });
                conditionVersionValue = (long)(await conditionCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            }

            if (conditionVersionValue != condition.Expected.Value)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                var conditionVersion = AggregateVersion.From(conditionVersionValue)
                    .Match(v => v, e => throw new InvalidOperationException($"Impossible negative version from count(*): {e.Title}"));
                return Result<IReadOnlyList<AppendedEvent>>.Fail(
                    DomainErrors.ConditionConflict(condition.Aggregate, condition.Expected, conditionVersion));
            }
        }

        // R6.60 (errata G57): the guard is judged here -- under the lock, after the stream checks, before the INSERT -- so a commit that
        // landed after the caller's read and before this lock was taken is in the delta. An empty delta proves only that nothing changed
        // since the read and calls nothing. A delta over the cap is counted (a count limited to cap + 1 rows, which
        // returns one scalar; whether the plan is index-only is P4's measurement and no test's) and refused before the function is called (LCB9).
        if (guard is not null)
        {
            var refusal = await EvaluateGuardAsync(connection, transaction, guard, cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Result<IReadOnlyList<AppendedEvent>>.Fail(refusal);
            }
        }

        // Errata G89, R6.70: the frontier of the stored tree, read under the lock and after the guard, so the nodes this append writes are of the log it appends to. When the table does not cover the log (a log from before
        // db/0010, or a faulted backfill) no node is written and the row is appended as it always was: a node over a gap is a wrong node, and only `backfill-nodes` fills the table.
        var frontier = await ActaNodeWriter.ReadFrontierAsync(connection, transaction, SqlIdentifier.Quote(_schema), cancellationToken).ConfigureAwait(false);
        if (!frontier.Covers) _diagnostics?.Report(ActaNodeNoticeKind.WriteSkipped, "not-covered");

        // Errata G94, R11.125: whether the counted-standing ledger covers the log, read under the lock before the INSERT, and the key a moderation record is written with (the database's md5 of the root row's author). An uncovered log is appended to
        // as it always was: a ledger row over a gap is a wrong total, and only `curia-operator backfill-posture` fills the table.
        var quotedSchema = SqlIdentifier.Quote(_schema);
        var ledgerCovers = await PostgresPostureLedger.CoversAsync(connection, transaction, quotedSchema, cancellationToken).ConfigureAwait(false);
        var moderatedKey = events.Any(ev => ev.Type.Value == FlagProjector.ModerationAppliedType)
            ? await PostgresPostureLedger.ModerationKeyAsync(connection, transaction, _qualifiedTable, aggregateId, events, cancellationToken).ConfigureAwait(false)
            : null;

        // R6.69: the column holds microseconds, so the instant is cut to them here and the leaf below is of the value the column will hold; a leaf of a seventh digit the row cannot keep
        // would be a leaf no recomputation from the row reproduces.
        var serverTimestamp = ServerTimestamp.At(TruncatedToMicroseconds(_clock.GetUtcNow()));

        // R6.69: the leaf of each row, from the six things the row is made of (seq is no member, R6.46), computed before the INSERT and written in it. The payload is the one MapRow
        // will read back (the stored text, parsed and put in canonical member order), so the leaf is of the row as a reader sees it and not of the caller's tree.
        var leaves = new byte[events.Count][];
        for (var i = 0; i < events.Count; i++)
        {
            var asRead = JsonReader.ParseUnrestricted(Encoding.UTF8.GetBytes(payloads[i])).Bind(CanonicalJson.InCanonicalMemberOrder);
            if (!asRead.TryGetValue(out var payloadAsRead, out var readError))
                return Result<IReadOnlyList<AppendedEvent>>.Fail(readError!);
            if (!LogLeaf.Hash(aggregateId, serverTimestamp, events[i] with { Payload = payloadAsRead }).TryGetValue(out var leaf, out var leafError))
                return Result<IReadOnlyList<AppendedEvent>>.Fail(leafError!);
            leaves[i] = [.. leaf];
        }

        var appended = new List<AppendedEvent>(events.Count);
        await using (var insertCommand = BuildInsertCommand(_qualifiedTable, connection, transaction, aggregateId, serverTimestamp, events, payloads, leaves, moderatedKey))
        await using (var reader = await insertCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                appended.Add(MapRow(reader));
        }

        // R6.69: what was written is checked against what a reader recomputes from the row as read back, before the commit. A row whose stored leaf is not its row's leaf is never committed
        // by this store: the transaction is disposed, which rolls it back, and the append throws (a bug in the one function both sides call, not a modeled outcome).
        foreach (var row in appended)
        {
            var expected = LogLeaf.Hash(row).Match(h => LogEntries.Prefixed(h), e => throw new InvalidOperationException($"The appended row has no leaf: {e.Type}"));
            if (!string.Equals(row.StoredLeafHash, expected, StringComparison.Ordinal))
                throw new InvalidOperationException("The leaf this append computed is not the leaf of the row it wrote; nothing was committed (R6.69).");
        }

        // Errata G88, R9.75, R11.115: the keyword channel's rows of each discussion post, written on this connection and in this transaction, so a post is searchable at the instant it is served and a post that
        // cannot be indexed is not stored. No try: a fault here is the append's, the transaction is disposed and rolled back, and the caller sees what it sees for any other store fault.
        foreach (var row in appended)
        {
            if (_searchRules.Index(row) is { } indexed)
                await SearchIndexWriter.WriteAsync(connection, transaction, SqlIdentifier.Quote(_schema), _searchRules.Version, indexed, skipExisting: false, cancellationToken).ConfigureAwait(false);
        }

        // Errata G94, R11.125: the ledger rows the appended events cause and the cursor, in this connection, this transaction and under this lock, after the INSERT returned the rows' seq. No ON CONFLICT: a row the table holds that the log
        // does not account for fails the append (the transaction is disposed and rolled back). Written only when the ledger covers the log; an append that causes no row writes the cursor alone.
        if (ledgerCovers)
        {
            var causes = await PostureLedger.RowsForAsync(appended, new PostgresPostureSource(connection, transaction, quotedSchema), cancellationToken).ConfigureAwait(false);
            await PostgresPostureLedger.WriteAsync(connection, transaction, quotedSchema, causes, appended.Max(r => r.Seq.Value), cancellationToken).ConfigureAwait(false);
        }

        // Errata G89, R6.70: the nodes of the rows just appended and of every perfect subtree they complete, in this connection, this transaction and under this lock, after the INSERT returned the rows' seq. No ON CONFLICT: a
        // conflict is a row the table holds that the log does not account for, the append fails (the transaction is disposed and rolled back) and the operator is told, never a swallowed node nobody checked.
        if (frontier.Covers)
        {
            try
            {
                await ActaNodeWriter.WriteAsync(connection, transaction, SqlIdentifier.Quote(_schema), frontier, [.. appended.Select(r => r.Seq.Value)], [.. leaves.Select(l => System.Collections.Immutable.ImmutableArray.Create(l))], cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                _diagnostics?.Report(ActaNodeNoticeKind.WriteConflict, "first leaf index " + frontier.Size.ToString(System.Globalization.CultureInfo.InvariantCulture));
                throw;
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        // Defensive, not load-bearing: the INSERT's source list is already in call order and
        // Postgres RETURNING for a single non-parallel INSERT observably preserves it, but
        // ORDER BY seq in BuildInsertCommand's SQL is the actual guarantee this relies on --
        // sorting again here costs nothing and removes any doubt for a reader of this method.
        appended.Sort(static (a, b) => a.Seq.CompareTo(b.Seq));
        return Result<IReadOnlyList<AppendedEvent>>.Ok(appended);
    }

    /// <summary>
    /// R6.60: the events after the guard's position, counted then read on the append's own connection and transaction, and the verdict of the guard's function
    /// over them. Returns the error to answer when the append must not go on, or <see langword="null"/> to proceed. A throw leaves the method and the caller's
    /// transaction is disposed (rolled back); it is never read as a pass.
    /// </summary>
    [SuppressMessage(
        "Reliability",
        "CA2007:Consider calling ConfigureAwait on the awaited task",
        Justification = "See AppendCoreAsync's identical suppression: the flags left are `await using`'s compiler-generated DisposeAsync() awaits.")]
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The only interpolated text is _qualifiedTable and the SelectColumns constant; every per-call value is a bound parameter.")]
    private async Task<Error?> EvaluateGuardAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        AppendGuard guard,
        CancellationToken cancellationToken)
    {
        long delta;
        await using (var countCommand = new NpgsqlCommand(
            $"SELECT count(*) FROM (SELECT 1 FROM {_qualifiedTable} WHERE seq > @after LIMIT @cap) d;", connection, transaction))
        {
            countCommand.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Bigint) { Value = guard.After.Value });
            countCommand.Parameters.Add(new NpgsqlParameter("cap", NpgsqlDbType.Bigint) { Value = (long)AppendGuard.DeltaCap + 1 });
            delta = (long)(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }

        if (delta == 0)
            return null;

        if (delta > AppendGuard.DeltaCap)
            return DomainErrors.AppendDeltaTooLarge();

        IReadOnlyList<AppendedEvent> events;
        await using (var readCommand = new NpgsqlCommand(
            $"SELECT {SelectColumns} FROM {_qualifiedTable} WHERE seq > @after ORDER BY seq;", connection, transaction))
        {
            readCommand.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Bigint) { Value = guard.After.Value });
            events = await ReadRowsAsync(readCommand, cancellationToken).ConfigureAwait(false);
        }

        return guard.Evaluate(events).Match<Error?>(
            proceed: () => null,
            refuse: error => error,
            redecide: DomainErrors.AppendRedecide);
    }

    /// <summary>
    /// Errata G87, R11.113: a <see cref="ReadPlan"/> answered in one <c>REPEATABLE READ, READ ONLY</c> snapshot, each clause by the index it names, each row with its R6.47 index. The default
    /// of <see cref="IPositionedEventReader"/> reads the whole log; this does not.
    /// </summary>
    public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default) =>
        PostgresPlanReader.ReadAsync(_dataSource, _qualifiedTable, plan, _diagnostics, cancellationToken);

    [SuppressMessage(
        "Reliability",
        "CA2007:Consider calling ConfigureAwait on the awaited task",
        Justification = "See AppendAsync's identical suppression: the flags left after every " +
            "explicit await already has ConfigureAwait(false) are `await using`'s compiler-generated " +
            "DisposeAsync() awaits, which have no call site to attach one to.")]
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "See AppendAsync's identical suppression: the only interpolated text is " +
            "_qualifiedTable, computed once in the constructor, never caller-supplied per call.")]
    public async Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(
        AggregateId aggregateId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                $"SELECT {SelectColumns} FROM {_qualifiedTable} WHERE aggregate_id = @agg AND {InTheLog} ORDER BY seq;", connection);
            command.Parameters.Add(new NpgsqlParameter("agg", NpgsqlDbType.Text) { Value = aggregateId.Value });

            return Result<IReadOnlyList<AppendedEvent>>.Ok(await ReadRowsAsync(command, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception e) when (PostgresStoreFaults.IsStoreFault(e, cancellationToken))
        {
            // R11.71: a fault of the store is thrown, never returned as a failed Result, which a caller can read as an empty log.
            throw PostgresStoreFaults.Unreadable(e);
        }
    }

    [SuppressMessage(
        "Reliability",
        "CA2007:Consider calling ConfigureAwait on the awaited task",
        Justification = "See AppendAsync's identical suppression: the flags left after every " +
            "explicit await already has ConfigureAwait(false) are `await using`'s compiler-generated " +
            "DisposeAsync() awaits, which have no call site to attach one to.")]
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "See AppendAsync's identical suppression: the only interpolated text is " +
            "_qualifiedTable, computed once in the constructor, never caller-supplied per call.")]
    public async Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(
        EventSequence afterSeq,
        int? maxCount = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                // "LIMIT @limit" with a NULL @limit is "LIMIT ALL" per Postgres semantics -- no
                // limit -- so maxCount: null needs no separate SQL text/branch.
                $"SELECT {SelectColumns} FROM {_qualifiedTable} WHERE seq > @after ORDER BY seq LIMIT @limit;", connection);
            command.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Bigint) { Value = afterSeq.Value });

            var limitParameter = new NpgsqlParameter("limit", NpgsqlDbType.Bigint);
            // Written as an if/else, not a `maxCount is { } m ? m : DBNull.Value` conditional
            // expression: the ternary's common type is object, and CA1508 cannot see that boxing
            // a null int? produces a real null reference (not a boxed default(int?)), so it
            // reports the DBNull.Value arm as unreachable dead code -- it is not.
            if (maxCount is { } limit)
                limitParameter.Value = limit;
            else
                limitParameter.Value = DBNull.Value;
            command.Parameters.Add(limitParameter);

            return Result<IReadOnlyList<AppendedEvent>>.Ok(await ReadRowsAsync(command, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception e) when (PostgresStoreFaults.IsStoreFault(e, cancellationToken))
        {
            // R11.71: see ReadByAggregateAsync.
            throw PostgresStoreFaults.Unreadable(e);
        }
    }

    [SuppressMessage(
        "Reliability",
        "CA2007:Consider calling ConfigureAwait on the awaited task",
        Justification = "See AppendAsync's identical suppression: the flag left after the explicit " +
            "await already has ConfigureAwait(false) is `await using`'s compiler-generated " +
            "DisposeAsync() await, which has no call site to attach one to.")]
    private static async Task<IReadOnlyList<AppendedEvent>> ReadRowsAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var rows = new List<AppendedEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(MapRow(reader));
        return rows;
    }

    /// <summary>
    /// One multi-row VALUES INSERT for however many events the batch carries -- "a single
    /// batched insert returning seq" (scoping doc, "Infrastructure notes"). RETURNING pulls
    /// back every column, not only seq/server_ts, so the row this method hands back is read
    /// straight from Postgres through the identical <see cref="MapRow"/> every read path uses
    /// -- including the payload's JSONB round trip -- rather than reassembling the result
    /// from the caller's original in-memory <see cref="DomainEvent"/> values.
    /// </summary>
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Every event-carried value (event_id, event_type, actor_id, payload) is bound " +
            "through a parameterized NpgsqlParameter below, never concatenated into CommandText. The " +
            "only text this method appends to the SQL string is the loop index i (an int this method " +
            "computes itself, not caller-supplied text), the SelectColumns constant, and " +
            "qualifiedTable -- computed once in the constructor from QuoteIdentifier(schema), never " +
            "caller-supplied text either -- so there is no path from a DomainEvent's field values, or " +
            "from unescaped user input of any kind, to the command text CA2100 is warning about.")]
    private static NpgsqlCommand BuildInsertCommand(
        string qualifiedTable,
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        AggregateId aggregateId,
        ServerTimestamp serverTimestamp,
        IReadOnlyList<DomainEvent> events,
        string[] payloads,
        byte[][] leaves,
        string? moderatedKey)
    {
        var command = new NpgsqlCommand { Connection = connection, Transaction = transaction };
        var sql = new StringBuilder(
            $"WITH ins AS (INSERT INTO {qualifiedTable} (event_id, event_type, aggregate_id, actor_id, payload, server_ts, leaf_hash, signal_target, moderated_author_md5) VALUES ");

        for (var i = 0; i < events.Count; i++)
        {
            if (i > 0)
                sql.Append(", ");
            sql.Append("(@id").Append(i).Append(", @type").Append(i).Append(", @agg, @actor").Append(i)
                .Append(", @payload").Append(i).Append(", @ts, @leaf").Append(i).Append(", @target").Append(i).Append(", @mod").Append(i).Append(')');

            var domainEvent = events[i];
            command.Parameters.Add(new NpgsqlParameter($"id{i}", NpgsqlDbType.Text) { Value = domainEvent.Id.Value });
            command.Parameters.Add(new NpgsqlParameter($"type{i}", NpgsqlDbType.Text) { Value = domainEvent.Type.Value });
            command.Parameters.Add(new NpgsqlParameter($"actor{i}", NpgsqlDbType.Text)
            {
                Value = domainEvent.Actor is { } actor ? actor.Value : DBNull.Value,
            });
            command.Parameters.Add(new NpgsqlParameter($"payload{i}", NpgsqlDbType.Jsonb)
            {
                Value = payloads[i],
            });
            command.Parameters.Add(new NpgsqlParameter($"leaf{i}", NpgsqlDbType.Bytea) { Value = leaves[i] });
            // R11.6 (add.): the signal target of a vote or verification, read from its signed envelope by the reader the verification fold uses; NULL for any other row. Never SQL over the canonical text.
            command.Parameters.Add(new NpgsqlParameter($"target{i}", NpgsqlDbType.Text) { Value = (object?)SignalTargetColumn.Of(domainEvent) ?? DBNull.Value });
            // Errata G94 (Q-E): a moderation record carries the database's md5 of its stream root's author; every other row carries NULL (the column's CHECK refuses anything else).
            command.Parameters.Add(new NpgsqlParameter($"mod{i}", NpgsqlDbType.Text) { Value = domainEvent.Type.Value == FlagProjector.ModerationAppliedType && moderatedKey is not null ? moderatedKey : DBNull.Value });
        }

        command.Parameters.Add(new NpgsqlParameter("agg", NpgsqlDbType.Text) { Value = aggregateId.Value });
        command.Parameters.Add(new NpgsqlParameter("ts", NpgsqlDbType.TimestampTz) { Value = serverTimestamp.Value });

        sql.Append("RETURNING ").Append(SelectColumns).Append(") SELECT ").Append(SelectColumns).Append(" FROM ins ORDER BY seq;");
        command.CommandText = sql.ToString();
        return command;
    }

    private static DateTimeOffset TruncatedToMicroseconds(DateTimeOffset instant) =>
        new(instant.Ticks - (instant.Ticks % 10), instant.Offset);

    /// <summary>
    /// Payload -&gt; JSON text for the jsonb parameter, in two steps that answer two different
    /// questions -- <i>may this be stored at all</i>, and <i>what text goes in the column</i>.
    ///
    /// <b>Admission</b> is decided by <see cref="CanonicalJson.CanonicalizeWithNfc"/>, the
    /// Cūria profile, with its bytes discarded (R11.24, errata E12). <b>Storage</b> is rendered
    /// by the pure <see cref="CanonicalJson.Canonicalize"/> (RFC 8785, no NFC) -- storage is
    /// not signing or verification, R6.9's NFC mandate governs content that will be signed or
    /// verified, and NFC-normalizing a payload on its way into the system of record would be a
    /// mutation sec. 6.4 forbids outright.
    ///
    /// That "storage is not signing" defence, which this method used to give for using the
    /// pure profile throughout, is sound for what gets *written* and does not carry over to
    /// what gets *admitted*. Admission only ever refuses, and refusing mutates nothing, so the
    /// no-mutation invariant has nothing to say about admitting less. What does have something
    /// to say is R11.9: this table is the system of record. A payload whose member names
    /// collide only after NFC -- precomposed <c>café</c> against <c>cafe</c> + U+0301 -- has a
    /// pure canonical form, so the old check passed it, and <c>jsonb</c> compares keys bytewise
    /// so it retains both members (measured against this fixture's PostgreSQL 18.4:
    /// <c>'{"café":1,"café":2}'::jsonb</c> keeps both). Round-tripping is lossless
    /// and nothing is lost today. But <see cref="CanonicalJson.CanonicalizeWithNfc"/> fails on
    /// that same tree with <c>curia/canon/duplicate-normalized-key</c>, so the moment event
    /// payloads are digested into a Merkle leaf or an <i>Acta</i> entry -- sec. 9's dump
    /// manifests -- the table would already hold rows that cannot be canonicalized for the
    /// purpose, and the defect would surface at signing time rather than at write time. The
    /// tightening is narrow by construction: a payload full of NFD text still passes; only a
    /// collision is refused.
    ///
    /// The failure this propagates is real, not ceremonial, and this call site is why errata
    /// E10 exists. <see cref="CanonicalJson.Canonicalize"/> rejects an object carrying two
    /// members with the same name (R6.38), and a <see cref="DomainEvent"/>'s payload is a
    /// <see cref="JsonValue"/> tree a caller may have built in memory rather than parsed, so
    /// no earlier layer has necessarily inspected it. Before that rejection existed this
    /// method's own doc comment asserted "Canonicalize never fails" and threw on the branch
    /// that could not happen -- and a duplicate-membered payload was written to Postgres,
    /// whose <c>jsonb</c> input conversion resolves duplicate keys last-wins
    /// (<c>'{"a":1,"a":2}'::jsonb</c> is <c>{"a": 2}</c>), so the event table silently kept a
    /// document that was not the one the caller appended. Refusing the append is the only
    /// outcome compatible with an append-only system of record: there is no repair the
    /// no-mutation invariant (R6.12-R6.17) would permit, and storing a collapsed payload is
    /// data loss in the one table that is supposed to be the system of record.
    ///
    /// Two walks of the tree, then, not one, and deliberately so: the admission verdict and the
    /// stored rendering come from two different functions because they answer two different
    /// questions, and collapsing them into one call would mean either storing NFC-normalized
    /// text (a mutation) or admitting what cannot be signed (the hazard above). A raw duplicate
    /// still reports <c>curia/admit/duplicate-key</c> and not the normalized slug, because
    /// <see cref="CanonicalJson.CanonicalizeWithNfc"/> preserves errata E1's precedence between
    /// the two predicates -- this method does not re-derive it.
    /// </summary>
    private static Result<string> SerializePayload(JsonValue payload) =>
        CanonicalJson.CanonicalizeWithNfc(payload)
            .Bind(_ => CanonicalJson.Canonicalize(payload))
            .Map(bytes => Encoding.UTF8.GetString(bytes.Span));

    /// <summary>
    /// Reconstructs an <see cref="AppendedEvent"/> from one row shaped like
    /// <see cref="SelectColumns"/>. Every <c>Result&lt;T&gt;.Fail</c> branch below is corrupt-data,
    /// not a modeled domain outcome -- every value in <c>events</c> was written by this exact
    /// adapter after the same typed constructors already validated it (CS-10: "exceptions are
    /// reserved for bugs and infrastructure faults"), so a failure here means the row did not
    /// come from this adapter's own INSERT path, which is exactly the "bug or infrastructure
    /// fault" tier. That holds for the payload's reordering step too: the one condition
    /// <see cref="CanonicalJson.InCanonicalMemberOrder"/> fails on is an object with duplicate
    /// member names, which <c>jsonb</c> cannot produce (its input conversion resolves
    /// duplicates last-wins, so the value in the column never has any) and which
    /// <see cref="SerializePayload"/> refuses before the INSERT in any case.
    /// </summary>
    internal static AppendedEvent MapRow(NpgsqlDataReader reader)
    {
        var seq = EventSequence.From(reader.GetInt64(0))
            .Match(v => v, e => throw new InvalidOperationException($"Corrupt events.seq: {e.Title}"));
        var eventId = EventId.Create(reader.GetString(1))
            .Match(v => v, e => throw new InvalidOperationException($"Corrupt events.event_id: {e.Title}"));
        var eventType = EventType.Create(reader.GetString(2))
            .Match(v => v, e => throw new InvalidOperationException($"Corrupt events.event_type: {e.Title}"));
        var aggregateId = AggregateId.Create(reader.GetString(3))
            .Match(v => v, e => throw new InvalidOperationException($"Corrupt events.aggregate_id: {e.Title}"));
        ActorId? actorId = reader.IsDBNull(4)
            ? null
            : ActorId.Create(reader.GetString(4)).Match(
                v => (ActorId?)v,
                e => throw new InvalidOperationException($"Corrupt events.actor_id: {e.Title}"));

        // Two steps, and the second one is the port promise R11.23 states, not a tidy-up.
        // jsonb is a parsed binary form, not the text this adapter handed it: it re-sorts every
        // object's keys by its own rule -- key length first, then bytewise -- so the RFC 8785
        // order SerializePayload wrote is emphatically not the order that comes back
        // ({"z":1,"longer_key_b":2,"a":3} appended reads as {"a": 3, "z": 1, "longer_key_b": 2},
        // measured against PostgreSQL 18.4). The ordering is lost inside the database, so it
        // has to be re-established here, on the way out. Restoring it is deterministic and
        // costs nothing in fidelity: member order is not information in JSON, so this changes
        // no fact, and the alternative -- letting the payload out in jsonb's order -- left the
        // in-memory adapter the more faithful of the two, which is the E11 shape (R11.22).
        var payloadText = reader.GetString(5);
        var payload = JsonReader.ParseUnrestricted(Encoding.UTF8.GetBytes(payloadText))
            .Bind(CanonicalJson.InCanonicalMemberOrder)
            .Match(v => v, e => throw new InvalidOperationException($"Corrupt events.payload (not valid JSON): {e.Title}"));

        var serverTimestamp = ServerTimestamp.At(reader.GetFieldValue<DateTimeOffset>(6));

        // R6.69: what the column says, in the wire form; null for a row with none. A value that is not 32 bytes cannot be here (the column's CHECK) and is not guessed at.
        var storedLeaf = reader.IsDBNull(7) ? null : LogEntries.Prefixed([.. reader.GetFieldValue<byte[]>(7)]);
        var storedTarget = reader.IsDBNull(8) ? null : reader.GetString(8);

        return new AppendedEvent(seq, aggregateId, serverTimestamp, new DomainEvent(eventId, eventType, actorId, payload), storedLeaf, storedTarget);
    }
}
