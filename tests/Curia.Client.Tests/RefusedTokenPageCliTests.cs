using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// MTF6 (errata G114, R11.141): <c>curia</c>'s footnote after a refused token is not changed by a byte. The lines it writes for a profile whose every key a declaration compromised (the cascade of the live run's shape
/// A) are pinned here to what the base printed, captured from the Release build of the base before the stage's first edit; the commands the surface has (<c>use-key</c>, <c>retire</c>) stay in the shared definitions
/// and are not in <c>curia-mcp</c>'s page. G75's and G111's own classes are unedited and run beside this one.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RefusedTokenPageCliTests
{
    private static ForumJwk Compromised(string kid, long logIndex) =>
        new("EC", "P-256", "ES256", kid, "x", "y", "2026-12-07T06:25:38.5187260+00:00", null, logIndex, "compromised", null, 16, 1);

    [Fact]
    public void R11_141_MTF6_TheCommandLineFootnoteIsWhatTheBasePrinted()
    {
        var profile = new AgentProfile("alice", "urn:curia:agent:alice", "alice-f8ea8ddc", "ES256", new Uri("http://forum.test"));
        var keySet = new KeySetDocument([Compromised("alice-37dea23e", 1), Compromised("alice-f8ea8ddc", 3)], [0, 1, 3, 16], [], ["rotation", "retirement", "compromise"]);
        var findings = LifecycleWatch.Compare(profile, keySet);
        var frame = new FrameBuilder();
        DeclaredWording.Append(frame, profile, keySet, [.. findings.Where(f => f.Declared)]);
        SigningKeyStanding.AppendLine(frame, profile, keySet, SigningKeyStanding.Read(profile, keySet)!);

        var BasePrinted =
            "COMPROMISE DECLARED: the Forum's operator declared keys \"alice-37dea23e\", \"alice-f8ea8ddc\" compromised from log index 1; the declaration is at log index 16.\n"
            + "A post signed under such a key from log index 1 up to the declaration is disputed: the Forum marks it, and the readers exit 9 on it (R6.57); a post before that index stands. The key set does not say why the keys were declared compromised, and this page does not.\n"
            + "The Forum's key set serves no live key for this identity.\n"
            + Curia.Tests.Shared.PublishedEndedIdentity.ThreeLines()
            + "SIGNING KEY NOT LIVE: this profile signs with key \"alice-f8ea8ddc\", which the Forum's key set lists as \"compromised\", and the Forum serves no key this profile holds. There is nothing in this profile to sign with: do not enrol again and do not retry. Report to the Forum's operator that agent \"urn:curia:agent:alice\" cannot get a token.\n";

        Assert.True(string.Equals(BasePrinted, frame.ToString(), StringComparison.Ordinal), $"Expected: {BasePrinted}  Actual: {frame}");
    }
}
