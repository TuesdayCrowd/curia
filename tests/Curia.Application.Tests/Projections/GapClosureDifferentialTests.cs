using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.OperatorActs;
using Curia.Domain;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// RST6h (errata G122, trap 339): the closure against an independent derivation. The oracle is what Task 0 (n) did by hand: delete the lost row from the log, then delete every row the production fold skips, and fold
/// again until none is skipped. The scenes are built through the real writers (fillers, enrolments, attestations), and the lost position runs over every position of each scene. Two differences from the oracle are
/// the ruled ones and are expected, not tolerated: an enrolment key binding whose root is lost is kept (it is the orphan), and a row already skipped before the loss (the operator key row lost, so no attestation was
/// ever honoured) is kept inert and not deleted.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class GapClosureDifferentialTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private static async Task<(IReadOnlyList<AppendedEvent> Rows, LifecycleVerifier Verifier)> SceneAsync(int fillersBefore, int identities, int fillersAfter)
    {
        var h = new KeyActHarness();
        var n = 0;
        for (var i = 0; i < fillersBefore; i++) await FillerAsync(h, n++).ConfigureAwait(false);
        for (var i = 0; i < identities; i++)
        {
            var agent = "https://agents.example/agent-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await h.EnrollAsync(agent, TestIdentity.New("k-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ConfigureAwait(false);
            Require(await SignedActWriters.Attest(h.Events, h.Clock)
                .RecordAsync(AgentId.Parse(agent), Require(OwnerId.Create("owner-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))), true, OwnerVerificationMethod.Manual, "attested for a test", Require(ActorId.Create("operator:ops")), Ct).ConfigureAwait(false));
        }

        for (var i = 0; i < fillersAfter; i++) await FillerAsync(h, n++).ConfigureAwait(false);
        return (Require(await h.Events.ReadAllAsync(Ct).ConfigureAwait(false)), new LifecycleVerifier(h.Verifiers));
    }

    private static async Task FillerAsync(KeyActHarness h, int i) =>
        Require(await h.Events.AppendAsync(
            Require(AggregateId.Create("filler-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create("f" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))), Require(EventType.Create("test.note")), Require(ActorId.Create("operator:ops")), new Curia.Canon.Json.JsonValue.Object([new("n", new Curia.Canon.Json.JsonValue.Number(i))]))],
            Ct).ConfigureAwait(false));

    /// <summary>The independent derivation: physically delete, fold, delete what is skipped, repeat.</summary>
    private static HashSet<string> OracleKept(IReadOnlyList<AppendedEvent> rows, int lost, LifecycleVerifier verifier)
    {
        var kept = rows.Where((_, i) => i != lost).ToList();
        while (true)
        {
            var skipped = verifier.OfLog(kept).AllSkipped();
            if (skipped.IsEmpty) return [.. kept.Select(r => r.Event.Id.Value)];
            var drop = skipped.Select(s => (int)s.LogIndex).ToHashSet();
            kept = [.. kept.Where((_, i) => !drop.Contains(i))];
        }
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(2, 2, 1)]
    [InlineData(3, 1, 2)]
    [InlineData(1, 3, 0)]
    public async Task RST6h_TheClosureKeepsExactlyWhatTheDeleteAndFoldOracleKeepsAtEveryLostPosition(int fillersBefore, int identities, int fillersAfter)
    {
        var (rows, verifier) = await SceneAsync(fillersBefore, identities, fillersAfter).ConfigureAwait(true);
        var operatorKeyAt = rows.Select((r, i) => (r, i)).Single(t => t.r.Event.Type.Value == "log.operator-key").i;

        for (var lost = 0; lost < rows.Count; lost++)
        {
            var entries = rows.Select((r, i) => i == lost ? (ProvenEntry)new ProvenLostEntry(i, Require(Curia.Domain.Acta.LogLeaf.Hash(r))) : new ProvenRow(i, r)).ToImmutableArray();
            var plan = Assert.IsType<ClosurePlanned>(GapClosure.Plan(new ProvenLog(rows.Count, entries, [], [], [], null, []), verifier)).Plan;
            var got = plan.Proven.Rows.Select(r => r.Event.Id.Value).ToHashSet(StringComparer.Ordinal);
            var oracle = OracleKept(rows, lost, verifier);

            // The ruled differences: an orphan binding is kept; with the operator key row lost no attestation was ever honoured, and the rows are kept inert.
            var expected = oracle.ToHashSet(StringComparer.Ordinal);
            if (rows[lost].Event.Type.Value == "agent.enrolled")
                foreach (var r in rows.Where(r => r.AggregateId == rows[lost].AggregateId && r.Event.Type.Value == "agent.key-bound")) expected.Add(r.Event.Id.Value);
            if (lost == operatorKeyAt)
                foreach (var r in rows.Where(r => r.Event.Type.Value == "agent.owner-attested")) expected.Add(r.Event.Id.Value);

            Assert.True(expected.SetEquals(got), $"scene ({fillersBefore},{identities},{fillersAfter}) lost {lost} ({rows[lost].Event.Type.Value}): closure kept {got.Count}, the oracle {expected.Count}");
        }
    }
}
