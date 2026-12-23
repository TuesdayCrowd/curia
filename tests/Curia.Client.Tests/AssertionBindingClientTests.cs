using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Curia.Client;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// R5.30 (errata G158): every client assertion names, in <c>cnf.jkt</c>, the RFC 7638 thumbprint of the key that signs the proof. The builders are called directly, over profiles the test made, so
/// nothing here reads an assertion off a client run. The expected thumbprint is the test's own computation; the Forum's comparison of the client's value with its own is D29's fact in the Api tests.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class AssertionBindingClientTests : IDisposable
{
    private static readonly Uri Forum = new("http://forum.test");

    private static readonly Uri TokenEndpoint = new("http://forum.test/oauth/token");

    private readonly string _root = Directory.CreateTempSubdirectory("curia-binding-tests-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static JsonElement Segment(string compact, int index) => JsonDocument.Parse(Base64Url.DecodeFromChars(compact.Split('.')[index])).RootElement.Clone();

    /// <summary>RFC 7638 over the proof header's <c>jwk</c>, computed here: the required members of an EC key in lexicographic order.</summary>
    private static string OfTheProofKey(string proof)
    {
        var jwk = Segment(proof, 0).GetProperty("jwk");
        var canonical = $"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{jwk.GetProperty("x").GetString()}\",\"y\":\"{jwk.GetProperty("y").GetString()}\"}}";
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    [Theory]
    [InlineData("in-process")]
    [InlineData("external")]
    public void R5_30_AB6_TheAssertionNamesTheKeyThatSignsTheProof(string custody)
    {
        var store = new ProfileStore(_root);
        using var process = TestSigner.Create("held-kid-binding");
        EnrolledAgent agent;
        if (custody == "external")
        {
            Assert.True(ExternalSigner.Describe(process.Command).TryGetValue(out var held, out var described), described?.Detail);
            Assert.True(store.Create("bound", "urn:curia:agent:bound", Forum, held!).TryGetValue(out var made, out var failed), failed?.Detail);
            agent = made!;
        }
        else
        {
            Assert.True(store.Create("bound", "urn:curia:agent:bound", "bound-kid", Forum).TryGetValue(out var made, out var failed), failed?.Detail);
            agent = made!;
        }

        using (agent)
        {
            var signer = new DpopSigner(agent);
            var now = DateTimeOffset.UtcNow;
            var assertion = signer.ClientAssertion(TokenEndpoint, now);
            var proof = signer.Proof("POST", TokenEndpoint, now);

            var cnf = Segment(assertion, 1).GetProperty("cnf");
            Assert.Equal(OfTheProofKey(proof), cnf.GetProperty("jkt").GetString());
        }
    }

    /// <summary>AB7: the client's thumbprint of the example key of RFC 9449 section 5 is the value that RFC states for it.</summary>
    [Fact]
    public void R5_30_AB7_TheThumbprintOfTheRfc9449ExampleKeyIsTheRfcs()
    {
        using var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = Base64Url.DecodeFromChars("l8tFrhx-34tV3hRICRDY9zCkDlpBhF42UQUfWVAWBFs"),
                Y = Base64Url.DecodeFromChars("9VE4jf_Ok_o64zbTTlcuNJajHmt6v9TDVrU0CdvGRDA"),
            },
        });

        Assert.Equal("0ZcOCORZNYy-DWpqq30jZyJGHTN0d2HglBV3uiguA4I", EnrollmentProof.Thumbprint("ES256", key.ExportSubjectPublicKeyInfo()));
    }
}
