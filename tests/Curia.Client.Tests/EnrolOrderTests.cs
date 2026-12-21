#pragma warning disable CA1416 // the signer stand-ins are POSIX scripts: the probes set Unix modes, as AgentHost does

using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.EnrolWords;

namespace Curia.Client.Tests;

/// <summary>EO1 (errata G146, R11.107 (rev. 2)): the order of the checks of <c>curia enrol</c>, recorded by the seams: a request log, a signer's marker and the home's tree. Every refusal at steps 1 to 8 leaves all three untouched.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class EnrolOrderTests
{
    private const string A = "https://forum-a.test";
    private const string Id = "urn:curia:agent:s";
    private const string Secret = "https://u:notasecret@forum-b.test/";

    private static async Task<(string Script, string Marker)> SignerAsync(EnrolWorld world)
    {
        var marker = Path.Combine(Path.GetTempPath(), "g146-order-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(Path.GetTempPath(), "g146-order-" + Guid.NewGuid().ToString("N") + ".sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\necho ran >> '" + marker + "'\nexit 1\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return (script, marker);
    }

    [Fact]
    public async Task EO1_EveryRefusalBeforeTheFirstRequestLeavesTheHomeTheForumAndTheSignerUntouched()
    {
        using var world = new EnrolWorld();
        var (script, marker) = await SignerAsync(world);

        // Setup, by real paths: an unreadable profile u (made by a real enrol that met the Forum's closure, then damaged) and a completed one c.
        world.Forum(A).Closed = true;
        Assert.Equal(4, (await world.RunAsync(null, "enrol", "--agent", "u", "--agent-id", Id, "--forum", A)).Exit);
        world.Forum(A).Closed = false;
        await File.WriteAllTextAsync(Path.Combine(world.Store.DirectoryFor("u"), "identity.json"), "{", TestContext.Current.CancellationToken);
        Assert.Equal(0, (await world.RunAsync(null, "enrol", "--agent", "c", "--agent-id", Id, "--forum", A)).Exit);
        world.Seen.Clear();
        var before = EnrolWorld.Hash(world.Home);

        (string Name, string? Ambient, string[] Args, int Exit, string Expect)[] rows =
        [
            ("1 unknown flag before the slug and the Forum", null, ["enrol", "--bogus", "x", "--agent", "../x", "--forum", Secret], 1, "unknown flag \"--bogus\""),
            ("2 signer with kid before the slug", null, ["enrol", "--signer", script, "--kid", "k", "--agent", "../x"], 1, "names its own kid"),
            ("3 no agent before the Forum", null, ["enrol", "--forum", Secret], 1, "--agent <local-name> is required"),
            ("4 slug before the Forum", null, ["enrol", "--agent", "../x", "--forum", Secret], 1, PublishedEnrolmentWords.SlugNotAccepted),
            ("5 typed Forum before the profile read", null, ["enrol", "--agent", "u", "--forum", Secret], 1, "carries a user name or password"),
            ("6 profile read before the first run's Forum", null, ["enrol", "--agent", "u", "--agent-id", Id, "--signer", script], 2, "cannot be read"),
            ("7 an unacceptable variable for a first run", Secret, ["enrol", "--agent", "fresh", "--signer", script], 1, "carries a user name or password"),
            ("7b a first run with no Forum at all", null, ["enrol", "--agent", "fresh", "--signer", script], 1, "no Forum is named"),
            ("8 the existence test before the signer is described", null, ["enrol", "--agent", "c", "--agent-id", Id, "--forum", A, "--signer", script], 2, "keys are never overwritten"),
        ];

        foreach (var (name, ambient, args, exit, expect) in rows)
        {
            var (got, stdout, stderr) = await world.RunAsync(ambient, args);
            Assert.True(got == exit, $"{name}: exit {got}: {stderr}");
            Assert.True((stdout + stderr).Contains(expect, StringComparison.Ordinal), $"{name}: {stderr}");
            Assert.DoesNotContain("notasecret", stdout + stderr, StringComparison.Ordinal);
            Assert.True(world.Seen.Count == 0, $"{name}: {world.Seen.Count} request(s)");
            Assert.True(!File.Exists(marker), $"{name}: the signer ran");
            Assert.True(before == EnrolWorld.Hash(world.Home), $"{name}: the home changed");
        }
    }
}
