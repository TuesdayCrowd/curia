using System.Diagnostics.CodeAnalysis;
using Curia.Api.Tests.RestoreCheck;
using Curia.Canon.Json;
using Xunit;
using static Curia.Api.Tests.RestoreRepair.RepairActWorld;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// SUS18 (defect D168): a repair prints no command a shell would run for an act row that does not verify, and still prints one for a row that does. Rows with no signature or a wrong one in throwaway
/// databases; every expectation is written from how the row was made.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class RepairUnverifiedActTests
{
    private const string Post = "01K4CQ4B0000000000000000P1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An enrolled agent, the operator key, a post, one filler row (the one to lose), then <paramref name="act"/> given that filler's position.</summary>
    private static async Task<(RepairActWorld World, long Filler)> LogAsync(Func<RepairActWorld, long, Task> act)
    {
        var w = await RepairActWorld.CreateAsync();
        var post = RestoreRepairMootTests.PostRow(Post, "2026-09-05T10:00:00.000000Z");
        await w.World.Log.AppendAsync(Post, post.Type, Parse(post.Payload));
        var filler = await w.World.Log.CountAsync();
        await w.World.FillAsync(1);
        await act(w, filler);
        await w.ProveAsync();
        return (w, filler);
    }

    private static async Task<Repair> RepairWithLossAsync(RepairActWorld w, long lost, RestoreWorld target)
    {
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, lost);
        return await w.RepairAsync(target, damaged);
    }

    private static void NothingRunnable(Repair repair, string command)
    {
        Assert.True(repair.Exit == 9, repair.Out);
        Assert.True(!repair.Runnable.Any(l => l.Contains(command, StringComparison.Ordinal)), repair.Out + repair.Reissue);
        Assert.DoesNotContain(repair.Out.Split('\n'), l => l.TrimStart().StartsWith("curia-operator " + command, StringComparison.Ordinal));
        Assert.Contains("# curia-operator " + command, repair.Reissue, StringComparison.Ordinal);
        Assert.Contains("unverified", repair.Reissue, StringComparison.Ordinal);
    }

    private static JsonValue.Object Bare(params (string, JsonValue)[] members) => new([.. members.Select(m => new KeyValuePair<string, JsonValue>(m.Item1, m.Item2))]);

    /// <summary>The same row with its signature's last characters changed.</summary>
    private static JsonValue.Object BadSignature(JsonValue.Object row) => new([.. row.Members.Select(m =>
        m.Key == "authorization" && m.Value is JsonValue.String s
            ? new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String(s.Value[..^8] + (s.Value[^8] == 'A' ? "B" : "A") + s.Value[^7..]))
            : m)]);

    [Fact]
    public async Task SUS18_AModerationRowWithNoSignaturePrintsNoRunnableLine()
    {
        var (w, filler) = await LogAsync((w, filler) => w.World.Log.AppendAsync(Post, "moderation.applied", Bare(
            S("actor_id", "operator:ops"), S("post_id", Post), S("category", "spam"), S("effect", "restore"), S("rationale", "nobody signed this"), N("prev", filler))));
        await using var world = w;
        await using var target = await RestoreWorld.CreateAsync(w.World.Key, publish: false);

        using var repair = await RepairWithLossAsync(w, filler, target);

        NothingRunnable(repair, "moderate");
    }

    [Fact]
    public async Task SUS18_AnAttestationRowWithNoSignaturePrintsNoRunnableLine()
    {
        var (w, filler) = await LogAsync((w, filler) => w.World.Log.AppendAsync(Agent, "agent.owner-attested", Bare(
            S("actor_id", "operator:ops"), S("agent_id", Agent), S("owner_id", "owner:nobody"), ("owner_verified", new JsonValue.Bool(true)), S("method", "manual"), S("reason", "nobody signed this"), N("prev", filler))));
        await using var world = w;
        await using var target = await RestoreWorld.CreateAsync(w.World.Key, publish: false);

        using var repair = await RepairWithLossAsync(w, filler, target);

        NothingRunnable(repair, "attest-owner");
    }

    [Fact]
    public async Task SUS18_AModerationRowWithAWrongSignatureAfterALostRowPrintsNoRunnableLine()
    {
        var (w, filler) = await LogAsync((w, filler) => w.World.Log.AppendAsync(Post, "moderation.applied", BadSignature(w.Moderation(Post, "restore", filler))));
        await using var world = w;
        await using var target = await RestoreWorld.CreateAsync(w.World.Key, publish: false);

        using var repair = await RepairWithLossAsync(w, filler, target);

        NothingRunnable(repair, "moderate");
    }

    [Fact]
    public async Task SUS18_ADeclarationRowWithNoSignaturePrintsNoRunnableLine()
    {
        var (w, filler) = await LogAsync((w, filler) => w.World.Log.AppendAsync(Agent, "agent.key-compromised", Bare(
            S("actor_id", "operator:ops"), S("agent_id", Agent), ("kids", new JsonValue.Array([new JsonValue.String("conformance-ed25519-minimal")])), S("reason", "operator-observed"), N("from_index", filler), N("prev", filler))));
        await using var world = w;
        await using var target = await RestoreWorld.CreateAsync(w.World.Key, publish: false);

        using var repair = await RepairWithLossAsync(w, filler, target);

        NothingRunnable(repair, "compromise");
    }

    /// <summary>The control: the same shape with a record the operator key did sign, moved by the closing, keeps its runnable line.</summary>
    [Fact]
    public async Task SUS18_ASignedRecordTheClosingMovedStillPrintsARunnableLine()
    {
        var (w, filler) = await LogAsync((w, _) => w.World.Log.AppendAsync(Post, "moderation.applied", w.Moderation(Post, "withhold", w.Root + 3)));
        await using var world = w;
        await using var target = await RestoreWorld.CreateAsync(w.World.Key, publish: false);
        Assert.True(filler > 0);

        // the first filler row: every later position moves down one, the record's prev among them
        using var repair = await RepairWithLossAsync(w, 0, target);

        Assert.True(repair.Exit == 9, repair.Out);
        Assert.Contains(repair.Runnable, l => l.StartsWith("curia-operator moderate --post", StringComparison.Ordinal));
        Assert.DoesNotContain("unverified", repair.Reissue, StringComparison.Ordinal);
    }
}
