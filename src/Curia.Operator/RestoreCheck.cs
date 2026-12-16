using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Curia.Infrastructure;

namespace Curia.OperatorTool;

/// <summary>
/// Errata G120, R12.23, R10.120: <c>curia-operator restore-check</c>. Opens every restored copy read-only and writes nothing; holds each to the signed heads it carries under the log key the owner announced (a
/// file, never a source's own <c>log.key</c> row); checks every head, with the rows recomputed and the stored leaf column never an input; and reports per source what its rows prove, where the damage lies, and
/// what derived state is missing. The report carries identifiers and counts only: a log index, a size, an event type, a thumbprint kid of the announced file, a source's position, and, in a fork, the two roots
/// the log key signed. It never carries a payload, a row's root, a key or a connection.
/// </summary>
public static class RestoreCheckVerb
{
    private static readonly CultureInfo N = CultureInfo.InvariantCulture;

    /// <summary>The rank when several outcomes apply: a fork, then damage, then a source that could not be checked, then none (the help says why 7 outranks 8 here).</summary>
    private const int Listed = 20;

    /// <summary>An environment variable's name: letters, digits and underscores, not beginning with a digit. Anything else (a connection string has <c>=</c> and <c>;</c>) is not a name.</summary>
    private static bool IsVariableName(string value) =>
        value.Length > 0 && !char.IsAsciiDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private sealed record Arguments(string? KeysPath, List<string> Kids, List<string> Variables, List<string> RetainedPaths, string? Error);

    private static Arguments Parse(IReadOnlyList<string> argv)
    {
        string? keys = null;
        var kids = new List<string>();
        var variables = new List<string>();
        var retained = new List<string>();
        for (var i = 0; i < argv.Count; i++)
        {
            var flag = argv[i];
            if (flag is not ("--log-keys" or "--log-kid" or "--source-var" or "--retained-head"))
                return new Arguments(null, [], [], [], $"unexpected argument '{flag}'. restore-check takes --log-keys, --log-kid, --source-var and --retained-head.");
            if (i + 1 >= argv.Count)
                return new Arguments(null, [], [], [], $"{flag} needs a value.");

            var value = argv[++i];
            switch (flag)
            {
                case "--log-keys":
                    if (keys is not null) return new Arguments(null, [], [], [], "--log-keys is given once.");
                    keys = value;
                    break;
                case "--log-kid":
                    kids.Add(value);
                    break;
                case "--source-var":
                    // A connection string on a command line is visible in a process list: the verb takes the name of a variable and refuses a value that is not a name.
                    if (!IsVariableName(value))
                        return new Arguments(null, [], [], [], "--source-var takes the NAME of an environment variable that holds a connection string, not the connection string itself.");
                    variables.Add(value);
                    break;
                default:
                    retained.Add(value);
                    break;
            }
        }

        if (keys is null) return new Arguments(null, [], [], [], "--log-keys <file> is required: the log's public key as the owner announced it, saved from GET /v1/log/jwks or kept from when it was published.");
        if (variables.Count == 0) return new Arguments(null, [], [], [], "at least one --source-var <NAME> is required.");
        return new Arguments(keys, kids, variables, retained, null);
    }

