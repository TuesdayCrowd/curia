using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Credentials;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Credentials;

namespace Curia.Application.Projections;

/// <summary>Where a suspension row the repaired log does not hold was found.</summary>
public enum SuspensionRowPlace
{
    /// <summary>A row no head proves.</summary>
    Tail,

    /// <summary>A row a head's stretch does not contain.</summary>
    SetAside,

    /// <summary>A proven row the closing did not insert.</summary>
    NotInserted,

    /// <summary>A row the repaired log holds and the Forum does not honour, in a log a position was lost from.</summary>
    Kept,
}

/// <summary>A suspension or lift a source holds and the repaired log does not. <see cref="Proof"/> says whether it is signed by the operator key the proven rows publish.</summary>
public sealed record UnwrittenSuspension(long Seq, string EventId, JsonValue.Object Entry, string Agent, string Effect, SuspensionRowPlace Place, ActProof Proof, string CheckedUnder);

/// <summary>A proven suspension row the repaired log holds and skips because the operator key's own row was lost: what <c>lifecycle-audit</c> may excuse, by this leaf and no other.</summary>
public sealed record SkippedSuspension(string LeafHash, string Agent, string Effect);

public sealed record SuspensionAssessment(
    ImmutableArray<Obligation> Obligations,
    ImmutableArray<UnwrittenSuspension> Unwritten,
    ImmutableArray<string> Suspended,
    ImmutableArray<SkippedSuspension> Skipped,
    bool AnyRows);

/// <summary>
/// Errata G163 (third part), R6.78: what a repair owes and says about suspensions. It reads every <c>agent.suspension-applied</c> row of every source, proven, set aside and past the last head, because a
/// suspension is usually the newest row and the closure reads proven rows only. A row is checked by its closed form, its aggregate and its signature under the first operator key the proven rows publish;
/// one that cannot be checked can make the repair print and nothing more. A lift is never owed. The safe error is leaving an agent stopped.
/// </summary>
public static class SuspensionRepair
{
    private sealed record Seen(long Seq, string Id, JsonValue Payload, JsonValue.Object Entry, string Leaf, string Agent, string Effect, string? PrevLeaf, long? Position, bool Proven, ActProof Proof, bool Verified);

