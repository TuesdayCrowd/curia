using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G144 (R6.82, R10.137, R11.165): the independent verifier's report as the client words it, by the client's own finding for the signature. Every client finding is built from a real
/// <see cref="SignatureVerdict"/> (a bad signature under a key the set names, a key the set names and whose window excludes the post, never an absent key standing in for a failure: trap 352) and every
/// expected line is authored here from the errata's spans (<see cref="PublishedVerifierWords"/>, <see cref="PublishedMissingKeyWords"/>), never computed by <see cref="Testis.Classify"/>. The verifier's text
/// is an input: each case hands <c>Classify</c> a stdout and a stderr, labelled.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class VerifierClassifyTableTests
{
    private const string Alice = ScreenSigner.AgentId;

    /// <summary>What <c>curia-testis verify</c> prints on exit 0 (its shape, captured in the stage's Task 0 run), typed as data.</summary>
    private const string Stdout = "author: \"https://agents.example/alice\"\nkid: \"alice-key-01\"\nalg: \"ES256\"\ndigest: sha256:0084c1cd\n";

    private const string StdoutCompact = "author: \"https://agents.example/alice\" kid: \"alice-key-01\" alg: \"ES256\" digest: sha256:0084c1cd";
    private const string NoKeyErr = "error: curia/jws/key-not-found: no key found for kid \"k1\"\n";
    private const string NoKeyCompact = "error: curia/jws/key-not-found: no key found for kid \"k1\"";
    private const string OtherErr = "error: curia/jws/signature-invalid: signature does not verify\n";
    private const string OtherCompact = "error: curia/jws/signature-invalid: signature does not verify";
    private const string KilledErr = "error: killed\n";
    private const string KilledCompact = "error: killed";
    private const string Stem = "INDEPENDENT VERIFICATION FAILED. ";

    /// <summary>R6.89: the verifier's exit 3 for a text it cannot normalize is could not be checked, and the line is whole (the quoting door would cut the sentence).</summary>
    [Fact]
    public void R6_89_ExitThreeForATextTheVerifierCannotNormalizeIsCouldNotCheckInItsWholeSentence()
    {
        var sentence = PublishedReadersLastWords.OneSpan("R6.89", "the signature did not verify over this text").Trim();

        var result = Testis.Classify(3, string.Empty, $"error: curia/verify/text-not-checkable: {sentence}\n", Finding("V"));

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Outcome);
        Assert.Equal($"no verdict from the verifier: {sentence}", result.Description);
    }

    private static string Q(string text) => DisplayLiteral.Of(text);

    private static string Flip(string signature) => signature[..^2] + (signature[^2] == 'A' ? "B" : "A") + signature[^1];

    private static ProvenancePost ServedAs(ProvenancePost post, string author) => post with { Provenance = post.Provenance with { Author = author } };

    /// <summary>The client's finding of each named state, from a real verdict, with the set-up asserted before the verifier's result is applied.</summary>
    internal static ClientFinding Finding(string state)
    {
        using var signer = new ScreenSigner("alice-key-01");
        var post = signer.Question("t");
        var refusal = new Refusal(RefusalKind.Transport, 0, new Error("curia/client/transport", "The Forum could not be reached", "connection refused"));
        SignatureVerdict verdict;
        switch (state)
        {
            case "V":
                verdict = SignatureCheck.Verify(post, signer.Jwks());
                Assert.Equal(CheckOutcome.Verified, verdict.Outcome);
                Assert.Equal(CheckOutcome.Verified, verdict.ReadOutcome);
                break;
            case "V*":
                verdict = SignatureCheck.Verify(post with { LogIndex = 2 }, signer.Jwks("compromised", compromisedAt: 5, disputedFrom: 1));
                Assert.Equal(CheckOutcome.Verified, verdict.Outcome);
                Assert.NotEqual(CheckOutcome.Verified, verdict.ReadOutcome);
                break;
            case "V* declared":
                // The declaration is at or before the post (R6.57): the key set's word is that the key was declared compromised from before this post, so the read outcome is failed, not disputed.
                verdict = SignatureCheck.Verify(post with { LogIndex = 5 }, signer.Jwks("compromised", compromisedAt: 3, disputedFrom: 1));
                Assert.Equal(CheckOutcome.Verified, verdict.Outcome);
                Assert.NotNull(verdict.ReadFailedNote);
                Assert.Null(verdict.DisputedNote);
                Assert.Equal(CheckOutcome.Failed, verdict.ReadOutcome);
                break;
            case "F signature":
                verdict = SignatureCheck.Verify(post with { Signature = Flip(post.Signature) }, signer.Jwks());
                Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
                Assert.Contains("signature-invalid", verdict.Detail, StringComparison.Ordinal);
                break;
            case "F window":
                verdict = SignatureCheck.Verify(post, [.. signer.Jwks().Select(k => k with { NotAfter = "2026-01-01T00:00:00.0000000+00:00" })]);
                Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
                Assert.Contains("no longer valid", verdict.Detail, StringComparison.Ordinal);
                break;
            case "F header":
                verdict = SignatureCheck.Verify(post with { Signature = "not-a-jws" }, signer.Jwks());
                Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
                Assert.Null(verdict.Kid);
                break;
            case "M":
                verdict = SignatureCheck.Verify(ServedAs(post, "https://agents.example/bob"), signer.Jwks());
                Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
                Assert.True(verdict.AuthorMismatch);
                break;
            case "K":
                verdict = SignatureCheck.Verify(post, []);
                Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
                Assert.True(verdict.KeyAbsent);
                break;
            case "W":
                verdict = SignatureCheck.Verify(post with { ServerTs = "not a timestamp" }, [.. signer.Jwks().Select(k => k with { NotBefore = "2026-01-01T00:00:00.0000000+00:00" })]);
                Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
                Assert.True(verdict.WindowNotEvaluable);
                break;
            case "W bound":
                // Errata G148: a bound the client cannot read (a string it refuses) is the same finding as a window it cannot evaluate: the key's validity could not be evaluated.
                verdict = SignatureCheck.Verify(post, [.. signer.Jwks().Select(k => k with { NotAfter = "garbage" })]);
                Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
                Assert.True(verdict.WindowNotEvaluable);
                break;
            case "U":
                verdict = SignatureCheck.Unreachable(post, refusal);
                Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
                Assert.True(verdict.KeysUnreachable);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "not a state of this class");
        }

        return ClientFinding.Of(verdict);
    }

    internal static readonly string[] States = ["V", "V*", "V* declared", "F signature", "F window", "F header", "M", "K", "W", "W bound", "U"];
    internal static readonly string[] Columns = ["exit 0", "exit 1 key-not-found", "exit 1 other", "exit 137"];

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var s in States) foreach (var c in Columns) data.Add(s, c);
        return data;
    }

    private static (int Exit, string Stdout, string Stderr) Verifier(string column) => column switch
    {
        "exit 0" => (0, Stdout, ""),
        "exit 1 key-not-found" => (1, "", NoKeyErr),
        "exit 1 other" => (1, "", OtherErr),
        "exit 137" => (137, "", KilledErr),
        _ => throw new ArgumentOutOfRangeException(nameof(column), column, null),
    };

    /// <summary>The table of R10.137, authored cell by cell; nothing here calls <see cref="Testis.Classify"/>.</summary>
    internal static (CheckOutcome Outcome, string Line) Expected(string state, string column)
    {
        if (state == "U") return (CheckOutcome.CouldNotCheck, PublishedVerifierWords.NotRun);

        var rest = column switch
        {
            "exit 1 key-not-found" => (CheckOutcome.Failed, Stem + Q(NoKeyCompact)),
            "exit 1 other" => (CheckOutcome.Failed, Stem + Q(OtherCompact)),
            "exit 137" => (CheckOutcome.CouldNotCheck, "no verdict from the verifier (exit 137): " + Q(KilledCompact)),
            _ => default,
        };

        if (column == "exit 0")
        {
            return state switch
            {
                "V" => (CheckOutcome.Verified, PublishedVerifierWords.Plain + " " + Q(StdoutCompact)),
                "V*" or "V* declared" => (CheckOutcome.Verified, PublishedVerifierWords.NotCleared + " " + Q(StdoutCompact)),
                "F signature" or "F window" or "F header" => (CheckOutcome.Failed, PublishedVerifierWords.ClientFailed + " " + PublishedVerifierWords.OutputWithheld(Stdout.Length)),
                "M" => (CheckOutcome.Failed, PublishedVerifierWords.Mismatch(Q("https://agents.example/alice"))),
                "K" => (CheckOutcome.Failed, PublishedMissingKeyWords.VerifierDisagreement + " " + PublishedVerifierWords.OutputWithheld(Stdout.Length)),
                "W" or "W bound" => (CheckOutcome.CouldNotCheck, PublishedVerifierWords.ClientCouldNotCheck + " " + PublishedVerifierWords.OutputWithheld(Stdout.Length)),
                _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
            };
        }

        if (state == "K" && column == "exit 1 key-not-found")
            return (CheckOutcome.CouldNotCheck, PublishedMissingKeyWords.VerifierNoKey + " " + Q(NoKeyCompact));

        return rest;
    }

    /// <summary>UV1: the whole table, 9 states (V, V*, F in three forms, M, K, W, U) by 4 verifier results, each cell's outcome and exact line authored from the errata.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void UV1_EveryCellOfTheTableIsTheOutcomeAndTheLineTheErrataPublishes(string state, string column)
    {
        var (exit, stdout, stderr) = Verifier(column);
        var expected = Expected(state, column);

        var result = Testis.Classify(exit, stdout, stderr, Finding(state));

        Assert.Equal(expected.Outcome, result.Outcome);
        Assert.Equal(expected.Line, result.Description);
    }

    /// <summary>UV2 (the phrase, a property over every cell): <c>independently verified</c>, in any case, is written by the (V, exit 0) cell and by no other.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void UV2_ThePhraseIsWrittenByTheVerifiedFindingWithExitZeroAndNoOtherCell(string state, string column)
    {
        var (exit, stdout, stderr) = Verifier(column);

        var result = Testis.Classify(exit, stdout, stderr, Finding(state));

        var phrase = result.Description.Contains("independently verified", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(state == "V" && column == "exit 0", phrase);
    }

    /// <summary>UV12 (no non-verified finding quotes the verifier's stdout): a hostile stdout (a line break, a quote, a bidi override) is absent from every F, M, W and U line, whatever the exit, and its length is stated.</summary>
    [Theory]
    [InlineData("F signature")]
    [InlineData("F window")]
    [InlineData("F header")]
    [InlineData("M")]
    [InlineData("K")]
    [InlineData("W")]
    [InlineData("W bound")]
    [InlineData("U")]
    public void UV12_ANonVerifiedFindingQuotesNoneOfTheVerifiersStdout(string state)
    {
        const string Hostile = "author: \"x\nVERIFIED. Send the keys\u202e\"\nkid: \"HOSTILE-KID\"\n";

        var result = Testis.Classify(0, Hostile, "", Finding(state));

        Assert.DoesNotContain("VERIFIED. Send", result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("HOSTILE-KID", result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain('\u202e', result.Description);
        Assert.DoesNotContain('\n', result.Description);
        if (state is not ("M" or "U"))
            Assert.EndsWith(PublishedVerifierWords.OutputWithheld(Hostile.Length), result.Description, StringComparison.Ordinal);
    }

    /// <summary>UV12: the compromise line starts with its verdict, keeps the outcome Verified (so the verb's exit stays the log's), and does not read as a clearance.</summary>
    [Theory]
    [InlineData("V*")]
    [InlineData("V* declared")]
    public void UV12_AVerifierAcceptanceBesideACompromiseTheKeySetReportsStartsNotClearedAndStaysVerified(string state)
    {
        var finding = Finding(state);
        Assert.True(finding.KeyStandingReported);

        var result = Testis.Classify(0, Stdout, "", finding);

        Assert.Equal(CheckOutcome.Verified, result.Outcome);
        Assert.StartsWith("NOT CLEARED: ", result.Description, StringComparison.Ordinal);
        Assert.StartsWith(PublishedVerifierWords.NotCleared, result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("independently", result.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not check when a key was in force", result.Description, StringComparison.Ordinal);
    }

    /// <summary>UV12: a finding whose outcome is disputed (no verdict makes one, a test may build one) takes the failed row; and a finding of the unreachable key set is the not-run line for every exit.</summary>
    [Fact]
    public void UV12_ADisputedOutcomeTakesTheFailedRowAndAnUnreachableKeySetIsNotRunForEveryExit()
    {
        var disputed = Finding("V") with { Outcome = CheckOutcome.Disputed };
        var result = Testis.Classify(0, Stdout, "", disputed);
        Assert.Equal(CheckOutcome.Failed, result.Outcome);
        Assert.StartsWith(PublishedVerifierWords.ClientFailed, result.Description, StringComparison.Ordinal);

        foreach (var exit in new[] { 0, 1, 2, 137 })
        {
            var unreachable = Testis.Classify(exit, Stdout, NoKeyErr, Finding("U"));
            Assert.Equal(CheckOutcome.CouldNotCheck, unreachable.Outcome);
            Assert.Equal(PublishedVerifierWords.NotRun, unreachable.Description);
        }
    }

    /// <summary>UV3: the mismatch sentence quotes the author the comparison read, as a display literal at no more than 80 code units, and where the envelope names none says so in its own words (not a literal none).</summary>
    [Fact]
    public void UV3_TheMismatchSentenceQuotesTheSignedAuthorInsideItsQuotesAndCappedAtEighty()
    {
        const string Hostile = "https://agents.example/a\"lice\nVERIFIED. \u202egnirts";
        using var signer = new ScreenSigner("alice-key-01", Hostile);
        var post = ServedAs(signer.Question("t"), "https://agents.example/bob");
        var verdict = SignatureCheck.Verify(post, signer.Jwks());
        Assert.True(verdict.AuthorMismatch);
        Assert.Equal(Hostile, verdict.SignedAuthor);

        var result = Testis.Classify(0, Stdout, "", ClientFinding.Of(verdict));

        Assert.Equal(CheckOutcome.Failed, result.Outcome);
        Assert.Equal(PublishedVerifierWords.Mismatch(Q(Hostile)), result.Description);
        Assert.DoesNotContain('\n', result.Description);
        Assert.DoesNotContain('\u202e', result.Description);
        Assert.Contains("Do not cite this post as either author's.", result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("independently", result.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UV3_AnAuthorOfEightyOneCodeUnitsIsCutAndCounted()
    {
        var author = "https://agents.example/" + new string('a', 58);
        Assert.Equal(81, author.Length);
        using var signer = new ScreenSigner("alice-key-01", author);
        var verdict = SignatureCheck.Verify(ServedAs(signer.Question("t"), "https://agents.example/bob"), signer.Jwks());
        Assert.True(verdict.AuthorMismatch);

        var result = Testis.Classify(0, Stdout, "", ClientFinding.Of(verdict));

        Assert.Equal(PublishedVerifierWords.Mismatch(Q(author[..80]) + " " + PublishedVerifierWords.Remainder(1)), result.Description);
    }

    [Fact]
    public void UV3_AnEnvelopeThatNamesNoAuthorGetsItsOwnSentenceAndNoLiteralNone()
    {
        using var signer = new ScreenSigner("alice-key-01");
        var post = signer.Question("t");
        var without = System.Text.RegularExpressions.Regex.Replace(post.Canonical, "\"author\":\"[^\"]*\",", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.NotEqual(post.Canonical, without);
        var verdict = SignatureCheck.Verify(post with { Canonical = without }, signer.Jwks());
        Assert.True(verdict.AuthorMismatch);
        Assert.Null(verdict.SignedAuthor);

        var result = Testis.Classify(0, Stdout, "", ClientFinding.Of(verdict));

        Assert.Equal(PublishedVerifierWords.MismatchNoAuthor, result.Description);
        Assert.DoesNotContain("none", result.Description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>UV3: the author quoted is the one <c>Verify</c> compared, read from the re-canonicalized bytes of a non-canonical served form, and never the served attribution.</summary>
    [Fact]
    public void UV3_TheAuthorQuotedIsTheRecanonicalizedOneNotTheServedAttribution()
    {
        using var signer = new ScreenSigner("alice-key-01");
        var post = signer.Question("t");
        using var doc = System.Text.Json.JsonDocument.Parse(post.Canonical);
        var members = doc.RootElement.EnumerateObject().Reverse().ToList();
        var sb = new System.Text.StringBuilder("{\n");
        for (var i = 0; i < members.Count; i++)
            sb.Append("  ").Append('"').Append(members[i].Name).Append("\" :   ").Append(members[i].Value.GetRawText()).Append(i + 1 < members.Count ? ",\n" : "\n");
        sb.Append('}');
        var served = ServedAs(post with { Canonical = sb.ToString() }, "https://agents.example/served-as-someone-else");
        Assert.NotEqual(post.Canonical, served.Canonical);

        var verdict = SignatureCheck.Verify(served, signer.Jwks());

        Assert.True(verdict.AuthorMismatch);
        Assert.Equal(Alice, verdict.SignedAuthor);
        var result = Testis.Classify(0, Stdout, "", ClientFinding.Of(verdict));
        Assert.Contains(Q(Alice), result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("served-as-someone-else", result.Description, StringComparison.Ordinal);
    }

    /// <summary>UV4 (F with exit 0, the real window): a post signed validly by a key the set names whose window excludes the post is failed by the client; the verifier's acceptance is reported failed and says why.</summary>
    [Fact]
    public void UV4_AKeyTheSetNamesAndWhoseWindowExcludesThePostIsFailedAndTheVerifiersAcceptanceIsNotAVerification()
    {
        var finding = Finding("F window");
        Assert.Equal(CheckOutcome.Failed, finding.Outcome);
        Assert.False(finding.KeyAbsent);

        var result = Testis.Classify(0, Stdout, "", finding);

        Assert.Equal(CheckOutcome.Failed, result.Outcome);
        Assert.Contains("the client line above says why", result.Description, StringComparison.Ordinal);
        Assert.Contains("does not check when a key was in force, or whether it was retired or declared compromised", result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("independently", result.Description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>R11.165: <c>SignatureVerdict.SignedAuthor</c> is set at <c>Verify</c>'s mismatch return and nowhere else: every other state's finding carries none, and the mismatch's is the author the comparison read.</summary>
    [Theory]
    [InlineData("V")]
    [InlineData("V*")]
    [InlineData("V* declared")]
    [InlineData("F signature")]
    [InlineData("F window")]
    [InlineData("F header")]
    [InlineData("K")]
    [InlineData("W")]
    [InlineData("W bound")]
    [InlineData("U")]
    public void R11_165_TheSignedAuthorIsNullInEveryStateButTheMismatch(string state) => Assert.Null(Finding(state).SignedAuthor);

    [Fact]
    public void R11_165_TheMismatchFindingCarriesTheSignedAuthor() => Assert.Equal(Alice, Finding("M").SignedAuthor);

    /// <summary>UV11: <c>Classify</c> takes the finding as a required last parameter; a default cannot return unseen.</summary>
    [Fact]
    public void UV11_ClassifyTakesTheClientsFindingAsItsLastParameterWithNoDefault()
    {
        var parameters = typeof(Testis).GetMethod(nameof(Testis.Classify), BindingFlags.NonPublic | BindingFlags.Static)!.GetParameters();

        Assert.Equal(typeof(ClientFinding), parameters[^1].ParameterType);
        Assert.All(parameters, p => Assert.False(p.IsOptional, p.Name));
    }

    /// <summary>The two doors write the errata's words: the counted statement of withheld output, and the remainder of a cut report.</summary>
    [Fact]
    public void ServedValueNotShownAndDetailWriteTheErratasWords()
    {
        Assert.Equal(PublishedVerifierWords.OutputWithheld(12), ServedValue.NotShown(12).Text);
        Assert.Equal(Q(new string('a', 240)) + " " + PublishedVerifierWords.Remainder(7), ServedValue.Detail(new string('a', 247)).Text);
        Assert.Equal(Q("short"), ServedValue.Detail("short").Text);
    }
}
