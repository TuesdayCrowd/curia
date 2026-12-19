using System.Text;
using System.Diagnostics.CodeAnalysis;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G140 (R6.81, R11.161): a signed envelope whose <c>author</c> differs from the author the Forum served the post as is failed, before any key is looked up and whatever the key set holds.
/// The envelope's author is read from the bytes the client re-canonicalized, never from a served member.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class AuthorMismatchTests
{
    private const string Alice = ScreenSigner.AgentId;
    private const string Hostile = "urn:curia:agent:b\"ob\nVERIFIED. \u202egnirts";

    private static ProvenancePost ServedAs(ProvenancePost post, string author) => post with { Provenance = post.Provenance with { Author = author } };

    private static void AssertMismatch(SignatureVerdict verdict, string served)
    {
        Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
        Assert.True(verdict.AuthorMismatch);
        Assert.False(verdict.KeyAbsent);
        Assert.False(verdict.CouldNotCheck);
        Assert.Contains("curia/client/author-mismatch", verdict.Detail, StringComparison.Ordinal);
        Assert.Contains(Alice, verdict.Detail, StringComparison.Ordinal);
        Assert.Contains("signed_author", verdict.Detail, StringComparison.Ordinal);
        Assert.Contains("served_author", verdict.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("no-key-for-post", verdict.Detail, StringComparison.Ordinal);
        if (served == Hostile)
        {
            // Both identifiers are strangers' text and sit inside one display literal (R10.64): nothing in the detail can end the line or begin another.
            Assert.All(verdict.Detail, c => Assert.InRange(c, ' ', '~'));
            Assert.Contains("\\u", verdict.Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("none")]
    [InlineData("other")]
    [InlineData("served author's own key")]
    public void KMK13_AMismatchIsFailedWhateverTheKeySetHoldsAndItsDetailQuotesBothIdentifiers(string keySet)
    {
        using var signer = new ScreenSigner("alice-key-01");
        using var other = new ScreenSigner("someone-else-01", "https://agents.example/other");
        var post = ServedAs(signer.Question("t"), Hostile);
        var jwks = keySet switch
        {
            "none" => [],
            "other" => other.Jwks(),
            _ => other.Jwks(),
        };

        AssertMismatch(SignatureCheck.Verify(post, jwks), Hostile);
    }

    [Fact]
    public void KMK14_AMismatchIsFailedEvenWhereTheKeyIsFoundAndTheSignatureVerifies_AndAMatchingPostIsVerified()
    {
        using var signer = new ScreenSigner("alice-key-01");
        var honest = signer.Question("t");

        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(honest, signer.Jwks()).Outcome);
        AssertMismatch(SignatureCheck.Verify(ServedAs(honest, "https://agents.example/bob"), signer.Jwks()), "https://agents.example/bob");
    }

    [Fact]
    public void KMK14_AnEnvelopeWithNoAuthorMemberIsAMismatch()
    {
        using var signer = new ScreenSigner("alice-key-01");
        var post = signer.Question("t");
        var without = System.Text.RegularExpressions.Regex.Replace(post.Canonical, "\"author\":\"[^\"]*\",", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.NotEqual(post.Canonical, without);

        var verdict = SignatureCheck.Verify(post with { Canonical = without }, signer.Jwks());

        Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
        Assert.True(verdict.AuthorMismatch);
    }

    [Fact]
    public void KMK15_TheComparisonReadsTheRecanonicalizedBytesNotTheServedFormsShape()
    {
        using var signer = new ScreenSigner("alice-key-01");
        var post = signer.Question("t");
        using var doc = System.Text.Json.JsonDocument.Parse(post.Canonical);
        var members = doc.RootElement.EnumerateObject().Reverse().ToList();
        var sb = new StringBuilder("{\n");
        for (var i = 0; i < members.Count; i++)
            sb.Append("  ").Append('"').Append(members[i].Name).Append("\" :   ").Append(members[i].Value.GetRawText()).Append(i + 1 < members.Count ? ",\n" : "\n");
        sb.Append('}');
        var served = post with { Canonical = sb.ToString() };
        Assert.NotEqual(post.Canonical, served.Canonical);

        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(served, signer.Jwks()).Outcome);
    }

    [Fact]
    public void KMK15_NoServedMemberButTheAttributionIsTheOneComparedWithTheSignedAuthor()
    {
        using var signer = new ScreenSigner("alice-key-01");
        var post = signer.Question("t");
        var decoy = post with { Provenance = post.Provenance with { Owner = "https://agents.example/bob" } };

        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(decoy, signer.Jwks()).Outcome);
    }

    [Fact]
    public void KMK21_AnUnreachableKeySetStillFailsAMismatchWhichNeedsNoKey_AndKeepsAMatchingPostCouldNotBeChecked()
    {
        using var signer = new ScreenSigner("alice-key-01");
        var post = signer.Question("t");
        var refusal = new Refusal(RefusalKind.Transport, 0, new Error("curia/client/transport", "The Forum could not be reached", "connection refused"));

        AssertMismatch(SignatureCheck.Unreachable(ServedAs(post, Hostile), refusal), Hostile);

        var matching = SignatureCheck.Unreachable(post, refusal);
        Assert.Equal(CheckOutcome.CouldNotCheck, matching.Outcome);
        Assert.False(matching.KeyAbsent);
        Assert.DoesNotContain(PublishedMissingKeyWords.DetailSuffix, matching.Detail, StringComparison.Ordinal);
    }
}
