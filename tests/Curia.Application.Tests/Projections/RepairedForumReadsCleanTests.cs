using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Projections;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// Errata G126 (R12.25, R6.79): the classification of who owes an obligation, and the matching of skipped rows to a repair's own record. Pure: the content decision is handed in as <c>Done</c>, and each expectation
/// is written from the rule, not from the code.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RepairedForumReadsCleanTests
{
    private const string Act = "act-broken-link";
    private const string Link = "broken-link";

    [Theory]
    [InlineData("agent.enrolled")]
    [InlineData("agent.key-bound")]
    [InlineData("agent.key-retired")]
    public void SRC3_TheThreeTypesOnlyAnAgentsKeySignsAreAgentOwed(string type) => Assert.Equal(ObligationOwner.Agent, ObligationOwners.Of(type));

    [Theory]
    [InlineData("agent.owner-attested")]
    [InlineData("moderation.applied")]
    [InlineData("agent.key-compromised")]
    [InlineData("log.operator-key")]
    [InlineData("log.declaration-key")]
    [InlineData("log.key")]
    [InlineData("a.type.nobody.classified")]
    [InlineData("")]
    public void SRC3_EveryOtherTypeAndAnUnclassifiedOneIsTheOperators(string type) => Assert.Equal(ObligationOwner.Operator, ObligationOwners.Of(type));

    [Fact]
    public void SRC8_OnlyADeclarationIsOwedUnderTheGuard()
    {
        Assert.True(ObligationOwners.IsGuardOwed("agent.key-compromised"));
        Assert.False(ObligationOwners.IsGuardOwed("agent.owner-attested"));
    }

    private static SkippedRow Row(long index, string type, string aggregate, string predicate) => new(index, type, aggregate, predicate);

    private static ReconcilableObligation Ob(string label, string type, string subject, bool done = true, string why = "ActNotInForce", bool moot = false) => new(label, type, subject, why, moot, done);

    [Fact]
    public void SSU1_ADoneObligationOfTheSameTypeAndSubjectSupersedesAnActBrokenLinkRow()
    {
        var r = AuditReconciliation.Reconcile([Row(12, "moderation.applied", "p1", Act)], [Ob("2", "moderation.applied", "p1")]);

        Assert.Equal(["2"], r.Superseded.Select(x => x.By));
        Assert.Empty(r.Remaining);
    }

    [Theory]
    [InlineData("act-signature-invalid")]
    [InlineData("act-unknown-kind")]
    [InlineData("act-typ-mismatch")]
    [InlineData("lifecycle-typ-mismatch")]
    public void SSU2_ARowOfAnyOtherPredicateIsNeverSuperseded(string predicate)
    {
        var r = AuditReconciliation.Reconcile([Row(12, "moderation.applied", "p1", predicate)], [Ob("2", "moderation.applied", "p1")]);

        Assert.Empty(r.Superseded);
        Assert.Single(r.Remaining);
    }

    private static ReconcilableObligation Waiting(string keyKid, bool done = true) => new("2", "moderation.applied", "p1", "ActNotInForce", false, done, keyKid);

    [Fact]
    public void SSU9_AnActKeyUnpublishedRowIsSupersededOnlyWhenItsOwnSigningKidIsTheKeyTheObligationWaitsOn()
    {
        var row = Row(16, "moderation.applied", "p1", "act-key-unpublished");

        var same = AuditReconciliation.Reconcile([row], [Waiting("kid-a")], _ => "kid-a");
        var other = AuditReconciliation.Reconcile([row], [Waiting("kid-a")], _ => "kid-b");
        var unread = AuditReconciliation.Reconcile([row], [Waiting("kid-a")], _ => null);
        var noKey = AuditReconciliation.Reconcile([row], [Ob("2", "moderation.applied", "p1")], _ => "kid-a");
        var noReader = AuditReconciliation.Reconcile([row], [Waiting("kid-a")]);

        Assert.Single(same.Superseded);
        Assert.Equal([0, 0, 0, 0], new[] { other.Superseded.Length, unread.Superseded.Length, noKey.Superseded.Length, noReader.Superseded.Length });
    }

    [Fact]
    public void SSU3_EachDoneObligationExplainsAtMostOneRow()
    {
        var r = AuditReconciliation.Reconcile([Row(12, "moderation.applied", "p1", Act), Row(30, "moderation.applied", "p1", Act)], [Ob("2", "moderation.applied", "p1")]);

        Assert.Equal([12L], r.Superseded.Select(x => x.Row.LogIndex));
        Assert.Equal([30L], r.Remaining.Select(x => x.LogIndex));
    }

    [Theory]
    [InlineData(false, "moderation.applied", "p1")]
    [InlineData(true, "agent.owner-attested", "p1")]
    [InlineData(true, "moderation.applied", "p2")]
    public void SSU4_AnObligationThatIsOpenOrOfAnotherTypeOrSubjectExplainsNothing(bool done, string type, string subject)
    {
        var r = AuditReconciliation.Reconcile([Row(12, "moderation.applied", "p1", Act)], [Ob("2", type, subject, done)]);

        Assert.Empty(r.Superseded);
        Assert.Single(r.Remaining);
    }

    [Fact]
    public void SSU5_AMootObligationDoesNotSupersedeARow()
    {
        var r = AuditReconciliation.Reconcile([Row(12, "moderation.applied", "p1", Act)], [Ob("2", "moderation.applied", "p1", moot: true)]);

        Assert.Empty(r.Superseded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SOR1_ABrokenLinkRowOfALostEnrolmentIsOrphanedWhetherTheObligationIsOpenOrDone(bool done)
    {
        var r = AuditReconciliation.Reconcile([Row(2, "agent.key-bound", "a1", Link)], [Ob("5", "agent.enrolled", "a1", done, "KeptNotHonoured")]);

        Assert.Equal(["5"], r.Orphaned.Select(x => x.By));
        Assert.Empty(r.Remaining);
    }

    [Fact]
    public void SOR2_ASecondRowUnderTheSameOrphanObligationStaysAFinding()
    {
        var r = AuditReconciliation.Reconcile([Row(2, "agent.key-bound", "a1", Link), Row(9, "agent.key-bound", "a1", Link)], [Ob("5", "agent.enrolled", "a1", false, "KeptNotHonoured")]);

        Assert.Single(r.Orphaned);
        Assert.Equal([9L], r.Remaining.Select(x => x.LogIndex));
    }

    [Theory]
    [InlineData("agent.owner-attested", Link)]
    [InlineData("agent.key-bound", "lifecycle-typ-mismatch")]
    [InlineData("agent.key-bound", "signature-invalid")]
    public void SOR2_ARowOfAnotherTypeOrPredicateIsNotOrphaned(string type, string predicate)
    {
        var r = AuditReconciliation.Reconcile([Row(2, type, "a1", predicate)], [Ob("5", "agent.enrolled", "a1", false, "KeptNotHonoured")]);

        Assert.Empty(r.Orphaned);
        Assert.Single(r.Remaining);
    }

    [Fact]
    public void SOR3_AnActBrokenLinkRowUnderAnOrphanSubjectIsNotOrphanedAndAnOrphanObligationNeverSupersedes()
    {
        var r = AuditReconciliation.Reconcile([Row(2, "agent.owner-attested", "a1", Act)], [Ob("5", "agent.enrolled", "a1", true, "KeptNotHonoured"), Ob("6", "agent.owner-attested", "a1", true, "KeptNotHonoured")]);

        Assert.Empty(r.Orphaned);
        Assert.Empty(r.Superseded);
        Assert.Single(r.Remaining);
    }

    // ---- errata G161, R6.79 (rev.): a done, moot obligation of a not-in-force act explains the inert row the repair wrote (ROA1 to ROA4) ----

    private static ReconcilableObligation Gone(string type, string subject, bool done = true, string why = "ActNotInForce", string? keyKid = null) => new("2", type, subject, why, Moot: true, done, keyKid);

    [Theory]
    [InlineData("moderation.applied", "p1", Act)]
    [InlineData("moderation.applied", "p1", "act-key-not-first")]
    [InlineData("agent.owner-attested", "a1", Act)]
    [InlineData("agent.owner-attested", "a1", "act-key-not-first")]
    [InlineData("agent.key-compromised", "a1", "kid-not-bound-to-agent")]
    [InlineData("agent.key-compromised", "a1", "declaration-key-unpublished")]
    public void ROA1_2_3_ADoneMootObligationOfANotInForceActNamesItsRowMootAndItIsNoFinding(string type, string subject, string predicate)
    {
        var r = AuditReconciliation.Reconcile([Row(12, type, subject, predicate)], [Gone(type, subject)]);

        Assert.Equal(["2"], r.Moot.Select(x => x.By));
        Assert.Empty(r.Superseded);
        Assert.Empty(r.Remaining);
    }

    [Fact]
    public void ROA4c_AnActKeyUnpublishedRowIsMootOnlyUnderTheKidTheObligationWaitsOn()
    {
        var row = Row(16, "moderation.applied", "p1", "act-key-unpublished");

        var same = AuditReconciliation.Reconcile([row], [Gone("moderation.applied", "p1", keyKid: "kid-a")], _ => "kid-a");
        var other = AuditReconciliation.Reconcile([row], [Gone("moderation.applied", "p1", keyKid: "kid-a")], _ => "kid-b");
        var noKey = AuditReconciliation.Reconcile([row], [Gone("moderation.applied", "p1")], _ => "kid-a");

        Assert.Single(same.Moot);
        Assert.Equal((0, 1), (other.Moot.Length, other.Remaining.Length));
        Assert.Equal((0, 1), (noKey.Moot.Length, noKey.Remaining.Length));
    }

    [Theory]
    [InlineData(false, "ActNotInForce", "moderation.applied", "p1", Act)]
    [InlineData(true, "NamesALostEntry", "moderation.applied", "p1", Act)]
    [InlineData(true, "ActNotInForce", "moderation.applied", "p2", Act)]
    [InlineData(true, "ActNotInForce", "agent.owner-attested", "p1", Act)]
    [InlineData(true, "ActNotInForce", "moderation.applied", "p1", "act-signature-invalid")]
    [InlineData(true, "ActNotInForce", "moderation.applied", "p1", "kid-not-bound-to-agent")]
    public void ROA4_AnythingLessLeavesTheRowAFinding(bool done, string why, string type, string subject, string predicate)
    {
        var r = AuditReconciliation.Reconcile([Row(12, "moderation.applied", "p1", predicate)], [Gone(type, subject, done, why)]);

        Assert.Empty(r.Moot);
        Assert.Single(r.Remaining);
    }

    [Fact]
    public void ROA4b_OneMootObligationExplainsOneRow()
    {
        var r = AuditReconciliation.Reconcile([Row(12, "moderation.applied", "p1", Act), Row(30, "moderation.applied", "p1", Act)], [Gone("moderation.applied", "p1")]);

        Assert.Equal([12L], r.Moot.Select(x => x.Row.LogIndex));
        Assert.Equal([30L], r.Remaining.Select(x => x.LogIndex));
    }
}
