using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G140 (R6.81, R10.133), the signature check's half: a key set that names no key with the post's <c>kid</c> is could not be checked, with the cause set and the
/// retry words in its detail; a key the set names and cannot use, or whose window excludes the post, or that does not verify, stays failed. Posts are signed by a key the test
/// generates and the key sets are authored here; the expected words are the errata's spans, read by <see cref="PublishedMissingKeyWords"/>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MissingKeyOutcomeTests
{
    private const string Kid = "alice-key-01";

    private static string Suffix => PublishedMissingKeyWords.DetailSuffix;

    private static ForumJwk Held(ScreenSigner signer) => signer.Jwks().Single();

    private static string NoKeyDetail(SignatureVerdict verdict, string kid)
    {
        Assert.Contains("curia/client/no-key-for-post", verdict.Detail, StringComparison.Ordinal);
        Assert.Contains(Check.Quote("kid=" + kid), verdict.Detail, StringComparison.Ordinal);
        return verdict.Detail;
    }

    [Fact]
    public void KMK1_AKeySetWithNoKeysIsCouldNotBeCheckedAndSaysARetryWillNotHelp()
    {
        using var signer = new ScreenSigner(Kid);
        var verdict = SignatureCheck.Verify(signer.Question("t"), []);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.True(verdict.CouldNotCheck);
        Assert.True(verdict.KeyAbsent);
        Assert.False(verdict.AuthorMismatch);
        Assert.EndsWith(Suffix, NoKeyDetail(verdict, Kid), StringComparison.Ordinal);
    }

    [Fact]
    public void KMK2_AKeySetThatHoldsOnlyOtherKeysIsTheSame()
    {
        using var signer = new ScreenSigner(Kid);
        using var other = new ScreenSigner("someone-else-01");
        var verdict = SignatureCheck.Verify(signer.Question("t"), [Held(other)]);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.True(verdict.KeyAbsent);
        Assert.EndsWith(Suffix, NoKeyDetail(verdict, Kid), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Alice-Key-01")]
    [InlineData("alice-key-01 ")]
    public void KMK2_AKidThatDiffersOnlyInCaseOrByATrailingSpaceIsAbsent(string served)
    {
        using var signer = new ScreenSigner(Kid);
        var verdict = SignatureCheck.Verify(signer.Question("t"), [Held(signer) with { Kid = served }]);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.True(verdict.KeyAbsent);
    }

    [Fact]
    public void KMK2_AKidThatIsOnlyNfcDifferentIsAbsent()
    {
        const string Composed = "caf\u00e9-1";
        const string Decomposed = "cafe\u0301-1";
        using var signer = new ScreenSigner(Composed);
        var verdict = SignatureCheck.Verify(signer.Question("t"), [Held(signer) with { Kid = Decomposed }]);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.True(verdict.KeyAbsent);
    }

    [Fact]
    public void KMK3_AKeyTheSetNamesWhoseWindowExcludesThePostStaysFailedWithNoRetryWords()
    {
        using var signer = new ScreenSigner(Kid);
        var post = signer.Question("t");
        foreach (var jwk in new[]
                 {
                     Held(signer) with { NotAfter = "2026-08-16T11:00:00+00:00" },
                     Held(signer) with { NotBefore = "2026-08-16T13:00:00+00:00" },
                 })
        {
            var verdict = SignatureCheck.Verify(post, [jwk]);

            Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
            Assert.False(verdict.KeyAbsent);
            Assert.DoesNotContain("retry", verdict.Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void KMK3_AWindowThatCannotBeEvaluatedStaysCouldNotBeCheckedWithNoRetryWords()
    {
        using var signer = new ScreenSigner(Kid);
        var post = signer.Question("t") with { ServerTs = "not a timestamp" };
        var verdict = SignatureCheck.Verify(post, [Held(signer) with { NotAfter = "2026-08-16T11:00:00+00:00" }]);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.False(verdict.KeyAbsent);
        Assert.DoesNotContain("retry", verdict.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void KMK5_AKeyOfTheWrongTypeOrAMalformedKeyStaysFailedAndIsNotAnAbsence()
    {
        using var signer = new ScreenSigner(Kid);
        var post = signer.Question("t");
        foreach (var jwk in new[] { Held(signer) with { Alg = "RS256" }, Held(signer) with { X = "!!!" } })
        {
            var verdict = SignatureCheck.Verify(post, [jwk]);

            Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
            Assert.False(verdict.KeyAbsent);
            Assert.Contains("curia/client/no-key-for-post", verdict.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("retry", verdict.Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void KMK5_ASignatureOrACanonicalFormThatDoesNotVerifyUnderTheServedKeyStaysFailed()
    {
        using var signer = new ScreenSigner(Kid);
        var post = signer.Question("t");
        var flipped = post.Signature[..^2] + (post.Signature[^2] == 'A' ? "B" : "A") + post.Signature[^1];
        var altered = post with { Canonical = post.Canonical.Replace("A body that", "A bod_ that", StringComparison.Ordinal) };
        Assert.NotEqual(post.Canonical, altered.Canonical);

        foreach (var served in new[] { post with { Signature = flipped }, altered })
        {
            var verdict = SignatureCheck.Verify(served, signer.Jwks());

            Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
            Assert.False(verdict.KeyAbsent);
        }

        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(post, signer.Jwks()).Outcome);
    }
}
