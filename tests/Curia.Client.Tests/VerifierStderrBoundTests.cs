using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G144, R10.137 and R11.165 (UV13): the verifier's stderr is another program's words, and its <c>alg</c>, <c>kid</c> and duplicate member names are a signature header's own text, escaped and uncapped
/// (the stage's Task 0 run: a 5 KB <c>alg</c> gave a 5095-character stderr, a 5 KB <c>kid</c> 5056). Every line that quotes it quotes at most 240 UTF-16 code units and counts the rest; the classification of a
/// missing key reads the raw first line and is untouched. The 240 is authored here as a literal and checked against the errata's R10.136 prose; the counts are computed by hand from the planted text, never by
/// <c>ServedValue.Detail</c>. Each case is a text handed to <c>Classify</c>, labelled as the verifier's.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class VerifierStderrBoundTests
{
    private const int Bound = 240;
    private const string NoKeyHead = "error: curia/jws/key-not-found: no key found for kid \"";

    private static string Q(string text) => DisplayLiteral.Of(text);

    private static string Cut(string compact) => Q(compact[..Bound]) + " " + PublishedVerifierWords.Remainder(compact.Length - Bound);

    [Fact]
    public void UV13_TheErratasR10136StatesTheBoundOfAWholeDetailAs240()
    {
        Assert.True(PublishedVerifierWords.ErrataStatesTheDetailBound240());
        Assert.Equal(240, Bound);
    }

    /// <summary>UV13a, arm: the K exit-1 arm (the client found no key; the verifier's first line is the missing-key predicate, with a 5,000-character kid).</summary>
    [Fact]
    public void UV13a_TheMissingKeyArmQuotesAtMost240CodeUnitsOfAFiveKilobyteKid()
    {
        var compact = NoKeyHead + new string('k', 5000) + "\"";

        var result = Testis.Classify(1, "", compact + "\n", VerifierFindings.NoKey);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Outcome);
        Assert.Equal(PublishedMissingKeyWords.VerifierNoKey + " " + Cut(compact), result.Description);
        Assert.DoesNotContain(new string('k', Bound), result.Description, StringComparison.Ordinal);
    }

    /// <summary>UV13a, arm: exit 1 for any other predicate (a 5,000-character algorithm name).</summary>
    [Fact]
    public void UV13a_TheFailedArmQuotesAtMost240CodeUnitsOfAFiveKilobyteAlg()
    {
        var compact = "error: curia/jws/algorithm-not-allowed: algorithm \"" + new string('a', 5000) + "\" is not allowed (only EdDSA and ES256 are)";

        var result = Testis.Classify(1, "", compact + "\n", VerifierFindings.Verified);

        Assert.Equal(CheckOutcome.Failed, result.Outcome);
        Assert.Equal("INDEPENDENT VERIFICATION FAILED. " + Cut(compact), result.Description);
    }

    /// <summary>UV13a, arm: any other exit (2 prints a usage block after its error line; 137 is a kill).</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(137)]
    public void UV13a_TheNoVerdictArmQuotesAtMost240CodeUnitsOfFiveThousand(int exit)
    {
        var compact = "error: " + new string('z', 5000);

        var result = Testis.Classify(exit, "", compact + "\n" + "usage: curia-testis verify --envelope <path> --jwks <path>\n", VerifierFindings.Verified);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Outcome);
        var whole = compact + " usage: curia-testis verify --envelope <path> --jwks <path>";
        Assert.Equal($"no verdict from the verifier (exit {exit}): " + Cut(whole), result.Description);
    }

    /// <summary>UV13b: the missing-key classification reads the raw first line. A prefix with a 5 KB kid is still the K row; the same text after an empty first line is not, and is bounded.</summary>
    [Fact]
    public void UV13b_ThePrefixWithAFiveKilobyteKidIsStillAMissingKeyAndAnEmptyFirstLineIsStillFailed_BothBounded()
    {
        var line = NoKeyHead + new string('k', 5000) + "\"";

        var soft = Testis.Classify(1, "", line + "\n", VerifierFindings.NoKey);
        var failed = Testis.Classify(1, "", "\n" + line + "\n", VerifierFindings.NoKey);

        Assert.Equal(CheckOutcome.CouldNotCheck, soft.Outcome);
        Assert.StartsWith(PublishedMissingKeyWords.VerifierNoKey, soft.Description, StringComparison.Ordinal);
        Assert.Equal(CheckOutcome.Failed, failed.Outcome);
        Assert.Equal("INDEPENDENT VERIFICATION FAILED. " + Cut(line), failed.Description);
    }

    /// <summary>UV13d, the boundary: 239 and 240 code units print exactly as a string printed before (the display literal alone); 241 carries a count of one.</summary>
    [Theory]
    [InlineData(239)]
    [InlineData(240)]
    [InlineData(241)]
    public void UV13d_BothSidesOfTheBoundaryAreAuthoredFromTheErrata(int length)
    {
        var compact = "e" + new string('x', length - 1);

        var result = Testis.Classify(137, "", compact + "\n", VerifierFindings.Verified);

        var expected = length <= Bound ? Q(compact) : Q(compact[..Bound]) + " " + PublishedVerifierWords.Remainder(length - Bound);
        Assert.Equal("no verdict from the verifier (exit 137): " + expected, result.Description);
    }

    /// <summary>UV13d: a surrogate pair that straddles the bound is not cut in two: the cut falls before it and the count includes both units.</summary>
    [Fact]
    public void UV13d_ASurrogatePairAtTheBoundaryIsNotSplit()
    {
        var compact = new string('x', Bound - 1) + "\U0001F600" + new string('y', 10);

        var result = Testis.Classify(137, "", compact + "\n", VerifierFindings.Verified);

        Assert.Equal("no verdict from the verifier (exit 137): " + Q(compact[..(Bound - 1)]) + " " + PublishedVerifierWords.Remainder(compact.Length - (Bound - 1)), result.Description);
    }
}
