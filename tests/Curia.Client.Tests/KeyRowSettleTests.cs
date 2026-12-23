using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G154 (R6.84 (c), R11.99 (settling) (add.), R11.100 (add.)): a member this client could not read is not evidence that an act did not happen, and a report it cannot make is said, not dropped.
/// "Kept" means the key file and <c>identity.json</c> are byte for byte as they were and the stand-in saw no POST. The sentences are read from the errata.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class KeyRowSettleTests
{
    private const string MyKid = "a-0000abcd";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Sent = UnheardScene.Sent;

    private static readonly DateTimeOffset Past = UnheardScene.Sent + UnheardWords.Window;

    private static string Lit(string value) => DisplayLiteral.Of(value);

    private static string NotWhole(string member) => member + " (" + PublishedLifecycleWords.NotWhole + ")";

    private static string Negative(string member) => member + " (" + PublishedLifecycleWords.Negative + ")";

    private static string Unknown(int length) =>
        "curia_status (" + PublishedLifecycleWords.UnknownStatus.Replace("<n>", length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) + ")";

    private static KeyActDouble.Key Row(string kid, long? at, string status = "active") => new(kid, at, status);

    private static string Keys(IEnumerable<KeyActDouble.Key> keys, long[] lifecycle, params (string Kid, string Member, string? Json)[] edits)
    {
        var rows = keys.Select(k => k.X is not null ? k : k with { X = KeyActDouble.Base64Url(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(k.Kid))) });
        var document = JsonNode.Parse(KeyActDouble.KeySetJson(rows, lifecycle))!.AsObject();
        foreach (var (kid, member, json) in edits)
        {
            var row = document["keys"]!.AsArray().Select(k => k!.AsObject()).Single(k => (string?)k["kid"] == kid);
            if (json is null) row.Remove(member);
            else row[member] = JsonNode.Parse(json);
        }

        return document.ToJsonString();
    }

    private static Task<(int Exit, string Stdout, string Stderr)> Cli(KeyActRig rig, params string[] args) => SigningKeyNotLiveKit.CliAsync(rig, args);

    private static string Instant => UnheardWords.Instant(Sent);

    private static string S8(string kid, string entries) => PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeyActRefusal, ("<kid>", Lit(kid)), ("<entries>", entries));

    private static string S17Rotation(string kid) => PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeptRotationKept, ("<new kid>", Lit(kid)), ("<sent>", Instant));

    private static string S17Retirement(string kid) => PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeptRetirementKept, ("<kid>", Lit(kid)), ("<sent>", Instant));

    private static string S18Rotation(string kid) => PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeptRotationNotChecked, ("<new kid>", Lit(kid)), ("<sent>", Instant));

    private static string S18Retirement(string kid) => PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeptRetirementNotChecked, ("<kid>", Lit(kid)), ("<sent>", Instant));

    private static string S19(params long[] indices) => PublishedLifecycleWords.Fill(
        PublishedLifecycleWords.NotCompared, ("<list>", string.Join(", ", indices.Select(i => i.ToString(CultureInfo.InvariantCulture)))));

    private static string S20(string list) => PublishedLifecycleWords.Fill(PublishedLifecycleWords.HeldUnreadAdopted, ("<list>", list));

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>What "kept" means: the profile's files and the requests.</summary>
    private static void AssertKept(UnheardScene scene, string before, (int Exit, string Stdout, string Stderr) run)
    {
        Assert.Equal(before, scene.Snapshot());
        Assert.Equal(0, scene.Rig.Double.AllPosts);
        Assert.DoesNotContain("dropped", run.Stdout + run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("settled", run.Stdout + run.Stderr, StringComparison.Ordinal);
        Assert.Single(scene.Rig.Profile().Pending);
        Assert.Equal(8, run.Exit);
    }

    private static string RotationKeys(UnheardScene scene, params (string Kid, string Member, string? Json)[] edits) => Keys(
        [Row(MyKid, 1), KeyActDouble.Key.Bound(UnheardScene.KeptKid, UnheardScene.BoundAt, scene.KeptPem!)], [0, 1, UnheardScene.BoundAt], edits);

    // ---- settling a kept rotation ----

    [Theory]
    [InlineData("\"5\"")]
    [InlineData("true")]
    [InlineData("null")]
    public async Task PSETTLEKEPT_ARotationWhoseRowCannotBeReadIsKept(string json)
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.KeySet = RotationKeys(scene, (UnheardScene.KeptKid, "curia_log_index", json));
        var before = scene.Snapshot();

        var run = await scene.RotateAsync(Ct);

        AssertKept(scene, before, run);
        Assert.True(scene.KeyFileHeld(UnheardScene.KeptKid));
        Assert.Contains(S8(UnheardScene.KeptKid, NotWhole("curia_log_index")), run.Stderr, StringComparison.Ordinal);
        Assert.Contains(S17Rotation(UnheardScene.KeptKid), run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PSETTLENEGATIVE_ANegativeIndexSettlesNoRotation()
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.KeySet = RotationKeys(scene, (UnheardScene.KeptKid, "curia_log_index", "-1"));
        var before = scene.Snapshot();

        var run = await scene.RotateAsync(Ct);

        AssertKept(scene, before, run);
        Assert.Contains(S8(UnheardScene.KeptKid, Negative("curia_log_index")), run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PSETTLENEGATIVE_ANegativeIndexSettlesNoRetirement()
    {
        using var scene = await UnheardScene.PendingRetirementAsync(Past, Ct);
        scene.Rig.Double.KeySet = Keys(
            [Row(MyKid, 1, "retired"), Row(scene.SigningKid, 3)], [0, 1, 3], (MyKid, "curia_retired_log_index", "-1"));
        var before = scene.Snapshot();

        var run = await scene.RetireAsync(Ct);

        AssertKept(scene, before, run);
        Assert.Contains(S8(MyKid, Negative("curia_retired_log_index")), run.Stderr, StringComparison.Ordinal);
        Assert.Contains(S17Retirement(MyKid), run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PSETTLEWINDOW_AnUnreadRowIsSaidBeforeTheWindow()
    {
        using var scene = UnheardScene.PendingRotation(Sent + TimeSpan.FromMinutes(1));
        scene.Rig.Double.KeySet = RotationKeys(scene, (UnheardScene.KeptKid, "curia_log_index", "\"5\""));
        var before = scene.Snapshot();

        var run = await scene.RotateAsync(Ct);

        AssertKept(scene, before, run);
        Assert.Contains(S17Rotation(UnheardScene.KeptKid), run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("may yet be recorded", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PSETTLEHELD_AnUnreadRowKeepsTheRecordPendingAndNotReleased(bool noSkippedList)
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.SkippedMembers = noSkippedList ? null : "\"curia_skipped\":[{\"log_index\":9,\"type\":\"agent.key-bound\",\"predicate\":\"broken-link\"}],\"curia_skipped_total\":1";
        scene.Rig.Double.KeySet = RotationKeys(scene, (UnheardScene.KeptKid, "curia_log_index", "\"5\""));
        var before = scene.Snapshot();

        var run = await scene.RotateAsync(Ct);

        AssertKept(scene, before, run);
    }

    [Fact]
    public async Task PSETTLEOMITTED_AnUnreadRowOfAnotherKeyKeepsARotationWhoseRowIsAbsent()
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.KeySet = Keys([Row(MyKid, 1), Row("ghost", null, "retired")], [0, 1], ("ghost", "curia_compromised_log_index", "\"5\""));
        var before = scene.Snapshot();

        var run = await scene.RotateAsync(Ct);

        AssertKept(scene, before, run);
        Assert.Contains(S8("ghost", NotWhole("curia_compromised_log_index")), run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PSETTLERETIRE_TheRetiringKeysUnreadRowKeepsTheRecord()
    {
        using var scene = await UnheardScene.PendingRetirementAsync(Past, Ct);
        scene.Rig.Double.KeySet = Keys(
            [Row(MyKid, 1, "retired"), Row(scene.SigningKid, 3)], [0, 1, 3], (MyKid, "curia_retired_log_index", "\"5\""));
        var before = scene.Snapshot();

        var run = await scene.RetireAsync(Ct);

        AssertKept(scene, before, run);
    }

    [Fact]
    public async Task PSETTLERETIRE_AnUnmatchedEntryKeepsARetirementWhoseRowIsAbsent()
    {
        using var scene = await UnheardScene.PendingRetirementAsync(Past, Ct);
        scene.Rig.Double.KeySet = Keys(
            [Row(scene.SigningKid, 3), Row("ghost", null, "retired")], [0, 1, 3, 5], ("ghost", "curia_retired_log_index", "\"5\""));
        var before = scene.Snapshot();

        var run = await scene.RetireAsync(Ct);

        AssertKept(scene, before, run);
        Assert.Contains(S8("ghost", NotWhole("curia_retired_log_index")), run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PSETTLEFOREIGN_Control_AStrangersRotationIsForeignBeforeTheUnreadRow()
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.KeySet = Keys(
            [Row(MyKid, 1), KeyActDouble.Key.Bound(UnheardScene.KeptKid, UnheardScene.BoundAt, scene.KeptPem!), Row("stranger", 9)],
            [0, 1, UnheardScene.BoundAt, 9],
            (UnheardScene.KeptKid, "curia_log_index", "\"5\""));
        var before = scene.Snapshot();

        var run = await scene.RotateAsync(Ct);

        Assert.Equal(6, run.Exit);
        Assert.Equal(before, scene.Snapshot());
        Assert.Contains("FOREIGN:", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PSETTLERECORDED_Control_AReadableIndexSettlesWhateverElseCannotBeRead()
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.KeySet = Keys(
            [Row(MyKid, 1), KeyActDouble.Key.Bound(UnheardScene.KeptKid, UnheardScene.BoundAt, scene.KeptPem!, "suspended"), Row("ghost", null, "retired")],
            [0, 1, UnheardScene.BoundAt],
            ("ghost", "curia_status", "7"));

        var run = await scene.RotateAsync(Ct);

        Assert.True(run.Exit == 0, run.Stderr);
        Assert.Empty(scene.Rig.Profile().Pending);
        Assert.Equal(UnheardScene.KeptKid, scene.Rig.Profile().Kid);
    }

    [Theory]
    [InlineData("rotate")]
    [InlineData("retire")]
    public async Task PSETTLEKEYS_TheKeyPageSaysNotCheckedAndNothingElseOfTheKeptAct(string act)
    {
        using var scene = act == "rotate" ? UnheardScene.PendingRotation(Past) : await UnheardScene.PendingRetirementAsync(Past, Ct);
        scene.Rig.Double.KeySet = act == "rotate"
            ? RotationKeys(scene, (UnheardScene.KeptKid, "curia_log_index", "\"5\""))
            : Keys([Row(MyKid, 1, "retired"), Row(scene.SigningKid, 3)], [0, 1, 3], (MyKid, "curia_retired_log_index", "\"5\""));
        var before = scene.Snapshot();

        var run = await scene.KeysAsync(Ct);

        Assert.Equal(8, run.Exit);
        Assert.Contains(act == "rotate" ? S18Rotation(UnheardScene.KeptKid) : S18Retirement(MyKid), run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("NOT RECORDED", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("UNKNOWN", run.Stdout, StringComparison.Ordinal);
        Assert.Equal(before, scene.Snapshot());
        Assert.Equal(0, scene.Rig.Double.AllPosts);
    }

    // ---- a key set that compares nothing ----

    private static string S21Rotation => PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeptRotationNotCompared, ("<new kid>", Lit(UnheardScene.KeptKid)), ("<sent>", Instant));

    private static string S21Retirement => PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeptRetirementNotCompared, ("<kid>", Lit(MyKid)), ("<sent>", Instant));

    private static string With(string keySet, string member, string? json)
    {
        var document = JsonNode.Parse(keySet)!.AsObject();
        if (json is null) document.Remove(member);
        else document[member] = JsonNode.Parse(json);
        return document.ToJsonString();
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[1,\"x\"]")]
    [InlineData(null)]
    public async Task PNOCOMPAREROWS_ARotationIsKeptWhereNoRowStatesABinding(string? keys)
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.KeySet = keys is null ? Keys([Row(MyKid, null)], [0, 1]) : With(Keys([Row(MyKid, 1)], [0, 1]), "keys", keys);
        var before = scene.Snapshot();

        var run = await scene.RotateAsync(Ct);

        AssertKept(scene, before, run);
        Assert.True(scene.KeyFileHeld(UnheardScene.KeptKid));
        Assert.Contains(S21Rotation, Lines(run.Stderr));
        Assert.Contains(PublishedLifecycleWords.KeptWhomToTell, Lines(run.Stderr));
    }

    [Theory]
    [InlineData("rotate", null)]
    [InlineData("rotate", "[]")]
    [InlineData("retire", null)]
    [InlineData("retire", "[]")]
    public async Task PNOCOMPARELIFECYCLE_AnActIsKeptWhereNoLifecycleIsNamed(string act, string? lifecycle)
    {
        using var scene = act == "rotate" ? UnheardScene.PendingRotation(Past) : await UnheardScene.PendingRetirementAsync(Past, Ct);
        scene.Rig.Double.KeySet = With(act == "rotate" ? Keys([Row(MyKid, 1)], [0, 1]) : Keys([Row(MyKid, 1), Row(scene.SigningKid, 3)], [0, 1, 3]), "curia_lifecycle", lifecycle);
        var before = scene.Snapshot();

        var run = act == "rotate" ? await scene.RotateAsync(Ct) : await scene.RetireAsync(Ct);

        AssertKept(scene, before, run);
        Assert.Contains(act == "rotate" ? S21Rotation : S21Retirement, Lines(run.Stderr));
    }

    [Fact]
    public async Task PNOCOMPAREHELD_AListedSkippedRowDoesNotReleaseTheRecordThere()
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.SkippedMembers = "\"curia_skipped\":[{\"log_index\":9,\"type\":\"agent.key-bound\",\"predicate\":\"broken-link\"}],\"curia_skipped_total\":1";
        scene.Rig.Double.KeySet = With(Keys([Row(MyKid, 1)], [0, 1]), "keys", "[]");
        var before = scene.Snapshot();

        AssertKept(scene, before, await scene.RotateAsync(Ct));
    }

    [Fact]
    public async Task PNOCOMPAREKEYS_TheKeyPageSaysItCouldNotBeChecked()
    {
        using var scene = UnheardScene.PendingRotation(Past);
        scene.Rig.Double.KeySet = Keys([Row(MyKid, null)], [0, 1]);
        var before = scene.Snapshot();

        var run = await scene.KeysAsync(Ct);

        Assert.Equal(8, run.Exit);
        Assert.Contains(S21Rotation, Lines(run.Stdout));
        Assert.DoesNotContain("NOT RECORDED", run.Stdout, StringComparison.Ordinal);
        Assert.Equal(before, scene.Snapshot());
    }

    [Fact]
    public async Task PHALFLESS_AHeldKeyWhosePublicHalfCannotBeReadIsStillNamed()
    {
        using var rig = KeyActRig.Create();
        var (signing, k0) = (HeldKey.New(MyKid), HeldKey.New("a-k0"));
        SigningKeyNotLiveKit.Seed(rig, signing, [(k0, true)], [("rotation", signing.Kid, 3, true)]);
        rig.Double.KeySet = Keys([k0.Served(1), signing.Served(3, "compromised")], [0, 1, 3], (k0.Kid, "curia_compromised_log_index", "\"5\""));
        File.Delete(Assert.Single(Directory.GetFiles(Path.Combine(rig.Directory, "keys"))));
        Assert.Null(Assert.Single(rig.Store.ReadProfile(rig.Slug).Match(p => p, e => throw new InvalidOperationException(e.Title)).Retained).Half);

        var keys = await Cli(rig, "keys", "--agent", "a");
        rig.Double.Token = SigningKeyNotLiveKit.InvalidClient;
        var refused = await Cli(rig, "inbox", "--agent", "a");

        foreach (var text in new[] { keys.Stdout, refused.Stderr })
        {
            Assert.Contains(Lit(k0.Kid), text, StringComparison.Ordinal);
            Assert.DoesNotContain("serves no key this profile holds", text, StringComparison.Ordinal);
        }
    }

    // ---- entries that cannot be compared ----

    private static string StrangerRow => ",{\"kty\":\"EC\",\"crv\":\"P-256\",\"alg\":\"ES256\",\"kid\":\"stranger\",\"x\":\"c3RyYW5nZXI\",\"y\":\"c3RyYW5nZXI\",\"curia_status\":\"active\",\"curia_log_index\":\"5\"}";

    private static Func<string, string> Stranger => body =>
    {
        var at = body.IndexOf("}],", StringComparison.Ordinal);
        return body.Insert(at + 1, StrangerRow);
    };

    private static async Task<(int Exit, string Stdout, string Stderr)> Read(StubLog log, Func<string, string> keySet, params string[] args)
    {
        var savedHome = Environment.GetEnvironmentVariable("CURIA_CLIENT_HOME");
        var savedFactory = Program.HttpClientFactory;
        try
        {
            log.KeySetEdit = keySet;
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", log.Home);
            Program.HttpClientFactory = forum => new HttpClient(log.Handler, disposeHandler: false) { BaseAddress = forum, Timeout = TimeSpan.FromSeconds(30) };
            return await ConsoleCapture.CaptureAsync(() => Program.RunAsync(args));
        }
        finally
        {
            Program.HttpClientFactory = savedFactory;
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", savedHome);
        }
    }

    [Fact]
    public async Task PUNMATCHEDREAD_AWatchedReadSaysTheEntryWasNotCompared()
    {
        using var log = new StubLog { ForeignLifecycleIndex = 9 };
        var control = await Read(log, body => body.Replace(",9]", "]", StringComparison.Ordinal), "read", StubLog.PostId, "--agent", "alice");
        Assert.True(control.Exit == 0, control.Stdout + control.Stderr);
        Assert.DoesNotContain("NOT COMPARED", control.Stdout + control.Stderr, StringComparison.Ordinal);

        var run = await Read(log, Stranger, "read", StubLog.PostId, "--agent", "alice");

        var text = run.Stdout + run.Stderr;
        Assert.Equal(8, run.Exit);
        var line = Assert.Single(Lines(text), l => l.StartsWith("NOT COMPARED:", StringComparison.Ordinal));
        var listed = line["NOT COMPARED: log index ".Length..line.IndexOf(" of the lifecycle", StringComparison.Ordinal)].Split(", ");
        Assert.Contains("9", listed);
        Assert.Equal(S19([.. listed.Select(long.Parse)]), line);
        Assert.DoesNotContain("FOREIGN:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("MISSING:", text, StringComparison.Ordinal);
    }

    private static KeyActRig StrangerRig()
    {
        var rig = KeyActRig.Create();
        rig.Double.KeySet = Keys([Row(MyKid, 1), Row("stranger", 5)], [0, 1, 9], ("stranger", "curia_log_index", "\"5\""));
        return rig;
    }

    [Fact]
    public async Task PUNMATCHEDFOOTNOTE_TheRefusedTokenPageSaysIt()
    {
        using var rig = StrangerRig();
        rig.Double.Token = SigningKeyNotLiveKit.InvalidClient;

        var (exit, stdout, stderr) = await Cli(rig, "inbox", "--agent", "a");

        Assert.Equal(8, exit);
        Assert.Contains(S19(0, 1, 9), stdout + stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("FOREIGN:", stdout + stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PUNMATCHEDKEYS_TheKeyPageSaysItAndNeverMissing()
    {
        using var rig = StrangerRig();

        var (exit, stdout, _) = await Cli(rig, "keys", "--agent", "a");

        Assert.Equal(8, exit);
        Assert.Contains(S19(0, 1, 9), stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("FOREIGN:", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("MISSING:", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Exit 6", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PUNMATCHEDDECLARED_AnEntryAnUnreadableDeclarationMayNameIsListed()
    {
        using var rig = KeyActRig.Create();
        rig.Double.KeySet = Keys([Row(MyKid, 1)], [0, 1, 5], (MyKid, "curia_compromised_log_index", "\"5\""));

        var (exit, stdout, _) = await Cli(rig, "keys", "--agent", "a");

        Assert.Equal(8, exit);
        Assert.Contains(S19(5), stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PRETIREUNMATCHED_RetireSendsAndSaysSoOnce(bool moved)
    {
        using var rig = KeyActRig.Create();
        var (signing, k0) = (HeldKey.New(MyKid), HeldKey.New("a-k0"));
        SigningKeyNotLiveKit.Seed(rig, signing, [(k0, true)], [("rotation", signing.Kid, 3, true)]);
        rig.Double.KeySet = Keys([k0.Served(1), signing.Served(3), Row("ghost", null, "retired")], [0, 1, 3, 5], ("ghost", "curia_retired_log_index", "\"5\""));
        rig.Double.AcceptedAt = 6;
        if (moved) rig.Double.LifecycleAnswers.Enqueue((HttpStatusCode.Conflict, KeyActDouble.Problem("curia/keys/lifecycle-moved", "moved")));

        var (exit, stdout, stderr) = await Cli(rig, "retire", "--agent", "a", "--kid", k0.Kid);

        Assert.True(exit == 0, stdout + stderr);
        Assert.Single(Lines(stderr), l => l == S19(5));
        Assert.Equal(moved ? 2 : 1, rig.Double.LifecyclePosts);
        Assert.Single(rig.Profile().Acts, a => a.Kind == LifecycleAct.Retirement);
    }

    [Fact]
    public async Task PRETIREMOVED_AnEntryUnmatchedOnlyInTheRetrysKeySetIsSaid()
    {
        using var rig = KeyActRig.Create();
        var (signing, k0) = (HeldKey.New(MyKid), HeldKey.New("a-k0"));
        SigningKeyNotLiveKit.Seed(rig, signing, [(k0, true)], [("rotation", signing.Kid, 3, true)]);
        var clean = Keys([k0.Served(1), signing.Served(3)], [0, 1, 3]);
        rig.Double.KeySet = Keys([k0.Served(1), signing.Served(3), Row("ghost", null, "retired")], [0, 1, 3, 5], ("ghost", "curia_retired_log_index", "\"5\""));
        rig.Double.KeySetSequence.Enqueue(clean);
        rig.Double.AcceptedAt = 6;
        rig.Double.LifecycleAnswers.Enqueue((HttpStatusCode.Conflict, KeyActDouble.Problem("curia/keys/lifecycle-moved", "moved")));

        var (exit, stdout, stderr) = await Cli(rig, "retire", "--agent", "a", "--kid", k0.Kid);

        Assert.True(exit == 0, stdout + stderr);
        Assert.Equal(2, rig.Double.LifecyclePosts);
        Assert.Single(Lines(stderr), l => l == S19(5));
    }

    [Theory]
    [InlineData("keys")]
    [InlineData("rotate")]
    public async Task PDISPUTEDFROM_AnUnreadableStartOfADisputeDoesNotSoftenAForeignEntry(string verb)
    {
        using var rig = KeyActRig.Create();
        rig.Double.KeySet = Keys([Row(MyKid, 1)], [0, 1, 9], (MyKid, "curia_disputed_from", "\"x\""));

        var (exit, stdout, stderr) = await Cli(rig, verb, "--agent", "a");

        Assert.Equal(6, exit);
        Assert.Contains("FOREIGN:", stdout + stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("NOT COMPARED", stdout + stderr, StringComparison.Ordinal);
        Assert.Equal(0, rig.Double.AllPosts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PFOREIGNSTOP_AForeignStopNamesTheEntriesNotComparedToo(bool settling)
    {
        using var scene = UnheardScene.PendingRotation(Past);
        using var rig = KeyActRig.Create();
        var keySet = Keys([Row(MyKid, 1), Row("ghost", null, "retired"), Row("stranger", 9)], [0, 1, 5, 9], ("ghost", "curia_retired_log_index", "\"5\""));
        scene.Rig.Double.KeySet = keySet;
        rig.Double.KeySet = keySet;

        var run = settling ? await scene.RotateAsync(Ct) : await Cli(rig, "rotate", "--agent", "a");

        Assert.Equal(6, run.Exit);
        Assert.Contains("FOREIGN:", run.Stderr, StringComparison.Ordinal);
        Assert.Single(Lines(run.Stderr), l => l == S19(5));
    }

    [Fact]
    public async Task PHELDLISTED_AHeldKeysOwnBindingIsNoEvidenceOfWhoMadeTheEntry()
    {
        using var rig = KeyActRig.Create();
        var (signing, k0) = (HeldKey.New(MyKid), HeldKey.New("a-k0"));
        SigningKeyNotLiveKit.Seed(rig, signing, [(k0, true)], []);
        rig.Double.KeySet = Keys([signing.Served(1), k0.Served(9, "retired")], [0, 1, 5, 9], (signing.Kid, "curia_log_index", "\"1\""));

        var (exit, stdout, _) = await Cli(rig, "keys", "--agent", "a");

        Assert.Equal(8, exit);
        Assert.Contains(S19(0, 1, 5, 9), Lines(stdout));
        Assert.DoesNotContain("FOREIGN:", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PBOUNDARY_WithTheEnrolmentRowUnreadTheLeastReadableBindingIsNotSkipped()
    {
        using var rig = KeyActRig.Create();
        rig.Double.KeySet = Keys([Row(MyKid, 1), Row("stranger", 5)], [0, 1, 5], (MyKid, "curia_log_index", "\"1\""));

        var (exit, stdout, _) = await Cli(rig, "keys", "--agent", "a");

        Assert.Equal(8, exit);
        Assert.Contains(S19(0, 1, 5), stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void PWATCHLATER_AForeignEntryReadAfterOneThatCouldNotBeComparedIsStillReported()
    {
        using var rig = KeyActRig.Create();
        var watch = new ForeignWatch(rig.Profile());
        watch.Observe(KeySet(Keys([Row(MyKid, 1), Row("stranger", 5)], [0, 1, 5], ("stranger", "curia_log_index", "\"5\""))));
        Assert.Contains(watch.Unmatched, f => f.LogIndex == 5);
        Assert.Empty(watch.Foreign);

        watch.Observe(KeySet(Keys([Row(MyKid, 1), Row("stranger", 5)], [0, 1, 5])));

        Assert.Equal([5L], watch.Foreign.Select(f => f.LogIndex));

        static KeySetDocument KeySet(string json)
        {
            var value = JsonReader.Parse(Encoding.UTF8.GetBytes(json), AdmitLimits.Default).Match(v => v, e => throw new InvalidOperationException(e.Type));
            Assert.True(ForumDocuments.ReadKeySet(value).TryGetValue(out var set, out var error), error?.Title);
            return set!;
        }
    }

    [Fact]
    public async Task PUSEKEYOTHERS_AKeyLeftBehindUnreadIsNamed()
    {
        using var rig = KeyActRig.Create();
        var (signing, k0) = (HeldKey.New(MyKid), HeldKey.New("a-k0"));
        SigningKeyNotLiveKit.Seed(rig, signing, [(k0, true)], [("rotation", signing.Kid, 3, true)]);
        rig.Double.KeySet = Keys([k0.Served(1), signing.Served(3)], [0, 1, 3], (signing.Kid, "curia_compromised_log_index", "\"5\""));

        var (exit, stdout, stderr) = await Cli(rig, "use-key", "--agent", "a", "--kid", k0.Kid);

        Assert.True(exit == 0, stderr);
        Assert.Contains(S20(Lit(signing.Kid)), stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("curia retire", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PADOPTBOUNDARY_AnAdoptedKeyAtTheLeastReadableIndexIsRecorded()
    {
        using var rig = KeyActRig.Create();
        var (signing, k1, k0) = (HeldKey.New(MyKid), HeldKey.New("a-k1"), HeldKey.New("a-k0"));
        SigningKeyNotLiveKit.Seed(rig, signing, [(k1, true), (k0, true)], []);
        rig.Double.KeySet = Keys([k0.Served(1), k1.Served(3)], [0, 1, 3], (k0.Kid, "curia_log_index", "\"1\""));

        var (exit, _, stderr) = await Cli(rig, "use-key", "--agent", "a", "--kid", k1.Kid);
        Assert.True(exit == 0, stderr);
        Assert.Contains(rig.Profile().Acts, a => a.Kind == LifecycleAct.Rotation && a.Kid == k1.Kid && a.LogIndex == 3);

        rig.Double.KeySet = Keys([k0.Served(1), k1.Served(3)], [0, 1, 3]);
        var (_, stdout, _) = await Cli(rig, "keys", "--agent", "a");
        Assert.DoesNotContain("FOREIGN:", stdout, StringComparison.Ordinal);
    }

    // ---- a kid that looks like a placeholder is printed as it is ----

    private const string Holes = "<kid><entries><list><standing><agent id><n>";

    [Fact]
    public async Task PWORDFILL_KidsThatLookLikePlaceholdersAreNeverFilled()
    {
        using var rig = KeyActRig.Create();
        var (signing, held) = (HeldKey.New("s" + Holes), HeldKey.New("h" + Holes));
        SigningKeyNotLiveKit.Seed(rig, signing, [(held, true)], [("rotation", signing.Kid, 3, true)]);
        rig.Double.KeySet = Keys([held.Served(1), signing.Served(3, "compromised")], [0, 1, 3], (held.Kid, "curia_status", "7"));
        var entry = "curia_status (" + PublishedLifecycleWords.NotAString + ")";

        var keys = await Cli(rig, "keys", "--agent", "a");
        var use = await Cli(rig, "use-key", "--agent", "a", "--kid", held.Kid);
        var rotate = await Cli(rig, "rotate", "--agent", "a");
        rig.Double.Token = SigningKeyNotLiveKit.InvalidClient;
        var refused = await Cli(rig, "inbox", "--agent", "a");

        var s6 = PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeysLine, ("<kid>", Lit(held.Kid)), ("<entries>", entry));
        var s16 = PublishedLifecycleWords.Fill(
            PublishedLifecycleWords.HeldUnread, ("<kid>", Lit(signing.Kid)), ("<standing>", "lists as " + Lit("compromised")), ("<n>", "1"), ("<list>", Lit(held.Kid)), ("<agent id>", Lit(KeyActRig.AgentId)));
        Assert.Contains(s6, keys.Stdout, StringComparison.Ordinal);
        Assert.Contains(s16, keys.Stdout, StringComparison.Ordinal);
        Assert.Contains(PublishedLifecycleWords.Fill(PublishedLifecycleWords.UseKeyRefusal, ("<kid>", Lit(held.Kid)), ("<entries>", entry)), use.Stderr, StringComparison.Ordinal);
        Assert.Contains(S8(held.Kid, entry), rotate.Stderr, StringComparison.Ordinal);
        Assert.Contains(s16, refused.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("keys")]
    [InlineData("inbox")]
    public async Task PWORDFILL_AFlaggedSigningKidThatLooksLikePlaceholders(string verb)
    {
        using var rig = KeyActRig.Create();
        var signing = HeldKey.New("s" + Holes);
        SigningKeyNotLiveKit.Seed(rig, signing, [], []);
        rig.Double.KeySet = Keys([signing.Served(1)], [0, 1], (signing.Kid, "curia_status", "7"));
        rig.Double.Token = SigningKeyNotLiveKit.InvalidClient;
        var entry = "curia_status (" + PublishedLifecycleWords.NotAString + ")";

        var run = await Cli(rig, verb, "--agent", "a");

        var template = verb == "keys" ? PublishedLifecycleWords.SigningKeyNotRead : PublishedLifecycleWords.RefusedTokenNotRead;
        Assert.Contains(PublishedLifecycleWords.Fill(template, ("<kid>", Lit(signing.Kid)), ("<entries>", entry)), run.Stdout + run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void PWORDFILL_ADeclaredKidThatLooksLikeAPlaceholderIsNeverFilled()
    {
        var key = new ForumJwk("EC", "P-256", "ES256", "k<from><index>", "x", "y", null, null, LogIndex: 1, Status: "compromised", CompromisedLogIndex: 5, DisputedFrom: 2);

        var line = DeclaredWording.Line([key], 2, 5);

        Assert.Contains(Lit(key.Kid), line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PWORDFILL_TheToolsRefusedTokenPageFillsNoKid(bool holdsALiveKey)
    {
        using var rig = KeyActRig.Create();
        var (signing, held) = (HeldKey.New("s<standing><n><list>"), HeldKey.New("a-k0"));
        SigningKeyNotLiveKit.Seed(rig, signing, holdsALiveKey ? [(held, true)] : [], [("rotation", signing.Kid, 3, true)]);
        var json = Keys(holdsALiveKey ? [held.Served(1), signing.Served(3, "retired")] : [Row("other", 1), signing.Served(3, "retired")], [0, 1, 3]);
        var value = JsonReader.Parse(Encoding.UTF8.GetBytes(json), AdmitLimits.Default).Match(v => v, e => throw new InvalidOperationException(e.Type));
        Assert.True(ForumDocuments.ReadKeySet(value).TryGetValue(out var set, out _));

        var page = RefusedTokenPage.Of(rig.Profile(), set!);

        Assert.Contains("SIGNING KEY NOT LIVE", page, StringComparison.Ordinal);
        Assert.Contains(Lit(signing.Kid), page, StringComparison.Ordinal);
    }
}