    private sealed record SourceResult(int Number, LogHeadReport Report, ImmutableArray<(long Size, HeadVerdictKind Kind)> Retained, bool Damaged, bool NotChecked);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The source is opened in a try that only refuses a value that is no connection string, and is disposed by the await using that follows.")]
    public static async Task<int> RunAsync(
        IReadOnlyList<string> argv,
        Func<string, string?> readVariable,
        TimeProvider clock,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(readVariable);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        var parsed = Parse(argv);
        if (parsed.Error is { } usage)
        {
            await stderr.WriteLineAsync("error: " + usage).ConfigureAwait(false);
            return ExitCode.Usage;
        }

        // The announced key is read first, so a missing key never reads a source.
        if (!AnnouncedLogKeys.Read(parsed.KeysPath!).TryGetValue(out var announced, out var keyError))
        {
            await stderr.WriteLineAsync($"error: {keyError!.Type}: {keyError.Detail}").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        var missingKid = parsed.Kids.FirstOrDefault(k => !announced!.Kids.Contains(k, StringComparer.Ordinal));
        if (missingKid is not null)
        {
            await stderr.WriteLineAsync("error: a --log-kid is not the thumbprint of any key in the announced file: compare the kids this verb prints with the announcement.").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        var retainedHeads = new List<SignedHead>();
        var unverifiedRetained = 0;
        foreach (var path in parsed.RetainedPaths)
        {
            byte[] bytes;
            try
            {
                if (new FileInfo(path).Length > 64 * 1024) throw new IOException();
                bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                await stderr.WriteLineAsync("error: a --retained-head file could not be read.").ConfigureAwait(false);
                return ExitCode.Environment;
            }

            if (!JsonReader.Parse(bytes, AdmitLimits.Default).TryGetValue(out var body, out _) || LogHeadAgreement.ReadRetained(body!) is not { } head)
            {
                await stderr.WriteLineAsync("error: a --retained-head file is not the body of GET /v1/log/head.").ConfigureAwait(false);
                return ExitCode.Environment;
            }

            if (announced!.Verifies(head)) retainedHeads.Add(head);
            else unverifiedRetained++;
        }

        var connections = new List<string>();
        foreach (var name in parsed.Variables)
        {
            if (readVariable(name) is not { Length: > 0 } value)
            {
                await stderr.WriteLineAsync($"error: the variable {name} is not set or is empty. It names the connection string of a restored copy.").ConfigureAwait(false);
                return ExitCode.Environment;
            }

            connections.Add(value);
        }

        await stdout.WriteLineAsync($"restore-check  anchor kid {string.Join(", ", announced!.Kids)}  sources {connections.Count.ToString(N)}").ConfigureAwait(false);
        if (unverifiedRetained > 0)
            await stdout.WriteLineAsync($"retained  {unverifiedRetained.ToString(N)} retained head(s) {RestoreCheckWording.NotVerifiedReason}: counted, never trusted").ConfigureAwait(false);

        var results = new List<SourceResult>();
        var pooled = new List<PooledHead>();
        for (var i = 0; i < connections.Count; i++)
        {
            RestoreSource source;
            try
            {
                source = RestoreSource.Open(connections[i], i + 1, clock);
            }
            catch (ArgumentException)
            {
                await stderr.WriteLineAsync($"error: the variable {parsed.Variables[i]} does not hold a connection string.").ConfigureAwait(false);
                return ExitCode.Environment;
            }

            await using (source.ConfigureAwait(false))
            {
                IReadOnlyList<AppendedEvent> rows;
                try
                {
                    var read = await source.Rows.ReadAllAsync(cancellationToken).ConfigureAwait(false);
                    if (!read.TryGetValue(out var all, out var readError))
                        return await StoreFaultAsync(stderr, source.Number, readError!.Type).ConfigureAwait(false);
                    rows = all!;
                }
                catch (Exception e) when (e is not OperationCanceledException && (e is LogUnreadableException || PostgresStoreFaults.Is(e)))
                {
                    return await StoreFaultAsync(stderr, source.Number, e is LogUnreadableException u ? u.Cause : PostgresStoreFaults.Cause(e)).ConfigureAwait(false);
                }

                var report = LogHeadAgreement.Check(rows, announced.Verifies);
                var retained = LogHeadAgreement.Judge(rows, retainedHeads);
                foreach (var verified in report.Verified) pooled.Add(new PooledHead(source.Number, verified.Head));

                var result = await WriteSourceAsync(stdout, source, rows, report, retainedHeads, retained, cancellationToken).ConfigureAwait(false);
                results.Add(result);
            }
        }

        foreach (var head in retainedHeads) pooled.Add(new PooledHead(0, head));

        // Two verified heads of one size with different roots are two histories the log key signed: neither is picked.
        if (HeadPool.FindFork(pooled) is { } fork)
        {
            await stdout.WriteLineAsync(
                $"fork  two verified heads of tree_size {fork.A.Head.TreeSize.ToString(N)} have different roots: {Describe(fork.A)} root {LogEntries.Prefixed(fork.A.Head.Root)} and {Describe(fork.B)} root {LogEntries.Prefixed(fork.B.Head.Root)}; neither is picked")
                .ConfigureAwait(false);
            if (results.Any(r => r.Damaged))
                await stdout.WriteLineAsync("closing  " + RestoreCheckWording.DamagedForkClosing).ConfigureAwait(false);
            await stderr.WriteLineAsync("error: curia/restore/fork: the log key signed two histories. Nothing was chosen and nothing was written.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        if (retainedHeads.Count == 0)
            await stdout.WriteLineAsync(RestoreCheckWording.Rollback).ConfigureAwait(false);

        if (results.Any(r => r.Damaged))
        {
            await stdout.WriteLineAsync("closing  " + RestoreCheckWording.DamagedClosing).ConfigureAwait(false);
            return ExitCode.LifecycleRowsSkipped;
        }

        if (results.Any(r => r.NotChecked)) return ExitCode.NotChecked;
        return ExitCode.Ok;
    }

    private static string Describe(PooledHead pooled) =>
        pooled.Source == 0 ? "a retained head" : $"source {pooled.Source.ToString(N)} (log index {pooled.Head.LogIndex.ToString(N)})";

    private static async Task<int> StoreFaultAsync(TextWriter stderr, int source, string cause)
    {
        await stderr.WriteLineAsync($"error: curia/store/unavailable: source {source.ToString(N)} could not be read (cause: {TerminalText.Line(cause)}); nothing was written").ConfigureAwait(false);
        return ExitCode.StoreFault;
    }

    private static async Task<SourceResult> WriteSourceAsync(
        TextWriter stdout,
        RestoreSource source,
        IReadOnlyList<AppendedEvent> rows,
        LogHeadReport report,
        List<SignedHead> retainedHeads,
        ImmutableArray<HeadVerdictKind> retainedVerdicts,
        CancellationToken cancellationToken)
    {
        var n = source.Number.ToString(N);
        var notVerified = report.Heads.Count(h => h.Kind == HeadVerdictKind.NotVerified);
        await stdout.WriteLineAsync($"source {n}  rows {report.RowCount.ToString(N)}  heads {report.Heads.Length.ToString(N)}  verified {report.Verified.Length.ToString(N)}  not-verified {notVerified.ToString(N)}").ConfigureAwait(false);

        foreach (var head in report.Heads.Take(Listed))
            await stdout.WriteLineAsync($"head  log_index={head.LogIndex.ToString(N)}  tree_size={head.TreeSize.ToString(N)}  {(head.Kind == HeadVerdictKind.Agrees ? "agrees" : RestoreCheckWording.Reason(head.Kind))}").ConfigureAwait(false);
        if (report.Heads.Length > Listed)
            await stdout.WriteLineAsync($"and {(report.Heads.Length - Listed).ToString(N)} more head(s)").ConfigureAwait(false);

        await stdout.WriteLineAsync(report.Proven is { } proven ? $"proven {proven.Size.ToString(N)}" : "proven none").ConfigureAwait(false);

        var disagreeing = report.Verified.Where(v => v.Kind is HeadVerdictKind.FewerRowsThanTheHeadStates or HeadVerdictKind.RootDiffers or HeadVerdictKind.LeafUncomputable).ToList();
        var retainedDamaged = false;
        var claimedByRetainedOnly = false;
        for (var i = 0; i < retainedHeads.Count; i++)
        {
            var size = retainedHeads[i].TreeSize.ToString(N);
            switch (retainedVerdicts[i])
            {
                case HeadVerdictKind.Agrees:
                    await stdout.WriteLineAsync($"retained  tree_size={size}  agrees").ConfigureAwait(false);
                    break;
                case HeadVerdictKind.FewerRowsThanTheHeadStates:
                    claimedByRetainedOnly = true;
                    await stdout.WriteLineAsync($"retained  tree_size={size}  claimed by a retained head only: this source holds {report.RowCount.ToString(N)} row(s)").ConfigureAwait(false);
                    break;
                default:
                    retainedDamaged = true;
                    await stdout.WriteLineAsync($"retained  tree_size={size}  {RestoreCheckWording.Reason(retainedVerdicts[i])}").ConfigureAwait(false);
                    break;
            }
        }

        if (disagreeing.Count > 0)
        {
            var first = disagreeing.MinBy(v => v.Head.TreeSize)!;
            var below = report.Verified.Where(v => v.Kind == HeadVerdictKind.Agrees && v.Head.TreeSize < first.Head.TreeSize).Select(v => v.Head.TreeSize).DefaultIfEmpty(0).Max();
            await stdout.WriteLineAsync($"damaged  between {below.ToString(N)} and {first.Head.TreeSize.ToString(N)}  reason: {RestoreCheckWording.Reason(first.Kind)}").ConfigureAwait(false);
            await stdout.WriteLineAsync(RestoreCheckWording.NotDetermined).ConfigureAwait(false);
        }

        if (report.Latest is not null)
            await stdout.WriteLineAsync($"tail  {report.Tail.ToString(N)} row(s) follow the latest verified head: {RestoreCheckWording.TailNote}").ConfigureAwait(false);

        var cutBack = await WriteDerivedAsync(stdout, source, rows, report, cancellationToken).ConfigureAwait(false);

        var damaged = disagreeing.Count > 0 || retainedDamaged;
        var notChecked = !damaged && (report.Verified.Length == 0 || claimedByRetainedOnly || cutBack);
        await stdout.WriteLineAsync($"verdict  {(damaged ? "damaged" : notChecked ? "not checked" : "agrees")}").ConfigureAwait(false);
        if (notChecked)
        {
            // One closing per source, the first that applies: a retained head larger than the rows, then cut back, then no head at all (errata G135), then no head that verifies.
            var closing = claimedByRetainedOnly ? RestoreCheckWording.RetainedClosing : cutBack ? RestoreCheckWording.CutBackClosing : report.Heads.Length == 0 ? RestoreCheckWording.NoHeadClosing : RestoreCheckWording.NothingProvedClosing;
            await stdout.WriteLineAsync("closing  " + closing).ConfigureAwait(false);
        }

        return new SourceResult(source.Number, report, [], damaged, notChecked);
    }

    /// <summary>
    /// Derived state, kept apart from damage in the rows: said, with the verb that rebuilds it, and never a change of the exit. <b>Except one thing it can say that the rows cannot</b> (cold-read round 1, CRB-1): stored nodes
    /// at a level-0 index at or past the row count (or a node covering one), a posture cursor past the log's last seq, and ledger rows that name a seq past it are the tables of a longer log. They are untrusted and
    /// admit no row; they only raise a concern: this copy appears to have been cut back. Returns whether any such evidence was found.
    /// </summary>
    private static async Task<bool> WriteDerivedAsync(TextWriter stdout, RestoreSource source, IReadOnlyList<AppendedEvent> rows, LogHeadReport report, CancellationToken cancellationToken)
    {
        var evidence = new List<string>();
        var lastIndex = rows.Count - 1;
        var lastSeq = rows.Count == 0 ? 0 : rows[^1].Seq.Value;

        await stdout.WriteLineAsync(
            $"derived  stored-leaves  missing {report.StoredLeafMissing.ToString(N)}  mismatched {report.StoredLeafMismatched.ToString(N)}" +
            (report.StoredLeafMissing + report.StoredLeafMismatched > 0 ? "  run curia-operator backfill-leaves with the database owner's connection" : string.Empty)).ConfigureAwait(false);

        var nodeLine = "derived  stored-nodes  could not be read";
        var nodeHint = string.Empty;
        try
        {
            var stored = await source.Nodes.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (stored.TryGetValue(out var held, out _) && StoredNodeAudit.Check(rows, held!).TryGetValue(out var nodes, out _))
            {
                nodeLine = $"derived  stored-nodes  missing {nodes!.MissingCount.ToString(N)}  differing {nodes.DifferingCount.ToString(N)}  extra {nodes.ExtraCount.ToString(N)}";
                nodeHint = nodes.MissingCount + nodes.DifferingCount + nodes.ExtraCount > 0 ? "  run curia-operator backfill-nodes" : string.Empty;
                var pastEnd = held!.Where(n => n.Level == 0 && n.Index >= rows.Count).Select(n => n.Index).DefaultIfEmpty(-1).Min() is var firstPast && firstPast >= 0 ? firstPast : -1;
                if (pastEnd < 0 && held!.Any(n => n.Level > 0 && (n.Index + 1) << n.Level > rows.Count))
                    pastEnd = rows.Count;
                if (pastEnd >= 0) evidence.Add(RestoreCheckWording.NodesEvidence(pastEnd, lastIndex));
            }
        }
        catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
        {
            // the line above stands: could not be read
        }

        var postureLine = "derived  stored-posture  could not be read";
        var postureHint = string.Empty;
        try
        {
            var stored = await source.Posture.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (stored.TryGetValue(out var held, out _))
            {
                var posture = PostureAudit.Check(rows, held!);
                postureLine = $"derived  stored-posture  covered {(posture.Covered ? "yes" : "no")}  mismatched {posture.Mismatched.Count.ToString(N)}  unaccounted {posture.Unaccounted.Count.ToString(N)}";
                postureHint = !posture.Covered || posture.StoredPostureHasFindings ? "  run curia-operator backfill-posture" : string.Empty;
                if (posture.CursorMax > lastSeq) evidence.Add(RestoreCheckWording.CursorEvidence(posture.CursorMax, lastSeq));
                var ledgerPast = posture.Unaccounted.Count(seq => seq > lastSeq);
                if (ledgerPast > 0) evidence.Add(RestoreCheckWording.LedgerEvidence(ledgerPast, lastSeq));
            }
        }
        catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
        {
            // the line above stands: could not be read
        }

        // Where the derived state lies past the end, the backfills are not recommended: neither removes it (backfill-nodes inserts what is absent and leaves what is held; backfill-posture stops at a ledger row the log does not account for).
        var cutBack = evidence.Count > 0;
        await stdout.WriteLineAsync(nodeLine + (cutBack ? string.Empty : nodeHint)).ConfigureAwait(false);
        await stdout.WriteLineAsync(postureLine + (cutBack ? string.Empty : postureHint)).ConfigureAwait(false);
        foreach (var line in evidence) await stdout.WriteLineAsync("evidence  " + line).ConfigureAwait(false);
        if (cutBack)
        {
            await stdout.WriteLineAsync(RestoreCheckWording.CutBack).ConfigureAwait(false);
            await stdout.WriteLineAsync(RestoreCheckWording.DoNotBackfill).ConfigureAwait(false);
        }

        return cutBack;
    }
}
