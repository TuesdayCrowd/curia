using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Credentials;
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
/// log's honoured rows say and never by an index. Exit 0 only when every obligation is done; 7 when any is open; 8 when the database could not be read; 2 for a file that is not an obligations file. An obligation only an
/// agent can discharge is never "satisfied": the verb says what it found and that it cannot tell more.
/// </summary>
public static class RestoreObligationsVerb
{
    private static readonly CultureInfo N = CultureInfo.InvariantCulture;

    private static readonly LifecycleVerifier Verifier = new(new Dictionary<string, IContentVerifier>(StringComparer.Ordinal)
    {
        ["EdDSA"] = new Ed25519Adapter(),
        ["ES256"] = new Es256Adapter(),
    });

    private static string? Text(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;

    private static long? Number(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.Number n ? (long)n.Value : null;

    private sealed record Item(int Ordinal, string Type, string Subject, string Why, long? Old, long? New, ImmutableDictionary<string, string> Decision, bool Moot);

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

        if (!TryRead(file, out var items, out var rootsAtRepair))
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

        var honoured = Verifier.OfLog(rows).HonouredEvents.Events.ToList();
        var open = 0;
        foreach (var item in items)
        {
            var (done, words) = Decide(item, honoured, rootsAtRepair, rows);
            if (!done) open++;
            await stdout.WriteLineAsync($"obligation {item.Ordinal.ToString(N)}  {(done ? "done" : "open")}  {item.Type}  subject {DisplayLiteral.Of(item.Subject)}  {words}").ConfigureAwait(false);
        }

        await stdout.WriteLineAsync($"restore-obligations  open {open.ToString(N)}  done {(items.Count - open).ToString(N)}").ConfigureAwait(false);
        if (open > 0) await stdout.WriteLineAsync(RestoreRepairWording.DoNotAnnounce).ConfigureAwait(false);
        return open == 0 ? ExitCode.Ok : ExitCode.LifecycleRowsSkipped;
    }

    private static bool TryRead(string path, out List<Item> items, out long roots)
    {
        items = [];
        roots = 0;
        try
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024) return false;
            var bytes = File.ReadAllBytes(path);
            if (!JsonReader.Parse(bytes, AdmitLimits.Default).TryGetValue(out var doc, out _) || doc is not JsonValue.Object o) return false;
            if (Number(o, "version") != 1 || Number(o, "honoured_roots_at_repair") is not { } r) return false;
            if (o.Members.FirstOrDefault(m => m.Key == "obligations").Value is not JsonValue.Array list) return false;
            roots = r;
            foreach (var entry in list.Items)
            {
                if (entry is not JsonValue.Object e || Text(e, "type") is not { } type || Text(e, "subject") is not { } subject || Text(e, "why") is not { } why || Number(e, "ordinal") is not { } ordinal) return false;
                var decision = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
                if (e.Members.FirstOrDefault(m => m.Key == "decision").Value is JsonValue.Object d)
                    foreach (var m in d.Members) if (m.Value is JsonValue.String s) decision[m.Key] = s.Value;
                items.Add(new Item((int)ordinal, type, subject, why, Number(e, "old"), Number(e, "new"), decision.ToImmutable(), e.Members.FirstOrDefault(m => m.Key == "moot").Value is JsonValue.Bool { Value: true }));
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static (bool Done, string Words) Decide(Item item, IReadOnlyList<AppendedEvent> honoured, long rootsAtRepair, IReadOnlyList<AppendedEvent> all)
    {
        // A moot act is decided by what the target says and never by the file's flag: done only while no honoured row names the subject; where one does, it is an ordinary obligation again.
        if (item.Moot && !SubjectPresent(item, honoured, all)) return (true, RestoreRepairMootWording.MootDone);
        var (done, words) = DecideByContent(item, honoured, rootsAtRepair, all);
        return item.Moot && !done ? (false, RestoreRepairMootWording.SubjectPresent) : (done, words);
    }

    /// <summary>Whether an honoured row of the target names the moot act's subject: a post's root, an agent's enrolment.</summary>
    private static bool SubjectPresent(Item item, IReadOnlyList<AppendedEvent> honoured, IReadOnlyList<AppendedEvent> all) => item.Type == "moderation.applied"
        ? all.Any(r => r.Event.Type.Value == "post.accepted" && r.AggregateId.Value == item.Subject)
        : honoured.Any(r => r.Event.Type.Value == "agent.enrolled" && r.AggregateId.Value == item.Subject);

    private static (bool Done, string Words) DecideByContent(Item item, IReadOnlyList<AppendedEvent> honoured, long rootsAtRepair, IReadOnlyList<AppendedEvent> all)
    {
        var rows = honoured.Where(r => r.Event.Type.Value == item.Type).Select(r => (Row: r, Payload: r.Event.Payload as JsonValue.Object)).Where(t => t.Payload is not null).ToList();
        if (item.Why == nameof(RowFateKind.KeptNotHonoured))
        {
            var now = honoured.Count(r => r.Event.Type.Value == "agent.enrolled");
            return now > rootsAtRepair ? (true, RestoreRepairWording.DoneNewIdentifier) : (false, "a root for a new identifier does not exist yet");
        }

        switch (item.Type)
        {
            case "agent.owner-attested":
                return (rows.Any(t => Text(t.Payload!, "agent_id") == item.Subject && Text(t.Payload!, "owner_id") == item.Decision.GetValueOrDefault("owner_id")
                    && (t.Payload!.Members.FirstOrDefault(m => m.Key == "owner_verified").Value is JsonValue.Bool b ? b.Value : true) == (item.Decision.GetValueOrDefault("owner_verified", "true") == "true")),
                    "an honoured attestation of this owner for this agent");
            case "moderation.applied":
                return (rows.Any(t => Text(t.Payload!, "post_id") == item.Subject && Text(t.Payload!, "category") == item.Decision.GetValueOrDefault("category") && Text(t.Payload!, "effect") == item.Decision.GetValueOrDefault("effect")),
                    "an honoured moderation record of this category and effect on this post");
            case "agent.key-compromised":
            {
                var from = item.New ?? item.Old ?? 0;
                return (rows.Any(t => GapClosure.StatementOf(t.Row.Event.Payload).TryGetValue(out var st, out _)
                    && Text(st!, "agent_id") == item.Subject
                    && st!.Members.FirstOrDefault(m => m.Key == "kids").Value is JsonValue.Array kids && kids.Items.OfType<JsonValue.String>().Any(k => k.Value == item.Decision.GetValueOrDefault("kid"))
                    && Number(st, "from_index") is { } f && f <= from),
                    "an honoured declaration of this key from this index or earlier");
            }

            case "agent.enrolled":
            case "agent.key-bound":
            case "agent.key-retired":
                return (rows.Any(t => Text(t.Payload!, "agent_id") == item.Subject && (item.Decision.GetValueOrDefault("kid", string.Empty).Length == 0 || Text(t.Payload!, "kid") == item.Decision.GetValueOrDefault("kid"))),
                    RestoreRepairWording.DoneByTheAgent);
            case LogEntries.OperatorKeyType:
            case LogEntries.DeclarationKeyType:
            case LogEntries.KeyType:
            {
                // A key publication is decided by content: the target publishes the kid under that row type (honoured rows are the lifecycle's, a key row is not one of them).
                var kid = item.Decision.GetValueOrDefault("kid", item.Subject);
                var published = all.Any(r => r.Event.Type.Value == item.Type && r.Event.Payload is JsonValue.Object o && Text(o, "kid") == kid);
                return (published, "the target publishes this key");
            }

            default:
                return (false, "not checkable here");
        }
    }
}
