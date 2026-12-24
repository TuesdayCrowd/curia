using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Reads;
using Curia.Canon.Json;
using Curia.Canon.Envelope;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;

namespace Curia.Application.Projections;

/// <summary>
/// The rows a repair may write, in order, and nothing else (errata G122, R6.78): the constructor is internal and its one caller is <see cref="GapClosure"/>, which receives only a
/// <see cref="ProvenLog"/>, so a row no head proves cannot be passed to the writer without a compile error.
/// </summary>
public sealed class ProvenRows
{
    internal ProvenRows(ImmutableArray<AppendedEvent> rows) => Rows = rows;

    public ImmutableArray<AppendedEvent> Rows { get; }
}

/// <summary>What became of one position of the old numbering (R10.122 words: the closed list).</summary>
public enum RowFateKind
{
    Inserted,
    LostPositionProven,
    BlockLost,
    StaleHead,
    NamesAChangedIndex,
    NamesALostEntry,
    FollowsInChain,

    /// <summary>A row kept as proven that the Forum will skip (an enrolment key binding whose enrolment root was lost): it binds no key and is not removed, because removing it would shift every later index and would not rescue the identifier.</summary>
    KeptNotHonoured,

    /// <summary>An operator act or declaration the repaired log kept and its folds skip because a lost row could have held what it needs (a key's publication, its chain): owed, and named as possibly in force.</summary>
    ActNotInForce,

    /// <summary>A key the repaired log does not publish that the verbs that sign under it need (the announced log key).</summary>
    KeyNotPublished,

    /// <summary>A suspension a source holds that the repaired log does not honour (errata G163, third part): owed by the operator. Never a row's fate.</summary>
    SuspensionNotWritten,
}

/// <summary>Whether a repair could check the signature of the act an obligation was read from (defect D168).</summary>
public enum ActProof
{
    /// <summary>The old log honoured it, or its signature verifies under the first key of its class the proven rows publish: its command is printed to be run.</summary>
    Proven,

    /// <summary>The proven rows publish the key and the row is not signed by it, or is not signed at all: its command is printed commented out.</summary>
    Unverified,

    /// <summary>Neither the announced file nor the proven rows hold a key of the class, so nothing can be checked: its command is printed commented out.</summary>
    NoKey,

    /// <summary>The announced file and the proven rows name different first keys of the class: its command is printed commented out.</summary>
    KeysDiffer,
}

public sealed record RowFate(long OldPosition, RowFateKind Kind);

/// <summary>Who must sign an act again (R10.122 words).</summary>
public enum ObligationSigner
{
    /// <summary>The operator-acts key: an owner attestation or a moderation record.</summary>
    OperatorActsKey,

    /// <summary>The declaration key: a compromise declaration.</summary>
    DeclarationKey,

    /// <summary>The agent's own key: an enrolment, a rotation or a retirement. The operator cannot sign it.</summary>
    Agent,

    /// <summary>The operator publishes a key again: <c>publish-operator-key</c>, <c>publish-declaration-key</c> or <c>sign-head</c> for the log key.</summary>
    KeyPublication,
}

/// <summary>A signed row the repair did not insert, with what to do about it. The decision members are what <c>restore-obligations</c> decides "done" by, by content and never by index.</summary>
public sealed record Obligation(
    long OldIndex,
    string EventType,
    string Subject,
    ObligationSigner Signer,
    string Member,
    long? OldValue,
    long? NewValue,
    RowFateKind Why,
    ImmutableDictionary<string, string> Decision,
    ImmutableArray<string> OriginalAdjudicates,
    int? AfterOrdinal,
    ImmutableArray<string>? WillName = null,
    bool Moot = false,
    ActProof Proof = ActProof.Proven,
    string CheckedUnder = "");

/// <summary>Old range, new range, and how far every index in it moved down.</summary>
public sealed record IndexOffset(long OldFrom, long OldTo, long Minus);

