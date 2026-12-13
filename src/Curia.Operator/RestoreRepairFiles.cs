using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Projections;
using Curia.Canon.Acta;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;

namespace Curia.OperatorTool;

internal sealed record RestoreRepairFileSet(string Description, string ObligationsName);

/// <summary>
/// Errata G122, R12.24, Task 7: what <c>restore-repair</c> writes under <c>--out</c> and nowhere else. The evidence bundle is written in the bodies of the Forum's own routes
/// (<c>GET /v1/log/entries/{i}</c>, <c>/proof/{i}</c>, <c>/head</c>), so <c>curia-testis log inclusion</c> reads it unchanged: for every row the repair proved and did not insert, its entry and an inclusion proof
/// against the OLD signed head that covers its position, which is the recovery artifact and holds the row's content (the report does not).
/// </summary>
internal static class RestoreRepairFiles
{
    private static readonly CultureInfo N = CultureInfo.InvariantCulture;

    private static JsonValue.Object Obj(params (string Name, JsonValue Value)[] members) => new([.. members.Select(m => new KeyValuePair<string, JsonValue>(m.Name, m.Value))]);

    private static JsonValue.String S(string v) => new(v);

    private static JsonValue.Number Num(long v) => new(v);

    private static byte[] Bytes(JsonValue value) =>
        CanonicalJson.Canonicalize(value).Match(b => b.Span.ToArray(), e => throw new InvalidOperationException(e.Type));

    internal static string Signer(ObligationSigner s) => s switch
    {
        ObligationSigner.OperatorActsKey => "operator-acts-key",
        ObligationSigner.DeclarationKey => "declaration-key",
        ObligationSigner.Agent => "agent",
        ObligationSigner.KeyPublication => "operator-publication",
        _ => "operator-publication",
    };

    internal static async Task<RestoreRepairFileSet> WriteAsync(string outDir, string keysPath, ProvenLog log, ClosurePlan plan, LifecycleVerifier verifier, CancellationToken ct)
    {
        Directory.CreateDirectory(outDir);
        var roots = verifier.OfLog(plan.Proven.Rows).HonouredEvents.Events.Count(e => e.Event.Type.Value == "agent.enrolled");

        var obligations = plan.Obligations.Select((o, i) => (JsonValue)Obj(
            ("ordinal", Num(i + 1)),
            ("old_index", Num(o.OldIndex)),
            ("type", S(o.EventType)),
            ("subject", S(o.Subject)),
            ("signer", S(Signer(o.Signer))),
            ("why", S(o.Why.ToString())),
            ("member", S(o.Member)),
            ("old", o.OldValue is { } old ? Num(old) : JsonValue.Null.Instance),
            ("new", o.NewValue is { } nw ? Num(nw) : JsonValue.Null.Instance),
            ("after", o.AfterOrdinal is { } a ? Num(a) : JsonValue.Null.Instance),
            ("decision", new JsonValue.Object([.. o.Decision.Select(kv => new KeyValuePair<string, JsonValue>(kv.Key, S(kv.Value)))])),
            ("moot", new JsonValue.Bool(o.Moot)),
            ("adjudicates", new JsonValue.Array([.. o.OriginalAdjudicates.Select(x => (JsonValue)S(x))])),
            ("will_name", o.WillName is { } w ? new JsonValue.Array([.. w.Select(x => (JsonValue)S(x))]) : JsonValue.Null.Instance))).ToImmutableArray();
        var document = Obj(("version", Num(1)), ("honoured_roots_at_repair", Num(roots)), ("obligations", new JsonValue.Array(obligations)));
        await File.WriteAllBytesAsync(Path.Combine(outDir, "obligations.json"), Bytes(document), ct).ConfigureAwait(false);

        var operatorLines = new StringBuilder("# Signed with your own keys, in this order. A line that says \"after\" waits for the agent's row. This file is a list, not a script.\n");
        var agentLines = new StringBuilder();
        var k = 0;
        foreach (var ob in plan.Obligations)
        {
            k++;
            var lines = ObligationText.Instructions(ob, k, plan.Obligations).ToList();
            if (ob.Signer == ObligationSigner.Agent)
            {
                agentLines.Append("# obligation ").Append(k.ToString(N)).Append(": ").AppendLine(ObligationText.Describe(ob));
                foreach (var l in lines) agentLines.AppendLine(l);
            }
            else
            {
                operatorLines.Append("# obligation ").Append(k.ToString(N)).Append(": ").AppendLine(ObligationText.Describe(ob));
                foreach (var l in lines) operatorLines.AppendLine(l.StartsWith("curia-operator ", StringComparison.Ordinal) ? l : "# " + l);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(outDir, "reissue-operator.txt"), operatorLines.ToString(), ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "agent-actions.txt"), agentLines.ToString(), ct).ConfigureAwait(false);

        var evidence = Path.Combine(outDir, "evidence");
        Directory.CreateDirectory(evidence);
        File.Copy(keysPath, Path.Combine(evidence, "log-jwks.json"));
        var written = await WriteEvidenceAsync(evidence, log, plan, ct).ConfigureAwait(false);

        var aside = new StringBuilder();
        foreach (var row in log.SetAside)
            aside.AppendLine(Encoding.UTF8.GetString(Bytes(Obj(("seq", Num(row.Event.Seq.Value)), ("event_id", S(row.Event.Event.Id.Value)), ("why", S(row.Reason.ToString())), ("label", S("not proven into any head")), ("entry", LogLeaf.Entry(row.Event))))));
        await File.WriteAllTextAsync(Path.Combine(outDir, "set-aside.jsonl"), aside.ToString(), ct).ConfigureAwait(false);

        var tail = new StringBuilder();
        foreach (var row in log.Tail)
            tail.AppendLine(Encoding.UTF8.GetString(Bytes(Obj(("seq", Num(row.Seq.Value)), ("label", S("authored, not proven")), ("authorship", S("not checked by this verb")), ("entry", LogLeaf.Entry(row))))));
        await File.WriteAllTextAsync(Path.Combine(outDir, "unproven-tail.jsonl"), tail.ToString(), ct).ConfigureAwait(false);

        return new RestoreRepairFileSet(
            $"obligations.json, reissue-operator.txt, agent-actions.txt, evidence/ ({written.Entries.ToString(N)} entries, {written.Proofs.ToString(N)} proofs, {written.Heads.ToString(N)} heads), set-aside.jsonl, unproven-tail.jsonl under the --out directory",
            "obligations.json");
    }

