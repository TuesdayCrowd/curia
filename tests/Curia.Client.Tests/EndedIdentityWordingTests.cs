using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// END3 to END5 (errata G116, R10.116 words, R11.143): the words an all-ended identity's pages say, read from the errata at test time, once from <c>EndedIdentityWording</c>, for no key set that lists a live key
/// or states no status. END4 is the literal fence: the old silence and the unbuilt recovery are named nowhere.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class EndedIdentityWordingTests
{
    private static ForumJwk Key(string kid, string? status, long index) =>
        new("EC", "P-256", "ES256", kid, "x", "y", "2026-12-07T06:25:38.5187260+00:00", null, index, status, null, status == "compromised" ? 16 : null, status == "compromised" ? 1 : null);

    private static AgentProfile Profile() => new("alice", "urn:curia:agent:alice", "alice-f8ea8ddc", "ES256", new Uri("http://forum.test"));

    private static KeySetDocument KeySet(params ForumJwk[] keys) => new([.. keys], [0, 1, 3, 16], [], ["rotation", "retirement", "compromise"]);

    private static string Declared(KeySetDocument keySet)
    {
        var profile = Profile();
        var frame = new FrameBuilder();
        DeclaredWording.Append(frame, profile, keySet, [.. LifecycleWatch.Compare(profile, keySet).Where(f => f.Declared)]);
        return frame.ToString();
    }

    [Fact]
    public void R10_116_END3a_AnAllEndedIdentitysPageSaysTheThreeSentencesAfterNoLiveKeyInOrder()
    {
        var page = Declared(KeySet(Key("alice-37dea23e", "compromised", 1), Key("alice-f8ea8ddc", "compromised", 3)));

        Assert.Contains(DeclaredWording.NoLiveKey + "\n" + PublishedEndedIdentity.ThreeLines(), page.Replace("\r", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void R10_116_END3b_AProfileWithALiveKeySeesNoneOfIt()
    {
        var page = Declared(KeySet(Key("alice-37dea23e", "compromised", 1), Key("alice-f8ea8ddc", "active", 3)));

        Assert.DoesNotContain(PublishedEndedIdentity.Terminal(), page, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedEndedIdentity.Successor(), page, StringComparison.Ordinal);
    }

    [Fact]
    public void R10_116_END3c_AKeySetThatStatesNoStatusIsNotReadAsEnded()
    {
        Assert.False(EndedIdentityWording.Applies(KeySet(Key("alice-37dea23e", null, 1))));
        Assert.False(EndedIdentityWording.Applies(KeySet()));
    }

    [Fact]
    public void R10_116_END3d_TheMcpRefusedTokenPageSaysItAndTheOldClosingIsGone()
    {
        var page = RefusedTokenPage.Of(Profile(), KeySet(Key("alice-37dea23e", "compromised", 1), Key("alice-f8ea8ddc", "compromised", 3)))!;

        Assert.Contains(PublishedEndedIdentity.ThreeLines(), page.Replace("\r", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("how an identity is recovered", page, StringComparison.Ordinal);
    }

    [Fact]
    public void R10_116_END5_TheSuccessorSentenceSaysT0AndNothingCarriesOverAndHonoursNoLink()
    {
        var successor = PublishedEndedIdentity.Successor();

        Assert.Contains("T0", successor, StringComparison.Ordinal);
        Assert.Contains("carries over from this one", successor, StringComparison.Ordinal);
        Assert.Contains("does not check", successor, StringComparison.Ordinal);
        Assert.DoesNotContain("honour", successor, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] Roots = ["src", "tests", "docs/runbooks"];

    [Fact]
    public void R10_116_END4_NoSourceTestRunbookOrReadmeKeepsTheOldSilenceOrTheUnbuiltRecovery()
    {
        var root = PublishedKeyPagesWords.Root();
        string[] banned = ["how an identity is recovered", "recovery on its owner's", "recovery on its owner" + "'s re-authorization"];
        var files = Roots.SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*", SearchOption.AllDirectories))
            .Where(f => !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal) && !f.EndsWith("EndedIdentityWordingTests.cs", StringComparison.Ordinal))
            .Append(Path.Combine(root, "README.md")).ToList();
        var hits = files.Where(f => banned.Any(b => File.ReadAllText(f).Contains(b, StringComparison.Ordinal))).Select(f => Path.GetRelativePath(root, f)).ToList();

        Assert.True(hits.Count == 0, "the old wording remains in: " + string.Join(", ", hits));
    }
}