public sealed record ClosurePlan(
    ProvenRows Proven,
    ImmutableArray<(long OldPosition, AppendedEvent Event)> Kept,
    ImmutableArray<RowFate> Fates,
    ImmutableArray<Obligation> Obligations,
    ImmutableArray<IndexOffset> Offsets,
    ImmutableArray<AppendedEvent> StaleHeads,
    ImmutableArray<AppendedEvent> Excluded,
    int Passes);

public abstract record ClosureOutcome;

public sealed record ClosurePlanned(ClosurePlan Plan) : ClosureOutcome;

/// <summary>
/// An identity holds an enrolment key binding with no root before it and a root after it: a log the Forum's writers cannot make, so the sources are not copies of one Forum's log (the architect's ruling of 2026-12-12).
/// The verb refuses (exit 2, <c>curia/restore/orphan-then-root</c>), names the identity and writes nothing.
/// </summary>
public sealed record ClosureOrphanThenRoot(string Identity) : ClosureOutcome;

/// <summary>The closure did not settle, or settled to rows the folds do not honour as they honoured them (<c>curia/restore/closure-unsettled</c>): the verb refuses and writes nothing.</summary>
public sealed record ClosureUnsettled(string Reason) : ClosureOutcome;

/// <summary>
/// Errata G122, R6.78, trap 339. A row whose signed members name a log index the closing changes is not inserted and is not dropped silently. The set is settled by a fixpoint over the folds' own
/// decisions (the old decisions: <c>OfSlice</c> over the proven rows with their own indices and <c>ReadScope.Whole</c>, read from the honoured set because <c>Skipped()</c> is out of scope on a slice;
/// the new decisions: <c>OfLog</c> over the target rows numbered by position), with an explicit member scan (<c>prev</c>, <c>from_index</c>) as the second derivation. No fold is copied.
/// </summary>
public static class GapClosure
{
    public const int MaxPasses = 64;

