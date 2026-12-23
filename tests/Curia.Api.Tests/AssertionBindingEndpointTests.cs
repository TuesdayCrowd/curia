using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Curia.Api.Tests.Fuzz;
using Microsoft.AspNetCore.TestHost;
using Xunit;

using Probe = Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// R5.29 (errata G158) at the real token endpoint. Every key is the test's own: a refusal is shown by an assertion that names another of the test's keys than the one that signs the proof.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed partial class AssertionBindingEndpointTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string Missing = "curia/authn/assertion-cnf-missing";

    private const string Mismatch = "curia/authn/assertion-cnf-mismatch";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static string Refusal() => $"{{\"error\":\"invalid_client\",\"error_description\":\"{PublishedDescription()}\"}}";

    /// <summary>The description as errata G158 publishes it, read from the errata and never from the code.</summary>
    private static string PublishedDescription()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var lines = File.ReadAllLines(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
        var start = Assert.Single(Enumerable.Range(0, lines.Length), i => lines[i].StartsWith("**R5.29 words.**", StringComparison.Ordinal));
        var paragraph = string.Join(' ', lines.Skip(start).TakeWhile(l => l.Length > 0));
        return Assert.Single(DescriptionSpan().Matches(paragraph)).Groups["span"].Value;
    }

    [GeneratedRegex(@"\*Description:\*\s+`(?<span>[^`]+)`")]
    private static partial Regex DescriptionSpan();

    private static Action<JsonObject> Names(string jkt) => payload => payload["cnf"] = new JsonObject { ["jkt"] = jkt };

    private static DpopClient AnotherClient() => DpopClient.For(ForumAgent.Create("urn:curia:agent:other-key", "other-key"), System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256));

    private async Task<SceneActor> EnrolAsync(string name) => await AcceptedAnswerScene.EnrolAsync(forum, name, Ct);

    [Fact]
    public async Task R5_29_AB1_AB9_AnAssertionNamingAnotherKeyThanTheProofsIsRefusedWithThePublishedWords()
    {
        await using var captured = new CapturedForum(forum);
        var actor = await EnrolAsync("bind-ab1");
        var assertion = actor.Dpop.ClientAssertion(Probe.TokenEndpoint, forum.Now, Names(AnotherClient().DpopThumbprint));

        var mark = captured.Log.Mark();
        var (status, body) = await actor.Dpop.RequestTokenAsync(captured.Client, Probe.TokenEndpoint, forum.Now, actor.Agent.AgentId, assertion, Ct);

        Assert.Equal($"401 {Refusal()}", $"{(int)status} {body}");
        Assert.Equal(Mismatch, captured.Log.SingleType(mark, 5001));
    }

    [Theory]
    [InlineData("no cnf", Missing)]
    [InlineData("cnf a string", Missing)]
    [InlineData("cnf an array", Missing)]
    [InlineData("cnf null", Missing)]
    [InlineData("no jkt", Missing)]
    [InlineData("jkt a number", Missing)]
    [InlineData("jkt an object", Missing)]
    [InlineData("jkt an array", Missing)]
    [InlineData("jkt null", Missing)]
    [InlineData("jkt empty", Mismatch)]
    public async Task R5_29_AB2_AB9_AnAbsentOrMisshapenConfirmationIsRefusedWithTheSameBytes(string shape, string slug)
    {
        await using var captured = new CapturedForum(forum);
        var actor = await EnrolAsync("bind-ab2");
        var right = actor.Dpop.DpopThumbprint;
        var assertion = actor.Dpop.ClientAssertion(Probe.TokenEndpoint, forum.Now, payload =>
        {
            switch (shape)
            {
                case "no cnf": payload.Remove("cnf"); break;
                case "cnf a string": payload["cnf"] = right; break;
                case "cnf an array": payload["cnf"] = new JsonArray(right); break;
                case "cnf null": payload["cnf"] = null; break;
                case "no jkt": payload["cnf"] = new JsonObject(); break;
                case "jkt a number": payload["cnf"] = new JsonObject { ["jkt"] = 1 }; break;
                case "jkt an object": payload["cnf"] = new JsonObject { ["jkt"] = new JsonObject() }; break;
                case "jkt an array": payload["cnf"] = new JsonObject { ["jkt"] = new JsonArray(right) }; break;
                case "jkt null": payload["cnf"] = new JsonObject { ["jkt"] = null }; break;
                default: payload["cnf"] = new JsonObject { ["jkt"] = string.Empty }; break;
            }
        });

        var mark = captured.Log.Mark();
        var (status, body) = await actor.Dpop.RequestTokenAsync(captured.Client, Probe.TokenEndpoint, forum.Now, actor.Agent.AgentId, assertion, Ct);

        Assert.Equal($"401 {Refusal()}", $"{(int)status} {body}");
        Assert.Equal(slug, captured.Log.SingleType(mark, 5001));
    }

    [Fact]
    public async Task R5_29_AB3_ARefusedAssertionsJtiIsNotSpent()
    {
        var actor = await EnrolAsync("bind-ab3");
        var jti = Guid.NewGuid().ToString("N");
        var other = AnotherClient().DpopThumbprint;
        var wrong = actor.Dpop.ClientAssertion(Probe.TokenEndpoint, forum.Now, p => { p["jti"] = jti; p["cnf"] = new JsonObject { ["jkt"] = other }; });
        var right = actor.Dpop.ClientAssertion(Probe.TokenEndpoint, forum.Now, p => p["jti"] = jti);

        var (refused, refusedBody) = await actor.Dpop.RequestTokenAsync(forum.Client, Probe.TokenEndpoint, forum.Now, actor.Agent.AgentId, wrong, Ct);
        var (accepted, acceptedBody) = await actor.Dpop.RequestTokenAsync(forum.Client, Probe.TokenEndpoint, forum.Now, actor.Agent.AgentId, right, Ct);

        Assert.Equal($"401 {Refusal()}", $"{(int)refused} {refusedBody}");
        Assert.True(accepted == HttpStatusCode.OK, $"the second assertion with the same jti: expected 200, actual {(int)accepted} {acceptedBody}");
    }

    [Fact]
    public async Task R5_29_AB4_TheRefusalReadsNothingOfTheLogAndSpendsNoProofJti()
    {
        var counter = new Counter();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.CountRequestReads(counter)));
        using var client = host.CreateClient();
        var actor = await EnrolAsync("bind-ab4");
        var proof = actor.Dpop.Proof("POST", Probe.TokenEndpoint, forum.Now);
        var wrong = actor.Dpop.ClientAssertion(Probe.TokenEndpoint, forum.Now, Names(AnotherClient().DpopThumbprint));

        counter.Count = 0;
        var refused = await DpopClient.RequestTokenReplyAsync(client, actor.Agent.AgentId, wrong, proof, Ct);
        var reads = counter.Count;

        Assert.True(refused.Status == 401, $"expected 401, actual {refused.Says}");
        Assert.True(reads == 0, $"reads of the log by the refused request: expected 0, actual {reads}");
        var served = await DpopClient.RequestTokenReplyAsync(client, actor.Agent.AgentId, actor.Dpop.ClientAssertion(Probe.TokenEndpoint, forum.Now), proof, Ct);
        Assert.True(served.Status == 200, $"the same proof with a matching assertion: expected 200, actual {served.Says}");
        Assert.True(counter.Count >= 1, "the counter saw no read of the served request, so it measured nothing");
    }

    [Fact]
    public async Task R5_29_AB10_TheTokensConfirmationIsTheAssertionsAndTheProofKeys()
    {
        var actor = await EnrolAsync("bind-ab10");
        var assertion = actor.Dpop.ClientAssertion(Probe.TokenEndpoint, forum.Now);
        var proof = actor.Dpop.Proof("POST", Probe.TokenEndpoint, forum.Now);

        var served = await DpopClient.RequestTokenReplyAsync(forum.Client, actor.Agent.AgentId, assertion, proof, Ct);
        Assert.True(served.Status == 200, $"expected 200, actual {served.Says}");
        using var reply = JsonDocument.Parse(served.Body);
        var token = JwsBuilder.Segment(reply.RootElement.GetProperty("access_token").GetString()!, 1)["cnf"]!["jkt"]!.GetValue<string>();

        var asserted = JwsBuilder.Segment(assertion, 1)["cnf"]!["jkt"]!.GetValue<string>();
        var jwk = JwsBuilder.Segment(proof, 0)["jwk"]!.AsObject();
        var canonical = $"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{jwk["x"]}\",\"y\":\"{jwk["y"]}\"}}";
        var ofProofKey = JwsBuilder.B64(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

        Assert.Equal(asserted, token);
        Assert.Equal(ofProofKey, token);
    }
}
