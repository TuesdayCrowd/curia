using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Application.Credentials;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.OperatorActs;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Application.Ports;
using Curia.Domain.Acta;
using Curia.Domain.Content;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// GCL1 to GCL8 (errata G122, R6.78, trap 339; the pure half of RST6f and RST6h): the closure over signed rows. Two kinds of log: real signed vectors from <c>conformance/operator-acts</c> (the rows are read from
/// the vector files, a different artifact from the code under test) and a log built through the real writers with filler rows before the acts. Every expectation is written from the construction: which
/// position was lost, what each signed row names, and what the shift does to it.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class GapClosureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    /// <summary>A proven log over <paramref name="rows"/> whose positions in <paramref name="lost"/> are held only by their leaf hash.</summary>
    private static ProvenLog Proven(IReadOnlyList<AppendedEvent> rows, params int[] lost)
    {
        var entries = rows.Select((row, i) => lost.Contains(i)
            ? (ProvenEntry)new ProvenLostEntry(i, Require(LogLeaf.Hash(row)))
            : new ProvenRow(i, row)).ToImmutableArray();
        return new ProvenLog(rows.Count, entries, [], [], [], null, []);
    }

    private static ClosurePlan Plan(ProvenLog log, LifecycleVerifier? verifier = null) =>
        Assert.IsType<ClosurePlanned>(GapClosure.Plan(log, verifier ?? ConformanceLog.Verifier())).Plan;

    private static List<AppendedEvent> Vector(string name) => ActVectors.LogOf(name);

    [Fact]
    public void GCL1_ALogWithNothingLostInsertsEveryRowAndOwesNothing()
    {
        var rows = Vector("attestation-honoured");
        var plan = Plan(Proven(rows));

        Assert.Equal(rows.Count, plan.Proven.Rows.Length);
        Assert.Empty(plan.Obligations);
        Assert.All(plan.Fates, f => Assert.Equal(RowFateKind.Inserted, f.Kind));
        Assert.Equal([new IndexOffset(0, rows.Count - 1, 0)], plan.Offsets);
    }

    [Fact]
    public void GCL2_AnAttestationWhoseSubjectRootIsLostIsNotInsertedAndTheOperatorIsToldToSignItAgain()
    {
        var rows = Vector("attestation-honoured");
        var plan = Plan(Proven(rows, 0));

        Assert.DoesNotContain(plan.Proven.Rows, r => r.Event.Type.Value == "agent.owner-attested");
        var owed = Assert.Single(plan.Obligations, o => o.EventType == "agent.owner-attested");
        Assert.Equal(ObligationSigner.OperatorActsKey, owed.Signer);
        Assert.Equal(RowFateKind.NamesALostEntry, owed.Why);
        Assert.Equal(3, owed.OldIndex);
        Assert.Equal("agent://curia.example/tuesdaycrowd/scriptor", owed.Subject);
        Assert.Equal("true", owed.Decision["owner_verified"]);
        Assert.False(owed.Decision["by"].StartsWith("operator:", StringComparison.Ordinal), "the role is printed without the operator: prefix");
        Assert.Contains(plan.Fates, f => f is { OldPosition: 0, Kind: RowFateKind.LostPositionProven });
    }

    /// <summary>
    /// GCL3: the limit the plan states (non-property (j)). The enrolment binding that follows a lost root states no index, so no member names the lost entry; the old fold (with the hole) already skipped it,
    /// so it is inserted as proven and is inert. The attestation that does name the lost root is owed, and nothing is waiting on another signer here.
    /// </summary>
    [Fact]
    public void GCL3_ABindingThatStatesNoIndexAndWasAlreadySkippedIsInsertedAsProvenAndOwedPerIdentity()
    {
        var plan = Plan(Proven(Vector("attestation-honoured"), 0));

        Assert.Contains(plan.Proven.Rows, r => r.Event.Type.Value == "agent.key-bound");
        Assert.Null(Assert.Single(plan.Obligations, o => o.EventType == "agent.owner-attested").AfterOrdinal);
        Assert.Single(plan.Obligations, o => o.Why == RowFateKind.KeptNotHonoured);
    }

    private static readonly string[] DecisionKeys = ["category", "effect", "rationale", "by"];

    [Fact]
    public void GCL4_AModerationRecordKeepsItsOwnWordsAndNamesWhatItAdjudicated()
    {
        var rows = Vector("moderation-honoured");
        var plan = Plan(Proven(rows, 3));

        var owed = Assert.Single(plan.Obligations);
        Assert.Equal("moderation.applied", owed.EventType);
        Assert.Equal(ObligationSigner.OperatorActsKey, owed.Signer);
        Assert.Equal("01K4CQ4B0000000000000000P1", owed.Subject);
        Assert.False(string.IsNullOrEmpty(owed.Decision["rationale"]));
        Assert.False(owed.Decision["by"].StartsWith("operator:", StringComparison.Ordinal));
        Assert.All(DecisionKeys, k => Assert.True(owed.Decision.ContainsKey(k), k));
    }

    private static async Task Filler(KeyActHarness h, int i) =>
        Require(await h.Events.AppendAsync(
            Require(AggregateId.Create("filler-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create("f" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))), Require(EventType.Create("test.note")), Require(ActorId.Create("operator:ops")), new JsonValue.Object([new("n", new JsonValue.Number(i))]))],
            Ct).ConfigureAwait(false));

    /// <summary>Two fillers, an enrolment, an attestation (a log index each: 0, 1, then enrolled 2 and key-bound 3, operator key 4, attestation 5), and optionally a filler after.</summary>
    private static async Task<IReadOnlyList<AppendedEvent>> BuildAsync(bool fillerAfter)
    {
        var h = new KeyActHarness();
        await Filler(h, 0).ConfigureAwait(false);
        await Filler(h, 1).ConfigureAwait(false);
        await h.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-a")).ConfigureAwait(false);
        Require(await SignedActWriters.Attest(h.Events, h.Clock)
            .RecordAsync(AgentId.Parse(KeyActHarness.Alice), Require(OwnerId.Create("owner-a")), true, OwnerVerificationMethod.Manual, "attested for a test", Require(ActorId.Create("operator:ops")), Ct).ConfigureAwait(false));
        if (fillerAfter) await Filler(h, 2).ConfigureAwait(false);
        return Require(await h.Events.ReadAllAsync(Ct).ConfigureAwait(false));
    }

    [Fact]
    public async Task GCL5_AFillerLostBeforeTheActsShiftsTheirIndicesAndTheAttestationIsOwedWithItsTranslatedValue()
    {
        var rows = await BuildAsync(false);
        var attest = rows.Select((r, i) => (r, i)).Single(t => t.r.Event.Type.Value == "agent.owner-attested");
        var plan = Plan(Proven(rows, 1), SignedActWriters.Verifier);

        var owed = Assert.Single(plan.Obligations);
        Assert.Equal(attest.i, owed.OldIndex);
        Assert.Equal("prev", owed.Member);
        Assert.Equal(RowFateKind.NamesAChangedIndex, owed.Why);
        Assert.Equal(owed.OldValue - 1, owed.NewValue);
        Assert.DoesNotContain(plan.Proven.Rows, r => r.Event.Type.Value == "agent.owner-attested");
        Assert.Equal([new IndexOffset(0, 0, 0), new IndexOffset(2, attest.i - 1, 1)], plan.Offsets.ToArray());
    }

    [Fact]
    public async Task GCL6_AFillerLostAfterTheActsLeavesThemInsertedUnchanged()
    {
        var rows = await BuildAsync(true);
        var plan = Plan(Proven(rows, rows.Count - 1), SignedActWriters.Verifier);

        Assert.Empty(plan.Obligations);
        Assert.Contains(plan.Proven.Rows, r => r.Event.Type.Value == "agent.owner-attested");
        Assert.Equal(rows.Count - 1, plan.Proven.Rows.Length);
    }

    [Fact]
    public void GCL7_AHeadWhoseSizeExceedsTheFirstRemovedPositionIsStaleAndOneAtOrBelowItIsKept()
    {
        var rows = new LogHeadAgreementTests.Fixture().Plain(6).Head(6).Plain(3).Head(9).Rows();
        // Position 7 is lost: head(6), at position 6 and stating 6, still describes a prefix the repair leaves unchanged; head(9) does not.
        var plan = Plan(Proven(rows, 7), SignedActWriters.Verifier);
        Assert.Single(plan.StaleHeads);
        Assert.Contains(plan.Proven.Rows, r => r.Event.Type.Value == LogEntries.HeadType);
        Assert.Equal(rows.Count - 2, plan.Proven.Rows.Length);
        Assert.Contains(plan.Fates, f => f is { Kind: RowFateKind.StaleHead });

        var early = Plan(Proven(rows, 2), SignedActWriters.Verifier);
        Assert.Equal(2, early.StaleHeads.Length);
    }

    [Fact]
    public void GCL7b_AHeadStatingExactlyTheFirstRemovedPositionDescribesAnUnchangedPrefixAndIsKept()
    {
        var rows = new LogHeadAgreementTests.Fixture().Plain(7).Head(6).Plain(2).Head(9).Rows();
        // Position 6 is lost: head(6) covers positions 0 to 5, which the repair leaves exactly as they were; head(9) covers the lost one.
        var plan = Plan(Proven(rows, 6), SignedActWriters.Verifier);
        Assert.Single(plan.StaleHeads);
        Assert.Single(plan.Proven.Rows, r => r.Event.Type.Value == LogEntries.HeadType);
    }

    [Fact]
    public void GCL8_TheIndexMembersTableIsTheSetTheStatementReadersRead()
    {
        var root = ConformanceLog.Root();
        var repo = Directory.GetParent(root)!.FullName;
        var keys = File.ReadAllText(Path.Combine(repo, "src", "Curia.Domain", "Keys", "KeyStatements.cs"));
        var acts = File.ReadAllText(Path.Combine(repo, "src", "Curia.Application", "Credentials", "OperatorActFold.cs"));
        var named = Regex.Matches(keys, "Integer\\(Member\\(o!, \"([a-z_]+)\"").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(acts, "\\(\"([a-z_]+)\", Member\\.Index\\)").Select(m => m.Groups[1].Value))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(named, GapClosure.IndexMembers.Order(StringComparer.Ordinal).ToArray());
    }

    // ---- a lost subject is moot; an act the repaired log skips for a lost row's sake is owed (MOO1 to MOO4, MOO8, MOO11 to MOO13) ----

    private static Obligation ActOf(ClosurePlan plan, string type) => Assert.Single(plan.Obligations, o => o.EventType == type);

    /// <summary>The moderation vector with its stand-in post row (index 3) replaced by a well-formed post, so the projection the verb reads holds it.</summary>
    private static async Task<List<AppendedEvent>> ModerationWithARealPostAsync()
    {
        var rows = Vector("moderation-honoured");
        const string post = "01K4CQ4B0000000000000000P1";
        var scene = new PostLogScene();
        await scene.PostAsync(post, PostLogScene.DigestOf('a'), PostKind.Question, "agent://curia.example/tuesdaycrowd/scriptor", null, null, Ct).ConfigureAwait(false);
        var built = await scene.BuildAsync(Ct).ConfigureAwait(false);
        rows[3] = LogEvents.At(3, post, rows[3].ServerTimestamp.Value, post, PostProjector.PostAcceptedType, "agent://curia.example/tuesdaycrowd/scriptor", built.Log[0].Event.Payload);
        return rows;
    }

    [Fact]
    public async Task MOO1_AModerationOfAPostWhoseRootIsLostIsMootAndKeepsItsDecision()
    {
        var plan = Plan(Proven(await ModerationWithARealPostAsync(), 3));

        var act = ActOf(plan, "moderation.applied");
        Assert.True(act.Moot);
        Assert.Equal(4, act.OldIndex);
        Assert.Equal("01K4CQ4B0000000000000000P1", act.Subject);
        Assert.False(string.IsNullOrEmpty(act.Decision["rationale"]));
    }

    [Fact]
    public async Task MOO2_AModerationOfAPostWhoseRootIsKeptIsOwedEvenWhenItsAuthorsEnrolmentRootIsLost()
    {
        // index 0 is the enrolment root of the author: the post root (3) stays, the record's prev moves, and moderate accepts a post by an unenrolled author.
        var plan = Plan(Proven(await ModerationWithARealPostAsync(), 0));

        var act = ActOf(plan, "moderation.applied");
        Assert.False(act.Moot);
        Assert.Equal(RowFateKind.NamesAChangedIndex, act.Why);
    }

    [Fact]
    public async Task MOO3_AnAttestationOfAnAgentWhoseEnrolmentRootIsLostIsMootAndTheControlWithTheRootKeptIsOwed()
    {
        var moot = ActOf(Plan(Proven(Vector("attestation-honoured"), 0)), "agent.owner-attested");
        Assert.True(moot.Moot);

        var rows = await BuildAsync(false);
        var owed = ActOf(Plan(Proven(rows, 1), SignedActWriters.Verifier), "agent.owner-attested");
        Assert.False(owed.Moot);
    }

    private static async Task<(IReadOnlyList<AppendedEvent> Rows, int Declaration)> WithDeclarationAsync(int prev)
    {
        var h = new KeyActHarness();
        await h.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-a")).ConfigureAwait(false);
        await Filler(h, 0).ConfigureAwait(false);
        var payload = new JsonValue.Object([
            new("agent_id", new JsonValue.String(KeyActHarness.Alice)),
            new("kids", new JsonValue.Array([new JsonValue.String("k-a")])),
            new("from_index", new JsonValue.Number(0)),
            new("prev", new JsonValue.Number(prev)),
            new("reason", new JsonValue.String("operator-observed")),
            new("actor_id", new JsonValue.String("operator:ops")),
        ]);
        Require(await h.Events.AppendAsync(
            Require(AggregateId.Create(KeyActHarness.Alice)),
            Require(AggregateVersion.From(2)),
            [new DomainEvent(Require(EventId.Create("d1")), Require(EventType.Create("agent.key-compromised")), Require(ActorId.Create("operator:ops")), payload)],
            Ct).ConfigureAwait(false));
        var rows = Require(await h.Events.ReadAllAsync(Ct).ConfigureAwait(false));
        return (rows, rows.Select((r, i) => (r, i)).Single(t => t.r.Event.Type.Value == "agent.key-compromised").i);
    }

    [Fact]
    public async Task MOO4_ADeclarationOfALostIdentityIsMootAndOneOfAKeptIdentityIsOwedAsAClassificationOnly()
    {
        // rows: enrolled 0, key-bound 1, filler 2, declaration 3. The declaration names the lost position as its predecessor.
        var (kept, _) = await WithDeclarationAsync(2);
        var owed = ActOf(Plan(Proven(kept, 2), SignedActWriters.Verifier), "agent.key-compromised");
        Assert.False(owed.Moot);
        Assert.Equal(ObligationSigner.DeclarationKey, owed.Signer);

        var (lostRoot, _) = await WithDeclarationAsync(0);
        var moot = ActOf(Plan(Proven(lostRoot, 0), SignedActWriters.Verifier), "agent.key-compromised");
        Assert.True(moot.Moot);
    }

    private static async Task<IReadOnlyList<AppendedEvent>> BuildWithRetirementAsync()
    {
        var h = new KeyActHarness();
        await Filler(h, 0).ConfigureAwait(false);
        await Filler(h, 1).ConfigureAwait(false);
        await h.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-a")).ConfigureAwait(false);
        Require(await SignedActWriters.Attest(h.Events, h.Clock)
            .RecordAsync(AgentId.Parse(KeyActHarness.Alice), Require(OwnerId.Create("owner-a")), true, OwnerVerificationMethod.Manual, "attested for a test", Require(ActorId.Create("operator:ops")), Ct).ConfigureAwait(false));
        // indices: fillers 0, 1; enrolled 2; key-bound 3; operator key 4; attestation 5; then an agent-signed retirement naming the enrolment root.
        var retired = new JsonValue.Object([new("agent_id", new JsonValue.String(KeyActHarness.Alice)), new("kid", new JsonValue.String("k-a")), new("authorized_by", new JsonValue.String("k-a")), new("prev", new JsonValue.Number(2))]);
        Require(await h.Events.AppendAsync(
            Require(AggregateId.Create(KeyActHarness.Alice)),
            Require(AggregateVersion.From(3)),
            [new DomainEvent(Require(EventId.Create("r1")), Require(EventType.Create("agent.key-retired")), Require(ActorId.Create(KeyActHarness.Alice)), retired)],
            Ct).ConfigureAwait(false));
        var rows = Require(await h.Events.ReadAllAsync(Ct).ConfigureAwait(false));
        return rows;
    }

    [Fact]
    public async Task MOO8_AnObligationOfTheSameSubjectDoesNotWaitOnAMootOne()
    {
        var rows = await BuildWithRetirementAsync();
        var plan = Plan(Proven(rows, 2), SignedActWriters.Verifier);

        Assert.True(ActOf(plan, "agent.owner-attested").Moot);
        Assert.Null(ActOf(plan, "agent.key-retired").AfterOrdinal);
        Assert.False(ActOf(plan, "agent.key-retired").Moot, "an obligation with no subject rule is owed, never moot");
    }

    /// <summary>
    /// The attestation vector with its minimal enrolment row (index 0) given the <c>reason</c> every row <c>EnrollAgent</c> writes carries: without it the standing holds no enrolment and <c>attest-owner</c>
    /// refuses the agent, so the vector's own row is not a subject the verb accepts (errata G161).
    /// </summary>
    private static List<AppendedEvent> AttestationOfAnEnrolledAgent()
    {
        var rows = Vector("attestation-honoured");
        var root = rows[0];
        var payload = new JsonValue.Object([.. ((JsonValue.Object)root.Event.Payload).Members, new(AgentStandingProjector.ReasonField, new JsonValue.String("enrolled for a test"))]);
        rows[0] = LogEvents.At(0, root.AggregateId.Value, root.ServerTimestamp.Value, root.Event.Id.Value, root.Event.Type.Value, root.AggregateId.Value, payload);
        return rows;
    }

    [Fact]
    public void MOO11_AnActTheRepairedLogSkipsBecauseItsKeyRowWasLostIsOwedBehindTheKeyPublication()
    {
        var rows = AttestationOfAnEnrolledAgent();
        var plan = Plan(Proven(rows, 2));

        Assert.Contains(plan.Proven.Rows, r => r.Event.Type.Value == "agent.owner-attested");
        var key = Assert.Single(plan.Obligations, o => o.Signer == ObligationSigner.KeyPublication);
        Assert.Equal(LogEntries.OperatorKeyType, key.EventType);
        Assert.Equal("8-fjJHNfZxgDU8d2skL2pS_a_ENOkweUSzdU7t_p68I", key.Subject);
        var act = ActOf(plan, "agent.owner-attested");
        Assert.Equal(RowFateKind.ActNotInForce, act.Why);
        Assert.False(act.Moot);
        Assert.Equal(1 + plan.Obligations.ToList().IndexOf(key), act.AfterOrdinal);
        Assert.Contains(plan.Fates, f => f is { OldPosition: 3, Kind: RowFateKind.ActNotInForce });
    }

    [Fact]
    public void MOO12_ControlWithTheKeyRowKeptNothingIsOwed()
    {
        Assert.Empty(Plan(Proven(Vector("attestation-honoured"))).Obligations);
    }

    [Fact]
    public void MOO13_ControlAnActTheSourceItselfSkippedWithNoLostPositionBeforeItIsNotOwed()
    {
        var v = Vector("attestation-honoured");
        // the key row after the act: the act is skipped as act-key-unpublished by every fold; the lost position (the key row, now last) comes after it.
        var rows = new List<AppendedEvent> { v[0], v[1], v[3], v[2] };
        var plan = Plan(Proven(rows, 3));

        Assert.Empty(plan.Obligations);
        Assert.All(plan.Fates, f => Assert.NotEqual(RowFateKind.ActNotInForce, f.Kind));
    }

    [Fact]
    public void MOO13b_ControlAnActSkippedForAReasonNoLostRowCanCauseIsNotOwedEvenWithALostPositionBeforeIt()
    {
        // the attestation's signature is bad (act-signature-invalid) and the lost position (the key binding, index 1) precedes it: a lost row did not make the signature bad.
        var plan = Plan(Proven(Vector("attestation-bad-signature"), 1));

        Assert.DoesNotContain(plan.Obligations, o => o.Why == RowFateKind.ActNotInForce);
        Assert.All(plan.Fates, f => Assert.NotEqual(RowFateKind.ActNotInForce, f.Kind));
    }

    // ---- errata G161, R6.78 (rev. 2): an act the repair writes and the folds skip is moot too when its subject is lost (ROM1, ROM2, ROM4, ROM5) ----

    private static Obligation[] ActsOf(ClosurePlan plan, string type) => [.. plan.Obligations.Where(o => o.EventType == type).OrderBy(o => o.OldIndex)];

    [Fact]
    public void ROM1_BothModerationsOfAPostWhoseRootIsLostAreMootTheOneHeldBackAndTheOneWrittenAndSkipped()
    {
        // rows: enrolled 0, key-bound 1, operator key 2, post 3, withhold 4 (prev 3), restore 5 (prev 4). The post root is lost.
        var acts = ActsOf(Plan(Proven(Vector("moderation-withhold-then-restore"), 3)), "moderation.applied");

        Assert.Equal([RowFateKind.NamesALostEntry, RowFateKind.ActNotInForce], acts.Select(a => a.Why));
        Assert.Equal([true, true], acts.Select(a => a.Moot));
    }

    [Fact]
    public void ROM2_BothAttestationsOfAnAgentWhoseEnrolmentRootIsLostAreMoot()
    {
        // rows: enrolled 0, key-bound 1, operator key 2, attestation 3 (prev 0), attestation 4 (prev 3). The enrolment root is lost.
        var acts = ActsOf(Plan(Proven(Vector("second-owner-is-honoured-and-does-not-rebind"), 0)), "agent.owner-attested");

        Assert.Equal([RowFateKind.NamesALostEntry, RowFateKind.ActNotInForce], acts.Select(a => a.Why));
        Assert.Equal([true, true], acts.Select(a => a.Moot));
    }

    [Fact]
    public async Task ROM4_WithTheOperatorKeyRowLostAndThePostKeptTheActIsOwedBehindTheKey()
    {
        var plan = Plan(Proven(await ModerationWithARealPostAsync(), 2));

        var act = ActOf(plan, "moderation.applied");
        Assert.Equal(RowFateKind.ActNotInForce, act.Why);
        Assert.False(act.Moot);
        Assert.Equal(LogEntries.OperatorKeyType, plan.Obligations[0].EventType);
        Assert.Equal(1, act.AfterOrdinal);
    }

    [Fact]
    public void ROM5_WithTheKeyRowAndThePostRootLostTheWrittenActIsMootAndTheKeyIsStillOwed()
    {
        var plan = Plan(Proven(Vector("moderation-withhold-then-restore"), 2, 3));

        var acts = ActsOf(plan, "moderation.applied");
        Assert.All(acts, a => Assert.True(a.Moot));
        Assert.Contains(acts, a => a.Why == RowFateKind.ActNotInForce);
        var key = Assert.Single(plan.Obligations, o => o.Signer == ObligationSigner.KeyPublication);
        Assert.Equal(LogEntries.OperatorKeyType, key.EventType);
        Assert.False(key.Moot);
    }
}
