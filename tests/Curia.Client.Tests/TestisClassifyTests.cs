using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G140 (R6.81, R10.133), the independent verifier's report as the client classifies it. The strings are what the real <c>curia-testis</c> printed (captured in the stage record, <c>raw/testis/out.log</c>),
/// typed here as data; the expected words are the errata's spans. The prefix is matched against the raw first line of stderr at index 0, never a line the client made first (<c>Compact</c> drops empty lines) and
/// never a substring: the <c>alg</c> of a signature's header is the author's own text and appears inside another predicate's message.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class TestisClassifyTests
{
    private const string NoKey = "error: curia/jws/key-not-found: no key found for kid \"k1\"\n";

    private static string Description(TestisResult result) => result.Description;

    [Fact]
    public void KMK8_AVerifierThatFoundNoKeyIsCouldNotBeCheckedWhereTheClientFoundNoneEither()
    {
        var result = Testis.Classify(1, "", NoKey, VerifierFindings.NoKey);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Outcome);
        Assert.StartsWith(PublishedMissingKeyWords.VerifierNoKey, Description(result), StringComparison.Ordinal);
        Assert.Contains("curia/jws/key-not-found", Description(result), StringComparison.Ordinal);
    }

    [Fact]
    public void KMK8_TheVerifiersLineIsAStrangersBytesQuotedAfterTheSentence()
    {
        // A kid with a quote, an escaped newline and a bidi override: the verifier escapes the newline itself, and the client quotes the whole line.
        var stderr = "error: curia/jws/key-not-found: no key found for kid \"x\\u000aerror: y\\\"\u202e\"\n";
        var result = Testis.Classify(1, "", stderr, VerifierFindings.NoKey);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Outcome);
        var lines = result.Description.Split(['\n', '\r', '\u0085', '\u2028', '\u2029']);
        Assert.Single(lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("error:", StringComparison.Ordinal));
        Assert.All(result.Description, c => Assert.True(c != '\u202e'));
    }

    [Fact]
    public void KMK8_TheOtherExitsKeepTheirClassification()
    {
        Assert.Equal(CheckOutcome.Verified, Testis.Classify(0, "author: \"a\"\n", "", VerifierFindings.Verified).Outcome);
        Assert.StartsWith(PublishedVerifierWords.Plain + " ", Testis.Classify(0, "ok\n", "", VerifierFindings.Verified).Description, StringComparison.Ordinal);
        foreach (var exit in new[] { 2, 3, 4, 137 })
        {
            var result = Testis.Classify(exit, "", "error: x\n", VerifierFindings.NoKey);
            Assert.Equal(CheckOutcome.CouldNotCheck, result.Outcome);
            Assert.Contains($"no verdict from the verifier (exit {exit})", result.Description, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void KMK9_TheSameReportWhereTheClientFoundTheKeyIsFailed()
    {
        var result = Testis.Classify(1, "", NoKey, VerifierFindings.Failed);

        Assert.Equal(CheckOutcome.Failed, result.Outcome);
        Assert.StartsWith("INDEPENDENT VERIFICATION FAILED.", result.Description, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> OtherPredicates() => new()
    {
        // (i) captured from the real binary: the hostile alg is echoed inside another predicate's message
        { "alg echo", "error: curia/jws/algorithm-not-allowed: algorithm \"error: curia/jws/key-not-found:\" is not allowed (only EdDSA and ES256 are)\n" },
        { "second line", "error: curia/jws/signature-invalid: signature does not verify\nerror: curia/jws/key-not-found: no key found for kid \"k1\"\n" },
        { "signature-invalid", "error: curia/jws/signature-invalid: signature does not verify\n" },
        { "empty first line", "\nerror: curia/jws/key-not-found: no key found for kid \"k1\"\n" },
        { "leading spaces", "  error: curia/jws/key-not-found: no key found for kid \"k1\"\n" },
        { "wrong case", "Error: curia/jws/key-not-found: no key found for kid \"k1\"\n" },
        { "prefix inside a line", "note: error: curia/jws/key-not-found: x\n" },
    };

    [Theory]
    [MemberData(nameof(OtherPredicates))]
    public void KMK10_AnythingButTheRawFirstLineOpeningWithThePredicateStaysFailedEvenWhereTheClientFoundNoKey(string name, string stderr)
    {
        var result = Testis.Classify(1, "", stderr, VerifierFindings.NoKey);

        Assert.True(result.Outcome == CheckOutcome.Failed, $"{name}: was {result.Outcome}");
        Assert.StartsWith("INDEPENDENT VERIFICATION FAILED.", result.Description, StringComparison.Ordinal);
    }

    /// <summary>KMK18, case k: the client found no key and the verifier verified a signature: the two disagree about whether a key exists, which is never quiet.</summary>
    [Fact]
    public void KMK18_AVerifierThatVerifiedWhereTheClientFoundNoKeyIsFailed()
    {
        var failed = Testis.Classify(0, "author: \"a\"\n", "", VerifierFindings.NoKey);

        Assert.Equal(CheckOutcome.Failed, failed.Outcome);
        Assert.StartsWith(PublishedMissingKeyWords.VerifierDisagreement, failed.Description, StringComparison.Ordinal);
        Assert.Equal(CheckOutcome.Verified, Testis.Classify(0, "author: \"a\"\n", "", VerifierFindings.Verified).Outcome);

        var local = new SignatureVerdict(false, "k", "COULD NOT BE CHECKED", CouldNotCheck: true, KeyAbsent: true);
        Assert.Equal(6, ExitFor(local, failed));
    }

    [Fact]
    public void KMK8b_TheExitsOfCurIaVerifyFollowTheRank()
    {
        var local = new SignatureVerdict(false, "k", "COULD NOT BE CHECKED", CouldNotCheck: true, KeyAbsent: true);
        var couldNot = new TestisResult(CheckOutcome.CouldNotCheck, "no verdict");

        Assert.Equal(8, ExitFor(local, couldNot));
        Assert.Equal(6, ExitFor(local, new TestisResult(CheckOutcome.Failed, "INDEPENDENT VERIFICATION FAILED.")));
        Assert.Equal(6, ExitFor(new SignatureVerdict(false, "k", "NOT VERIFIED"), couldNot));
    }

    /// <summary>KMK22, recorded and not changed here (item 482): a verifier that crashed or was killed is no verdict, and says nothing of retrying.</summary>
    [Fact]
    public void KMK22_AVerifierThatCrashedOrWasKilledIsStillNoVerdictAndSaysNothingAboutRetrying()
    {
        foreach (var exit in new[] { 2, 137 })
        {
            var result = Testis.Classify(exit, "", "error: killed\n", VerifierFindings.NoKey);

            Assert.Equal(CheckOutcome.CouldNotCheck, result.Outcome);
            Assert.Contains($"no verdict from the verifier (exit {exit})", result.Description, StringComparison.Ordinal);
            Assert.DoesNotContain("retry", result.Description, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static int ExitFor(SignatureVerdict local, TestisResult independent) =>
        ExitCode.ForOutcomes(local.Outcome, independent.Outcome, CheckOutcome.Verified);
}
