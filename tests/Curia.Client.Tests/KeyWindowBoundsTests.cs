using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G148 (R6.31 (rev. 2)): a key's declared window bound that this client cannot read is not evaluable, whatever the post's <c>server_ts</c> and never valid or unbounded; a bound that is absent is no bound. The key set here is
/// JSON read by <c>ForumDocuments.ReadJwks</c>, so the presence of each member is decided where the key is read (trap 364). Expected lines are built from the errata's spans (<see cref="PublishedInstantWords"/>).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class KeyWindowBoundsTests : IDisposable
{
    private const string Kid = "alice-1";
    private const string Readable = "2026-01-01T00:00:00Z";

    private readonly ScreenSigner _signer = new();

    public void Dispose() => _signer.Dispose();

    /// <summary>The bound values of PB: the JSON as served, and the clause the bound's detail says of it (the errata: a quoted text, an empty string, or a member that is not a string).</summary>
    private static readonly (string Name, string Json, string Clause)[] Unreadable =
    [
        ("number", "1", PublishedInstantWords.BoundServedNotAString),
        ("null", "null", PublishedInstantWords.BoundServedNotAString),
        ("true", "true", PublishedInstantWords.BoundServedNotAString),
        ("object", "{}", PublishedInstantWords.BoundServedNotAString),
        ("array", "[]", PublishedInstantWords.BoundServedNotAString),
        ("empty", "\"\"", PublishedInstantWords.BoundServedString(string.Empty)),
        ("trailing space", "\"2026-01-01T00:00:00Z \"", PublishedInstantWords.BoundServedString("2026-01-01T00:00:00Z ")),
        ("leading space", "\" 2026-01-01T00:00:00Z\"", PublishedInstantWords.BoundServedString(" 2026-01-01T00:00:00Z")),
        ("garbage", "\"garbage\"", PublishedInstantWords.BoundServedString("garbage")),
        ("offset-less", "\"2026-01-01T00:00:00\"", PublishedInstantWords.BoundServedString("2026-01-01T00:00:00")),
        ("offset without colon", "\"2026-01-01T00:00:00+0000\"", PublishedInstantWords.BoundServedString("2026-01-01T00:00:00+0000")),
        ("eight fraction digits", "\"2026-01-01T00:00:00.12345678Z\"", PublishedInstantWords.BoundServedString("2026-01-01T00:00:00.12345678Z")),
    ];

    /// <summary>The post instants of PB: inside the window of the readable other bound, after it, before it, and not an instant.</summary>
    private static readonly string[] Served = ["2026-06-01T00:00:00Z", "3000-01-01T00:00:00Z", "1960-01-01T00:00:00Z", "garbage"];

    private ForumJwk KeyFromJson(params (string Member, string Json)[] members)
    {
        var key = _signer.Jwks()[0];
        var sb = new StringBuilder($$"""{"keys":[{"kty":"EC","crv":"P-256","alg":"ES256","kid":"{{Kid}}","x":"{{key.X}}","y":"{{key.Y}}" """);
        foreach (var (member, json) in members) sb.Append(",\"").Append(member).Append("\":").Append(json);
        sb.Append("}]}");
        Assert.True(JsonReader.ParseUnrestricted(Encoding.UTF8.GetBytes(sb.ToString())).TryGetValue(out var value, out var parseError), parseError?.Type);
        Assert.True(ForumDocuments.ReadJwks(value!).TryGetValue(out var keys, out var readError), readError?.Type);
        return keys!.Single();
    }

    private static string BoundLine(string member, string clause) =>
        PublishedInstantWords.Line(PublishedInstantWords.BoundTitle, PublishedInstantWords.BoundDetail(Kid, member, clause));

    public static TheoryData<string, string, string, string> PbRows()
    {
        var rows = new TheoryData<string, string, string, string>();
        foreach (var member in new[] { "curia_not_before", "curia_not_after" })
            foreach (var other in new[] { "readable", "absent" })
                foreach (var (name, _, _) in Unreadable)
                    foreach (var served in Served)
                        rows.Add(member, other, name, served);
        return rows;
    }

    [Theory]
    [MemberData(nameof(PbRows))]
    public void PB_ABoundThatIsPresentAndCannotBeReadIsNotEvaluable_WhateverTheInstant(string member, string other, string name, string served)
    {
        var (_, json, clause) = Unreadable.Single(u => u.Name == name);
        var otherMember = member == "curia_not_before" ? "curia_not_after" : "curia_not_before";
        var members = new List<(string, string)> { (member, json) };
        if (other == "readable") members.Add((otherMember, otherMember == "curia_not_after" ? "\"2999-01-01T00:00:00Z\"" : "\"1970-01-01T00:00:00Z\""));
        var key = KeyFromJson([.. members]);

        var verdict = SignatureCheck.Verify(_signer.Question("t") with { ServerTs = served }, [key]);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.True(verdict.WindowNotEvaluable);
        Assert.False(verdict.Verified);
        Assert.Equal(BoundLine(member, clause), verdict.Detail);
    }

    [Fact]
    public void PB_Order_AnUnreadableBoundAndAnUnreadableInstantTogetherPrintTheBoundTitle_AndNotBeforeIsNamedFirst()
    {
        var key = KeyFromJson(("curia_not_before", "\"garbage\""), ("curia_not_after", "5"));

        var verdict = SignatureCheck.Verify(_signer.Question("t") with { ServerTs = "also garbage" }, [key]);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.Equal(BoundLine("curia_not_before", PublishedInstantWords.BoundServedString("garbage")), verdict.Detail);
    }

    [Fact]
    public void PB_AnUnreadableBoundFollowsTheCauseOfAMissingKey_ItIsOnlyForTheKeyTheSignatureNames()
    {
        var key = KeyFromJson(("curia_not_after", "5")) with { Kid = "someone-else" };

        var verdict = SignatureCheck.Verify(_signer.Question("t"), [key]);

        Assert.True(verdict.KeyAbsent);
        Assert.False(verdict.WindowNotEvaluable);
    }

    // ---- controls (green on base by design) ----

    [Fact]
    public void PBC1_AnActiveKeyWhoseNotAfterIsAbsentIsVerified()
    {
        var key = KeyFromJson(("curia_not_before", "\"1970-01-01T00:00:00.0000000+00:00\""));

        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(_signer.Question("t") with { ServerTs = "2026-06-01T00:00:00.0000000+00:00" }, [key]).Outcome);
    }

    [Fact]
    public void PBC2_AKeyWithNoBoundAtAllIsVerifiedWhateverTheInstant()
    {
        var key = KeyFromJson();

        foreach (var served in new[] { "2026-06-01T00:00:00.0000000+00:00", "2026-06-01T00:00:00", "garbage" })
            Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(_signer.Question("t") with { ServerTs = served }, [key]).Outcome);
    }

    [Fact]
    public void PBC3_AReadableNotAfterAndAnInstantAfterItIsFailedWithTheExistingSentence()
    {
        var key = KeyFromJson(("curia_not_before", "\"1970-01-01T00:00:00Z\""), ("curia_not_after", "\"2026-01-01T00:00:00Z\""));

        var verdict = SignatureCheck.Verify(_signer.Question("t") with { ServerTs = "2026-06-01T00:00:00Z" }, [key]);

        Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
        Assert.Contains("kid=alice-1 was no longer valid at server_ts 2026-06-01T00:00:00.0000000+00:00", verdict.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void PBC4_AReadableNotBeforeAndAnInstantBeforeItIsFailedWithTheExistingSentence()
    {
        var key = KeyFromJson(("curia_not_before", "\"2026-01-01T00:00:00Z\""));

        var verdict = SignatureCheck.Verify(_signer.Question("t") with { ServerTs = "2025-06-01T00:00:00Z" }, [key]);

        Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
        Assert.Contains("kid=alice-1 was not yet valid at server_ts 2025-06-01T00:00:00.0000000+00:00", verdict.Detail, StringComparison.Ordinal);
    }

    // ---- IS3, IS4: a windowed key and an offset-less server_ts ----

    private ForumJwk Windowed() => _signer.Jwks()[0] with { NotBefore = "1970-01-01T00:00:00.0000000+00:00", NotAfter = Readable };

    [Fact]
    public void IS3_AWindowedKeyMetWithAnOffsetLessServerTsIsCouldNotBeChecked_WithTheInstantWords_AndNoContent_AndExit8()
    {
        var post = _signer.Question("t") with { ServerTs = "2026-01-01T00:30:00" };

        var verdict = SignatureCheck.Verify(post, [Windowed()]);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.True(verdict.WindowNotEvaluable);
        Assert.Equal(PublishedInstantWords.Line(PublishedInstantWords.InstantTitle, PublishedInstantWords.InstantDetail(Kid, "1970-01-01T00:00:00.0000000+00:00", Readable, "2026-01-01T00:30:00")), verdict.Detail);

        var passage = ScreenSigner.Passage(post, [Windowed()]);
        Assert.Contains(PublishedUnshownWords.Window, passage.Render().Split('\n'));
        Assert.Equal(8, ExitCode.ForOutcomes(passage.Outcome));
    }

    [Fact]
    public void IS3_TheSameWindowAnUnreadableBoundCarries_PrintsTheSameContentLineAndExit8()
    {
        var key = KeyFromJson(("curia_not_after", "5"));
        var passage = ScreenSigner.Passage(_signer.Question("t"), [key]);

        Assert.Contains(PublishedUnshownWords.Window, passage.Render().Split('\n'));
        Assert.Equal(8, ExitCode.ForOutcomes(passage.Outcome));
    }

    [Fact]
    public void IS4_Control_AKeyWithNoBoundMemberProceedsWhateverTheInstant()
    {
        var key = _signer.Jwks()[0];

        foreach (var served in new[] { "2026-01-01T00:30:00", "2026-01-01T00:30:00Z", "garbage", string.Empty })
            Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(_signer.Question("t") with { ServerTs = served }, [key]).Outcome);
    }

    // ---- PBL: the log route ----

    private static async Task<PostVerification> VerifyAsync(StubLog log)
    {
        var home = Directory.CreateTempSubdirectory("curia-head-store-").FullName;
        try
        {
            var verifier = new PostVerifier(log.Client(), new HeadStore(home));
            var result = await verifier.VerifyAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
            Assert.True(result.TryGetValue(out var verification, out var refusal), refusal?.Summary);
            return verification!;
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    public static TheoryData<string, string> PblRows() => new()
    {
        { "number", "5" },
        { "null", "null" },
        { "empty", "\"\"" },
        { "trailing space", "\"2026-01-01T00:00:00Z \"" },
        { "offset-less", "\"2026-01-01T00:00:00\"" },
    };

    private static JsonValue Value(string json) =>
        JsonReader.ParseUnrestricted(Encoding.UTF8.GetBytes(json)).TryGetValue(out var v, out _) ? v! : throw new InvalidOperationException(json);

    [Theory]
    [MemberData(nameof(PblRows))]
    public async Task PBL_ALoggedKeyWhoseBoundCannotBeReadEndsAsAFailedKeyLine_AndThePostsOwnSignatureStaysVerified(string name, string json)
    {
        using var log = new StubLog();
        log.LogTheBoundKeyWithAWindowMember("curia_not_after", Value(json));

        var result = await VerifyAsync(log);
        _ = name; // the row name labels the served value in the report; the F1 line does not quote it
        Assert.Equal(CheckOutcome.Failed, result.KeyBinding.Outcome);
        // F1 (gate B): a Failed line must not carry the could-not-be-checked title, which says "Nothing failed".
        Assert.DoesNotContain("Nothing failed", result.KeyBinding.Detail, StringComparison.Ordinal);
        Assert.Equal(PublishedInstantWords.LogRouteLine(DisplayLiteral.Of(StubLog.Author), log.KeyIndex), result.KeyBinding.Detail);
        Assert.Equal(CheckOutcome.Verified, result.Signature.Outcome);
        Assert.Equal(CheckOutcome.Failed, result.Overall);
    }

    [Fact]
    public async Task PBL_Control_ALoggedKeyWithAnHonestWindowIsVerified()
    {
        using var log = new StubLog();
        log.LogTheBoundKeyWithAWindowMember("curia_not_after", new JsonValue.String("2999-01-01T00:00:00Z"));

        var result = await VerifyAsync(log);

        Assert.Equal(CheckOutcome.Verified, result.KeyBinding.Outcome);
    }
}