    public static IReadOnlySet<string> TrackedTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "agent.enrolled", "agent.key-bound", "agent.key-retired", "agent.key-compromised", AgentStandingProjector.OwnerAttestedType, FlagProjector.ModerationAppliedType,
        AgentStandingProjector.SuspensionAppliedType,
    };

    /// <summary>The members of a signed statement that name a log index: the closed table (B1 Task 0 (g)); the fence reads the three statement sources against it.</summary>
    public static IReadOnlyList<string> IndexMembers { get; } = ["prev", "from_index"];

    public static ClosureOutcome Plan(ProvenLog log, LifecycleVerifier verifier, PublishedKeys? announced = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(verifier);

        var byPosition = new SortedDictionary<long, AppendedEvent>();
        var removed = new HashSet<long>();
        var lost = new HashSet<long>();
        foreach (var entry in log.Entries)
        {
            switch (entry)
            {
                case ProvenRow row: byPosition[row.Position] = row.Event; break;
                default:
                    for (var i = 0L; i < entry.Length; i++) { removed.Add(entry.Position + i); lost.Add(entry.Position + i); }
                    break;
            }
        }

        // An identity whose first kept lifecycle row is an enrolment key binding and which holds a root later: a shape the Forum's writers cannot make (the route refuses it, IdentifierReserved).
        foreach (var group in byPosition.Where(kv => kv.Value.Event.Type.Value is "agent.enrolled" or "agent.key-bound").GroupBy(kv => kv.Value.AggregateId.Value, StringComparer.Ordinal))
        {
            var ordered = group.OrderBy(kv => kv.Key).ToList();
            if (ordered[0].Value.Event.Type.Value == "agent.key-bound" && ordered.Any(kv => kv.Value.Event.Type.Value == "agent.enrolled"))
                return new ClosureOrphanThenRoot(group.Key);
        }

        var reasons = new Dictionary<long, RowFateKind>();
        var staleHeads = new HashSet<long>();
        var oldHonoured = OldHonoured(byPosition, verifier);

        var passes = 0;
        while (true)
        {
            if (++passes > MaxPasses) return new ClosureUnsettled("the closure did not settle in " + MaxPasses.ToString(CultureInfo.InvariantCulture) + " passes");

            if (removed.Count > 0)
            {
                var first = removed.Min();
                foreach (var (position, ev) in byPosition)
                    if (!removed.Contains(position) && ev.Event.Type.Value == LogEntries.HeadType
                        && ActaLog.ReadHeadClaim(position, ev.Event.Payload).TryGetValue(out var head, out _) && head!.TreeSize > first)
                    {
                        removed.Add(position);
                        staleHeads.Add(position);
                        reasons[position] = RowFateKind.StaleHead;
                    }
            }

            var keptNow = byPosition.Where(kv => !removed.Contains(kv.Key)).ToList();
            var newHonoured = verifier.OfLog([.. keptNow.Select(kv => kv.Value)]).HonouredEvents.Events.Select(e => e.Event.Id.Value).ToHashSet(StringComparer.Ordinal);

            var affected = new List<(long Position, RowFateKind Why)>();
            foreach (var (position, ev) in keptNow)
            {
                if (!TrackedTypes.Contains(ev.Event.Type.Value)) continue;
                var id = ev.Event.Id.Value;
                var wasHonoured = oldHonoured.Contains(id);
                var isHonoured = newHonoured.Contains(id);
                // A row naming a lost entry is never inserted, whatever the old fold said (the lost entry was a row of its chain); a row whose other members move is held only if the folds honoured it.
                var scan = ScanMembers(ev, removed, lost);
                if (scan is { Why: RowFateKind.NamesALostEntry } || (wasHonoured && scan is not null)) affected.Add((position, scan!.Value.Why));
                else if (wasHonoured != isHonoured) affected.Add((position, RowFateKind.FollowsInChain));
            }

            if (affected.Count == 0)
            {
                // The self-check: what the folds honour in the target is what they honoured of those rows before.
                foreach (var (position, ev) in keptNow)
                {
                    if (!TrackedTypes.Contains(ev.Event.Type.Value)) continue;
                    if (oldHonoured.Contains(ev.Event.Id.Value) != newHonoured.Contains(ev.Event.Id.Value))
                        return new ClosureUnsettled("a kept row is decided differently in the target than before (old index " + position.ToString(CultureInfo.InvariantCulture) + ")");
                }

                return Build(log, byPosition, removed, lost, staleHeads, reasons, passes, verifier, NotInForce(byPosition, removed, lost, verifier), oldHonoured, announced);
            }

            foreach (var (position, why) in affected)
            {
                removed.Add(position);
                reasons[position] = why;
            }
        }
    }

    private static readonly HashSet<string> ActPredicatesALostRowCanCause = new(StringComparer.Ordinal)
    {
        OperatorActPredicates.BrokenLink, OperatorActPredicates.KeyUnpublished, OperatorActPredicates.KeyNotFirst,
    };

    private static readonly HashSet<string> DeclarationPredicatesALostRowCanCause = new(StringComparer.Ordinal)
    {
        LifecyclePredicates.DeclarationKeyUnpublished, LifecyclePredicates.KidNotBoundToAgent,
    };

    /// <summary>
    /// The predicates of a skipped row that a lost row can cause, by the row's type: an operator act's or a declaration's; null for any other row. The one definition, read by <see cref="NotInForce"/>
    /// and by <see cref="AuditReconciliation"/>'s moot rows (errata G161).
    /// </summary>
    internal static IReadOnlySet<string>? PredicatesALostRowCanCause(string type) => type switch
    {
        "agent.key-compromised" => DeclarationPredicatesALostRowCanCause,
        AgentStandingProjector.OwnerAttestedType or FlagProjector.ModerationAppliedType or AgentStandingProjector.SuspensionAppliedType => ActPredicatesALostRowCanCause,
        _ => null,
    };

    /// <summary>
    /// The operator acts and declarations the repaired log keeps and its folds skip for a predicate a lost row can cause, with a lost position before them (architect's ruling of 2026-12-13, B2): the old fold skipped
    /// them too when the lost row was their key, so "affected" never saw them. A lost position is the only evidence the repair has that they may have been in force; where none precedes the act, the source skipped it.
    /// </summary>
    private static HashSet<long> NotInForce(SortedDictionary<long, AppendedEvent> byPosition, HashSet<long> removed, HashSet<long> lost, LifecycleVerifier verifier)
    {
        var result = new HashSet<long>();
        if (lost.Count == 0) return result;
        var first = lost.Min();
        var kept = byPosition.Where(kv => !removed.Contains(kv.Key)).ToList();
        // A suspension row is read as not in force for a lost row only where that row could have been the operator key: with the key published, the one that no longer links is not inserted at all (it is
        // tracked), and a row skipped for any other reason is a finding and not the closing's.
        var operatorKeyKept = !PublishedKeys.OfLog(kept.Select(kv => kv.Value).ToList()).OperatorKeys.IsEmpty;
        foreach (var skipped in verifier.OfLog([.. kept.Select(kv => kv.Value)]).AllSkipped())
        {
            if (skipped.LogIndex < 0 || skipped.LogIndex >= kept.Count) continue;
            var (position, ev) = kept[(int)skipped.LogIndex];
            if (position <= first) continue;
            if (operatorKeyKept && ev.Event.Type.Value == AgentStandingProjector.SuspensionAppliedType) continue;
            if (PredicatesALostRowCanCause(ev.Event.Type.Value)?.Contains(skipped.Predicate) == true) result.Add(position);
        }

        return result;
    }

    internal static HashSet<string> OldHonoured(SortedDictionary<long, AppendedEvent> rows, LifecycleVerifier verifier)
    {
        var positioned = rows.Select(kv => new PositionedEvent(kv.Key, kv.Value)).ToList();
        var high = positioned.Count == 0 ? EventSequence.Zero : positioned[^1].Event.Seq;
        var slice = new LogSlice(positioned, high, ReadScope.Whole);
        return verifier.OfSlice(slice).HonouredEvents.Events.Select(e => e.Event.Id.Value).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The second derivation: a row any of whose signed index members names a removed position or moves under the closing.</summary>
    private static (RowFateKind Why, string Member, long Old, long? New)? ScanMembers(AppendedEvent ev, HashSet<long> removed, HashSet<long> lost)
    {
        if (!Statement(ev.Event.Payload).TryGetValue(out var statement, out _)) return null;
        foreach (var member in IndexMembers)
        {
            if (statement!.Members.FirstOrDefault(m => string.Equals(m.Key, member, StringComparison.Ordinal)).Value is not JsonValue.Number number) continue;
            var value = (long)number.Value;
            if (member == "prev")
            {
                if (lost.Contains(value)) return (RowFateKind.NamesALostEntry, member, value, null);
                if (removed.Contains(value)) return (RowFateKind.NamesAChangedIndex, member, value, null);
            }

            var moved = value - removed.Count(r => r < value);
            if (moved != value) return (RowFateKind.NamesAChangedIndex, member, value, moved);
        }

        return null;
    }

    /// <summary>The signed statement a row carries (the object a <c>statement</c> member holds as text), or the payload itself where the row carries none: the members the restore verbs read.</summary>
    public static Result<JsonValue.Object> StatementOf(JsonValue payload) => Statement(payload);

    private static Result<JsonValue.Object> Statement(JsonValue payload)
    {
        if (payload is not JsonValue.Object o) return Result<JsonValue.Object>.Fail(new Error("curia/restore/payload", "not an object", null));
        if (o.Members.FirstOrDefault(m => m.Key == "statement").Value is JsonValue.String text
            && JsonReader.ParseUnrestricted(Encoding.UTF8.GetBytes(text.Value)).TryGetValue(out var parsed, out _) && parsed is JsonValue.Object inner)
            return Result<JsonValue.Object>.Ok(inner);
        return Result<JsonValue.Object>.Ok(o);
    }

    private static ClosurePlanned Build(
        ProvenLog log,
        SortedDictionary<long, AppendedEvent> byPosition,
        HashSet<long> removed,
        HashSet<long> lost,
        HashSet<long> staleHeads,
        Dictionary<long, RowFateKind> reasons,
        int passes,
        LifecycleVerifier verifier,
        HashSet<long> notInForce,
        HashSet<string> oldHonoured,
        PublishedKeys? announced)
    {
        var kept = byPosition.Where(kv => !removed.Contains(kv.Key)).Select(kv => (kv.Key, kv.Value)).ToImmutableArray();

        var orphans = OrphanedIdentities(byPosition, removed);
        var notHonoured = orphans.SelectMany(o => o.Positions).ToHashSet();
        var fates = ImmutableArray.CreateBuilder<RowFate>();
        foreach (var entry in log.Entries)
        {
            switch (entry)
            {
                case ProvenRow row:
                    fates.Add(new RowFate(row.Position, removed.Contains(row.Position) ? reasons[row.Position] : notInForce.Contains(row.Position) ? RowFateKind.ActNotInForce : notHonoured.Contains(row.Position) ? RowFateKind.KeptNotHonoured : RowFateKind.Inserted));
                    break;
                case ProvenLostEntry e: fates.Add(new RowFate(e.Position, RowFateKind.LostPositionProven)); break;
                case ProvenLostBlock b:
                    for (var i = 0L; i < b.Length; i++) fates.Add(new RowFate(b.Position + i, RowFateKind.BlockLost));
                    break;
                default: break;
            }
        }

        var offsets = new List<IndexOffset>();
        long minus = 0, start = 0;
        for (var p = 0L; p < log.Size; p++)
        {
            if (!removed.Contains(p)) continue;
            if (p > start) offsets.Add(new IndexOffset(start, p - 1, minus));
            minus++;
            start = p + 1;
        }

        if (start < log.Size) offsets.Add(new IndexOffset(start, log.Size - 1, minus));

        var obligations = Obligations(byPosition, removed, reasons, lost, notInForce, kept, verifier, oldHonoured, announced);
        foreach (var (identity, firstPosition, _) in orphans)
        {
            obligations = obligations.Add(new Obligation(
                firstPosition,
                "agent.enrolled",
                identity,
                ObligationSigner.Agent,
                "root",
                null,
                null,
                RowFateKind.KeptNotHonoured,
                ImmutableDictionary<string, string>.Empty.Add("new_identifier", "true"),
                [],
                null));
        }

        var excluded = removed.Where(p => byPosition.ContainsKey(p) && !staleHeads.Contains(p)).OrderBy(p => p).Select(p => byPosition[p]).ToImmutableArray();
        var stale = staleHeads.OrderBy(p => p).Select(p => byPosition[p]).ToImmutableArray();
        var plan = new ClosurePlan(new ProvenRows([.. kept.Select(k => k.Value)]), kept, fates.ToImmutable(), obligations, [.. offsets], stale, excluded, passes);
        return new ClosurePlanned(plan);
    }

    /// <summary>
    /// An identity whose enrolment root is not among the kept rows but whose enrolment key binding is (architect's ruling, 2026-12-12): the binding is inserted, proven by its position, and the Forum skips it as
    /// <c>broken-link</c> and binds no key. One entry per identity: the first such row's old position and every such row's.
    /// </summary>
    private static List<(string Identity, long First, long[] Positions)> OrphanedIdentities(SortedDictionary<long, AppendedEvent> rows, HashSet<long> removed)
    {
        var kept = rows.Where(kv => !removed.Contains(kv.Key)).ToList();
        var rooted = kept.Where(kv => kv.Value.Event.Type.Value == "agent.enrolled").Select(kv => kv.Value.AggregateId.Value).ToHashSet(StringComparer.Ordinal);
        return [.. kept
            .Where(kv => kv.Value.Event.Type.Value == "agent.key-bound" && !rooted.Contains(kv.Value.AggregateId.Value))
            .GroupBy(kv => kv.Value.AggregateId.Value, StringComparer.Ordinal)
            .Select(g => (g.Key, g.Min(kv => kv.Key), g.Select(kv => kv.Key).ToArray()))
            .OrderBy(o => o.Item2)];
    }

    private static ImmutableArray<Obligation> Obligations(
        SortedDictionary<long, AppendedEvent> rows,
        HashSet<long> removed,
        Dictionary<long, RowFateKind> reasons,
        HashSet<long> lost,
        HashSet<long> notInForce,
        ImmutableArray<(long Key, AppendedEvent Value)> kept,
        LifecycleVerifier verifier,
        HashSet<string> oldHonoured,
        PublishedKeys? announced)
    {
        var keptEvents = kept.Select(k => k.Value).ToList();
        var seen = verifier.OfLog(keptEvents);
        var posts = PostProjector.Fold(keptEvents).Select(p => p.PostId).ToHashSet(StringComparer.Ordinal);

        var actKeys = ActKeys.Of(announced, PublishedKeys.OfLog(rows.Values.ToList()));
        var list = new List<Obligation>();
        // Errata G163 (third part): a suspension row is owed by its own reading of every source (SuspensionRepair), never here; one the lost operator key un-honoured still makes the key owed.
        var suspensionActs = new List<Obligation>();
        foreach (var position in removed.Where(rows.ContainsKey).Concat(notInForce).OrderBy(p => p))
        {
            var ev = rows[position];
            var type = ev.Event.Type.Value;
            if (!TrackedTypes.Contains(type) && type is not (LogEntries.KeyType or LogEntries.OperatorKeyType or LogEntries.DeclarationKeyType)) continue;
            if (reasons.TryGetValue(position, out var why) && why == RowFateKind.StaleHead) continue;
            if (type == AgentStandingProjector.SuspensionAppliedType)
            {
                if (notInForce.Contains(position))
                    suspensionActs.Add(Describe(position, ev, RowFateKind.ActNotInForce, removed, lost) with { Proof = actKeys.Check(ev, verifier, oldHonoured.Contains(ev.Event.Id.Value)) });
                continue;
            }

            var obligation = Describe(position, ev, notInForce.Contains(position) ? RowFateKind.ActNotInForce : why, removed, lost);
            // Defect D168. The honoured set filters operator acts and enrolment roots only, so a declaration is in it whatever it carries: it is read by its signature alone.
            if (obligation.Signer is ObligationSigner.OperatorActsKey or ObligationSigner.DeclarationKey)
            {
                var honoured = obligation.Signer == ObligationSigner.OperatorActsKey && oldHonoured.Contains(ev.Event.Id.Value);
                obligation = obligation with { Proof = actKeys.Check(ev, verifier, honoured), CheckedUnder = actKeys.For(type).Phrase(obligation.Signer == ObligationSigner.DeclarationKey ? "declaration" : "operator") };
            }

            // Errata G161, R6.78 (rev. 2): held back or written and skipped, an act is owed only if the verb accepts its subject.
            list.Add(obligation with { Moot = !SubjectInRepairedLog(obligation, seen, posts) });
        }

        // The keys a not-in-force act needs published before it, one obligation per kid, first in the list so every act waits on its key.
        var keys = new List<Obligation>();
        var waiting = list.Where(o => o.Why == RowFateKind.ActNotInForce).Concat(suspensionActs).ToList();
        foreach (var act in waiting)
        {
            var ev = rows[act.OldIndex];
            var keyType = ev.Event.Type.Value == "agent.key-compromised" ? LogEntries.DeclarationKeyType : LogEntries.OperatorKeyType;
            if (KidOf(ev) is not { Length: > 0 } kid || keys.Any(k => k.EventType == keyType && k.Subject == kid)) continue;
            var actIndex = kept.ToList().FindIndex(k => k.Key == act.OldIndex);
            var published = kept.Where((k, i) => i < actIndex && k.Value.Event.Type.Value == keyType && KeyRowKid(k.Value) == kid).Any();
            if (published) continue;

            // The role the line is printed with is read only from an act that verifies: a row that does not is somebody else's words in a command the operator runs.
            var checkedAct = waiting.FirstOrDefault(o => o.Proof == ActProof.Proven && KidOf(rows[o.OldIndex]) == kid);
            keys.Add(new Obligation(
                lost.Min(),
                keyType,
                kid,
                ObligationSigner.KeyPublication,
                "kid",
                null,
                null,
                RowFateKind.ActNotInForce,
                ImmutableDictionary<string, string>.Empty.Add("kid", kid).Add("by", checkedAct is null ? string.Empty : checkedAct.Decision.GetValueOrDefault("by", checkedAct.Decision.GetValueOrDefault("operator", string.Empty))),
                [],
                null,
                Proof: checkedAct is null ? ActProof.Unverified : ActProof.Proven));
        }

        var ordered = keys.Concat(list).ToList();

        // A dependency across signers: the later obligation of a subject waits for an earlier one signed by someone else, never for a moot one (it is not owed, so nothing is waiting to be recorded).
        var withAfter = new List<Obligation>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var o = ordered[i];
            if (o.Why == RowFateKind.ActNotInForce && o.Signer != ObligationSigner.KeyPublication)
            {
                var keyType = o.EventType == "agent.key-compromised" ? LogEntries.DeclarationKeyType : LogEntries.OperatorKeyType;
                var needs = ordered.FindIndex(k => k.Signer == ObligationSigner.KeyPublication && k.EventType == keyType && k.Subject == KidOf(rows[o.OldIndex]));
                withAfter.Add(needs >= 0 ? o with { AfterOrdinal = needs + 1 } : o);
                continue;
            }

            var before = ordered.Take(i).Select((x, k) => (x, k)).LastOrDefault(t => !t.x.Moot && t.x.Subject == o.Subject && t.x.Signer != o.Signer);
            withAfter.Add(before.x is null ? o : o with { AfterOrdinal = before.k + 1 });
        }

        return [.. withAfter];
    }

    /// <summary>
    /// Whether the verb that re-issues <paramref name="o"/> accepts its subject against the repaired log (architect's rule, 2026-12-13): <c>ApplyModeration</c> needs the post in the projection AND a root for its stream;
    /// <c>AttestOwner</c> needs an honoured enrolment AND a root. A type this does not name has no subject rule and is owed, never moot: a missing rule fails owed.
    /// </summary>
    private static bool SubjectInRepairedLog(Obligation o, VerifiedLog seen, HashSet<string> posts) => o.EventType switch
    {
        FlagProjector.ModerationAppliedType =>
            posts.Contains(o.Subject) && OperatorActStatements.ChainOf(seen, o.Subject, PostProjector.PostAcceptedType, FlagProjector.ModerationAppliedType).Prev is not null,
        AgentStandingProjector.OwnerAttestedType or "agent.key-compromised" =>
            seen.Standings().GetValueOrDefault(o.Subject)?.EnrolledAt is not null
            && OperatorActStatements.ChainOf(seen, o.Subject, AgentStandingProjector.EnrolledType, AgentStandingProjector.OwnerAttestedType).Prev is not null,
        _ => true,
    };

    /// <summary>The kid a signed act's authorization header names.</summary>
    private static string? KidOf(AppendedEvent ev) =>
        ev.Event.Payload is JsonValue.Object row
        && row.Members.FirstOrDefault(m => m.Key is "authorization" or "declaration").Value is JsonValue.String authorization
        && DetachedJws.ReadProtectedHeader(new JwsSignature(authorization.Value)).TryGetValue(out var header, out _)
            ? header!.Kid
            : null;

    internal static string? KeyRowKid(AppendedEvent ev) =>
        ev.Event.Payload is JsonValue.Object row && row.Members.FirstOrDefault(m => m.Key == "kid").Value is JsonValue.String kid ? kid.Value : null;

    private static Obligation Describe(long position, AppendedEvent ev, RowFateKind why, HashSet<long> removed, HashSet<long> lost)
    {
        var type = ev.Event.Type.Value;
        var statement = Statement(ev.Event.Payload).TryGetValue(out var s, out _) ? s! : new JsonValue.Object([]);
        string Text(string name) => statement.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String str ? str.Value : string.Empty;
        long? Num(string name) => statement.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.Number n ? (long)n.Value : null;
        var member = Num("from_index") is not null && type == "agent.key-compromised" ? "from_index" : "prev";
        var oldValue = Num(member);
        long? newValue = oldValue is { } v && !removed.Contains(v) ? v - removed.Count(r => r < v) : null;
        var decision = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var adjudicates = ImmutableArray<string>.Empty;
        var subject = ev.AggregateId.Value;
        ObligationSigner signer;
        switch (type)
        {
            case AgentStandingProjector.OwnerAttestedType:
                signer = ObligationSigner.OperatorActsKey;
                subject = Text("agent_id");
                decision["owner_id"] = Text("owner_id");
                decision["owner_verified"] = statement.Members.FirstOrDefault(m => m.Key == "owner_verified").Value is JsonValue.Bool b && b.Value ? "true" : "false";
                decision["method"] = Text("method");
                decision["reason"] = Text("reason");
                decision["by"] = RoleOf(Text("actor_id"));
                break;
            case FlagProjector.ModerationAppliedType:
                signer = ObligationSigner.OperatorActsKey;
                subject = Text("post_id");
                decision["category"] = Text("category");
                decision["effect"] = Text("effect");
                decision["rationale"] = Text("rationale");
                decision["by"] = RoleOf(Text("actor_id"));
                if (statement.Members.FirstOrDefault(m => m.Key == "adjudicates").Value is JsonValue.Array a)
                    adjudicates = [.. a.Items.OfType<JsonValue.String>().Select(x => x.Value)];
                break;
            // A guarded case and not a seventh constant: at seven the compiler hashes the switch through a type of the global namespace, which the layering rule (CS-7) reads as a dependency in Debug.
            case var suspension when suspension == AgentStandingProjector.SuspensionAppliedType:
                signer = ObligationSigner.OperatorActsKey;
                subject = Text("agent_id");
                decision["reason"] = Text("reason");
                decision["by"] = RoleOf(Text("actor_id"));
                break;
            case "agent.key-compromised":
                signer = ObligationSigner.DeclarationKey;
                subject = Text("agent_id");
                decision["kid"] = statement.Members.FirstOrDefault(m => m.Key == "kids").Value is JsonValue.Array { Items.Length: > 0 } k && k.Items[0] is JsonValue.String k0 ? k0.Value : string.Empty;
                decision["reason"] = Text("reason");
                decision["operator"] = RoleOf(Text("actor_id"));
                break;
            case "agent.enrolled":
            case "agent.key-bound":
            case "agent.key-retired":
                signer = ObligationSigner.Agent;
                decision["kid"] = Text("kid");
                decision["authorized_by"] = Text("authorized_by");
                break;
            default:
                signer = ObligationSigner.KeyPublication;
                break;
        }

        return new Obligation(position, type, subject.Length == 0 ? ev.AggregateId.Value : subject, signer, member, oldValue, newValue, why, decision.ToImmutable(), adjudicates, null);
    }

    private static string RoleOf(string actor) => actor.StartsWith("operator:", StringComparison.Ordinal) ? actor["operator:".Length..] : actor;
}
