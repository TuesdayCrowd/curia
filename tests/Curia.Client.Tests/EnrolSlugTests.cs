#pragma warning disable CA1416 // the signer stand-ins are POSIX scripts: the probes set Unix modes, as AgentHost does

using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.EnrolWords;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G146 (R11.169): a profile name is a plain name at <c>curia enrol</c>, and the profile store contains every name for every verb. EL1 and EL3 run the real command in process; EL4 is the store's own contract. EL2 and the
/// POSIX backslash row are controls (green on the base).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class EnrolSlugTests
{
    private const string A = "https://forum-a.test";
    private const string Id = "urn:curia:agent:s";

    public static TheoryData<string> NotPlain() =>
    [
        "../x", "../../x", "..", ".", "/g146-absolute-x", "a/b", "a\\b", ".hidden", "-x", string.Empty, "a b", "a\"b", "a\0b", new string('a', 65),
    ];

    [Theory]
    [MemberData(nameof(NotPlain))]
    public async Task EL1_ANameThatIsNotAPlainNameCreatesNothingAndSendsNothing(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);
        using var world = new EnrolWorld();
        var home = Path.Combine(world.Home, "home");
        var decoy = Path.Combine(world.Home, "x");
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(decoy);
        var before = EnrolWorld.Hash(world.Home);
        var marker = Path.Combine(Path.GetTempPath(), "g146-signer-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(world.Home, "signer.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\necho ran >> '" + marker + "'\nexit 1\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        before = EnrolWorld.Hash(world.Home);

        var (exit, stdout, stderr) = await world.RunInAsync(home, null, "enrol", "--agent", slug, "--agent-id", Id, "--forum", A, "--signer", script);

        // An empty --agent is the missing-flag usage error, which is the same exit and creates the same nothing; every other value is the span.
        Assert.Equal(1, exit);
        if (slug.Length > 0) Assert.Equal("error: " + PublishedEnrolmentWords.SlugNotAccepted, stderr.TrimEnd('\n'));
        Assert.Equal(string.Empty, stdout);
        Assert.Equal(before, EnrolWorld.Hash(world.Home));
        Assert.Empty(world.Seen);
        Assert.False(File.Exists(marker), "a signer process ran for a name that is refused");
        if (slug.Length > 3) Assert.DoesNotContain(slug, stdout + stderr, StringComparison.Ordinal);
    }

    /// <summary>A control (green on the base): the edge of the rule is a plain name, and <c>a..b</c> is one path component.</summary>
    [Theory]
    [InlineData("a..b")]
    [InlineData("a.b-c_d9")]
    public async Task EL2_APlainNameEnrols(string slug)
    {
        using var world = new EnrolWorld();

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", slug, "--agent-id", Id, "--forum", A);

        Assert.True(exit == 0, stderr);
        Assert.True(world.Store.Exists(slug));
    }

    [Fact]
    public async Task EL2b_ASixtyFourCharacterNameEnrols()
    {
        using var world = new EnrolWorld();
        var slug = "z" + new string('a', 63);

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", slug, "--agent-id", Id, "--forum", A);

        Assert.True(exit == 0, stderr);
    }

    [Theory]
    [InlineData("budget")]
    [InlineData("whoami")]
    [InlineData("read")]
    public async Task EL3_AReadingVerbNeverTouchesAProfileOutsideTheAgentsDirectory(string verb)
    {
        using var world = new EnrolWorld();

        // The CLI's home is <world>/agents, so the name ../x reaches <world>/agents/x: a profile a real Create made in another store root, which loads when the name is joined unchecked.
        var cli = Path.Combine(world.Home, "agents");
        Assert.True(new ProfileStore(world.Home).Create("x", "https://agents.example/x", "x-1", new Uri(A)).TryGetValue(out var planted, out var error), error?.Title);
        planted!.Dispose();
        var before = EnrolWorld.Hash(Path.Combine(cli, "x"));

        string[] args = verb == "read" ? ["read", "01READ0000000000000000000A", "--agent", "../x"] : [verb, "--agent", "../x"];
        var (exit, stdout, stderr) = await world.RunInAsync(cli, null, args);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("https://agents.example/x", stdout + stderr, StringComparison.Ordinal);
        Assert.Equal(before, EnrolWorld.Hash(Path.Combine(cli, "x")));
        Assert.Equal(0, world.RequestsAt(A));
        Assert.DoesNotContain(world.Seen, s => s.Authorization);
    }

    [Fact]
    public void EL4_TheStoreContainsEveryNameWhateverTheCaller()
    {
        var root = Directory.CreateTempSubdirectory("curia-g146-store-").FullName;
        try
        {
            var store = new ProfileStore(Path.Combine(root, "home"));
            var outside = new ProfileStore(root);
            Assert.True(outside.Create("x", "https://agents.example/x", "x-1", new Uri(A)).TryGetValue(out var other, out _));
            other!.Dispose();
            var before = EnrolWorld.Hash(root);

            Assert.False(store.Exists("../x"));
            Assert.False(store.Load("../x").IsOk);
            Assert.False(store.ReadProfile("../x").IsOk);
            Assert.False(store.Create("../y", "https://agents.example/y", "y-1", new Uri(A)).IsOk);
            Assert.Throws<ArgumentException>(() => store.DirectoryFor("../x"));
            Assert.Throws<ArgumentException>(() => store.DirectoryFor("/abs"));
            Assert.Equal(before, EnrolWorld.Hash(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A control (green on the base, named for the platform): a backslash is a separator on Windows only, so on POSIX a profile an older client made under such a name loads and is listed.</summary>
    [Fact]
    public void EL3b_ABackslashIsContainedOnPosixAndRefusedWhereItIsASeparator()
    {
        var root = Directory.CreateTempSubdirectory("curia-g146-store-").FullName;
        try
        {
            var store = new ProfileStore(root);
            var created = store.Create("back\\slash", "https://agents.example/b", "b-1", new Uri(A));

            if (Path.DirectorySeparatorChar == '\\')
            {
                Assert.False(created.IsOk);
                return;
            }

            Assert.True(created.TryGetValue(out var agent, out var error), error?.Title);
            agent!.Dispose();
            Assert.True(store.Exists("back\\slash"));
            Assert.True(store.Load("back\\slash").TryGetValue(out var loaded, out _));
            loaded!.Dispose();
            Assert.Contains("back\\slash", store.Slugs());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