    private sealed record Written(int Entries, int Proofs, int Heads);

    private static async Task<Written> WriteEvidenceAsync(string dir, ProvenLog log, ClosurePlan plan, CancellationToken ct)
    {
        var position = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var e in log.Entries.OfType<ProvenRow>()) position[e.Event.Event.Id.Value] = e.Position;
        var rows = plan.Excluded.Concat(plan.StaleHeads).Select(r => (Position: position[r.Event.Id.Value], Row: r)).OrderBy(t => t.Position).ToList();

        // The leaves of the old numbering, where every position has one (a block of lost positions has no leaves, and so proves no row beside it).
        var leaves = new List<ImmutableArray<byte>>();
        var complete = true;
        foreach (var entry in log.Entries)
        {
            switch (entry)
            {
                case ProvenRow r: leaves.Add(LogLeaf.Hash(r.Event).Match(h => h, e => throw new InvalidOperationException(e.Type))); break;
                case ProvenLostEntry l: leaves.Add(l.Hash); break;
                default: complete = false; break;
            }
        }

        var headBodies = new Dictionary<long, JsonValue>();
        foreach (var row in log.Entries.OfType<ProvenRow>().Select(r => r.Event).Concat(log.Tail).Concat(log.SetAside.Select(a => a.Event)))
            if (row.Event.Type.Value == LogEntries.HeadType && LogHeadAgreement.ReadRetained(row.Event.Payload) is { } head)
                headBodies.TryAdd(head.TreeSize, row.Event.Payload);

        int entries = 0, proofs = 0, heads = 0;
        var wroteHead = new HashSet<long>();
        foreach (var (pos, row) in rows)
        {
            var leaf = LogLeaf.Hash(row).Match(h => h, e => throw new InvalidOperationException(e.Type));
            var body = Obj(("log_index", Num(pos)), ("leaf_hash", S(LogEntries.Prefixed(leaf))), ("entry", LogLeaf.Entry(row)));
            await File.WriteAllBytesAsync(Path.Combine(dir, $"entry-{pos.ToString(N)}.json"), Bytes(body), ct).ConfigureAwait(false);
            entries++;
            if (!complete) continue;

            var covering = log.Checkpoints.Where(c => c.TreeSize > pos).OrderBy(c => c.TreeSize).FirstOrDefault();
            if (covering is null || !headBodies.TryGetValue(covering.TreeSize, out var headBody)) continue;
            var size = (int)covering.TreeSize;
            if (size > leaves.Count) continue;
            var window = leaves.Take(size).ToImmutableArray();
            var path = MerkleTree.InclusionPath(window, (int)pos);
            var proof = Obj(
                ("log_index", Num(pos)),
                ("tree_size", Num(size)),
                ("leaf_hash", S(LogEntries.Prefixed(leaf))),
                ("audit_path", new JsonValue.Array([.. path.Select(h => (JsonValue)S(LogEntries.Prefixed(h)))])),
                ("root_hash", S(LogEntries.Prefixed(MerkleTree.Root(window)))),
                ("signed_head", new JsonValue.Bool(true)));
            await File.WriteAllBytesAsync(Path.Combine(dir, $"proof-{pos.ToString(N)}.json"), Bytes(proof), ct).ConfigureAwait(false);
            proofs++;
            if (wroteHead.Add(covering.TreeSize))
            {
                await File.WriteAllBytesAsync(Path.Combine(dir, $"head-{covering.TreeSize.ToString(N)}.json"), Bytes(headBody), ct).ConfigureAwait(false);
                heads++;
            }
        }

        return new Written(entries, proofs, heads);
    }
}
