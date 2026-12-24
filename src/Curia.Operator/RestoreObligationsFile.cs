using Curia.Application.Ports;
using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Projections;
using Curia.Canon.Jws;
using Curia.Canon.Json;
using Curia.Canon.Sodium;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Credentials;

namespace Curia.OperatorTool;

/// <summary>One obligation of a repair's file, as <c>restore-obligations</c> and <c>lifecycle-audit</c> both read it.</summary>
internal sealed record ObligationItem(int Ordinal, string Type, string Subject, string Why, long? Old, long? New, ImmutableDictionary<string, string> Decision, bool Moot, int? After);

/// <summary>An obligations file: its obligations and the count of honoured enrolment roots the repair left.</summary>
internal sealed record ObligationsFile(IReadOnlyList<ObligationItem> Items, long RootsAtRepair, IReadOnlyList<string> SuspensionLeaves);

/// <summary>
/// Errata G122, G126: the one reading of the file <c>restore-repair</c> wrote and the one content decision over it, called by <c>restore-obligations</c> and by <c>lifecycle-audit --obligations</c> so that
/// "done" is decided in one place. Decided by what the log's honoured rows say and never by an index.
/// </summary>
internal static class ObligationsFileReader
{
    internal static readonly LifecycleVerifier Verifier = new(new Dictionary<string, IContentVerifier>(StringComparer.Ordinal)
    {
        ["EdDSA"] = new Ed25519Adapter(),
        ["ES256"] = new Es256Adapter(),
    });

    private static string? Text(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;

    private static long? Number(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.Number n ? (long)n.Value : null;

    internal static bool TryRead(string path, out ObligationsFile file)
    {
        file = new ObligationsFile([], 0, []);
        var items = new List<ObligationItem>();
        try
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024) return false;
            var bytes = File.ReadAllBytes(path);
            if (!JsonReader.Parse(bytes, AdmitLimits.Default).TryGetValue(out var doc, out _) || doc is not JsonValue.Object o) return false;
            if (Number(o, "version") != 1 || Number(o, "honoured_roots_at_repair") is not { } r) return false;
            if (o.Members.FirstOrDefault(m => m.Key == "obligations").Value is not JsonValue.Array list) return false;
            foreach (var entry in list.Items)
            {
                if (entry is not JsonValue.Object e || Text(e, "type") is not { } type || Text(e, "subject") is not { } subject || Text(e, "why") is not { } why || Number(e, "ordinal") is not { } ordinal) return false;
                var decision = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
                if (e.Members.FirstOrDefault(m => m.Key == "decision").Value is JsonValue.Object d)
                    foreach (var m in d.Members) if (m.Value is JsonValue.String s) decision[m.Key] = s.Value;
                items.Add(new ObligationItem((int)ordinal, type, subject, why, Number(e, "old"), Number(e, "new"), decision.ToImmutable(), e.Members.FirstOrDefault(m => m.Key == "moot").Value is JsonValue.Bool { Value: true }, Number(e, "after") is { } after ? (int)after : null));
            }

            var leaves = new List<string>();
            if (o.Members.FirstOrDefault(m => m.Key == "suspension_rows").Value is JsonValue.Array excused)
                foreach (var entry in excused.Items)
                {
                    if (entry is not JsonValue.Object e || Text(e, "leaf_hash") is not { } leaf) return false;
                    leaves.Add(leaf);
                }

            file = new ObligationsFile(items, r, leaves);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static (bool Done, string Words) Decide(ObligationItem item, IReadOnlyList<AppendedEvent> honoured, long rootsAtRepair, IReadOnlyList<AppendedEvent> all)
    {
        // A moot act is decided by what the target says and never by the file's flag: done only while no honoured row names the subject; where one does, it is an ordinary obligation again.
        if (item.Moot && !SubjectPresent(item, honoured, all)) return (true, RestoreRepairMootWording.MootDone);
        var (done, words) = DecideByContent(item, honoured, rootsAtRepair, all);
        return item.Moot && !done ? (false, RestoreRepairMootWording.SubjectPresent) : (done, words);
    }

    /// <summary>Whether an honoured row of the target names the moot act's subject: a post's root, an agent's enrolment.</summary>
    private static bool SubjectPresent(ObligationItem item, IReadOnlyList<AppendedEvent> honoured, IReadOnlyList<AppendedEvent> all) => item.Type == "moderation.applied"
        ? all.Any(r => r.Event.Type.Value == "post.accepted" && r.AggregateId.Value == item.Subject)
        : honoured.Any(r => r.Event.Type.Value == "agent.enrolled" && r.AggregateId.Value == item.Subject);

    private static (bool Done, string Words) DecideByContent(ObligationItem item, IReadOnlyList<AppendedEvent> honoured, long rootsAtRepair, IReadOnlyList<AppendedEvent> all)
    {
        var rows = honoured.Where(r => r.Event.Type.Value == item.Type).Select(r => (Row: r, Payload: r.Event.Payload as JsonValue.Object)).Where(t => t.Payload is not null).ToList();
        if (item.Why == nameof(RowFateKind.KeptNotHonoured))
        {
            var now = honoured.Count(r => r.Event.Type.Value == "agent.enrolled");
            return now > rootsAtRepair ? (true, RestoreRepairWording.DoneNewIdentifier) : (false, "a root for a new identifier does not exist yet");
        }

        switch (item.Type)
        {
            case AgentStandingProjector.SuspensionAppliedType:
            {
                // Counted, not the state: a later lift does not reopen it (errata G163, third part).
                var before = int.TryParse(item.Decision.GetValueOrDefault("honoured_suspends"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;
                var now = rows.Count(t => t.Row.AggregateId.Value == item.Subject
                    && GapClosure.StatementOf(t.Row.Event.Payload).TryGetValue(out var st, out _) && Text(st!, "effect") == SuspensionTerms.Suspend);
                if (now <= before) return (false, RestoreRepairSuspensionWording.Discharge);

                // Done does not say stopped: a later lift does not reopen the obligation.
                var last = rows.Where(t => t.Row.AggregateId.Value == item.Subject).Select(t => GapClosure.StatementOf(t.Row.Event.Payload).TryGetValue(out var st, out _) ? Text(st!, "effect") : null).LastOrDefault();
                return (true, RestoreRepairSuspensionWording.Discharge + "; "
                    + (last == SuspensionTerms.Suspend ? RestoreRepairSuspensionWording.AgentSuspendedNow : RestoreRepairSuspensionWording.AgentNotSuspendedNow));
            }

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
