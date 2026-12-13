using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Jws;
using Curia.Canon.Json;
using Curia.Canon.Sodium;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Infrastructure;

namespace Curia.OperatorTool;

/// <summary>
/// Errata G122, R12.24, R10.122: <c>curia-operator restore-obligations</c>. Reads the obligations file <c>restore-repair</c> wrote and a database read-only, and says per obligation whether it is done, decided by what the
/// log's honoured rows say and never by an index. Exit 0 only when every obligation is done; 7 when an operator-owed one is open (errata G126, R12.25); 9 when only obligations owed by an agent are open; 8 when the database could not be read; 2 for a file that is not an obligations file. An obligation only an
/// agent can discharge is never "satisfied": the verb says what it found and that it cannot tell more.
/// </summary>
public static class RestoreObligationsVerb
{
    private static readonly CultureInfo N = CultureInfo.InvariantCulture;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The source is opened in a try that only refuses a value that is no connection string, and is disposed by the await using that follows it.")]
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

        string? file = null, variable = null;
        for (var i = 0; i < argv.Count; i++)
        {
            if (argv[i] is not ("--obligations" or "--source-var") || i + 1 >= argv.Count)
            {
                await stderr.WriteLineAsync("error: restore-obligations takes --obligations <file> and --source-var <NAME>.").ConfigureAwait(false);
                return ExitCode.Usage;
            }

            if (argv[i] == "--obligations") file = argv[++i]; else variable = argv[++i];
        }

        if (file is null || variable is null)
        {
            await stderr.WriteLineAsync("error: restore-obligations takes --obligations <file> and --source-var <NAME>.").ConfigureAwait(false);
            return ExitCode.Usage;
        }

        if (variable.Length == 0 || char.IsAsciiDigit(variable[0]) || !variable.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            await stderr.WriteLineAsync("error: --source-var takes the NAME of an environment variable that holds a connection string, not the connection string itself.").ConfigureAwait(false);
            return ExitCode.Usage;
        }

        if (!ObligationsFileReader.TryRead(file, out var parsed))
        {
            await stderr.WriteLineAsync("error: curia/restore/not-an-obligations-file: the file is not the obligations file restore-repair writes.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        if (readVariable(variable) is not { Length: > 0 } connection)
        {
            await stderr.WriteLineAsync($"error: the variable {variable} is not set or is empty. It names the connection string of the repaired database.").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        IReadOnlyList<AppendedEvent> rows;
        try
        {
            RestoreSource source;
            try { source = RestoreSource.Open(connection, 1, clock); }
            catch (ArgumentException)
            {
                await stderr.WriteLineAsync($"error: the variable {variable} does not hold a connection string.").ConfigureAwait(false);
                return ExitCode.Environment;
            }

            await using (source.ConfigureAwait(false))
            {
                var read = await source.Rows.ReadAllAsync(cancellationToken).ConfigureAwait(false);
                if (!read.TryGetValue(out var all, out _))
                {
                    await stderr.WriteLineAsync("error: curia/store/unavailable: the repaired database could not be read.").ConfigureAwait(false);
                    return ExitCode.NotChecked;
                }

                rows = all!;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException && (e is LogUnreadableException || PostgresStoreFaults.Is(e)))
        {
            await stderr.WriteLineAsync("error: curia/store/unavailable: the repaired database could not be read.").ConfigureAwait(false);
            return ExitCode.NotChecked;
        }

        var honoured = ObligationsFileReader.Verifier.OfLog(rows).HonouredEvents.Events.ToList();
        var items = parsed.Items;

        // Errata G126, R12.25: each open obligation is owed by the operator or by an agent. An operator act that waits (its `after`) on an agent-owed obligation that is still open cannot be done by the operator
        // yet, so it counts with the agent side. An unclassified type is operator-owed (ObligationOwners.Of), the blocking direction.
        var openAgentOwed = new HashSet<int>();
        var lines = new List<string>();
        var operatorOpen = 0;
        var agentOpen = 0;
        foreach (var item in items)
        {
            var (done, words) = ObligationsFileReader.Decide(item, honoured, parsed.RootsAtRepair, rows);
            var owner = "";
            if (!done)
            {
                if (ObligationOwners.Of(item.Type) == ObligationOwner.Agent)
                {
                    openAgentOwed.Add(item.Ordinal);
                    agentOpen++;
                    owner = "  " + RestoreRepairReadsCleanWording.OwedByAgent;
                }
                else if (item.After is { } after && openAgentOwed.Contains(after))
                {
                    openAgentOwed.Add(item.Ordinal);
                    agentOpen++;
                    owner = "  " + RestoreRepairWording.Fill(RestoreRepairReadsCleanWording.WaitsOnAgent, after);
                }
                else
                {
                    operatorOpen++;
                    if (ObligationOwners.IsGuardOwed(item.Type)) owner = "  " + RestoreRepairReadsCleanWording.GuardOwed;
                }
            }

            lines.Add($"obligation {item.Ordinal.ToString(N)}  {(done ? "done" : "open")}  {item.Type}  subject {DisplayLiteral.Of(item.Subject)}  {words}{owner}");
        }

        foreach (var line in lines) await stdout.WriteLineAsync(line).ConfigureAwait(false);
        var open = operatorOpen + agentOpen;
        await stdout.WriteLineAsync($"restore-obligations  open {open.ToString(N)}  done {(items.Count - open).ToString(N)}  open operator {operatorOpen.ToString(N)}  open agent {agentOpen.ToString(N)}").ConfigureAwait(false);
        if (operatorOpen > 0) await stdout.WriteLineAsync(RestoreRepairWording.DoNotAnnounce).ConfigureAwait(false);
        else if (agentOpen > 0) await stdout.WriteLineAsync(RestoreRepairWording.Fill(RestoreRepairReadsCleanWording.AgentOwedNotBlocking, agentOpen)).ConfigureAwait(false);
        return operatorOpen > 0 ? ExitCode.LifecycleRowsSkipped : agentOpen > 0 ? ExitCode.RepairedWithLoss : ExitCode.Ok;
    }
}