    public static SuspensionAssessment Assess(IReadOnlyList<SourceCopy> sources, ProvenLog log, ClosurePlan plan, LifecycleVerifier verifier, PublishedKeys? announced = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(verifier);

        var proven = new SortedDictionary<long, AppendedEvent>();
        foreach (var entry in log.Entries.OfType<ProvenRow>()) proven[entry.Position] = entry.Event;
        var keys = ActKeys.Of(announced, PublishedKeys.OfLog(proven.Values.ToList()));
        var keyKnown = keys.Operator.Source != ActKeySource.None;

        var provenLeaves = new Dictionary<string, long>(StringComparer.Ordinal);
        var provenIds = new Dictionary<string, (long Position, string? Statement)>(StringComparer.Ordinal);
        foreach (var (position, ev) in proven)
        {
            provenLeaves[Leaf(ev)] = position;
            provenIds[ev.Event.Id.Value] = (position, Member(ev, "statement"));
        }

        var kept = plan.Proven.Rows;
        var keptLeaves = kept.Select(Leaf).ToHashSet(StringComparer.Ordinal);
        var asideLeaves = log.SetAside.Select(a => Leaf(a.Event)).ToHashSet(StringComparer.Ordinal);

        var rows = new List<Seen>();
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
            foreach (var row in source.Rows)
            {
                if (row.Event.Type.Value != AgentStandingProjector.SuspensionAppliedType) continue;
                var leaf = Leaf(row);
                if (!distinct.Add(leaf)) continue;

                var statement = GapClosure.StatementOf(row.Event.Payload).TryGetValue(out var s, out _) ? s! : new JsonValue.Object([]);
                long? position = null;
                var isProven = provenLeaves.TryGetValue(leaf, out var at);
                if (isProven) position = at;
                // A copy of a proven row altered beside its statement is that row's act, and stands where it stood.
                else if (provenIds.TryGetValue(row.Event.Id.Value, out var same) && same.Statement is { } text && string.Equals(text, Member(row, "statement"), StringComparison.Ordinal))
                    position = same.Position;

                var effect = Text(statement, "effect") ?? string.Empty;
                var proof = keys.Check(row, verifier);
                var verified = proof == ActProof.Proven || (proof == ActProof.KeysDiffer && effect == SuspensionTerms.Suspend && keys.SignedByEither(row, verifier));
                rows.Add(new Seen(row.Seq.Value, row.Event.Id.Value, row.Event.Payload, LogLeaf.Entry(row), leaf, row.AggregateId.Value, effect, Text(statement, "prev_leaf"), position, isProven, proof, verified));
            }

        var repaired = verifier.OfLog(kept);
        var honoured = repaired.HonouredEvents.Events.Where(e => e.Event.Type.Value == AgentStandingProjector.SuspensionAppliedType).ToList();
        var honouredIds = honoured.Select(e => e.Event.Id.Value).ToHashSet(StringComparer.Ordinal);
        var standings = repaired.Standings();
        var suspended = standings.Values
            .Where(st => CredentialLifecycle.Project(st.CredentialHistory).TryGetValue(out var state, out _) && state == CredentialState.Suspended)
            .Select(st => st.AgentId)
            .Order(StringComparer.Ordinal)
            .ToImmutableArray();

        var oldHonoured = GapClosure.OldHonoured(proven, verifier);
        var notInForce = plan.Fates.Where(f => f.Kind == RowFateKind.ActNotInForce).Select(f => f.OldPosition).ToHashSet();

        // A lift cancels a suspension only if it is proven, signed, after it, and either the old log honoured it or it names a suspension at or after that one: an old lift appended again names an older one.
        bool Lifted(Seen suspension) => suspension.Position is { } from && rows.Any(lift =>
            lift is { Effect: SuspensionTerms.Lift, Proven: true, Verified: true, Position: { } at }
            && at > from
            && string.Equals(lift.Agent, suspension.Agent, StringComparison.Ordinal)
            && (oldHonoured.Contains(lift.Id)
                || rows.Any(named => named is { Proven: true, Verified: true, Effect: SuspensionTerms.Suspend, Position: { } n } && n >= from && n < at
                    && string.Equals(named.Agent, lift.Agent, StringComparison.Ordinal) && string.Equals(named.Leaf, lift.PrevLeaf, StringComparison.Ordinal))));

        // A proven row the repaired log holds and skips because a row was lost.
        bool Skips(Seen row) => row.Proven && keptLeaves.Contains(row.Leaf) && row.Position is { } p && notInForce.Contains(p);

        // The lost operator key: a proven row the repaired log holds and skips for that row's sake cannot be checked, and is owed all the same, in the safe direction.
        bool Presumed(Seen row) => !keyKnown && Skips(row);

        var obligations = rows
            .Where(r => r.Effect == SuspensionTerms.Suspend
                && (r.Verified || Presumed(r))
                && !(keptLeaves.Contains(r.Leaf) && honouredIds.Contains(r.Id))
                && !suspended.Contains(r.Agent, StringComparer.Ordinal)
                && !Lifted(r))
            .GroupBy(r => r.Agent, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var row = g.OrderBy(r => r.Position ?? long.MaxValue).Last();
                var statement = GapClosure.StatementOf(row.Payload).TryGetValue(out var s, out _) ? s! : new JsonValue.Object([]);
                var actor = Text(statement, "actor_id") ?? string.Empty;
                var count = honoured.Count(e => e.AggregateId.Value == g.Key && GapClosure.StatementOf(e.Event.Payload).TryGetValue(out var st, out _) && Text(st!, "effect") == SuspensionTerms.Suspend);
                var lift = LiftOrder(row, rows);
                var takes = standings.GetValueOrDefault(g.Key)?.EnrolledAt is not null
                    && OperatorActStatements.ChainOf(repaired, g.Key, AgentStandingProjector.EnrolledType, AgentStandingProjector.SuspensionAppliedType).Prev is not null;
                return new Obligation(
                    row.Position ?? -1,
                    AgentStandingProjector.SuspensionAppliedType,
                    g.Key,
                    ObligationSigner.OperatorActsKey,
                    "prev",
                    null,
                    null,
                    Skips(row) ? RowFateKind.ActNotInForce : RowFateKind.SuspensionNotWritten,
                    ImmutableDictionary<string, string>.Empty
                        .Add("reason", Text(statement, "reason") ?? string.Empty)
                        .Add("by", actor.StartsWith("operator:", StringComparison.Ordinal) ? actor["operator:".Length..] : actor)
                        .Add("honoured_suspends", count.ToString(CultureInfo.InvariantCulture))
                        .AddRange(lift is null ? [] : [new KeyValuePair<string, string>(LiftMember, lift)]),
                    [],
                    null,
                    Moot: !takes,
                    Proof: row.Proof == ActProof.KeysDiffer ? ActProof.KeysDiffer : row.Verified ? ActProof.Proven : ActProof.NoKey);
            })
            .ToImmutableArray();

