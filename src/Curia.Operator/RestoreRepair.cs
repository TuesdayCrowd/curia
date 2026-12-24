using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Acta;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Sodium;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Credentials;
using Curia.Infrastructure;

namespace Curia.OperatorTool;

/// <summary>
/// Errata G122, R12.24, R10.122: <c>curia-operator restore-repair</c>. It reads several restored copies read-only, under the log key the owner announced as a file, assembles the longest log that signed heads prove
/// (<see cref="RestoreAssembly"/>), closes a gap it can prove by dropping nothing signed silently (<see cref="GapClosure"/>), and writes the result by <c>INSERT</c> into an empty target
/// (<see cref="PostgresRestoreWriter"/>). It signs nothing, writes to no source and to no live log, and exits 9, never 0, when it wrote and anything was lost, closed, set aside or is owed.
/// </summary>
public static class RestoreRepairVerb
{
    private static readonly CultureInfo N = CultureInfo.InvariantCulture;

    private static readonly LifecycleVerifier Verifier = new(new Dictionary<string, IContentVerifier>(StringComparer.Ordinal)
    {
        ["EdDSA"] = new Ed25519Adapter(),
        ["ES256"] = new Es256Adapter(),
    });

    private static bool IsVariableName(string value) =>
        value.Length > 0 && !char.IsAsciiDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>A value as one shell word in single quotes, or null where it holds a control character and is withheld (R10.65's rule).</summary>
    public static string? ShellQuote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Any(c => c < ' ' || c == '\u007f')) return null;
        return "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    private sealed record Arguments(string? KeysPath, List<string> Kids, List<string> Sources, string? Target, string? Out, List<string> Retained, string? Error);

    private static Arguments Parse(IReadOnlyList<string> argv)
    {
        string? keys = null, target = null, outDir = null;
        List<string> kids = [], sources = [], retained = [];
        for (var i = 0; i < argv.Count; i++)
        {
            var flag = argv[i];
            if (flag is not ("--log-keys" or "--log-kid" or "--source-var" or "--target-var" or "--out" or "--retained-head"))
                return Fail($"unexpected argument '{flag}'. restore-repair takes --log-keys, --log-kid, --source-var, --target-var, --out and --retained-head.");
            if (i + 1 >= argv.Count) return Fail($"{flag} needs a value.");
            var value = argv[++i];
            switch (flag)
            {
                case "--log-keys": if (keys is not null) return Fail("--log-keys is given once."); keys = value; break;
                case "--log-kid": kids.Add(value); break;
                case "--retained-head": retained.Add(value); break;
                case "--out": if (outDir is not null) return Fail("--out is given once."); outDir = value; break;
                case "--source-var":
                    if (!IsVariableName(value)) return Fail("--source-var takes the NAME of an environment variable that holds a connection string, not the connection string itself.");
                    sources.Add(value);
                    break;
                default:
                    if (!IsVariableName(value)) return Fail("--target-var takes the NAME of an environment variable that holds a connection string, not the connection string itself.");
                    if (target is not null) return Fail("--target-var is given once.");
                    target = value;
                    break;
            }
        }

        if (keys is null) return Fail("--log-keys <file> is required: the log's public key as the owner announced it. Nothing is read without it.");
        if (sources.Count == 0) return Fail("at least one --source-var <NAME> is required.");
        if (target is null) return Fail("--target-var <NAME> is required: the empty database the repaired log is written into.");
        if (outDir is null) return Fail("--out <dir> is required: where the report's files are written; it must not exist or be empty.");
        return new Arguments(keys, kids, sources, target, outDir, retained, null);

        static Arguments Fail(string message) => new(null, [], [], null, null, [], message);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The source is opened in a try that only refuses a value that is no connection string, and is disposed by the await using that follows it.")]
    /// <summary>The verb, and after any exit but 0 one line that says what the code means (errata G163, fourth part).</summary>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> argv,
        Func<string, string?> readVariable,
        TimeProvider clock,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var exit = await RunVerbAsync(argv, readVariable, clock, stdout, stderr, cancellationToken).ConfigureAwait(false);
        if (ExitMeaning(exit) is { } meaning)
            await (exit == ExitCode.RepairedWithLoss ? stdout : stderr).WriteLineAsync(meaning).ConfigureAwait(false);
        return exit;
    }

