using System.Diagnostics.CodeAnalysis;
using System.Net;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G140 (R6.81, R11.161) through <see cref="PostVerifier"/>: it reports the verdict's own outcome and cause, a mismatch first and without a key fetch, and the key-binding check over the
/// log's own key stays failed. The key set is served by the stub, whose knobs author each state; the expected words are the errata's spans.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class PostVerifierMissingKeyTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-head-store-").FullName;
    private readonly List<StubLog> _logs = [];

    public void Dispose()
    {
        foreach (var log in _logs) log.Dispose();
        Directory.Delete(_home, recursive: true);
    }

    private StubLog Log()
    {
        var log = new StubLog();
        _logs.Add(log);
        return log;
    }

    private async Task<PostVerification> VerifyAsync(StubLog log)
    {
        var verifier = new PostVerifier(log.Client(), new HeadStore(_home));
        var result = await verifier.VerifyAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(result.TryGetValue(out var verification, out var refusal), refusal?.Summary);
        return verification!;
    }

    [Fact]
    public async Task KMK6a_AKeySetWithNoKeysIsCouldNotBeCheckedWithTheCauseAndTheRetryWords()
    {
        var log = Log();
        log.JwksIsEmpty = true;

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Signature.Outcome);
        Assert.True(result.Signature.KeyAbsent);
        Assert.Contains("the Forum published no keys at all", result.Signature.Detail, StringComparison.Ordinal);
        Assert.EndsWith(PublishedMissingKeyWords.DetailSuffix, result.Signature.Detail, StringComparison.Ordinal);
        Assert.Equal(CheckOutcome.CouldNotCheck, result.Overall);
    }

    [Fact]
    public async Task KMK6b_AKeySetThatHoldsNoKeyForTheKidIsCouldNotBeCheckedNotFailed()
    {
        var log = Log();
        log.ServedKid = "someone-else-01";

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Signature.Outcome);
        Assert.True(result.Signature.KeyAbsent);
        Assert.Contains("curia/client/no-key-for-post", result.Signature.Detail, StringComparison.Ordinal);
        Assert.EndsWith(PublishedMissingKeyWords.DetailSuffix, result.Signature.Detail, StringComparison.Ordinal);
        Assert.Equal(CheckOutcome.CouldNotCheck, result.KeyBinding.Outcome);
        Assert.Equal(CheckOutcome.CouldNotCheck, result.Overall);
    }

    [Fact]
    public async Task KMK6f_AWindowThatCannotBeEvaluatedIsCouldNotBeCheckedAndNotAnAbsence()
    {
        var log = Log();
        log.ServedServerTs = "not a timestamp";

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Signature.Outcome);
        Assert.False(result.Signature.KeyAbsent);
        Assert.DoesNotContain("retry", result.Signature.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KMK6cd_AKeyTheSetNamesThatIsOutOfWindowOrDoesNotVerifyStaysFailed()
    {
        var early = Log();
        early.ServedServerTs = "1969-12-31T00:00:00Z";
        var earlyResult = await VerifyAsync(early);
        Assert.Equal(CheckOutcome.Failed, earlyResult.Signature.Outcome);
        Assert.False(earlyResult.Signature.KeyAbsent);
        Assert.Equal(CheckOutcome.Failed, earlyResult.Overall);

        var forged = Log();
        forged.ServedSignature = forged.Submission.Signature[..^2] + (forged.Submission.Signature[^2] == 'A' ? "B" : "A") + forged.Submission.Signature[^1];
        var forgedResult = await VerifyAsync(forged);
        Assert.Equal(CheckOutcome.Failed, forgedResult.Signature.Outcome);
        Assert.False(forgedResult.Signature.KeyAbsent);
        Assert.Equal(CheckOutcome.Failed, forgedResult.Overall);
    }

    [Fact]
    public async Task KMK6v_AnOrdinaryPostIsVerified()
    {
        var result = await VerifyAsync(Log());

        Assert.Equal(CheckOutcome.Verified, result.Signature.Outcome);
        Assert.False(result.Signature.KeyAbsent);
    }

    [Fact]
    public async Task KMK6e_AKeySetThatCouldNotBeFetchedIsCouldNotBeCheckedWithItsOwnWordsAndNoRetryClause()
    {
        var log = Log();
        log.JwksRefusesWith = HttpStatusCode.ServiceUnavailable;

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Signature.Outcome);
        Assert.False(result.Signature.KeyAbsent);
        Assert.DoesNotContain(PublishedMissingKeyWords.DetailSuffix, result.Signature.Detail, StringComparison.Ordinal);
    }

    /// <summary>R6.81: a post whose signed envelope names another author than the one it is served as is failed, whether the key route serves keys, none or refuses, and the key route is never asked.</summary>
    [Theory]
    [InlineData("keys")]
    [InlineData("none")]
    [InlineData("refused")]
    public async Task KMK20_AMismatchedPostIsFailedWithoutAKeyFetchWhateverTheKeyRouteWouldHaveSaid(string keyRoute)
    {
        var log = Log();
        log.ServedAs = "https://agents.example/mallory";
        if (keyRoute == "none") log.JwksIsEmpty = true;
        if (keyRoute == "refused") log.JwksRefusesWith = HttpStatusCode.ServiceUnavailable;

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Failed, result.Signature.Outcome);
        Assert.Contains("curia/client/author-mismatch", result.Signature.Detail, StringComparison.Ordinal);
        Assert.False(result.Signature.KeyAbsent);
        Assert.Equal(CheckOutcome.Failed, result.Overall);
        Assert.DoesNotContain(log.Requests, r => r.Contains("/v1/jwks", StringComparison.Ordinal) && r.Contains("mallory", StringComparison.Ordinal));
    }

    [Fact]
    public async Task KMK20_APostServedWithNoAuthorThatTheEnvelopeNamesIsFailedNotTheNamesNoAuthorCouldNotCheck()
    {
        var log = Log();
        log.ServedAs = string.Empty;

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Failed, result.Signature.Outcome);
        Assert.Contains("curia/client/author-mismatch", result.Signature.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// KMK7, a control: the key-binding check's key is the log's, the <c>kid</c> the post's own, and a log that accepted the post under another key is a contradiction and not an absence. It stays failed
    /// however the signature check reports a key the set does not name.
    /// </summary>
    [Fact]
    public async Task KMK7_ALogThatAcceptedThePostUnderAnotherKeyStaysFailed()
    {
        var log = Log();
        log.LogThePostUnderAnotherKey();

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Failed, result.KeyBinding.Outcome);
        Assert.Equal(CheckOutcome.Failed, result.Overall);
    }

    /// <summary>KMK15 (iii), for the verifier: the key route is asked for exactly the attribution the post is served as (R11.161), the contract <see cref="SignatureCheck.Verify"/>'s comparison relies on.</summary>
    [Fact]
    public async Task KMK15_TheKeyRouteIsAskedForTheAttributionAndNoOtherAgent()
    {
        var log = Log();

        await VerifyAsync(log);

        var asked = log.Queries.Where(q => q.Contains("agent=", StringComparison.Ordinal)).Distinct().ToList();
        Assert.NotEmpty(asked);
        Assert.All(asked, q => Assert.Contains("agent=" + Uri.EscapeDataString(StubLog.Author), q, StringComparison.Ordinal));
    }

    /// <summary>
    /// KMK7b: a served <c>server_ts</c> that does not parse is a difference from the log entry's instant (errata G145, R11.166), so the log leg fails on it and the key-binding line says the post was served differently from the
    /// log entry. The words are the errata's span, read through <see cref="PublishedColumnWords"/>. The key-binding mapping of a window this client cannot evaluate (FMK9) is not reachable through <see cref="PostVerifier"/>:
    /// the one input that makes a window unevaluable is the input the log leg fails first.
    /// </summary>
    [Fact]
    public async Task KMK7b_ALogsBoundKeyWhoseWindowCannotBeEvaluatedStaysFailedOnTheKeyBindingLine()
    {
        var log = Log();
        log.LogTheBoundKeyWithAWindow("1970-01-01T00:00:00Z");
        log.ServedServerTs = "not a timestamp";

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Failed, result.KeyBinding.Outcome);
        Assert.Equal(PublishedColumnWords.LogSentence("server_ts \"not a timestamp\"", "server_ts \"1970-01-01T00:00:00.000000Z\""), result.KeyBinding.Detail);
    }
}
