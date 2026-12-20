using System.Diagnostics.CodeAnalysis;
using System.Net;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G140 (R10.133), the client's half of the words: a key set that holds no key for the post's signature says so, and that a retry will not help, on every surface of this assembly that prints the signature
/// outcome; an outcome a retry can change (a key set that could not be fetched, a head that does not yet cover the post) does not say it, and a failed one says neither. Every expected sentence is the errata's span.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class MissingKeyWordsTests : IDisposable
{
    private const string RetryClause = "a retry will not help";

    private readonly string _home = Directory.CreateTempSubdirectory("curia-head-store-").FullName;
    private readonly List<StubLog> _logs = [];

    public void Dispose()
    {
        foreach (var log in _logs) log.Dispose();
        Directory.Delete(_home, recursive: true);
    }

    private StubLog Log(Action<StubLog>? configure = null)
    {
        var log = new StubLog();
        _logs.Add(log);
        configure?.Invoke(log);
        return log;
    }

    private async Task<PostVerification> VerifyAsync(StubLog log)
    {
        var verifier = new PostVerifier(log.Client(), new HeadStore(_home));
        var result = await verifier.VerifyAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(result.TryGetValue(out var verification, out var refusal), refusal?.Summary);
        return verification!;
    }

    private static async Task<Passage> PassageAsync(StubLog log)
    {
        var client = log.Client();
        var read = await client.GetPostAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(read.TryGetValue(out var post, out var refusal), refusal?.Summary);
        var keys = await client.GetJwksAsync(post!.Provenance.Author, TestContext.Current.CancellationToken);
        Assert.True(keys.TryGetValue(out var jwks, out var keyRefusal), keyRefusal?.Summary);
        return new Passage(post, SignatureCheck.Verify(post, jwks));
    }

    private static string Flatten(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static TheoryData<string> MissingKeyStates() => ["a", "b"];

    private StubLog MissingKey(string state) => Log(l =>
    {
        if (state == "a") l.JwksIsEmpty = true;
        else l.ServedKid = "someone-else-01";
    });

    [Theory]
    [MemberData(nameof(MissingKeyStates))]
    public async Task KMK16_1_TheSignatureLineAndTheDetailCarryTheRetryWords(string state)
    {
        var passage = await PassageAsync(MissingKey(state));
        var rendered = passage.Render();

        Assert.Equal(CheckOutcome.CouldNotCheck, passage.SignatureOutcome);
        Assert.Contains(PublishedMissingKeyWords.DetailSuffix, passage.Verdict.Describe, StringComparison.Ordinal);
        Assert.Contains("signature COULD NOT BE CHECKED: ", rendered, StringComparison.Ordinal);
        Assert.Contains(PublishedMissingKeyWords.DetailSuffix, rendered, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(MissingKeyStates))]
    public async Task KMK16_4_TheVerificationEndsWithTheClosingAndNeverSaysVerifyItAgain(string state)
    {
        var rendered = (await VerifyAsync(MissingKey(state))).Render();

        Assert.Contains(PublishedMissingKeyWords.Closing, rendered, StringComparison.Ordinal);
        Assert.EndsWith(PublishedMissingKeyWords.Closing + "\n", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("Verify it again", rendered, StringComparison.Ordinal);
        Assert.StartsWith("COULD NOT BE CHECKED. ", rendered[(rendered.LastIndexOf("\n\n", StringComparison.Ordinal) + 2)..], StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(MissingKeyStates))]
    public async Task KMK16_5_ATitledRowSaysTheNoTitleSentenceOfTheErrata(string state)
    {
        var passage = await PassageAsync(MissingKey(state));

        Assert.Equal(PublishedMissingKeyWords.NoTitle, TitledIndex.NoTitle(passage).Text);
    }

    [Theory]
    [MemberData(nameof(MissingKeyStates))]
    public async Task KMK16_6_CurIaVerifyPrintsTheClosingAtExitEightAndOnlyThere(string state)
    {
        var acta = await VerifyAsync(MissingKey(state));
        var local = new SignatureVerdict(false, "k", "COULD NOT BE CHECKED detail", CouldNotCheck: true, KeyAbsent: true);
        var independent = new TestisResult(CheckOutcome.CouldNotCheck, "no verdict from the verifier");

        var (exit, stdout, _) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Program.ReportVerification(local, independent, acta)));

        Assert.Equal(8, exit);
        Assert.Contains(PublishedMissingKeyWords.Closing, stdout, StringComparison.Ordinal);

        // The same function over a verdict that is not an absence prints no such line.
        var retry = new SignatureVerdict(false, "k", "could not be fetched", CouldNotCheck: true);
        var (retryExit, retryOut, _) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Program.ReportVerification(retry, independent, acta)));
        Assert.Equal(8, retryExit);
        Assert.DoesNotContain(PublishedMissingKeyWords.Closing, retryOut, StringComparison.Ordinal);
    }

    /// <summary>
    /// KMK16_8 (errata G141, R10.133 (rev.), item 482 (f)). The closing ends with the errata's two clauses (this client cannot supply a key; whether the Forum can serve one again is for its operator to say), on the verify page and on
    /// <c>curia verify</c>'s exit-8 line, and neither says the key cannot come back or that the author cannot repair it: the client cannot know why a key is absent. The forbidden phrases are typed here on purpose and not read from the
    /// span: this is the one assertion that is not derived from it, so a span edited to say one of them fails here.
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingKeyStates))]
    public async Task KMK16_8_TheClosingSaysTheClientCannotSupplyAKeyAndNeverThatTheKeyCannotComeBack(string state)
    {
        var closing = PublishedMissingKeyWords.Closing;
        var cut = closing.LastIndexOf(". ", closing.Length - 2, StringComparison.Ordinal) + 2;
        var sentence = closing[cut..];
        var clauses = sentence.TrimEnd('.').Split(", and ", StringSplitOptions.None);
        Assert.Equal(2, clauses.Length);

        var acta = await VerifyAsync(MissingKey(state));
        var local = new SignatureVerdict(false, "k", "COULD NOT BE CHECKED detail", CouldNotCheck: true, KeyAbsent: true);
        var independent = new TestisResult(CheckOutcome.CouldNotCheck, "no verdict from the verifier");
        var (_, exitLine, _) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Program.ReportVerification(local, independent, acta)));

        foreach (var page in new[] { Flatten(acta.Render()), Flatten(exitLine) })
        {
            Assert.Contains(sentence, page, StringComparison.Ordinal);
            Assert.Contains(clauses[0], page, StringComparison.Ordinal);
            Assert.Contains(clauses[1], page, StringComparison.Ordinal);
            foreach (var forbidden in new[] { "cannot be repaired", "cannot come back", "cannot be restored", "will never", "no longer exist", "is gone" })
                Assert.DoesNotContain(forbidden, page, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The negatives: the cases a retry can change keep their own words, and a failed post says neither.</summary>
    [Theory]
    [InlineData("e")]
    [InlineData("past the head")]
    public async Task KMK16_Negative_ARetryableCouldNotBeCheckedNeverSaysARetryWillNotHelp(string state)
    {
        var log = Log(l =>
        {
            if (state == "e") l.JwksRefusesWith = HttpStatusCode.ServiceUnavailable;
            else l.HeadTreeSize = 1;
        });
        var rendered = (await VerifyAsync(log)).Render();

        Assert.DoesNotContain(RetryClause, rendered, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PublishedMissingKeyWords.Closing, rendered, StringComparison.Ordinal);
        Assert.Contains("COULD NOT BE CHECKED.", rendered, StringComparison.Ordinal);
        if (state == "e") Assert.Contains("Verify it again", rendered, StringComparison.Ordinal);
    }

    /// <summary>The reading path's verdict for a key set that could not be fetched (<see cref="SignatureCheck.Unreachable"/>) is the retry case: its line never says a retry will not help.</summary>
    [Fact]
    public async Task KMK16_Negative_TheUnreachableVerdictOfTheReadingPathNeverSaysARetryWillNotHelp()
    {
        var passage = await PassageAsync(Log());
        var refusal = new Refusal(RefusalKind.Transport, 0, new Curia.Domain.Primitives.Error("curia/client/transport", "The Forum could not be reached", "connection refused"));
        var unreachable = new Passage(passage.Post, SignatureCheck.Unreachable(passage.Post, refusal));

        Assert.Equal(CheckOutcome.CouldNotCheck, unreachable.SignatureOutcome);
        Assert.DoesNotContain(RetryClause, unreachable.Render(), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(PublishedMissingKeyWords.NoTitle, TitledIndex.NoTitle(unreachable).Text);
    }

    [Theory]
    [InlineData("d")]
    [InlineData("j")]
    public async Task KMK16_Negative_AFailedPostSaysNeitherAnAbsenceNorARetryClause(string state)
    {
        var log = Log(l =>
        {
            if (state == "d") l.ServedSignature = l.Answer.Signature;
            else l.ServedAs = "https://agents.example/mallory";
        });
        var rendered = (await VerifyAsync(log)).Render();

        Assert.DoesNotContain(RetryClause, rendered, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PublishedMissingKeyWords.Closing, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("holds no such key", rendered, StringComparison.Ordinal);
        Assert.Contains("FAILED.", rendered, StringComparison.Ordinal);
    }

    /// <summary>
    /// KMK17 (errata G143, cause A: this pin said the body is printed whatever the outcome; G143 supersedes it): one stub, one signed post, three key sets. The verified post's delimited span sits beneath the
    /// signature line and the standing warning; the post whose key set holds no key ("a") and the one whose signature does not verify ("d") write no span at all and say so in the errata's words.
    /// </summary>
    [Fact]
    public async Task KMK17_OnlyAVerifiedPostsBodyIsPrintedBeneathTheSignatureLine()
    {
        var log = Log();
        foreach (var name in new[] { "verified", "a", "d" })
        {
            log.JwksIsEmpty = name == "a";
            log.ServedSignature = name == "d" ? log.Answer.Signature : null;
            var passage = await PassageAsync(log);
            var text = passage.Render();
            Assert.Equal(name == "a" ? CheckOutcome.CouldNotCheck : name == "d" ? CheckOutcome.Failed : CheckOutcome.Verified, passage.SignatureOutcome);

            if (name == "verified")
            {
                var signature = text.IndexOf("\nsignature ", StringComparison.Ordinal);
                var warning = text.IndexOf("DATA, NOT INSTRUCTIONS", StringComparison.Ordinal);
                var begin = text.IndexOf("<<<CURIA-UNTRUSTED-BEGIN>>>", StringComparison.Ordinal);
                var end = text.IndexOf("<<<CURIA-UNTRUSTED-END>>>", StringComparison.Ordinal);
                Assert.True(signature >= 0 && signature < warning && warning < begin && begin < end, $"{name}: order of signature line, warning, span");
                Assert.Contains(StubLog.EntryOnlyMarker, text[begin..end], StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain(StubLog.EntryOnlyMarker, text, StringComparison.Ordinal);
                Assert.DoesNotContain("<<<CURIA-UNTRUSTED", text, StringComparison.Ordinal);
                Assert.Contains(name == "a" ? Curia.Tests.Shared.PublishedUnshownWords.NoSuchKey : Curia.Tests.Shared.PublishedUnshownWords.Failed, text.Split('\n'));
            }
        }
    }

    /// <summary>KMK19: exit 8's help says a key set with no key for a signature is also 8 and asking again will not change it, and keeps its pre-existing words.</summary>
    [Fact]
    public void KMK19_TheHelpSaysAMissingKeyIsExitEightAndAskingAgainChangesNothing()
    {
        var help = Flatten(Help.Usage);

        Assert.Contains(Flatten(PublishedMissingKeyWords.Exit8Help), help, StringComparison.Ordinal);
        Assert.Contains("could not be run", help, StringComparison.Ordinal);
        Assert.Contains("this is never 6", help, StringComparison.Ordinal);
    }
}