    /// <summary>What each exit of <c>restore-repair</c> means; null for 0 and for a code this verb does not return.</summary>
    internal static string? ExitMeaning(int exit) => exit switch
    {
        ExitCode.Usage => RestoreRepairNextWording.ExitUsage,
        ExitCode.Refused => RestoreRepairNextWording.ExitRefused,
        ExitCode.Environment => RestoreRepairNextWording.ExitEnvironment,
        ExitCode.StoreFault => RestoreRepairNextWording.ExitStore,
        ExitCode.NotChecked => RestoreRepairNextWording.ExitNotChecked,
        ExitCode.RepairedWithLoss => RestoreRepairNextWording.ExitLoss,
        _ => null,
    };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each source is disposed by the await using that follows its opening.")]
    private static async Task<int> RunVerbAsync(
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

        // The announced key is read first: no key, no read of any source.
        if (!AnnouncedLogKeys.Read(parsed.KeysPath!).TryGetValue(out var announced, out var keyError))
        {
            await stderr.WriteLineAsync($"error: {keyError!.Type}: {keyError.Detail}").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        if (parsed.Kids.Any(k => !announced!.Kids.Contains(k, StringComparer.Ordinal)))
        {
            await stderr.WriteLineAsync("error: a --log-kid is not the thumbprint of any key in the announced file: compare the kids this verb prints with the announcement.").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        if (Directory.Exists(parsed.Out!) && Directory.EnumerateFileSystemEntries(parsed.Out!).Any() || File.Exists(parsed.Out!))
        {
            await stderr.WriteLineAsync("error: --out must not exist or must be an empty directory; nothing was written.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        var retainedHeads = new List<SignedHead>();
        var unverifiedRetained = 0;
        foreach (var path in parsed.Retained)
        {
            try
            {
                if (new FileInfo(path).Length > 64 * 1024) throw new IOException();
                var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                if (!JsonReader.Parse(bytes, AdmitLimits.Default).TryGetValue(out var body, out _) || LogHeadAgreement.ReadRetained(body!) is not { } head) throw new IOException();
                if (announced!.Verifies(head)) retainedHeads.Add(head);
                else unverifiedRetained++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                await stderr.WriteLineAsync("error: a --retained-head file could not be read as the body of GET /v1/log/head.").ConfigureAwait(false);
                return ExitCode.Environment;
            }
        }

        var sourceConnections = new List<string>();
        foreach (var name in parsed.Sources)
        {
            if (readVariable(name) is not { Length: > 0 } value)
            {
                await stderr.WriteLineAsync($"error: the variable {name} is not set or is empty. It names the connection string of a restored copy.").ConfigureAwait(false);
                return ExitCode.Environment;
            }

            sourceConnections.Add(value);
        }

        if (readVariable(parsed.Target!) is not { Length: > 0 } targetConnection)
        {
            await stderr.WriteLineAsync($"error: the variable {parsed.Target} is not set or is empty. It names the connection string of the target.").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        // Target guards, before the target is opened: not a source, not the Forum's own database.
        var targetIdentity = PostgresConnectionIdentity.Of(targetConnection);
        if (targetIdentity is null)
        {
            await stderr.WriteLineAsync($"error: the variable {parsed.Target} does not hold a connection string.").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        var forum = readVariable("CURIA_EVENTS_POSTGRES");
        if (sourceConnections.Any(c => PostgresConnectionIdentity.Of(c) == targetIdentity) || (forum is { Length: > 0 } && PostgresConnectionIdentity.Of(forum) == targetIdentity))
        {
            await stderr.WriteLineAsync("error: curia/restore/target-is-a-source: the target is the same database as a source or as the Forum's own; nothing was written.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        // Read every source, read-only.
        var copies = new List<SourceCopy>();
        IReadOnlyList<FlagDetail>? flagDetails = null;
        for (var i = 0; i < sourceConnections.Count; i++)
        {
            RestoreSource source;
            try
            {
                source = RestoreSource.Open(sourceConnections[i], i + 1, clock);
            }
            catch (ArgumentException)
            {
                await stderr.WriteLineAsync($"error: the variable {parsed.Sources[i]} does not hold a connection string.").ConfigureAwait(false);
                return ExitCode.Environment;
            }

            await using (source.ConfigureAwait(false))
            {
                try
                {
                    var read = await source.Rows.ReadAllAsync(cancellationToken).ConfigureAwait(false);
                    if (!read.TryGetValue(out var rows, out var readError)) return await StoreFaultAsync(stderr, source.Number, readError!.Type).ConfigureAwait(false);
                    IReadOnlyList<StoredNodeRow>? nodes = null;
                    try
                    {
                        var stored = await source.Nodes.ReadAllAsync(cancellationToken).ConfigureAwait(false);
                        if (stored.TryGetValue(out var nodeRows, out _)) nodes = nodeRows;
                    }
                    catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
                    {
                        nodes = null; // a copy that holds no node table: a fact, not a fault
                    }

                    copies.Add(new SourceCopy(rows!, nodes));
                    if (flagDetails is null)
                    {
                        try
                        {
                            var details = await source.ReadFlagDetailsAsync(cancellationToken).ConfigureAwait(false);
                            if (details.TryGetValue(out var held, out _)) flagDetails = held;
                        }
                        catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
                        {
                            flagDetails = null; // a copy with no flag-details table: said in the report, not a fault
                        }
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException && (e is LogUnreadableException || PostgresStoreFaults.Is(e)))
                {
                    return await StoreFaultAsync(stderr, source.Number, e is LogUnreadableException u ? u.Cause : PostgresStoreFaults.Cause(e)).ConfigureAwait(false);
                }
            }
        }

        var outcome = RestoreAssembly.Assemble(copies, announced!.Verifies, retainedHeads);
        switch (outcome)
        {
            case AssemblyRefused { Kind: AssemblyRefusalKind.Fork }:
                await stderr.WriteLineAsync("error: curia/restore/fork: the log key signed two histories. Nothing was chosen and nothing was written.").ConfigureAwait(false);
                return ExitCode.Refused;
            case AssemblyRefused { Kind: AssemblyRefusalKind.Lineage }:
                await stderr.WriteLineAsync("error: curia/restore/lineage: one event is at two positions in the sources, so they do not share one numbering (a repaired copy, or not a copy of the same log); run restore-check on each alone. Nothing was written.").ConfigureAwait(false);
                return ExitCode.Refused;
            case AssemblyRefused:
                await stderr.WriteLineAsync("error: curia/restore/nothing-proven: no source holds a head that verifies under the announced key. Nothing was written.").ConfigureAwait(false);
                return ExitCode.NotChecked;
            default:
                break;
        }

        var log = ((AssemblyAssembled)outcome).Log;
        if (log.StoppedBecause is UnresolvedReason.CapExceeded or UnresolvedReason.SearchBudgetExceeded)
        {
            await stderr.WriteLineAsync("error: curia/restore/search-exhausted: the search for a segment's rows reached its bound (" + (log.StoppedBecause == UnresolvedReason.CapExceeded ? "attempts" : "nodes") + "), so the verb refuses and guesses nothing. Nothing was written.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        if (log.Size == 0)
        {
            await stderr.WriteLineAsync("error: curia/restore/nothing-proven: no segment up to a signed head could be proven. Nothing was written.").ConfigureAwait(false);
            return ExitCode.NotChecked;
        }

        var closure = GapClosure.Plan(log, Verifier, announced.ActKeys);
        if (closure is ClosureOrphanThenRoot orphan)
        {
            await stderr.WriteLineAsync($"error: curia/restore/orphan-then-root: the identity {DisplayLiteral.Of(orphan.Identity)} holds an enrolment key binding with no root before it and a root after it; the sources are not copies of one Forum's log. Nothing was written.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        if (closure is ClosureUnsettled unsettled)
        {
            await stderr.WriteLineAsync($"error: curia/restore/closure-unsettled: {TerminalText.Line(unsettled.Reason)}. Nothing was written.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        var plan = ((ClosurePlanned)closure).Plan;
        plan = plan with { Obligations = [.. plan.Obligations.Select(o => o.EventType == "moderation.applied" && flagDetails is not null
            ? o with { WillName = ModerationAdjudication.WillName(plan.Proven.Rows, flagDetails, o.Subject, o.Decision.GetValueOrDefault("category", string.Empty)) }
            : o)] };
        // Errata G163 (third part): suspensions, read from every row of every source. One that waits on a lost operator key waits on its publication.
        var suspensions = SuspensionRepair.Assess(copies, log, plan, Verifier, announced.ActKeys);
        var operatorKey = plan.Obligations.ToList().FindIndex(o => o.Signer == ObligationSigner.KeyPublication && o.EventType == LogEntries.OperatorKeyType);
        // Where the key is not owed and the repaired log publishes none (it was lost with rows no head proves), the printed command would be refused, so it says what comes first.
        var publishesNone = PublishedKeys.OfLog(plan.Proven.Rows).OperatorKeys.IsEmpty;
        plan = plan with { Obligations = plan.Obligations.AddRange(suspensions.Obligations.Select(o =>
            o.Moot ? o
            : operatorKey >= 0 ? o with { AfterOrdinal = operatorKey + 1 }
            : publishesNone ? o with { Decision = o.Decision.Add(ObligationText.NeedsOperatorKey, "true") }
            : o)) };
        if (AnnouncedKeyObligation.For(plan, announced.Kids) is { } logKey) plan = plan with { Obligations = plan.Obligations.Add(logKey) };
        if (plan.Proven.Rows.Length == 0)
        {
            await stderr.WriteLineAsync("error: curia/restore/nothing-proven: the closure left no row to write. Nothing was written.").ConfigureAwait(false);
            return ExitCode.NotChecked;
        }

        // Only now is the target opened.
        PostgresRestoreWriter writer;
        try
        {
            writer = PostgresRestoreWriter.ForConnection(targetConnection);
        }
        catch (ArgumentException)
        {
            await stderr.WriteLineAsync($"error: the variable {parsed.Target} does not hold a connection string.").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        await using (writer.ConfigureAwait(false))
        {
            try
            {
                var written = await writer.WriteAsync(plan.Proven, cancellationToken).ConfigureAwait(false);
                if (!written.TryGetValue(out _, out var writeError))
                {
                    await stderr.WriteLineAsync($"error: {writeError!.Type}: {TerminalText.Line(writeError.Detail ?? writeError.Title)}. Nothing was written.").ConfigureAwait(false);
                    return ExitCode.Refused;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
            {
                await stderr.WriteLineAsync($"error: curia/store/unavailable: the target could not be written (cause: {TerminalText.Line(PostgresStoreFaults.Cause(e))}); nothing was written").ConfigureAwait(false);
                return ExitCode.StoreFault;
            }
        }

        var files = await RestoreRepairFiles.WriteAsync(parsed.Out!, parsed.KeysPath!, log, plan, suspensions, ObligationText.KeysDisagree(announced!, log), Verifier, cancellationToken).ConfigureAwait(false);
        await ReportAsync(stdout, announced, copies.Count, log, plan, suspensions, unverifiedRetained, files, cancellationToken).ConfigureAwait(false);

        var lossless = plan.Obligations.IsEmpty
            && plan.Fates.All(f => f.Kind == RowFateKind.Inserted)
            && plan.StaleHeads.IsEmpty
            && log.SetAside.IsEmpty
            && log.StoppedBecause is null
            && suspensions.Unwritten.IsEmpty;
        return lossless ? ExitCode.Ok : ExitCode.RepairedWithLoss;
    }

    private static async Task<int> StoreFaultAsync(TextWriter stderr, int source, string cause)
    {
        await stderr.WriteLineAsync($"error: curia/store/unavailable: source {source.ToString(N)} could not be read (cause: {TerminalText.Line(cause)}); nothing was written").ConfigureAwait(false);
        return ExitCode.StoreFault;
    }

    private static async Task ReportAsync(TextWriter o, AnnouncedLogKeys announced, int sources, ProvenLog log, ClosurePlan plan, SuspensionAssessment suspensions, int unverifiedRetained, RestoreRepairFileSet files, CancellationToken ct)
    {
        _ = ct;
        var kept = plan.Proven.Rows.Length;
        await o.WriteLineAsync($"restore-repair  anchor kid {string.Join(", ", announced.Kids)}  sources {sources.ToString(N)}  proven {log.Size.ToString(N)} log positions  inserted {kept.ToString(N)} rows").ConfigureAwait(false);

        var lostEntries = log.Entries.OfType<ProvenLostEntry>().ToList();
        var lostBlocks = log.Entries.OfType<ProvenLostBlock>().ToList();
        foreach (var e in lostEntries)
            await o.WriteLineAsync($"{RestoreRepairWording.LostPositionProven}  old index {e.Position.ToString(N)}  leaf hash {LogEntries.Prefixed(e.Hash)}").ConfigureAwait(false);
        foreach (var b in lostBlocks)
            await o.WriteLineAsync($"{RestoreRepairWording.Fill(RestoreRepairWording.BlockLost, b.Length)}  old indices {b.Position.ToString(N)} to {(b.Position + b.Length - 1).ToString(N)}").ConfigureAwait(false);
        if (log.StoppedBecause is { } reason)
            await o.WriteLineAsync(RestoreRepairWording.Fill(RestoreRepairWording.Unresolved, log.Size, reason.ToString())).ConfigureAwait(false);

        var removedPositions = plan.Fates.Count(f => f.Kind is not RowFateKind.Inserted and not RowFateKind.KeptNotHonoured and not RowFateKind.ActNotInForce);
        var lostPositions = lostEntries.Count + lostBlocks.Sum(b => b.Length);
        if (removedPositions > 0)
        {
            await o.WriteLineAsync("old index range -> new index range, minus k").ConfigureAwait(false);
            foreach (var off in plan.Offsets)
                await o.WriteLineAsync($"  {off.OldFrom.ToString(N)}..{off.OldTo.ToString(N)} -> {(off.OldFrom - off.Minus).ToString(N)}..{(off.OldTo - off.Minus).ToString(N)}  minus {off.Minus.ToString(N)}").ConfigureAwait(false);
            var firstRemoved = plan.Fates.Where(f => f.Kind is not RowFateKind.Inserted and not RowFateKind.KeptNotHonoured and not RowFateKind.ActNotInForce).Min(f => f.OldPosition);
            await o.WriteLineAsync(RestoreRepairWording.Fill(RestoreRepairWording.Closed, lostPositions)).ConfigureAwait(false);
            if (removedPositions > lostPositions)
                await o.WriteLineAsync(RestoreRepairWording.Fill(RestoreRepairNextWording.GapRows, removedPositions - lostPositions)).ConfigureAwait(false);
            await o.WriteLineAsync(RestoreRepairWording.Fill(RestoreRepairWording.Consequence, firstRemoved)).ConfigureAwait(false);
        }

        foreach (var group in plan.Fates.GroupBy(f => f.Kind).OrderBy(g => g.Key))
            await o.WriteLineAsync($"fate  {group.Key}  {group.Count().ToString(N)}").ConfigureAwait(false);

        var skippedRows = plan.Fates.Count(f => f.Kind is RowFateKind.ActNotInForce or RowFateKind.KeptNotHonoured);
        if (skippedRows > 0)
            await o.WriteLineAsync(RestoreRepairWording.Fill(RestoreRepairNextWording.Inserted, kept, skippedRows, plan.Fates.Count(f => f.Kind == RowFateKind.Inserted))).ConfigureAwait(false);

        var excludedObligations = plan.Obligations.Where(x => x.Why is not (RowFateKind.KeptNotHonoured or RowFateKind.ActNotInForce or RowFateKind.KeyNotPublished or RowFateKind.SuspensionNotWritten)).ToList();
        if (excludedObligations.Count > 0)
        {
            await o.WriteLineAsync(RestoreRepairWording.Fill(RestoreRepairWording.NotInserted, excludedObligations.Count)).ConfigureAwait(false);
            await o.WriteLineAsync(RestoreRepairWording.Interim).ConfigureAwait(false);
        }

        var written = plan.Obligations.Count(x => x.Why == RowFateKind.ActNotInForce && !x.Moot);
        if (written > 0) await o.WriteLineAsync(RestoreRepairWording.Fill(RestoreRepairNextWording.WrittenCount, written)).ConfigureAwait(false);

        var differ = ObligationText.KeysDisagree(announced, log);
        var runnable = false;
        var commands = false;
        var ordinal = 0;
        foreach (var ob in plan.Obligations)
        {
            ordinal++;
            await o.WriteLineAsync($"obligation {ordinal.ToString(N)}  {ObligationText.Describe(ob)}").ConfigureAwait(false);
            foreach (var line in ObligationText.Held(ObligationText.Instructions(ob, ordinal, plan.Obligations), differ))
            {
                if (ob.Signer != ObligationSigner.Agent && ObligationText.IsCommand(line))
                {
                    commands = true;
                    runnable |= !line.StartsWith('#');
                }

                await o.WriteLineAsync("  " + line).ConfigureAwait(false);
            }
        }

        if (runnable) await o.WriteLineAsync(RestoreRepairWording.Operator).ConfigureAwait(false);
        if (plan.Obligations.Any(x => x.AfterOrdinal is not null && !x.Moot)) await o.WriteLineAsync(RestoreRepairNextWording.AfterLines).ConfigureAwait(false);
        await o.WriteLineAsync(RestoreRepairWording.NotTyped).ConfigureAwait(false);
        var tailChecked = suspensions.Unwritten.Any(r => r.Place == SuspensionRowPlace.Tail && r.Proof != ActProof.NoKey);
        if (log.Tail.Length > 0) await o.WriteLineAsync(RestoreRepairWording.Fill(tailChecked ? RestoreRepairNextWording.TailSomeChecked : RestoreRepairWording.Tail, log.Tail.Length)).ConfigureAwait(false);
        if (log.SetAside.Length > 0) await o.WriteLineAsync($"set aside  {log.SetAside.Length.ToString(N)} row(s) no head proves into the log, in set-aside.jsonl").ConfigureAwait(false);
        var owedAgents = plan.Obligations.Where(x => x.EventType == AgentStandingProjector.SuspensionAppliedType && !x.Moot).Select(x => x.Subject).ToHashSet(StringComparer.Ordinal);
        foreach (var row in suspensions.Unwritten)
            await o.WriteLineAsync(ObligationText.Unwritten(row, owedAgents.Contains(row.Agent))).ConfigureAwait(false);
        if (unverifiedRetained > 0)
            await o.WriteLineAsync($"retained  {unverifiedRetained.ToString(N)} retained head(s) {RestoreCheckWording.NotVerifiedReason}: counted, never trusted").ConfigureAwait(false);
        foreach (var line in ObligationText.CheckedLines(announced, log, plan, suspensions))
            await o.WriteLineAsync(line).ConfigureAwait(false);
        // Said by every repair, lossy or not: a repair cannot know of a row no source holds.
        await o.WriteLineAsync(RestoreRepairWording.Fill(
            RestoreRepairSuspensionWording.InForce,
            suspensions.Suspended.IsEmpty ? RestoreRepairSuspensionWording.NoOne : string.Join(", ", suspensions.Suspended.Select(DisplayLiteral.Of)))).ConfigureAwait(false);
        await o.WriteLineAsync($"files  {files.Description}").ConfigureAwait(false);

        string[] steps = differ
            ? [RestoreRepairNextWording.StopNothing, RestoreRepairNextWording.StopAsk, RestoreRepairNextWording.StopAgain]
            :
            [
                RestoreRepairNextWording.StepBackfill,
                RestoreRepairNextWording.StepCopy,
                RestoreRepairNextWording.StepSignHead,
                RestoreRepairNextWording.StepCheck,
                .. commands ? (string[])[RestoreRepairNextWording.StepLines, RestoreRepairNextWording.StepSignAgain] : [RestoreRepairNextWording.StepNoLines],
                RestoreRepairWording.Fill(RestoreRepairNextWording.StepObligations, files.ObligationsName),
                RestoreRepairNextWording.StepOpen,
                RestoreRepairNextWording.StepReadiness,
            ];
        await o.WriteLineAsync(differ ? RestoreRepairNextWording.NextStop : RestoreRepairNextWording.Next).ConfigureAwait(false);
        foreach (var step in steps) await o.WriteLineAsync("  " + step).ConfigureAwait(false);
        await o.WriteLineAsync(RestoreRepairWording.DoNotAnnounce).ConfigureAwait(false);
    }
}

/// <summary>What an obligation is called and what its owner does about it, from the one table (R10.122 words).</summary>
public static class ObligationText
{
    private static readonly CultureInfo N = CultureInfo.InvariantCulture;

    /// <summary>The decision member of an owed suspension whose repaired log publishes no operator key and owes none: <c>publish-operator-key</c> comes before the printed line.</summary>
    internal const string NeedsOperatorKey = "needs_operator_key";

    /// <summary>A key publication's line. Its role is read from an act that verified; where none did, the line is commented out and names no role (errata G163, third part).</summary>
    private static IEnumerable<string> Publication(string verb, Obligation o)
    {
        if (o.Proof == ActProof.Proven && o.Decision.GetValueOrDefault("by", string.Empty).Length > 0)
        {
            yield return $"curia-operator {verb} --by {RestoreRepairVerb.ShellQuote(o.Decision.GetValueOrDefault("by", string.Empty)) ?? "<withheld: the value holds a control character; read obligations.json>"}";
            yield break;
        }

        yield return o.Proof == ActProof.Proven ? RestoreRepairSuspensionWording.NoRoleInRow : RestoreRepairSuspensionWording.NoRole;
        yield return $"# curia-operator {verb} --by 'ROLE'";
    }

    /// <summary>Whether every character shows as itself: no control, direction or other format character, line or paragraph separator, private or unassigned code point.</summary>
    internal static bool IsPlain(string value) => value.All(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
        or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned));

    /// <summary>Which key each class of act was checked against, said once, where the repair checked any (errata G163, third part).</summary>
    internal static IEnumerable<string> CheckedLines(AnnouncedLogKeys announced, ProvenLog log, ClosurePlan plan, SuspensionAssessment suspensions)
    {
        var keys = ActKeys.Of(announced.ActKeys, PublishedKeys.OfLog(log.Entries.OfType<ProvenRow>().Select(r => r.Event).ToList()));
        var operatorUsed = suspensions.AnyRows || plan.Obligations.Any(x => x.Signer == ObligationSigner.OperatorActsKey || x.EventType == LogEntries.OperatorKeyType);
        var declarationUsed = plan.Obligations.Any(x => x.Signer == ObligationSigner.DeclarationKey || x.EventType == LogEntries.DeclarationKeyType);
        foreach (var (used, choice, word, name) in new[] { (operatorUsed, keys.Operator, "operator", "Operator act and suspension"), (declarationUsed, keys.Declaration, "declaration", "Declaration") })
        {
            if (!used && choice.Source != ActKeySource.Differ) continue;
            if (choice.Source == ActKeySource.Differ)
            {
                yield return RestoreRepairWording.Fill(RestoreRepairSuspensionWording.Differ, word, DisplayLiteral.Of(choice.Kid), DisplayLiteral.Of(choice.RowsKid));
                continue;
            }

            if (choice.Source != ActKeySource.None) yield return RestoreRepairWording.Fill(RestoreRepairSuspensionWording.CheckedWith, name, choice.Phrase(word));
            if (!choice.FileHolds)
                yield return RestoreRepairWording.Fill(choice.Source == ActKeySource.None ? RestoreRepairSuspensionWording.NoKeyAnywhere : RestoreRepairSuspensionWording.NoFileKey, word);
        }
    }

    /// <summary>
    /// The report's line for a suspension or a lift a source holds and the repaired log does not (errata G163, third part). It prints no command. Where the agent has an owed suspension it points at that
    /// obligation instead of saying that no command is printed (fourth part).
    /// </summary>
    public static string Unwritten(UnwrittenSuspension row, bool owed)
    {
        ArgumentNullException.ThrowIfNull(row);
        var checkedWith = row.Proof switch
        {
            ActProof.Proven => RestoreRepairWording.Fill(RestoreRepairSuspensionWording.Verifies, row.CheckedUnder),
            ActProof.Unverified => RestoreRepairWording.Fill(RestoreRepairSuspensionWording.DoesNotVerify, row.CheckedUnder),
            ActProof.NoKey => RestoreRepairSuspensionWording.CannotCheck,
            ActProof.KeysDiffer => RestoreRepairSuspensionWording.CheckDiffers,
            _ => throw new InvalidOperationException("an unnamed proof"),
        };
        var word = row.Effect == SuspensionTerms.Lift ? "lift" : "suspension";
        return row.Place == SuspensionRowPlace.Kept
            ? RestoreRepairWording.Fill(owed ? RestoreRepairSuspensionWording.KeptOwedAbove : RestoreRepairSuspensionWording.Kept, word, DisplayLiteral.Of(row.Agent), checkedWith)
            : RestoreRepairWording.Fill(
                owed ? RestoreRepairSuspensionWording.OwedAbove : RestoreRepairSuspensionWording.Unwritten,
                word,
                DisplayLiteral.Of(row.Agent),
                row.Place switch
                {
                    SuspensionRowPlace.Tail => RestoreRepairSuspensionWording.InTail,
                    SuspensionRowPlace.SetAside => RestoreRepairSuspensionWording.InSetAside,
                    SuspensionRowPlace.NotInserted => RestoreRepairSuspensionWording.NotInserted,
                    SuspensionRowPlace.Kept => throw new InvalidOperationException("said above"),
                    _ => throw new InvalidOperationException("an unnamed place"),
                },
                checkedWith);
    }

    /// <summary>
    /// The command an owed suspension is recorded with (errata G163, fourth part). Run as printed only where the row it was read from verifies and every value in it is one the tool can print whole;
    /// otherwise it is a comment. The reason is one of the closed words or the placeholder, never the row's own text. No lift has an obligation, so no lift is ever printed.
    /// </summary>
    private static IEnumerable<string> Suspend(Obligation o)
    {
        var d = o.Decision;
        if (o.Proof != ActProof.Proven)
            yield return o.Proof == ActProof.KeysDiffer ? RestoreRepairSuspensionWording.KeysDiffer : RestoreRepairSuspensionWording.NoKey;
        if (d.ContainsKey(NeedsOperatorKey)) yield return RestoreRepairSuspensionWording.NeedsKey;
        if (d.GetValueOrDefault(SuspensionRepair.LiftMember) is { } lift)
            yield return lift switch
            {
                "after" => RestoreRepairNextWording.LiftAfter,
                "before" => RestoreRepairNextWording.LiftBefore,
                "unchecked" => RestoreRepairNextWording.LiftUnchecked,
                _ => RestoreRepairNextWording.LiftUnknown,
            };

        var reason = d.GetValueOrDefault("reason", string.Empty);
        var role = d.GetValueOrDefault("by", string.Empty);
        var agent = IsPlain(o.Subject) ? RestoreRepairVerb.ShellQuote(o.Subject) : null;
        var known = SuspensionTerms.SuspendReasons.Contains(reason, StringComparer.Ordinal);
        var by = o.Proof == ActProof.Proven && !string.IsNullOrWhiteSpace(role) && IsPlain(role) ? RestoreRepairVerb.ShellQuote(role) : null;
        var complete = agent is not null && by is not null && known;
        if (o.Proof == ActProof.Proven && !complete) yield return RestoreRepairSuspensionWording.Incomplete;

        var run = o.Proof == ActProof.Proven && complete ? string.Empty : "# ";
        yield return run + $"curia-operator suspend --agent {agent ?? "'AGENT'"} --reason {(known ? reason : "'REASON'")} --by {by ?? "'ROLE'"}";
    }

    private static string Suspension(Obligation o) =>
        $"{o.EventType}{(o.OldIndex >= 0 ? " at old index " + o.OldIndex.ToString(N) : string.Empty)}  subject {DisplayLiteral.Of(o.Subject)}  {NewRecord(o)}  "
        + (o.Moot ? RestoreRepairWording.Fill(RestoreRepairMootWording.Moot, SubjectWord(o)) : RestoreRepairSuspensionWording.Owed);

    public static string Describe(Obligation o) => ArgumentNullGuard(o).Why == RowFateKind.ActNotInForce && !o.Moot
        ? Named(o) + "  " + RestoreRepairNextWording.Written
        : Named(o);

    private static string Named(Obligation o) => o.EventType == AgentStandingProjector.SuspensionAppliedType
        ? Suspension(o)
        : o.Why == RowFateKind.KeptNotHonoured
        ? RestoreRepairWording.Fill(RestoreRepairWording.KeptNotHonoured, o.OldIndex) + "  identity " + DisplayLiteral.Of(o.Subject)
        : o.Moot
            ? $"{o.EventType} at old index {o.OldIndex.ToString(N)}  subject {DisplayLiteral.Of(o.Subject)}  {NewRecord(o)}  " + RestoreRepairWording.Fill(RestoreRepairMootWording.Moot, SubjectWord(o))
            : o.Why == RowFateKind.ActNotInForce && o.Signer != ObligationSigner.KeyPublication
                ? $"{o.EventType} at old index {o.OldIndex.ToString(N)}  subject {DisplayLiteral.Of(o.Subject)}  {NewRecord(o)}  " + RestoreRepairMootWording.NotInForce
                : o.Why == RowFateKind.ActNotInForce || o.Why == RowFateKind.KeyNotPublished
                    ? $"{o.EventType} key {DisplayLiteral.Of(o.Subject)}  {NewRecord(o)}  " + (o.Why == RowFateKind.KeyNotPublished ? RestoreRepairMootWording.LogKey : RestoreRepairMootWording.KeyToPublish)
                    : $"{o.EventType} at old index {o.OldIndex.ToString(N)}  subject {DisplayLiteral.Of(o.Subject)}  {Member(o)}  {NewRecord(o)}";

    /// <summary>What a moot act's subject is called: the post a moderation names, the agent an attestation or a declaration names.</summary>
    private static string SubjectWord(Obligation o) => o.EventType == "moderation.applied" ? "post" : "agent";

    private static string Member(Obligation o) =>
        o.OldValue is { } old ? $"{o.Member} {old.ToString(N)}" + (o.NewValue is { } nw ? $" -> {nw.ToString(N)}" : " names an entry that is gone") : o.Member;

    private static Obligation ArgumentNullGuard(Obligation o)
    {
        ArgumentNullException.ThrowIfNull(o);
        return o;
    }

    /// <summary>Which key a new record of this obligation would need. It never says of the old row that it was signed: a row that was not checked, or failed, is no act of that key.</summary>
    private static string NewRecord(Obligation o) => RestoreRepairWording.Fill(
        RestoreRepairNextWording.NewRecord,
        o.Signer == ObligationSigner.KeyPublication ? RestoreRepairNextWording.Publisher : SignerName(o.Signer));

    /// <summary>Whether the announced file and the proven rows name different first keys of either class: then nothing is signed, published or started.</summary>
    internal static bool KeysDisagree(AnnouncedLogKeys announced, ProvenLog log)
    {
        var keys = ActKeys.Of(announced.ActKeys, PublishedKeys.OfLog(log.Entries.OfType<ProvenRow>().Select(r => r.Event).ToList()));
        return keys.Operator.Source == ActKeySource.Differ || keys.Declaration.Source == ActKeySource.Differ;
    }

    internal static bool IsCommand(string line) => line.StartsWith("curia-operator ", StringComparison.Ordinal) || line.StartsWith("# curia-operator ", StringComparison.Ordinal);

    /// <summary>The instruction lines as written: where the keys disagree every command is a comment, of either class, and says why.</summary>
    internal static IEnumerable<string> Held(IEnumerable<string> lines, bool differ)
    {
        foreach (var line in lines)
        {
            if (differ && line.StartsWith("curia-operator ", StringComparison.Ordinal))
            {
                yield return RestoreRepairNextWording.HeldByDiffer;
                yield return "# " + line;
            }
            else
            {
                yield return line;
            }
        }
    }

    public static string SignerName(ObligationSigner s) => s switch
    {
        ObligationSigner.OperatorActsKey => "the operator-acts key",
        ObligationSigner.DeclarationKey => "the declaration key",
        ObligationSigner.Agent => "the agent's own key",
        ObligationSigner.KeyPublication => "the operator (a key publication)",
        _ => "the operator",
    };

    /// <summary>Which flags the re-issued record will name beside the original set, and whether they differ (R10.60: derived by the verb, never typed).</summary>
    public static string AdjudicatesLine(Obligation o)
    {
        ArgumentNullException.ThrowIfNull(o);
        var original = o.OriginalAdjudicates;
        if (o.WillName is not { } now)
            return $"the re-issued record names every flag of that category raised against the post once the flag details are copied into the repaired database; the original named {original.Length.ToString(N)}; no source held flag details, so what it will name cannot be said here";
        var added = now.Except(original, StringComparer.Ordinal).ToArray();
        var gone = original.Except(now, StringComparer.Ordinal).ToArray();
        var list = $"will name {now.Length.ToString(N)} flag(s) [{string.Join(", ", now.Select(DisplayLiteral.Of))}]; the original named {original.Length.ToString(N)} [{string.Join(", ", original.Select(DisplayLiteral.Of))}]";
        return added.Length == 0 && gone.Length == 0
            ? "the re-issued record " + list + ": the same set"
            : "the re-issued record " + list + $": it DIFFERS ({added.Length.ToString(N)} named now that the original did not, {gone.Length.ToString(N)} the original named that it will not)";
    }

    public static IEnumerable<string> Instructions(Obligation o, int ordinal, ImmutableArray<Obligation> all)
    {
        _ = all;
        ArgumentNullException.ThrowIfNull(o);
        if (o.Moot) yield break;
        if (o.AfterOrdinal is { } after) yield return $"after obligation {after.ToString(N)} is recorded";
        if (o.Why == RowFateKind.KeptNotHonoured)
        {
            yield return RestoreRepairWording.OrphanObligation;
            yield break;
        }

        var d = o.Decision;
        if (o.EventType == AgentStandingProjector.SuspensionAppliedType)
        {
            foreach (var line in Suspend(o)) yield return line;
            yield break;
        }

        // Defect D168: a command read from a row that could not be checked is never one a shell runs.
        var unchecked_ = o.Proof != ActProof.Proven;
        if (unchecked_ && o.Signer != ObligationSigner.KeyPublication)
        {
            yield return o.Proof switch
            {
                ActProof.NoKey => RestoreRepairSuspensionWording.NoKey,
                ActProof.KeysDiffer => RestoreRepairSuspensionWording.KeysDiffer,
                ActProof.Unverified => RestoreRepairWording.Fill(RestoreRepairSuspensionWording.Unverified, o.CheckedUnder),
                ActProof.Proven => throw new InvalidOperationException("checked above"),
                _ => throw new InvalidOperationException("an unnamed proof"),
            };
        }

        var run = unchecked_ ? "# " : string.Empty;
        string Q(string v) => (unchecked_ && !IsPlain(v) ? null : RestoreRepairVerb.ShellQuote(v)) ?? "<withheld: the value holds a control or direction character; read obligations.json>";
        // The role a row names is carried only where the row was checked.
        string Role(string name) => unchecked_ ? "'ROLE'" : Q(d.GetValueOrDefault(name, string.Empty));
        switch (o.EventType)
        {
            case "agent.owner-attested":
                yield return run + $"curia-operator attest-owner --agent {Q(o.Subject)} --owner {Q(d.GetValueOrDefault("owner_id", string.Empty))} --by {Role("by")} --method {Q(d.GetValueOrDefault("method", "manual"))} --reason {Q(d.GetValueOrDefault("reason", string.Empty))}" + (d.GetValueOrDefault("owner_verified", "true") == "false" ? " --unverified" : string.Empty);
                break;
            case "moderation.applied":
                yield return run + $"curia-operator moderate --post {Q(o.Subject)} --category {Q(d.GetValueOrDefault("category", string.Empty))} --effect {Q(d.GetValueOrDefault("effect", string.Empty))} --reason {Q(d.GetValueOrDefault("rationale", string.Empty))} --by {Role("by")}";
                yield return AdjudicatesLine(o);
                break;
            case "agent.key-compromised":
                yield return run + $"curia-operator compromise --agent {Q(o.Subject)} --kid {Q(d.GetValueOrDefault("kid", string.Empty))} --from-index {(o.NewValue ?? o.OldValue ?? 0).ToString(N)} --reason {Q(d.GetValueOrDefault("reason", "operator-observed"))} --operator {Role("operator")}";
                break;
            case "agent.enrolled":
            case "agent.key-bound":
            case "agent.key-retired":
                yield return RestoreRepairWording.Fill(RestoreRepairWording.Agent, DisplayLiteral.Of(o.Subject), o.EventType == "agent.key-retired" ? "retire" : "enrol");
                break;
            case LogEntries.OperatorKeyType:
                foreach (var line in Publication("publish-operator-key", o)) yield return line;
                break;
            case LogEntries.DeclarationKeyType:
                foreach (var line in Publication("publish-declaration-key", o)) yield return line;
                break;
            case LogEntries.KeyType:
                yield return RestoreRepairMootWording.LogKey;
                break;
            default:
                yield return "publish the key again with the verb that published it (publish-operator-key, publish-declaration-key, or sign-head for the log key)";
                break;
        }

        _ = ordinal;
    }
}

/// <summary>
/// The log key the repaired log does not publish (architect's ruling of 2026-12-13, B2): the repair is given the announced key, so whether the rows it writes list that key is a fact, not a guess. Owed as
/// <c>sign-head</c>, which publishes <c>log.key</c> first when the log does not list the key; null when the repaired rows publish it.
/// </summary>
public static class AnnouncedKeyObligation
{
    public static Obligation? For(ClosurePlan plan, IReadOnlyCollection<string> announcedKids)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(announcedKids);
        var published = plan.Proven.Rows
            .Where(r => r.Event.Type.Value == LogEntries.KeyType && r.Event.Payload is Curia.Canon.Json.JsonValue.Object)
            .Select(r => ((Curia.Canon.Json.JsonValue.Object)r.Event.Payload).Members.FirstOrDefault(m => m.Key == "kid").Value as Curia.Canon.Json.JsonValue.String)
            .Where(k => k is not null)
            .Select(k => k!.Value)
            .ToHashSet(StringComparer.Ordinal);
        if (announcedKids.Count == 0 || announcedKids.Any(published.Contains)) return null;
        var kid = announcedKids.First();
        return new Obligation(
            plan.Proven.Rows.Length,
            LogEntries.KeyType,
            kid,
            ObligationSigner.KeyPublication,
            "kid",
            null,
            null,
            RowFateKind.KeyNotPublished,
            System.Collections.Immutable.ImmutableDictionary<string, string>.Empty.Add("kid", kid),
            [],
            null);
    }
}
