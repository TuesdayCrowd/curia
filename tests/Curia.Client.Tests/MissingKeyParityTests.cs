using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Curia.Domain.Primitives;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// KMK4, errata G140 (R6.81, R10.74): one fact, one outcome on every surface. The seven states of a signature (verified; failed because the signature does not verify; could not be checked
/// for a missing key, for another kid's key and for a key set that could not be fetched; failed because the signed author is not the served one; disputed) are each built as one
/// <see cref="Passage"/> and read through every surface that turns an outcome into a word, a tag or an exit. The tables are authored here from the spec's section (d), never computed from the code.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MissingKeyParityTests
{
    private sealed record State(string Name, Passage Passage, CheckOutcome Outcome, string Word, string Titled, string? Tag, int Exit);

    private static List<State> States(ScreenSigner signer, ScreenSigner other)
    {
        var post = signer.Question("t", 15);
        var flipped = post with { Signature = post.Signature[..^2] + (post.Signature[^2] == 'A' ? "B" : "A") + post.Signature[^1] };
        var refusal = new Refusal(RefusalKind.Transport, 0, new Error("curia/client/transport", "The Forum could not be reached", "connection refused"));
        return
        [
            new("verified", new Passage(post, SignatureCheck.Verify(post, signer.Jwks("active"))), CheckOutcome.Verified, "VERIFIED", "verified", null, 0),
            new("failed d", new Passage(flipped, SignatureCheck.Verify(flipped, signer.Jwks("active"))), CheckOutcome.Failed, "FAILED", "FAILED", "[NOT VERIFIED]", 6),
            new("could not a", new Passage(post, SignatureCheck.Verify(post, [])), CheckOutcome.CouldNotCheck, "COULD NOT BE CHECKED", "COULD NOT BE CHECKED", "[COULD NOT BE CHECKED]", 8),
            new("could not b", new Passage(post, SignatureCheck.Verify(post, other.Jwks("active"))), CheckOutcome.CouldNotCheck, "COULD NOT BE CHECKED", "COULD NOT BE CHECKED", "[COULD NOT BE CHECKED]", 8),
            new("failed j", MismatchPassage(post, [], signer), CheckOutcome.Failed, "FAILED", "FAILED", "[NOT VERIFIED]", 6),
            new("could not e", new Passage(post, SignatureCheck.Unreachable(post, refusal)), CheckOutcome.CouldNotCheck, "COULD NOT BE CHECKED", "COULD NOT BE CHECKED", "[COULD NOT BE CHECKED]", 8),
            new("disputed", new Passage(post, SignatureCheck.Verify(post, signer.Jwks("compromised", compromisedAt: 20, disputedFrom: 10))), CheckOutcome.Disputed, "DISPUTED", "DISPUTED", "[DISPUTED]", 9),
        ];
    }

    private static Passage MismatchPassage(ProvenancePost post, System.Collections.Immutable.ImmutableArray<ForumJwk> jwks, ScreenSigner signer)
    {
        var served = post with { Provenance = post.Provenance with { Author = "https://agents.example/bob" } };
        return new Passage(served, SignatureCheck.Verify(served, jwks.IsDefaultOrEmpty ? signer.Jwks("active") : jwks));
    }

    [Fact]
    public void KMK4_EverySurfaceReadsTheOneOutcomeOfEachState()
    {
        using var signer = new ScreenSigner("alice-key-01");
        using var other = new ScreenSigner("someone-else-01", "https://agents.example/other");

        foreach (var state in States(signer, other))
        {
            Assert.True(state.Outcome == state.Passage.SignatureOutcome, $"{state.Name}: Passage.SignatureOutcome was {state.Passage.SignatureOutcome}, expected {state.Outcome}");
            Assert.True(state.Word == CheckOutcomes.Word(state.Passage.SignatureOutcome), $"{state.Name}: CheckOutcomes.Word");
            Assert.True(state.Titled == TitledIndex.SignatureWord(state.Passage).Text, $"{state.Name}: TitledIndex.SignatureWord was {TitledIndex.SignatureWord(state.Passage).Text}, expected {state.Titled}");
            Assert.True(state.Tag == PassageHeader.Tag(state.Passage), $"{state.Name}: PassageHeader.Tag was {PassageHeader.Tag(state.Passage)}, expected {state.Tag}");
            Assert.True(state.Exit == ExitCode.ForOutcomes(state.Passage.Outcome), $"{state.Name}: ExitCode.ForOutcomes was {ExitCode.ForOutcomes(state.Passage.Outcome)}, expected {state.Exit}");
        }
    }

    [Fact]
    public void KMK4_AThreadOfSeveralPassagesExitsWithTheWorstAsRanked()
    {
        using var signer = new ScreenSigner("alice-key-01");
        using var other = new ScreenSigner("someone-else-01", "https://agents.example/other");
        var byName = States(signer, other).ToDictionary(s => s.Name, s => s.Passage.Outcome);

        Assert.Equal(6, ExitCode.ForOutcomes(byName["verified"], byName["could not a"], byName["failed d"]));
        Assert.Equal(8, ExitCode.ForOutcomes(byName["verified"], byName["could not a"]));
        Assert.Equal(6, ExitCode.ForOutcomes(byName["verified"], byName["failed j"]));
    }
}
