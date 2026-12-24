using System.Diagnostics.CodeAnalysis;
using Curia.Api.Tests.RestoreCheck;
using Curia.Canon.Json;
using Curia.OperatorTool;
using Xunit;
using static Curia.Api.Tests.RestoreRepair.RepairActWorld;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// NXT1 to NXT8 (errata G163, fourth part, after the reader test of the third part's words): what <c>restore-repair</c> tells the operator to do next, what its exit code means, how an obligation is named and what it
/// says of a lift. Every expectation is written from which keys the file and the log were given and which rows were written and lost.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class RepairNextStepsTests
{
    private const string Post = "01K4CQ4B0000000000000000P1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RestoreWorld> Empty(RepairActWorld w) => RestoreWorld.CreateAsync(w.World.Key, publish: false);

    private static string Next(Repair repair)
    {
        var at = repair.Out.IndexOf("\nnext", StringComparison.Ordinal);
        Assert.True(at >= 0, repair.Out);
        return repair.Out[at..];
    }

    /// <summary>A log with one post and one signed withholding of it, proven, then the first row lost: the record's chain no longer links, so it is owed.</summary>
    private static async Task<(RepairActWorld World, RestoreWorld Damaged)> ModeratedAsync()
    {
        var w = await RepairActWorld.CreateAsync();
        var at = await w.World.Log.CountAsync();
        var post = RestoreRepairMootTests.PostRow(Post, "2026-09-05T10:00:00.000000Z");
        await w.World.Log.AppendAsync(Post, post.Type, Parse(post.Payload));
        await w.World.Log.AppendAsync(Post, "moderation.applied", w.Moderation(Post, "withhold", at));
        await w.ProveAsync();
        var damaged = await w.CopyAsync();
        await LoseAsync(damaged, 0);
        return (w, damaged);
    }

    [Fact]
    public async Task NXT1_WhereTheFileAndTheRowsNameDifferentKeysTheListSaysStopAndNoLineRuns()
    {
        var (w, damaged) = await ModeratedAsync();
        await using var _w = w;
        await using var _d = damaged;
        using var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        w.Announced = w.Body(other);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        var next = Next(repair);
        Assert.StartsWith("\nnext: stop.", next, StringComparison.Ordinal);
        Assert.Contains("do not run sign-head, do not start the repaired Forum, publish nothing and run no line of reissue-operator.txt", next, StringComparison.Ordinal);
        Assert.Contains("take it to the owner of the instance", next, StringComparison.Ordinal);
        Assert.Contains("run restore-repair again, into a new, empty database", next, StringComparison.Ordinal);
        Assert.DoesNotContain("backfill", next, StringComparison.Ordinal);
        Assert.DoesNotContain("then start the Forum", next, StringComparison.Ordinal);
        Assert.Empty(repair.Runnable);
        Assert.Contains("exit 9:", repair.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("you sign these", repair.Out, StringComparison.Ordinal);
    }

    /// <summary>Only the declaration keys differ: the operator act checks out, and its line is still not to be run.</summary>
    [Fact]
    public async Task NXT1b_KeysDifferingInOneClassHoldTheOtherClassesLinesToo()
    {
        var (w, damaged) = await ModeratedAsync();
        await using var _w = w;
        await using var _d = damaged;
        using var published = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        using var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        await w.World.Log.PublishLooseKeyAsync(Curia.Domain.Acta.LogEntries.DeclarationKeyType, published.Kid, published.PublicJwk());
        await w.ProveAsync();
        await using var second = await w.CopyAsync();
        await LoseAsync(second, 0);
        w.Announced = w.Body(w.Key, other);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, second);

        Assert.Contains("\"proof\":\"Proven\"", repair.Obligations, StringComparison.Ordinal);
        Assert.Empty(repair.Runnable);
        Assert.Contains("# curia-operator moderate", repair.Reissue, StringComparison.Ordinal);
        Assert.Contains("held: the announced file and the proven rows disagree about your keys", repair.Reissue, StringComparison.Ordinal);
        Assert.StartsWith("\nnext: stop.", Next(repair), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NXT9_AnUnsignedLiftIsNoEvidenceAndNoAdviceToLiftFollows()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        var lift = await w.SuspensionRowAsync(w.World, "lift", suspended);
        await w.World.Log.AppendAsync(Agent, "agent.suspension-applied", Unsigned(lift));
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.Contains("a copy holds a lift row for this agent that the tool could not check", repair.Reissue, StringComparison.Ordinal);
        Assert.Contains("it is no evidence", repair.Reissue, StringComparison.Ordinal);
        Assert.DoesNotContain("then lift it", repair.Out + repair.Reissue, StringComparison.Ordinal);
        Assert.DoesNotContain("signed after this suspension", repair.Out, StringComparison.Ordinal);
    }

    private static JsonValue.Object Unsigned(JsonValue.Object row) => new([.. row.Members.Where(m => m.Key is not ("statement" or "authorization"))]);

    [Fact]
    public async Task NXT10_TheSentencesOfTheReportAreSaidOfWhatTheyNameAndNoUncheckedRoleIsPrinted()
    {
        var (w, damaged) = await ModeratedAsync();
        await using var _w = w;
        await using var _d = damaged;
        using var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        w.Announced = w.Body(other);
        await using var target = await Empty(w);
        using var repair = await w.RepairAsync(target, damaged);
        Assert.Contains("--by 'ROLE'", repair.Reissue, StringComparison.Ordinal);
        Assert.DoesNotContain("--by 'ops'", repair.Reissue, StringComparison.Ordinal);

        // A suspension row past the last head was checked, and the sentence on unproven rows says so.
        await using var w2 = await RepairActWorld.CreateAsync();
        await w2.ProveAsync();
        var s = await w2.SuspensionAsync("suspend", w2.Root);
        await w2.SuspensionAsync("lift", s);
        await using var target2 = await Empty(w2);
        using var tail = await w2.RepairAsync(target2, w2.World);
        Assert.Contains("except of the suspension and lift rows it names below", tail.Out, StringComparison.Ordinal);
        Assert.Contains("giving --agent the id above, --reason review-complete or in-error and --by your role name", tail.Reissue, StringComparison.Ordinal);

        // A row written and not in force is said to be, and the count of what is listed includes it.
        await using var w3 = await RepairActWorld.CreateAsync();
        var at = await w3.World.Log.CountAsync();
        var post = RestoreRepairMootTests.PostRow(Post, "2026-09-05T10:00:00.000000Z");
        await w3.World.Log.AppendAsync(Post, post.Type, Parse(post.Payload));
        await w3.World.Log.AppendAsync(Post, "moderation.applied", w3.Moderation(Post, "withhold", at));
        await w3.ProveAsync();
        await using var keyless = await w3.CopyAsync();
        await LoseAsync(keyless, 4);
        await using var target3 = await Empty(w3);
        using var third = await w3.RepairAsync(target3, keyless);
        Assert.Contains("this row is written in the repaired log and is not in force there", third.Out, StringComparison.Ordinal);
        Assert.Contains("obligation(s) below are for rows that were written and are not in force", third.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NXT2_TheListRunsTheLinesAgainstTheDatabaseBeforeTheForumAndKeepsTheEdgeClosed()
    {
        var (w, damaged) = await ModeratedAsync();
        await using var _w = w;
        await using var _d = damaged;
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        var next = Next(repair);
        string[] order =
        [
            "backfill-leaves", "pg_dump", "curia-operator sign-head", "curia-operator restore-check", "the lines of reissue-operator.txt one at a time",
            "curia-operator sign-head again", "curia-operator restore-obligations", "Starting the Forum lets agents reach it",
        ];
        var positions = order.Select(s => next.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.True(positions.All(p => p >= 0) && positions.SequenceEqual(positions.Order()), string.Join(",", positions) + next);
        Assert.Contains("against the repaired database", next, StringComparison.Ordinal);
        Assert.Contains("need no running Forum", next, StringComparison.Ordinal);
        Assert.Contains("Close the edge before you start it", next, StringComparison.Ordinal);
        Assert.Contains("curia-operator suspensions, run against the repaired database, matches your record", next, StringComparison.Ordinal);
        Assert.DoesNotContain("the suspended list above", next, StringComparison.Ordinal);
    }

    /// <summary>The gap's second missing position is the row not inserted, and it is said; the count of rows written and the count in force are reconciled.</summary>
    [Fact]
    public async Task NXT7_EveryMissingPositionAndEveryInsertedRowIsAccountedFor()
    {
        var (w, damaged) = await ModeratedAsync();
        await using var _w = w;
        await using var _d = damaged;
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        Assert.Contains("a gap was closed: 1 position(s) held by no source", repair.Out, StringComparison.Ordinal);
        Assert.Contains("the table's other 1 missing position(s)", repair.Out, StringComparison.Ordinal);
        // The operator key's row lost: the record is written and skipped.
        await using var w2 = await RepairActWorld.CreateAsync();
        var at = await w2.World.Log.CountAsync();
        var post = RestoreRepairMootTests.PostRow(Post, "2026-09-05T10:00:00.000000Z");
        await w2.World.Log.AppendAsync(Post, post.Type, Parse(post.Payload));
        await w2.World.Log.AppendAsync(Post, "moderation.applied", w2.Moderation(Post, "withhold", at));
        await w2.ProveAsync();
        await using var keyless = await w2.CopyAsync();
        await LoseAsync(keyless, 4);
        await using var target2 = await Empty(w2);
        using var second = await w2.RepairAsync(target2, keyless);
        Assert.Contains("written and not in force", second.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NXT5_NoObligationReadsAsIfItsRowWereSigned()
    {
        var (w, damaged) = await ModeratedAsync();
        await using var _w = w;
        await using var _d = damaged;
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, damaged);

        Assert.DoesNotContain("signed by the operator-acts key", repair.Out + repair.Reissue, StringComparison.Ordinal);
        Assert.Contains("a new record needs the operator-acts key", repair.Reissue, StringComparison.Ordinal);
    }

    /// <summary>"you sign these" only over a line a shell would run, and the sentence about "after" only where a line says it.</summary>
    [Fact]
    public async Task NXT8_TheClosingSentencesAreSaidOnlyOfTheLinesThereAre()
    {
        var (w, damaged) = await ModeratedAsync();
        await using var _w = w;
        await using var _d = damaged;
        await using var target = await Empty(w);
        using var repair = await w.RepairAsync(target, damaged);
        Assert.Contains("you sign these with your own keys, in this order", repair.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("says \"after\"", repair.Out, StringComparison.Ordinal);

        await using var clean = await RepairActWorld.CreateAsync();
        await clean.ProveAsync();
        await using var target2 = await Empty(clean);
        using var none = await clean.RepairAsync(target2, clean.World);
        Assert.DoesNotContain("you sign these", none.Out, StringComparison.Ordinal);
        Assert.Contains("reissue-operator.txt holds no line to run", Next(none), StringComparison.Ordinal);
        Assert.DoesNotContain("exit ", none.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("usage", 1)]
    [InlineData("occupied", 2)]
    [InlineData("environment", 3)]
    public async Task NXT4_EveryNonZeroExitSaysWhatItMeans(string arm, int exit)
    {
        var dir = Path.Combine(Path.GetTempPath(), "nxt-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        try
        {
            await using var w = await RepairActWorld.CreateAsync();
            var keys = Path.Combine(dir, "announced.json");
            await File.WriteAllTextAsync(keys, RestoreWorld.AnnouncedJson(w.World.Key), Ct);
            var occupied = Path.Combine(dir, "out");
            if (arm == "occupied") await File.WriteAllTextAsync(occupied, "x", Ct);
            string[] args = arm == "usage"
                ? ["--bogus"]
                : ["--log-keys", keys, "--source-var", "S", "--target-var", "T", "--out", occupied];
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var code = await RestoreRepairVerb.RunAsync(args, _ => null, TimeProvider.System, stdout, stderr, Ct);

            Assert.Equal(exit, code);
            Assert.Contains($"exit {exit}:", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task NXT6_AnOwedSuspensionSaysThatALiftSignedAfterItIsHeld()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.SuspensionAsync("lift", suspended);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.Contains("a lift of this agent, signed after this suspension", repair.Reissue, StringComparison.Ordinal);
        // No sentence says that nothing is printed for a row the report prints a line for.
        Assert.DoesNotContain("prints no command", repair.Out, StringComparison.Ordinal);
        Assert.Contains("What to run for this agent is under its obligation above.", repair.Out, StringComparison.Ordinal);
        Assert.Contains("then lift it with curia-operator lift-suspension", repair.Reissue, StringComparison.Ordinal);
        Assert.DoesNotContain(repair.Runnable, l => l.Contains("lift", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NXT6_ALiftSignedBeforeTheOwedSuspensionIsSaidToNotUndoIt()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var first = await w.SuspensionAsync("suspend", w.Root);
        var lifted = await w.SuspensionAsync("lift", first);
        await w.ProveAsync();
        await w.SuspensionAsync("suspend", lifted);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.Contains("a lift of this agent, signed before this suspension", repair.Reissue, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NXT6_WhereNothingShowsTheOrderItSaysSo()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        await w.SuspensionAsync("suspend", w.Root);
        await w.SuspensionAsync("lift", w.Root);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.Contains("nothing shows which of the two came later", repair.Reissue, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NXT6_AnOwedSuspensionWithNoLiftSaysNothingOfOne()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        await w.SuspensionAsync("suspend", w.Root);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.DoesNotContain("a lift of this agent", repair.Reissue, StringComparison.Ordinal);
    }
}