        // With a position lost, a row the repaired log holds and the Forum skips is said as well as one it does not hold: the skip may be the loss's doing, and a suspension that does nothing reads as none.
        var lossy = log.Entries.Any(e => e is not ProvenRow);
        var unwritten = rows
            .Where(r => !keptLeaves.Contains(r.Leaf) || (lossy && !honouredIds.Contains(r.Id)))
            .Select(r => new UnwrittenSuspension(
                r.Seq,
                r.Id,
                r.Entry,
                r.Agent,
                r.Effect,
                keptLeaves.Contains(r.Leaf) ? SuspensionRowPlace.Kept : r.Proven ? SuspensionRowPlace.NotInserted : asideLeaves.Contains(r.Leaf) ? SuspensionRowPlace.SetAside : SuspensionRowPlace.Tail,
                r.Proof,
                keys.Operator.Phrase("operator")))
            .ToImmutableArray();

        var skipped = rows
            .Where(r => Skips(r) && (r.Verified || Presumed(r)) && !honouredIds.Contains(r.Id))
            .Select(r => new SkippedSuspension(r.Leaf, r.Agent, r.Effect))
            .ToImmutableArray();

        return new SuspensionAssessment(obligations, unwritten, suspended, skipped, rows.Count > 0);
    }

    /// <summary>The decision member of an owed suspension whose agent a source also holds a lift of: <c>after</c>, <c>before</c>, <c>unknown</c> or, where no lift held could be checked, <c>unchecked</c>.</summary>
    public const string LiftMember = "lift";

    /// <summary>
    /// Where the lifts a source holds of this agent stand against the owed suspension, as far as the chain proves it: a signed statement names by leaf the suspension row it follows, so one row is later than another
    /// where the chain of verified rows leads from it back to the other. Null where no lift is held. Only verified lifts are ordered: one signed later outranks one of unknown order, and both outrank an earlier one.
    /// </summary>
    private static string? LiftOrder(Seen suspension, IReadOnlyList<Seen> rows)
    {
        var verified = rows.Where(r => r.Verified).ToDictionary(r => r.Leaf, r => r.PrevLeaf, StringComparer.Ordinal);

        bool Follows(Seen later, Seen earlier)
        {
            var at = later.Verified ? later.PrevLeaf : null;
            for (var i = 0; i < rows.Count && at is not null; i++)
            {
                if (string.Equals(at, earlier.Leaf, StringComparison.Ordinal)) return true;
                at = verified.GetValueOrDefault(at);
            }

            return false;
        }

        var held = rows.Where(r => r.Effect == SuspensionTerms.Lift && string.Equals(r.Agent, suspension.Agent, StringComparison.Ordinal)).ToList();
        if (held.Count == 0) return null;

        // Only a verified lift says anything of order: a row anyone with the database could write is no evidence that a suspension was lifted.
        var lifts = held.Where(r => r.Verified).ToList();
        if (lifts.Count == 0) return "unchecked";
        if (lifts.Any(l => Follows(l, suspension))) return "after";
        return lifts.All(l => Follows(suspension, l)) ? "before" : "unknown";
    }

    /// <summary>The row's leaf hash, or its event id where it has none: one name per distinct row the sources hold.</summary>
    private static string Leaf(AppendedEvent row) => LogLeaf.Hash(row).TryGetValue(out var leaf, out _) ? LogEntries.Prefixed(leaf) : "event:" + row.Event.Id.Value;

    private static string? Member(AppendedEvent row, string name) => row.Event.Payload is JsonValue.Object o ? Text(o, name) : null;

    private static string? Text(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;
}
