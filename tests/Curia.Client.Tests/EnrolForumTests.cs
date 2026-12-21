#pragma warning disable CA1416 // the signer stand-ins are POSIX scripts: the probes set Unix modes, as AgentHost does

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.EnrolWords;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G146 (R11.107 (rev. 2), R11.167): <c>curia enrol</c> continues the profile's own Forum, names the Forum before it sends, assumes no default, and accepts a Forum only as an origin. Each probe runs the real command in
/// process against <see cref="OriginForum"/> stand-ins, one per origin, and reads every sentence from the errata (<see cref="PublishedEnrolmentWords"/>). <b>Written before the code</b>: each is red on the base by its own
/// assertion (REDLINES.md); EF8 is a control and is green on the base.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class EnrolForumTests
{
    private const string A = "https://forum-a.test";
    private const string B = "https://forum-b.test";
    private const string Id = "urn:curia:agent:s";

    private static string Named(string span, string agentId, string origin, string? other = null) =>
        Fill(span, ("agent_id", Lit(agentId)), ("origin", Lit(origin)), ("other origin", Lit(other ?? string.Empty)));

    /// <summary>A leftover profile <c>s</c> made by the real <c>enrol</c> meeting the Forum's own closure at A (exit 4); A is opened after, so a continuation can enrol.</summary>
    private static async Task LeftoverAtAAsync(EnrolWorld world, string slug = "s", string? agentId = null)
    {
        world.Forum(A).Closed = true;
        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", slug, "--agent-id", agentId ?? Id, "--forum", A);
        Assert.True(exit == 4, $"the closed Forum refused with exit {exit}: {stderr}");
        Assert.True(ProfileEnrolment.NeverCompleted(world.Profile(slug)));
        world.Forum(A).Closed = false;
        world.Seen.Clear();
    }

    [Fact]
    public async Task EF1_NoFlagContinuesAtTheRecordedForum()
    {
        using var world = new EnrolWorld();
        await LeftoverAtAAsync(world);

        var (exit, stdout, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id);

        Assert.True(exit == 0, $"exit {exit}: {stderr}");
        // One nonce request and one enrolment request, both at A; the key-set read after a continuation (G116) is the base's own and is at A too.
        Assert.Equal(1, world.Seen.Count(s => s.Path == "/v1/enroll/nonce"));
        Assert.Equal(1, world.Seen.Count(s => s.Path == "/v1/agents"));
        Assert.All(world.Seen, s => Assert.Equal(A, s.Origin));
        Assert.False(ProfileEnrolment.NeverCompleted(world.Profile("s")));
        Assert.Contains(Named(PublishedEnrolmentWords.ForumNamedRecorded, Id, A), stdout, StringComparison.Ordinal);
        Assert.Contains(PublishedEnrolWords.Continuing, stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EF2_TheVariableDoesNotOverrideTheProfile()
    {
        using var world = new EnrolWorld();
        await LeftoverAtAAsync(world);

        var (exit, stdout, stderr) = await world.RunAsync(B, "enrol", "--agent", "s", "--agent-id", Id);

        Assert.True(exit == 0, $"exit {exit}: {stderr}");
        Assert.Equal(0, world.RequestsAt(B));
        Assert.Equal(1, world.Seen.Count(s => s.Path == "/v1/agents"));
        Assert.Contains(Named(PublishedEnrolmentWords.ForumNamedEnvironmentUnused, Id, A, B), stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://forum-a.test")]
    [InlineData("https://forum-a.test/")]
    [InlineData("HTTPS://FORUM-A.TEST:443/")]
    public async Task EF3_ATypedEqualForumContinuesWhateverTheSpellingAndIsStoredAsTheOrigin(string spelling)
    {
        using var world = new EnrolWorld();
        await LeftoverAtAAsync(world);

        var (exit, stdout, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", spelling);

        Assert.True(exit == 0, $"exit {exit}: {stderr}");
        Assert.Contains(Named(PublishedEnrolmentWords.ForumNamedTyped, Id, A), stdout, StringComparison.Ordinal);
        Assert.Contains("\"forum\":\"" + A + "/\"", world.IdentityText("s"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EF4_ATypedDifferentForumIsRefusedWithBothOriginsAndNothingSentOrChanged()
    {
        using var world = new EnrolWorld();
        await LeftoverAtAAsync(world);
        var before = EnrolWorld.Hash(world.Store.DirectoryFor("s"));

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", B);

        Assert.Equal(2, exit);
        Assert.Empty(world.Seen);
        Assert.Equal(before, EnrolWorld.Hash(world.Store.DirectoryFor("s")));
        Assert.Contains(Lit(A), stderr, StringComparison.Ordinal);
        Assert.Contains(Lit(B), stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EF5_TheForumIsNamedBeforeTheFirstRequest()
    {
        using var world = new EnrolWorld();

        var (exit, stdout, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A);

        Assert.True(exit == 0, $"exit {exit}: {stderr}");
        var named = Named(PublishedEnrolmentWords.ForumNamedTyped, Id, A);
        Assert.Contains(named, world.Seen[0].StdoutSoFar, StringComparison.Ordinal);
        Assert.Contains(named, stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EF6_AFirstRunWithOnlyTheVariableSaysItCameFromTheVariable()
    {
        using var world = new EnrolWorld();

        var (exit, stdout, stderr) = await world.RunAsync(A, "enrol", "--agent", "s", "--agent-id", Id);

        Assert.True(exit == 0, $"exit {exit}: {stderr}");
        var named = Named(PublishedEnrolmentWords.ForumNamedAmbient, Id, A);
        Assert.Contains(named, world.Seen[0].StdoutSoFar, StringComparison.Ordinal);
        Assert.Contains("\"forum\":\"" + A + "/\"", world.IdentityText("s"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EF7_AnAbsentAgentIdOrKidIsTheProfilesAndAnAbsentSignerIsStillRefused()
    {
        using var world = new EnrolWorld();
        const string typed = "https://agents.example/typed";
        await LeftoverAtAAsync(world, "t", typed);

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "t");
        Assert.True(exit == 0, $"an absent --agent-id and --forum are the profile's: exit {exit}: {stderr}");
        Assert.Equal(typed, world.Profile("t").AgentId);

        using var signer = TestSigner.Create("held-kid");
        world.Forum(A).Closed = true;
        var (held, _, heldError) = await world.RunAsync(null, "enrol", "--agent", "g", "--agent-id", "https://agents.example/g", "--forum", A, "--signer", signer.Command);
        Assert.True(held == 4, heldError);
        world.Forum(A).Closed = false;
        world.Seen.Clear();

        var (refused, _, refusal) = await world.RunAsync(null, "enrol", "--agent", "g", "--agent-id", "https://agents.example/g", "--forum", A);
        Assert.Equal(2, refused);
        Assert.Contains("cannot be applied to it", refusal, StringComparison.Ordinal);
        Assert.Empty(world.Seen);
    }

    /// <summary>A control (green on the base): a profile that records its enrolment is refused as the base refuses it, byte for byte, whatever Forum is typed, and a lost answer is continued.</summary>
    [Fact]
    public async Task EF8_TheControlsAreTheBases()
    {
        using var world = new EnrolWorld();
        var (first, _, firstError) = await world.RunAsync(null, "enrol", "--agent", "c", "--agent-id", Id, "--forum", A);
        Assert.True(first == 0, firstError);
        var before = EnrolWorld.Hash(world.Store.DirectoryFor("c"));
        world.Seen.Clear();

        var (plain, _, plainError) = await world.RunAsync(null, "enrol", "--agent", "c", "--agent-id", Id, "--forum", A);
        var (other, _, otherError) = await world.RunAsync(null, "enrol", "--agent", "c", "--agent-id", Id, "--forum", B);

        Assert.Equal(2, plain);
        Assert.Equal(2, other);
        Assert.Contains("keys are never overwritten", plainError, StringComparison.Ordinal);
        Assert.Equal(plainError, otherError);
        Assert.Empty(world.Seen);
        Assert.Equal(before, EnrolWorld.Hash(world.Store.DirectoryFor("c")));

        world.Forum(A).DropNextAnswer = true;
        var (lost, _, _) = await world.RunAsync(null, "enrol", "--agent", "l", "--agent-id", "urn:curia:agent:l", "--forum", A);
        Assert.NotEqual(0, lost);
        Assert.True(ProfileEnrolment.NeverCompleted(world.Profile("l")));
        var (again, stdout, againError) = await world.RunAsync(null, "enrol", "--agent", "l", "--agent-id", "urn:curia:agent:l", "--forum", A);
        Assert.True(again == 0, againError);
        Assert.Contains(PublishedEnrolWords.Continuing, stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EF10_AFailedSendOfATypedForumNamesItFirstAndLeavesTheProfileRecordingIt()
    {
        using var world = new EnrolWorld();
        const string Down = "https://forum-down.test";
        world.Forum(Down).Unreachable = true;

        var (exit, stdout, _) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", Down);

        Assert.Equal(8, exit);
        Assert.Contains(Named(PublishedEnrolmentWords.ForumNamedTyped, Id, Down), world.Seen[0].StdoutSoFar, StringComparison.Ordinal);
        Assert.Contains(Named(PublishedEnrolmentWords.ForumNamedTyped, Id, Down), stdout, StringComparison.Ordinal);
        Assert.Contains("\"forum\":\"" + Down + "/\"", world.IdentityText("s"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EF11_ABareFirstRunIsRefusedBeforeAnythingIsCreatedAndTheTemplateRunsOnceFilled()
    {
        using var world = new EnrolWorld();

        var (exit, stdout, stderr) = await world.RunAsync(null, "enrol", "--agent", "s");

        Assert.Equal(1, exit);
        Assert.Empty(world.Seen);
        Assert.Equal(string.Empty, world.Listing());
        Assert.Equal(string.Empty, stdout);
        Assert.Equal("error: " + Fill(PublishedEnrolmentWords.ForumUnnamed, ("usage template", UsageTemplate)), stderr.TrimEnd('\n'));
        Assert.DoesNotContain("http", stderr, StringComparison.Ordinal);

        // The one run of a template: the placeholders filled with a name and a Forum, as the page tells its reader to.
        var filled = UsageTemplate.Replace("<name>", "filled", StringComparison.Ordinal).Replace("<origin>", A, StringComparison.Ordinal).Split(' ');
        Assert.Equal("curia", filled[0]);
        var (ran, _, ranError) = await world.RunAsync(null, filled[1..]);
        Assert.True(ran == 0, ranError);
        Assert.Equal(A + "/", world.Profile("filled").Forum.ToString());
    }

    [Fact]
    public async Task EF11b_WhoamiWithNoAgentGivesTheTemplateAndRunsNothing()
    {
        using var world = new EnrolWorld();

        var (exit, _, stderr) = await world.RunAsync(null, "whoami");

        Assert.Equal(2, exit);
        Assert.Equal("error: " + Fill(PublishedEnrolmentWords.WhoamiNoAgent, ("usage template", UsageTemplate)), stderr.TrimEnd('\n'));
    }

    public static TheoryData<string, string> Refused() => new()
    {
        { "file:///x", "scheme" },
        { "ftp://host.invalid/", "scheme" },
        { "ftp://u:notasecret@host.invalid/p", "scheme" },
        { "https://user:notasecret@forum-a.test/", "credential" },
        { "https://user:notasecret@forum-a.test/p?q#f", "credential" },
        { "https://forum-a.test/prefix", "shape" },
        { "https://forum-a.test/?token=x", "shape" },
        { "https://forum-a.test/#f", "shape" },
        { "https://forum-a.test:99999/", "unreadable" },
        { "notasecret@@@", "unreadable" },
        { "http://forum.invalid/", "http" },
        { "http://x.localhost/", "http" },
        { "http://localhost./", "http" },
        { "http://127.example/", "http" },
        { "http://[::ffff:127.0.0.1]/", "http" },
        { "http://0.0.0.0/", "http" },
        { "http://127.0.0.1./", "http" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task EF12_AForumIsAcceptedOnlyAsAnOriginAndTheValueIsNeverPrinted(string value, string cause)
    {
        await RefusedOnceAsync(value, cause, viaVariable: false);
        await RefusedOnceAsync(value, cause, viaVariable: true);
    }

    private static async Task RefusedOnceAsync(string value, string cause, bool viaVariable)
    {
        using var world = new EnrolWorld();
        {
            var (exit, stdout, stderr) = viaVariable
                ? await world.RunAsync(value, "enrol", "--agent", "s", "--agent-id", Id)
                : await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", value);

            var flag = viaVariable ? "CURIA_FORUM" : "--forum";
            var expected = "error: " + Fill(PublishedEnrolmentWords.ForumNotAccepted(cause), ("flag", flag)) + " " + PublishedEnrolmentWords.NothingCreated;
            Assert.True(exit == 1, $"{value} ({flag}): exit {exit}: {stderr}");
            Assert.Equal(expected, stderr.TrimEnd('\n'));
            Assert.Equal(string.Empty, stdout);
            Assert.Empty(world.Seen);
            Assert.Equal(string.Empty, world.Listing());
            Assert.DoesNotContain(value, stdout + stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("notasecret", stdout + stderr, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("http://localhost", "http://localhost")]
    [InlineData("http://127.0.0.1", "http://127.0.0.1")]
    [InlineData("http://127.255.255.254", "http://127.255.255.254")]
    [InlineData("http://[::1]", "http://[::1]")]
    [InlineData("http://127.1", "http://127.0.0.1")]
    [InlineData("http://2130706433", "http://127.0.0.1")]
    [InlineData("http://0x7f.0.0.1", "http://127.0.0.1")]
    [InlineData("HTTPS://FORUM-C.TEST:443/", "https://forum-c.test")]
    public async Task EF12b_ALoopbackHttpOrAnHttpsSpellingIsAcceptedAndStoredAsItsOrigin(string typed, string origin)
    {
        using var world = new EnrolWorld();

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", typed);

        Assert.True(exit == 0, $"{typed}: exit {exit}: {stderr}");
        Assert.All(world.Seen, s => Assert.Equal(origin, s.Origin));
        Assert.Contains("\"forum\":\"" + origin + "/\"", world.IdentityText("s"), StringComparison.Ordinal);
        Assert.Equal(origin + "/", Regex.Match(world.IdentityText("s"), "\"forum\":\"([^\"]*)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value);
    }

    /// <summary>A legacy control (a state no path of this client now produces): the profile file records user-info, a path, a query and a fragment. It is continued, read as its origin, and stores the origin: the secret is in no file of the home.</summary>
    [Fact]
    public async Task EF12c_AProfileThatRecordsAnythingButAnOriginIsReadAsItsOriginAndRewrittenAsOne()
    {
        using var world = new EnrolWorld();
        await LeftoverAtAAsync(world, "legacy");
        var path = Path.Combine(world.Store.DirectoryFor("legacy"), "identity.json");
        var damaged = (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Replace("\"forum\":\"" + A + "/\"", "\"forum\":\"https://user:notasecret@forum-a.test/p?q#f\"", StringComparison.Ordinal);
        Assert.Contains("notasecret", damaged, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, damaged, TestContext.Current.CancellationToken);

        var (exit, stdout, stderr) = await world.RunAsync(null, "enrol", "--agent", "legacy", "--agent-id", Id);

        Assert.True(exit == 0, $"exit {exit}: {stderr}");
        Assert.All(world.Seen, s => Assert.Equal(A, s.Origin));
        Assert.Contains("\"forum\":\"" + A + "/\"", world.IdentityText("legacy"), StringComparison.Ordinal);
        Assert.DoesNotContain("notasecret", stdout + stderr, StringComparison.Ordinal);
        foreach (var file in Directory.EnumerateFiles(world.Home, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("notasecret", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EF12d_WhoamiOfACompletedProfileThatRecordsACredentialSaysSoAndEditsNothing()
    {
        using var world = new EnrolWorld();
        var (made, _, madeError) = await world.RunAsync(null, "enrol", "--agent", "cred", "--agent-id", Id, "--forum", A);
        Assert.True(made == 0, madeError);
        var path = Path.Combine(world.Store.DirectoryFor("cred"), "identity.json");
        var damaged = (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Replace("\"forum\":\"" + A + "/\"", "\"forum\":\"https://user:notasecret@forum-a.test/\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, damaged, TestContext.Current.CancellationToken);

        var (exit, stdout, stderr) = await world.RunAsync(null, "whoami", "--agent", "cred");

        Assert.True(exit == 0, stderr);
        Assert.Contains(Fill(PublishedEnrolmentWords.ProfileCredential, ("profile file", Lit("agents/cred/identity.json"))), stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("notasecret", stdout + stderr, StringComparison.Ordinal);
        Assert.Equal(damaged, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EF12e_AnUnacceptableVariableIsNotReadForAProfileThatExistsAndIsNeverPrinted()
    {
        using var world = new EnrolWorld();
        await LeftoverAtAAsync(world);

        var (exit, stdout, stderr) = await world.RunAsync("https://user:notasecret@forum-b.test/", "enrol", "--agent", "s", "--agent-id", Id);

        Assert.True(exit == 0, $"exit {exit}: {stderr}");
        Assert.Contains(Named(PublishedEnrolmentWords.ForumNamedRecorded, Id, A), stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("environment", stdout.Replace("CURIA_FORUM names", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("notasecret", stdout + stderr, StringComparison.Ordinal);
        Assert.Equal(0, world.RequestsAt(B));
    }

    [Fact]
    public async Task EF13_AnUnreadableProfileIsNotSaidToBeEnrolledAndNoSignerIsRun()
    {
        using var world = new EnrolWorld();
        await LeftoverAtAAsync(world);
        var path = Path.Combine(world.Store.DirectoryFor("s"), "identity.json");
        await File.WriteAllTextAsync(path, "{", TestContext.Current.CancellationToken);
        Assert.False(world.Store.ReadProfile("s").TryGetValue(out _, out var parseError));

        var marker = Path.Combine(world.Home, "signer-ran");
        var script = Path.Combine(world.Home, "signer.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\necho ran >> '" + marker + "'\nexit 1\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A, "--signer", script);

        Assert.Equal(2, exit);
        var expected = "error: " + Fill(PublishedEnrolmentWords.ProfileUnreadable, ("slug", Lit("s")), ("parser type", Lit(parseError!.Detail ?? string.Empty)), ("profile file", Lit("agents/s/identity.json")));
        Assert.Equal(expected, stderr.TrimEnd('\n'));
        Assert.DoesNotContain("keys are never overwritten", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "the signer's command was run for a name that is refused");
        Assert.Empty(world.Seen);
    }

    /// <summary>
    /// EF15 (gate F1, security read 2): a profile that records <b>no completed enrolment</b> and a non-loopback <c>http</c> Forum is not continued: the key and the proof would cross the network unprotected, as they would for a typed or ambient one. Refused with
    /// <c>Recorded http</c>, exit 1, whether <c>--forum</c> is typed (any value) or not, before a signer is asked and before anything is sent or changed. The controls: a recorded loopback <c>http</c> Forum and a recorded <c>https</c> one continue.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("https://forum-a.test")]
    [InlineData("https://forum-b.test")]
    public async Task EF15_ARecordedNonLoopbackHttpForumIsNotContinued(string? typed)
    {
        using var world = new EnrolWorld();
        const string Recorded = "http://forum-a.test";
        Assert.True(world.Store.Create("s", Id, "s-kid", new Uri(Recorded)).TryGetValue(out var created, out var createError), createError?.Type);
        created!.Dispose();
        var marker = Path.Combine(world.Home, "signer-ran");
        var script = Path.Combine(world.Home, "signer.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\necho ran >> '" + marker + "'\nexit 1\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var before = EnrolWorld.Hash(world.Home);

        string[] flags = typed is null ? ["--signer", script] : ["--forum", typed, "--signer", script];
        var (exit, stdout, stderr) = await world.RunAsync(null, ["enrol", "--agent", "s", "--agent-id", Id, .. flags]);

        Assert.True(exit == 1, $"exit {exit}: {stdout}{stderr}");
        Assert.Contains("error: " + Fill(PublishedEnrolmentWords.RecordedHttp, ("recorded origin", Lit(Recorded))), stderr, StringComparison.Ordinal);
        Assert.Empty(world.Seen);
        Assert.Equal(before, EnrolWorld.Hash(world.Home));
        Assert.False(File.Exists(marker), "the signer's command was run for a profile that is refused");
    }

    [Fact]
    public async Task EF15b_ARecordedForumByHttpToThisMachineOrByHttpsIsContinued()
    {
        using var world = new EnrolWorld();
        foreach (var (slug, recorded) in new[] { ("loop", "http://127.0.0.1:5999"), ("tls", A) })
        {
            Assert.True(world.Store.Create(slug, "urn:curia:agent:" + slug, slug + "-kid", new Uri(recorded)).TryGetValue(out var created, out var createError), createError?.Type);
            created!.Dispose();

            var (exit, stdout, stderr) = await world.RunAsync(null, "enrol", "--agent", slug, "--agent-id", "urn:curia:agent:" + slug);

            Assert.True(exit == 0, $"{recorded}: exit {exit}: {stdout}{stderr}");
            Assert.DoesNotContain("by http to another machine", stderr, StringComparison.Ordinal);
            Assert.Contains(world.Seen, s => s.Origin == recorded);
        }
    }

    [Fact]
    public async Task EF14_TheStubsReceiptIsInTheForumsSpelling()
    {
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{6}\+00:00$", OriginForum.RecordedEnrolledAt);
        using var world = new EnrolWorld();

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A);

        Assert.True(exit == 0, stderr);
        Assert.Equal(OriginForum.RecordedEnrolledAt, world.Profile("s").EnrolledAt);
    }
}
