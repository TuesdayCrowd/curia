using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Json;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G145 (R6.83, R11.166), the log leg: <c>curia verify</c> compares the log entry's own copies of the members the page prints, the entry's <c>server_ts</c> as an instant, and (on the inclusion line) the entry's
/// <c>post_id</c> and <c>aggregate_id</c> with the served post, and fails a difference before the key's binding is looked for. <b>Fixture rule:</b> served = signed, the log's copy differs, and the leaf, the proof and the head
/// are built over the lying copy (an entry edited at the route fails inclusion first and tests nothing of this leg); a fixture whose served member differs from the signed one is already failed by <c>Verify</c> and proves
/// nothing here. The states are ones an honest Forum cannot produce and are built at the client level in the stub, and said so.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedColumnsLogLegTests : IDisposable
{
    private readonly List<StubLog> _logs = [];
    private readonly string _home = Directory.CreateTempSubdirectory("curia-g145-log-").FullName;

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

    private static JsonValue.String Text(string value) => new JsonValue.String(value);

    private const string EntryInstant = "1970-01-01T00:00:00.000000Z";

    private static void AssertLogLegFailed(PostVerification result, string expected)
    {
        Assert.Equal(CheckOutcome.Verified, result.Signature.Outcome);
        Assert.Equal(CheckOutcome.Verified, result.Inclusion.Outcome);
        Assert.Equal(CheckOutcome.Failed, result.KeyBinding.Outcome);
        Assert.Equal(expected, result.KeyBinding.Detail);
        Assert.Equal(CheckOutcome.Failed, result.Lifecycle.Outcome);
        Assert.Equal(CheckOutcome.Failed, result.Overall);
    }

    /// <summary>CL0 (control): the honest stub verifies end to end, its served instant and its entry's differing in spelling for every post (seven digits and an offset against six and Z).</summary>
    [Fact]
    public async Task CL0_TheHonestLogVerifies_AndTheTwoSpellingsOfTheInstantDiffer()
    {
        var log = Log();

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Verified, result.Overall);
        Assert.Equal("1970-01-01T00:00:00.0000000+00:00", System.Text.RegularExpressions.Regex.Match(log.PostJson(), "\"server_ts\":\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value);
        Assert.NotEqual("1970-01-01T00:00:00.0000000+00:00", EntryInstant);
    }

    /// <summary>
    /// CM3v (Gate B row a): a re-filed post is failed on the signature line, naming the column, whatever the key route would have said (keys, none, refused): the comparison needs no key, so a refused key route must not read as
    /// could not be checked and hide the mismatch. The key route is the author's, as KMK20 does for the author.
    /// </summary>
    [Theory]
    [InlineData("keys")]
    [InlineData("none")]
    [InlineData("refused")]
    public async Task CM3v_AReFiledPostIsFailedOnTheSignatureLineWhateverTheKeyRouteWouldHaveSaid(string keyRoute)
    {
        var log = Log(l =>
        {
            l.ServedBoardColumn = "design";
            if (keyRoute == "none") l.JwksIsEmpty = true;
            if (keyRoute == "refused") l.JwksRefusesWith = System.Net.HttpStatusCode.ServiceUnavailable;
        });

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Failed, result.Signature.Outcome);
        Assert.Equal(PublishedColumnWords.SignatureLine("board \"design\"", "board \"b\"")["NOT VERIFIED: ".Length..], result.Signature.Detail);
        Assert.Equal(CheckOutcome.Failed, result.Overall);
    }

    /// <summary>CL1: the entry's payload copy of each member differs from the served (= signed) one: failed, on the key line, naming the member, the leg before the key's binding.</summary>
    [Theory]
    [InlineData("board", "rust", "board \"b\"", "board \"rust\"")]
    [InlineData("kind", "answer", "kind \"question\"", "kind \"answer\"")]
    [InlineData("author", "https://agents.example/mallory", "author \"https://agents.example/alice\"", "author \"https://agents.example/mallory\"")]
    public async Task CL1_ALogCopyThatDiffersFromTheServedMemberIsFailedBeforeTheKeysBinding(string member, string logged, string servedEntry, string loggedEntry)
    {
        var log = Log();
        log.RewriteThePostEntry(e => StubLog.WithPayloadMember(e, member, Text(logged)));

        AssertLogLegFailed(await VerifyAsync(log), PublishedColumnWords.LogSentence(servedEntry, loggedEntry));
    }

    /// <summary>CL1, parent: a root the log records with a parent.</summary>
    [Fact]
    public async Task CL1_ARootTheLogRecordsWithAParentIsFailed()
    {
        var log = Log();
        log.RewriteThePostEntry(e => StubLog.WithPayloadMember(e, "parent", Text("01J0PARENT00000000000000P1")));

        AssertLogLegFailed(await VerifyAsync(log), PublishedColumnWords.LogSentence("no parent", "parent \"01J0PARENT00000000000000P1\""));
    }

    /// <summary>CL1, several: the sentence lists the members in the fixed order.</summary>
    [Fact]
    public async Task CL1_SeveralLogCopiesThatDifferAreListedInOrder()
    {
        var log = Log();
        log.RewriteThePostEntry(e => StubLog.WithPayloadMember(StubLog.WithPayloadMember(e, "board", Text("rust")), "kind", Text("answer")));

        AssertLogLegFailed(await VerifyAsync(log), PublishedColumnWords.LogSentence("kind \"question\"; board \"b\"", "kind \"answer\"; board \"rust\""));
    }

    /// <summary>CL2: a served instant that is not the entry's, an hour on and before: failed, the entry's instant and the served one printed as display literals; the key's binding is not reached.</summary>
    [Theory]
    [InlineData("1970-01-01T01:00:00.0000000+00:00")]
    [InlineData("1969-12-31T23:00:00.0000000+00:00")]
    [InlineData("1970-01-01T00:00:00.0000010+00:00")]
    [InlineData("not a timestamp")]
    [InlineData("1970-01-01T00:00:00")]
    public async Task CL2_AServedInstantThatIsNotTheEntrysIsFailed(string served)
    {
        var log = Log(l => l.ServedServerTs = served);

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Failed, result.KeyBinding.Outcome);
        Assert.Equal(PublishedColumnWords.LogSentence("server_ts \"" + served + "\"", "server_ts \"" + EntryInstant + "\""), result.KeyBinding.Detail);
        Assert.Equal(CheckOutcome.Failed, result.Overall);
    }

    /// <summary>CL2b: the same instant in another spelling, and a sub-microsecond difference, are the same instant: verified. A string comparison goes red here: it would fail every honest post.</summary>
    [Theory]
    [InlineData("1970-01-01T00:00:00.0000000+00:00")]
    [InlineData("1970-01-01T00:00:00.0000009+00:00")]
    [InlineData("1970-01-01T02:00:00.000000+02:00")]
    public async Task CL2b_TheSameInstantInAnotherSpellingIsVerified(string served)
    {
        var log = Log(l => l.ServedServerTs = served);

        Assert.Equal(CheckOutcome.Verified, (await VerifyAsync(log)).Overall);
    }

    /// <summary>
    /// CL2c (moved by errata G148, R6.31 (rev. 2): Gate B fix 6 of G145 read an instant that carries no offset as UTC on both sides; that reading is withdrawn). An instant that carries no offset is not read at all, so it is a difference from any instant, in both
    /// argument orders, on every machine. The last four rows carry an offset on both sides, so that <c>false</c> above is never green only because a side could not be read: the same instant is the same instant in three spellings, and one microsecond is a difference.
    /// </summary>
    [Theory]
    [InlineData("1970-01-01T00:00:00", "1970-01-01T00:00:00.000000Z", false)]
    [InlineData("1970-01-01T00:00:00.0000009", "1970-01-01T00:00:00.000000+00:00", false)]
    [InlineData("1970-01-01T00:00:00", "1970-01-01T00:00:00.000001Z", false)]
    [InlineData("1970-01-01T00:00:00", "1970-01-01T01:00:00.000000+01:00", false)]
    [InlineData("1970-01-01T00:00:00Z", "1970-01-01T00:00:00.000000Z", true)]
    [InlineData("1970-01-01T00:00:00.0000000+00:00", "1970-01-01T00:00:00.000000Z", true)]
    [InlineData("1970-01-01T01:00:00+01:00", "1970-01-01T00:00:00.000000Z", true)]
    [InlineData("1970-01-01T00:00:00.000001Z", "1970-01-01T00:00:00.000000Z", false)]
    public void CL2c_AnInstantWithNoOffsetIsADifferenceOnEveryMachine(string left, string right, bool same)
    {
        Assert.Equal(same, ServedColumns.SameInstant(left, right));
        Assert.Equal(same, ServedColumns.SameInstant(right, left));
    }

    /// <summary>CM5c: the entry's value hostile (a log whose copy carries a line feed, an escape and a bidi override, 300 characters; a carriage return or U+2028 in the entry fails the proof before this leg, so they are not used here): the sentence is one bounded line.</summary>
    [Fact]
    public async Task CM5c_AHostileLogValueStaysOnOneBoundedLine()
    {
        var hostile = "\n\u001b\u202e" + new string((char)120, 1000);
        var log = Log();
        log.RewriteThePostEntry(e => StubLog.WithPayloadMember(e, "board", Text(hostile)));

        var result = await VerifyAsync(log);

        // Non-vacuity: the proof holds over the lying copy, so the key line is failed by this leg and by nothing before it.
        Assert.Equal(CheckOutcome.Verified, result.Inclusion.Outcome);
        Assert.Equal(CheckOutcome.Failed, result.KeyBinding.Outcome);
        var detail = result.KeyBinding.Detail;
        Assert.Contains("records board", detail, StringComparison.Ordinal);
        Assert.All(detail, c => Assert.False(char.IsControl(c), $"U+{(int)c:X4}"));
        Assert.DoesNotContain('\u202e', detail);
        // The fixed words are the errata's span with nothing in its places (authored from the errata, not the code's constant); the entry's value is capped at 80 code units, quoted, with the count of what was cut, and the three control characters in it print as six-character escapes.
        var fixedWords = PublishedColumnWords.LogSentence("board \"b\"", string.Empty).Length;
        Assert.True(detail.Length <= fixedWords + "board ".Length + 80 + 2 + 40 + (3 * 6), $"{detail.Length} code units against {fixedWords} fixed");
    }

    /// <summary>PI1: an entry whose payload <c>post_id</c> or <c>aggregate_id</c> names another post (the leaf, the proof and the head built over it, so the arithmetic holds): failed on the inclusion line, naming the first differing member, and not as "does not carry this post's canonical bytes".</summary>
    [Theory]
    [InlineData("post_id")]
    [InlineData("aggregate_id")]
    public async Task PI1_AnEntryThatNamesAnotherPostIsFailedOnTheInclusionLineAndNamesTheMember(string member)
    {
        const string Other = "01J0000000000000000000000Z";
        var log = Log();
        log.RewriteThePostEntry(e => member == "post_id" ? StubLog.WithPayloadMember(e, "post_id", Text(Other)) : StubLog.WithMember(e, "aggregate_id", Text(Other)));

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Failed, result.Inclusion.Outcome);
        Assert.Equal(PublishedColumnWords.IdSentence(2, member, "\"" + Other + "\"", "\"" + StubLog.PostId + "\""), result.Inclusion.Detail);
        Assert.DoesNotContain("does not carry this post's canonical bytes", result.Inclusion.Detail, StringComparison.Ordinal);
        Assert.Equal(CheckOutcome.Failed, result.Overall);
    }

    /// <summary>PI2: an entry with no <c>aggregate_id</c>, or no payload <c>post_id</c>, is failed (an absent member differs) and says it carries none.</summary>
    [Theory]
    [InlineData("post_id")]
    [InlineData("aggregate_id")]
    public async Task PI2_AnEntryWithNoIdMemberIsFailedAndSaysItCarriesNone(string member)
    {
        var log = Log();
        log.RewriteThePostEntry(e => member == "post_id" ? StubLog.WithPayloadMember(e, "post_id", null) : StubLog.WithMember(e, "aggregate_id", null));

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Failed, result.Inclusion.Outcome);
        Assert.Equal(PublishedColumnWords.IdSentenceAbsent(2, member, "\"" + StubLog.PostId + "\""), result.Inclusion.Detail);
    }

    /// <summary>PI4: an entry of another post (another id and another canonical form) is reported as naming another post, on the inclusion line and on the key and lifecycle lines that run it first, and never as "does not carry this post's canonical bytes": the id comparison is made before the bytes are compared.</summary>
    [Fact]
    public async Task PI4_AnEntryOfAnotherPostIsReportedAsThatAndNotAsDifferingBytes()
    {
        const string Other = "01J0000000000000000000000Z";
        var log = Log();
        log.RewriteThePostEntry(e => StubLog.WithPayloadMember(StubLog.WithMember(e, "aggregate_id", Text(Other)), "canonical", Text("{\"v\":1}")));

        var result = await VerifyAsync(log);

        var sentence = PublishedColumnWords.IdSentence(2, "aggregate_id", "\"" + Other + "\"", "\"" + StubLog.PostId + "\"");
        Assert.Equal(sentence, result.Inclusion.Detail);
        Assert.Equal(sentence, result.KeyBinding.Detail);
        Assert.Equal(CheckOutcome.Failed, result.Lifecycle.Outcome);
    }

    /// <summary>PI3: an entry whose <c>event_id</c> is not the post id, and whose <c>post_id</c> and <c>aggregate_id</c> are, is verified: nothing specifies the event's id as the post's, and a conforming log's entries carry another.</summary>
    [Fact]
    public async Task PI3_AnEntryWhoseEventIdIsNotThePostIdIsVerified()
    {
        var log = Log();
        log.RewriteThePostEntry(e => StubLog.WithMember(e, "event_id", Text("01J0EVENT00000000000000001")));

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Verified, result.Inclusion.Outcome);
        Assert.Equal(CheckOutcome.Verified, result.Overall);
    }

    /// <summary>PI3, from the conformance vectors: the log the vectors' authority holds as conforming carries an event id that is not the post's; the probe reads it from <c>conformance/</c> and not from the code, then verifies the case.</summary>
    [Fact]
    public async Task PI3_AConformingLifecycleLogsEntriesCarryAnEventIdThatIsNotThePostsAndVerify()
    {
        var directory = Path.Combine(LifecycleConformanceTests.Root, "rotation-then-post");
        using var meta = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "meta.json"), TestContext.Current.CancellationToken));
        var index = meta.RootElement.GetProperty("post_index").GetInt64();
        using var entry = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "entries", $"{index}.json"), TestContext.Current.CancellationToken));
        var body = entry.RootElement.GetProperty("entry");
        var postId = body.GetProperty("payload").GetProperty("post_id").GetString();
        Assert.Equal(postId, body.GetProperty("aggregate_id").GetString());
        Assert.NotEqual(postId, body.GetProperty("event_id").GetString());

        using var forum = new LifecycleCaseForum(directory);
        var verifier = new PostVerifier(forum.Client(), new HeadStore(_home));
        var verified = await verifier.VerifyAsync(forum.Post(), TestContext.Current.CancellationToken);

        Assert.Equal(CheckOutcome.Verified, verified.Inclusion.Outcome);
        Assert.Equal(CheckOutcome.Verified, verified.Overall);
    }
}
