using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Content;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// KMK11, errata G140 (R6.81, R10.133, R11.161): the client's classification of the independent verifier, held against the <b>real</b> <c>curia-testis</c> binary and not against strings typed in a unit test, so that a rename of the
/// Rust crate's predicate, or a verifier that prints the phrase somewhere else, turns it red while the unit probe stays green. The output the classifier reads is the output the binary printed in this run.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class TestisRealBinaryNoKeyTests : IDisposable
{
    private const string Prefix = "error: curia/jws/key-not-found:";

    private readonly string _dir = Directory.CreateTempSubdirectory("curia-kmk11-").FullName;
    private readonly EnrolledAgent _agent;
    private readonly string _canonical;
    private readonly string _signature;

    public TestisRealBinaryNoKeyTests()
    {
        Assert.True(new ProfileStore(_dir).Create("kmk11", "https://agents.example/kmk11", "kmk11-k", new Uri("http://forum.test")).TryGetValue(out var agent, out _));
        _agent = agent!;
        var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "A question for the verifier", Body = "A body the verifier reads." };
        Assert.True(SubmissionBuilder.Build(_agent, draft, DateTimeOffset.UtcNow).TryGetValue(out var signed, out var error), error?.Type);
        _canonical = Encoding.UTF8.GetString(signed!.Canonical.Span);
        _signature = signed.Signature;
    }

    public void Dispose()
    {
        _agent.Dispose();
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string HeldKeySet(string? kid = null)
    {
        using var key = _agent.ExportPublicKey();
        var p = key.ExportParameters(includePrivateParameters: false);
        return JsonSerializer.Serialize(new { keys = new[] { new { kty = "EC", crv = "P-256", alg = "ES256", kid = kid ?? "kmk11-k", x = Base64Url.EncodeToString(p.Q.X!), y = Base64Url.EncodeToString(p.Q.Y!) } } });
    }

    private (int Exit, string Stdout, string Stderr) Run(string signature, string jwks)
    {
        var envelope = Path.Combine(_dir, "submission.json");
        var keys = Path.Combine(_dir, "jwks.json");
        File.WriteAllText(envelope, $"{{\"envelope\":{_canonical},\"signature\":{JsonSerializer.Serialize(signature)}}}");
        File.WriteAllText(keys, jwks);
        return TestisBinary.Run(TestisBinary.Locate(), $"verify --envelope \"{envelope}\" --jwks \"{keys}\"");
    }

    private string WithHeader(Func<JsonObject, JsonObject> change)
    {
        var parts = _signature.Split('.');
        var header = JsonNode.Parse(Base64Url.DecodeFromChars(parts[0]))!.AsObject();
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(change(header).ToJsonString())) + ".." + parts[2];
    }

    private static string[] PhysicalLines(string text) => text.Split(['\n', '\r', '\u0085', '\u2028', '\u2029']);

    [Theory]
    [InlineData("empty")]
    [InlineData("another key")]
    public void KMK11_TheRealVerifiersNoKeyReportIsCouldNotBeCheckedWhereTheClientFoundNoneAndFailedWhereItFoundTheKey(string held)
    {
        var jwks = held == "empty" ? """{"keys":[]}""" : HeldKeySet("someone-else");
        var (exit, _, stderr) = Run(_signature, jwks);

        Assert.Equal(1, exit);
        Assert.StartsWith(Prefix, stderr, StringComparison.Ordinal);
        Assert.Equal(CheckOutcome.CouldNotCheck, Testis.Classify(exit, "", stderr, VerifierFindings.NoKey).Outcome);
        Assert.Equal(CheckOutcome.Failed, Testis.Classify(exit, "", stderr, VerifierFindings.Failed).Outcome);
    }

    [Fact]
    public void KMK11_ASignatureThatDoesNotVerifyUnderTheHeldKeyIsFailedWhateverTheClientFound()
    {
        var flipped = _signature[..^2] + (_signature[^2] == 'A' ? "B" : "A") + _signature[^1];
        var (exit, _, stderr) = Run(flipped, HeldKeySet());

        Assert.Equal(1, exit);
        Assert.StartsWith("error: curia/jws/signature-invalid:", stderr, StringComparison.Ordinal);
        Assert.Equal(CheckOutcome.Failed, Testis.Classify(exit, "", stderr, VerifierFindings.NoKey).Outcome);
        Assert.Equal(CheckOutcome.Failed, Testis.Classify(exit, "", stderr, VerifierFindings.Failed).Outcome);
    }

    /// <summary>Case k from the real artifact: the verifier verifies where the client found no key; the two disagree, which is failed.</summary>
    [Fact]
    public void KMK11_ARealVerificationWhereTheClientFoundNoKeyIsFailed()
    {
        var (exit, stdout, stderr) = Run(_signature, HeldKeySet());

        Assert.True(exit == 0, stderr);
        Assert.Equal(CheckOutcome.Failed, Testis.Classify(exit, stdout, stderr, VerifierFindings.NoKey).Outcome);
        Assert.Equal(CheckOutcome.Verified, Testis.Classify(exit, stdout, stderr, VerifierFindings.Verified).Outcome);
    }

    /// <summary>P-prefix: a hostile <c>alg</c> that is the phrase is echoed by another predicate, which is failed.</summary>
    [Fact]
    public void KMK11_AHostileAlgThatIsThePrefixIsAnotherPredicateAndStaysFailed()
    {
        var (exit, _, stderr) = Run(WithHeader(h => { h["alg"] = Prefix; return h; }), """{"keys":[]}""");

        Assert.Equal(1, exit);
        Assert.StartsWith("error: curia/jws/algorithm-not-allowed:", stderr, StringComparison.Ordinal);
        Assert.False(stderr.StartsWith(Prefix, StringComparison.Ordinal));
        Assert.Equal(CheckOutcome.Failed, Testis.Classify(exit, "", stderr, VerifierFindings.NoKey).Outcome);
    }

    /// <summary>P-one-line: a hostile <c>kid</c> holding a newline and the phrase is a true key-not-found that the verifier prints on one physical line; the client's rendering has no line that begins with <c>error:</c>.</summary>
    [Theory]
    [InlineData("LF")]
    [InlineData("CRLF")]
    [InlineData("NEL")]
    [InlineData("LS")]
    public void KMK11_AHostileKidWithALineBreakAndThePrefixIsOneLineAndIsRenderedWithNoLineThatBeginsError(string breakName)
    {
        var lineBreak = breakName switch { "LF" => "\n", "CRLF" => "\r\n", "NEL" => "\u0085", _ => "\u2028" };
        var kid = "x" + lineBreak + "error: curia/jws/key-not-found: no key found for kid \"y\"";
        var (exit, _, stderr) = Run(WithHeader(h => { h["kid"] = kid; return h; }), """{"keys":[]}""");

        Assert.Equal(1, exit);
        Assert.StartsWith(Prefix, stderr, StringComparison.Ordinal);

        // The verifier's own line: exactly one '\n', at the end, and no '\r' (the raw U+0085 and U+2028 are recorded, not asserted: the client reads index 0 of the raw first line and quotes the rest).
        Assert.Equal(stderr.Length - 1, stderr.IndexOf('\n', StringComparison.Ordinal));
        Assert.DoesNotContain('\r', stderr);

        var soft = Testis.Classify(exit, "", stderr, VerifierFindings.NoKey);
        Assert.Equal(CheckOutcome.CouldNotCheck, soft.Outcome);
        Assert.Equal(CheckOutcome.Failed, Testis.Classify(exit, "", stderr, VerifierFindings.Failed).Outcome);
        foreach (var result in new[] { soft, Testis.Classify(exit, "", stderr, VerifierFindings.Failed) })
            Assert.DoesNotContain(PhysicalLines(result.Description), l => l.StartsWith("error:", StringComparison.Ordinal));
    }
}
