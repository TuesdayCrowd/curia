using System.Diagnostics.CodeAnalysis;
using Curia.Api.Tests.RestoreCheck;
using Curia.Canon.Json;
using Xunit;
using static Curia.Api.Tests.RestoreRepair.RepairActWorld;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// SUS13 to SUS19 (errata G163, third part): what a repair owes and says about suspensions. Every row is signed by the test's own operator key as the verb will sign it; every expectation is written from
/// which rows were written and which were lost, never read back from the repair.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class RepairSuspensionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Quoted = "\"" + Agent + "\"";
    private const string Obligation = "agent.suspension-applied";
    private const string NoneSuspended = "Suspended in this repaired log: none. A restore can lose a suspension or a lift that no copy holds";
    private const string Verifies = "It verifies under the first operator key the proven rows publish, kid ";
    private const string DoesNotVerify = "It does not verify under the first operator key the proven rows publish, kid ";

    private static Task<RestoreWorld> Empty(RepairActWorld w) => RestoreWorld.CreateAsync(w.World.Key, publish: false);

    /// <summary>The line for the rows the world writes: the reason and role are the ones signed into them.</summary>
    private const string SuspendLine = "curia-operator suspend --agent '" + Agent + "' --reason anomaly --by 'ops'";

    /// <summary>The same line for a row nothing could check: the role the row names is not carried.</summary>
    private const string Unchecked = "curia-operator suspend --agent '" + Agent + "' --reason anomaly --by 'ROLE'";

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    /// <summary>One suspension owed. <paramref name="runnable"/> is false where nothing could check the row, and then the line is there as a comment.</summary>
    private static void OwesOneSuspension(Repair repair, bool runnable = true)
    {
        Assert.True(repair.Exit == 9, repair.Out);
        Assert.Equal(1, Count(repair.Obligations, "\"type\":\"" + Obligation + "\""));
        if (runnable)
        {
            Assert.Equal(SuspendLine, Assert.Single(repair.Runnable, l => l.Contains("suspen", StringComparison.Ordinal)));
        }
        else
        {
            Assert.DoesNotContain(repair.Runnable, l => l.Contains("suspen", StringComparison.Ordinal));
            Assert.Contains("# " + Unchecked, repair.Reissue, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(repair.Runnable, l => l.Contains("lift-suspension", StringComparison.Ordinal));
        Assert.DoesNotContain("curia-operator lift-suspension --", repair.Out + repair.Reissue, StringComparison.Ordinal);
    }

    private static void OwesNoSuspension(Repair repair)
    {
        Assert.DoesNotContain("\"type\":\"" + Obligation + "\"", repair.Obligations, StringComparison.Ordinal);
        Assert.DoesNotContain("suspen", repair.Reissue, StringComparison.Ordinal);
        Assert.DoesNotContain("curia-operator suspend", repair.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("curia-operator lift", repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS13_ARepairOfALogWithNoSuspensionSaysNoneAndNothingElseAboutThem()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.True(repair.Exit == 0, repair.Out);
        Assert.Contains(NoneSuspended, repair.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("suspension_rows", repair.Obligations, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS13_AKeptSuspensionIsOwedNothingAndTheAgentIsNamedAsSuspended()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.SuspensionAsync("suspend", w.Root);
        await w.ProveAsync();
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.True(repair.Exit == 0, repair.Out);
        Assert.Contains("Suspended in this repaired log: " + Quoted, repair.Out, StringComparison.Ordinal);
        OwesNoSuspension(repair);
    }

    /// <summary>A row lost before the enrolment moves the root, so the suspension that follows it no longer links: it is owed, and discharged by a new honoured suspension, which a later lift does not undo.</summary>
    [Fact]
    public async Task SUS13_SUS14_ASuspensionTheRenumberingUnlinksIsOwedAndDischargedByANewOneAndALaterLiftDoesNotReopenIt()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.SuspensionAsync("suspend", w.Root);
        await w.ProveAsync();
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, 0);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        OwesOneSuspension(repair);
        Assert.Contains(NoneSuspended, repair.Out, StringComparison.Ordinal);
        Assert.Contains("A suspension for " + Quoted + " is in the proven rows this repair did not insert and is not in this repaired log. " + Verifies, repair.Out, StringComparison.Ordinal);
        await BackfillAsync(target);
        var open = await ObligationsAsync(repair, target);
        Assert.True(open.Exit == 7, open.Out);

        // the new suspension, chained to the root the repaired log holds (one lower than it was)
        var at = await target.Log.CountAsync();
        await target.Log.AppendAsync(Agent, Obligation, await w.SuspensionRowAsync(target, "suspend", w.Root - 1));
        var done = await ObligationsAsync(repair, target);
        Assert.True(done.Exit == 0, done.Out);
        var audit = await AuditAsync(repair, target);
        Assert.True(audit.Exit == 0, audit.Out);

        await target.Log.AppendAsync(Agent, Obligation, await w.SuspensionRowAsync(target, "lift", at));
        var lifted = await ObligationsAsync(repair, target);
        Assert.True(lifted.Exit == 0, lifted.Out);
    }

    [Fact]
    public async Task SUS13_SUS17_AProvenSuspensionAndItsLiftBothUnlinkedOweNothingAndTheLiftIsNeverACommand()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.SuspensionAsync("lift", suspended);
        await w.ProveAsync();
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, 0);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        Assert.True(repair.Exit == 9, repair.Out);
        OwesNoSuspension(repair);
        Assert.Contains("A lift for " + Quoted + " is in the proven rows this repair did not insert", repair.Out, StringComparison.Ordinal);
        Assert.Contains("A suspension for " + Quoted + " is in the proven rows this repair did not insert", repair.Out, StringComparison.Ordinal);
    }

    /// <summary>An old lift appended again after a newer suspension names the older one, so it does not cancel the newer one.</summary>
    [Fact]
    public async Task SUS13_AReplayedOldLiftDoesNotCancelALaterSuspension()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var first = await w.SuspensionAsync("suspend", w.Root);
        var oldLift = await w.SuspensionRowAsync(w.World, "lift", first);
        var lifted = await w.World.Log.CountAsync();
        await w.World.Log.AppendAsync(Agent, Obligation, oldLift);
        await w.SuspensionAsync("suspend", lifted);
        await w.World.Log.AppendAsync(Agent, Obligation, oldLift);
        await w.ProveAsync();
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, 0);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        OwesOneSuspension(repair);
    }

    [Fact]
    public async Task SUS15_ASuspensionAfterTheLastHeadIsExitNineOwedAndListed()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        await w.SuspensionAsync("suspend", w.Root);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        OwesOneSuspension(repair);
        Assert.Contains(NoneSuspended, repair.Out, StringComparison.Ordinal);
        Assert.Contains("A suspension for " + Quoted + " is in a copy's rows no head proves and is not in this repaired log. " + Verifies, repair.Out, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(repair.Dir, "out", "evidence", "suspension-rows.jsonl")));
    }

    /// <summary>A second suspension past the last head adds nothing to owe where the repaired log already suspends the agent: it is listed, and the exit still says a row is missing.</summary>
    [Fact]
    public async Task SUS15_AnAgentTheRepairedLogAlreadySuspendsIsOwedNothingMore()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var first = await w.SuspensionAsync("suspend", w.Root);
        await w.ProveAsync();
        await w.SuspensionAsync("suspend", first);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.True(repair.Exit == 9, repair.Out);
        OwesNoSuspension(repair);
        Assert.Contains("Suspended in this repaired log: " + Quoted, repair.Out, StringComparison.Ordinal);
    }

    /// <summary>Nothing is owed for a lift, and the exit still says a row is missing.</summary>
    [Fact]
    public async Task SUS15_ALiftAfterTheLastHeadIsExitNineAndOwesNothing()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.ProveAsync();
        await w.SuspensionAsync("lift", suspended);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.True(repair.Exit == 9, repair.Out);
        OwesNoSuspension(repair);
        Assert.Contains("A lift for " + Quoted + " is in a copy's rows no head proves", repair.Out, StringComparison.Ordinal);
        Assert.Contains("Suspended in this repaired log: " + Quoted, repair.Out, StringComparison.Ordinal);
    }

    /// <summary>A second copy holds a suspension at a position past the last head where the first holds a filler row: the assembly's tail keeps the first copy's row only, and the suspension is still read.</summary>
    [Fact]
    public async Task SUS15_ASuspensionOnlyTheSecondCopyHoldsPastTheLastHeadIsRead()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        await using var first = await w.CopyAsync();
        await using var second = await w.CopyAsync();
        await PutAsync(second, await w.World.Log.CountAsync() - 1, await w.SuspensionRowAsync(w.World, "suspend", w.Root));
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, first, second);

        OwesOneSuspension(repair);
    }

    /// <summary>A copy holds a suspension where the signed head proves a filler row: it is set aside, and owed.</summary>
    [Fact]
    public async Task SUS15_ASetAsideSuspensionIsReadAndOwed()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var filler = await w.World.Log.CountAsync();
        await w.World.FillAsync(1);
        await w.ProveAsync();
        await using var altered = await w.CopyAsync();
        await PutAsync(altered, filler, await w.SuspensionRowAsync(w.World, "suspend", w.Root));
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, altered, w.World);

        OwesOneSuspension(repair);
        Assert.Contains("is in the set-aside rows and is not in this repaired log. " + Verifies, repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS16_AnUnsignedSuspensionAndAnUnsignedLiftAreListedAndNeverOwedOrPrinted()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        var bare = await w.SuspensionRowAsync(w.World, "suspend", w.Root);
        var bareLift = await w.SuspensionRowAsync(w.World, "lift", w.Root);
        await w.World.Log.AppendAsync(Agent, Obligation, Unsigned(bare));
        await w.World.Log.AppendAsync(Agent, Obligation, Unsigned(bareLift));
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.True(repair.Exit == 9, repair.Out);
        OwesNoSuspension(repair);
        Assert.Contains("A suspension for " + Quoted + " is in a copy's rows no head proves and is not in this repaired log. " + DoesNotVerify, repair.Out, StringComparison.Ordinal);
        Assert.Contains("A lift for " + Quoted + " is in a copy's rows no head proves and is not in this repaired log. " + DoesNotVerify, repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS16_AnUnsignedLiftAfterASignedSuspensionDoesNotCancelIt()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.World.Log.AppendAsync(Agent, Obligation, Unsigned(await w.SuspensionRowAsync(w.World, "lift", suspended)));
        await w.ProveAsync();
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, 0);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        OwesOneSuspension(repair);
    }

    /// <summary>
    /// The operator key's own row lost: neither row can be checked, so the suspension is owed behind the key and the unverifiable lift does not cancel it. After the key and a new suspension, the audit
    /// reads both old rows as superseded by the suspension state and exits 0; a row planted afterwards stays a finding.
    /// </summary>
    [Fact]
    public async Task SUS13_SUS19_WithTheOperatorKeyLostTheSuspensionIsOwedAndTheAuditExcusesOnlyTheRowsTheRepairListed()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.SuspensionAsync("lift", suspended);
        await w.ProveAsync();
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, w.Root + 2);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        OwesOneSuspension(repair, runnable: false);
        // an older saved body holds no operator key: no act verifies, so no role is taken and the line is a comment
        Assert.Contains("# curia-operator publish-operator-key --by 'ROLE'", repair.Reissue, StringComparison.Ordinal);
        Assert.Contains("after obligation 1 is recorded", repair.Out, StringComparison.Ordinal);
        Assert.Contains("\"suspension_rows\"", repair.Obligations, StringComparison.Ordinal);
        await BackfillAsync(target);
        Assert.Equal(7, (await AuditAsync(repair, target)).Exit);

        await w.PublishOperatorKeyAsync(target);
        await target.Log.AppendAsync(Agent, Obligation, await w.SuspensionRowAsync(target, "suspend", w.Root));
        var done = await ObligationsAsync(repair, target);
        Assert.True(done.Exit == 0, done.Out);
        var audit = await AuditAsync(repair, target);
        Assert.True(audit.Exit == 0, audit.Out);
        Assert.Contains("superseded 2", audit.Out, StringComparison.Ordinal);
        Assert.Equal(2, Count(audit.Out, "  by the suspension state\n"));

        await target.Log.AppendAsync(Agent, Obligation, await w.SuspensionRowAsync(target, "lift", w.Root));
        var planted = await AuditAsync(repair, target);
        Assert.True(planted.Exit == 7, planted.Out);
        Assert.Contains("skipped 1", planted.Out, StringComparison.Ordinal);
    }

    /// <summary>The printed line, run as printed against the repaired database, discharges the obligation and suspends the agent there.</summary>
    [Fact]
    public async Task SUS29_TheCommandTheRepairPrintsDischargesTheObligation()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        await w.SuspensionAsync("suspend", w.Root);
        await using var target = await Empty(w);
        using var repair = await w.RepairAsync(target, w.World);
        await BackfillAsync(target);
        Assert.Equal(7, (await ObligationsAsync(repair, target)).Exit);

        var run = await w.RunPrintedAsync(SuspendLine, target);

        Assert.True(run.Exit == 0, run.Out);
        var done = await ObligationsAsync(repair, target);
        Assert.True(done.Exit == 0, done.Out);
        Assert.Contains("the agent is suspended now", done.Out, StringComparison.Ordinal);
        var list = await w.OperatorAsync(target, "suspensions");
        Assert.Contains("suspended  " + Quoted, list.Out, StringComparison.Ordinal);
        var audit = await AuditAsync(repair, target);
        Assert.True(audit.Exit == 0, audit.Out);
    }

    /// <summary>A suspension that was lifted, both lost: it is owed again, and cleared by running the line and then lifting. The obligation stays done and nobody is left suspended.</summary>
    [Fact]
    public async Task SUS30_AnOwedSuspensionThatWasReallyLiftedIsClearedBySuspendingAndThenLifting()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.SuspensionAsync("lift", suspended);
        await using var target = await Empty(w);
        using var repair = await w.RepairAsync(target, w.World);
        await BackfillAsync(target);

        var run = await w.RunPrintedAsync(SuspendLine, target);
        Assert.True(run.Exit == 0, run.Out);
        var lift = await w.OperatorAsync(target, "lift-suspension", "--agent", Agent, "--reason", "review-complete", "--by", "ops");
        Assert.True(lift.Exit == 0, lift.Out);

        var done = await ObligationsAsync(repair, target);
        Assert.True(done.Exit == 0, done.Out);
        Assert.Contains("the agent is not suspended now", done.Out, StringComparison.Ordinal);
        Assert.Equal("none", (await w.OperatorAsync(target, "suspensions")).Out.Trim());
    }

    /// <summary>A line read from a row nothing could check is a comment, whatever it says.</summary>
    [Fact]
    public async Task SUS31_ASuspensionNothingCouldCheckPrintsItsCommandCommentedOut()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.ProveAsync();
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, w.Root + 2);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        Assert.Contains("# " + Unchecked, repair.Reissue, StringComparison.Ordinal);
        Assert.DoesNotContain(SuspendLine, repair.Runnable);
        Assert.True(suspended > 0);
    }

    [Fact]
    public async Task SUS13_WithTheAgentsRootLostTheSuspensionIsMoot()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.SuspensionAsync("suspend", w.Root);
        await w.ProveAsync();
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, w.Root);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        Assert.True(repair.Exit == 9, repair.Out);
        Assert.Contains("moot: the agent it names is not in the repaired log", repair.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("curia-operator suspend", repair.Out, StringComparison.Ordinal);
    }

    private static JsonValue.Object Unsigned(JsonValue.Object row) => new([.. row.Members.Where(m => m.Key != "authorization")]);

    /// <summary>Makes the row at <paramref name="position"/> of a copy a suspension row, keeping its event id: a second copy that differs there.</summary>
    private static Task PutAsync(RestoreWorld copy, long position, JsonValue.Object row) =>
        copy.DamageAsync(
            "UPDATE events SET event_type = 'agent.suspension-applied', aggregate_id = '" + Agent + "', actor_id = 'operator:ops', payload = '"
            + System.Text.Encoding.UTF8.GetString(Curia.Canon.Canonical.CanonicalJson.Canonicalize(row).Match(b => b.Span.ToArray(), e => throw new InvalidOperationException(e.Type))).Replace("'", "''", StringComparison.Ordinal)
            + "'::jsonb WHERE seq = (SELECT seq FROM events ORDER BY seq OFFSET " + RestoreWorld.Number(position) + " LIMIT 1)");
}
