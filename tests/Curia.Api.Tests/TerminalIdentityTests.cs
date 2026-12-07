using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Curia.Domain.Primitives;
using Curia.OperatorTool;
using Curia.Tests.Shared;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>The Forum on a real socket, for the real client in a child process (END1).</summary>
public sealed class TerminalIdentityFixture : ForumFixture
{
    public TerminalIdentityFixture() => UseReservedKestrelPort();
}

/// <summary>
/// END1 and END2 (errata G116, D131, R4.49): the property "no path registers a key for an identity whose keys are all ended, mints it a token or accepts a post under it", asserted across every path
/// that can write or honour a key, on the real client over a real socket. The expected verdicts are written from R4.49's text (the log is unchanged, the key set lists no live key, a token is refused, a post
/// is refused), and the path list is the route table's (END1b): a route added under <c>/v1/agents</c> or the token endpoint without a row here fails the build. END2 is the positive control: the same paths on
/// an identity with a live key succeed, so a refusal is not a broken route.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class TerminalIdentityTests(TerminalIdentityFixture forum) : IClassFixture<TerminalIdentityFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-end1-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private async Task<(int Exit, string Stdout, string Stderr)> CuriaAsync(params string[] args)
    {
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        return await CuriaProcess.RunAsync(_home, Ct, args);
    }

    private async Task<int> OperatorAsync(string? logPem, string? declarationPem, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync(
            args, forum.ConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct,
            readLogSigningKeyPem: () => logPem,
            readDeclarationSigningKeyPem: () => declarationPem);
        Assert.True(exit == 0, "harness: operator " + args[0] + ": " + stdout + stderr);
        return exit;
    }

#pragma warning disable CA2100 // test SQL built from identifiers this class generated itself
    private async Task<long> Scalar(string sql)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    private async Task Exec(string sql)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
#pragma warning restore CA2100

    private async Task<(string Slug, string AgentId, string Kid)> EnrolledAsync(string stem, bool rotated)
    {
        var slug = stem + "-" + Guid.NewGuid().ToString("N")[..8];
        var enrolled = await CuriaAsync("enrol", "--agent", slug, "--forum", Address);
        Assert.True(enrolled.Exit == 0, "harness: enrol: " + enrolled.Stdout + enrolled.Stderr);
        var ask = await CuriaAsync("ask", "--agent", slug, "--forum", Address, "--board", "end1-" + slug, "--new-board", "--title", "How should a nightly backup be verified " + slug, "--body", "Restoring into a scratch database and counting rows is slow; is there a cheaper check that still catches a truncated dump " + slug + "?");
        Assert.True(ask.Exit == 0, "harness: ask: " + ask.Stdout + ask.Stderr);
        if (rotated)
        {
            var rotation = await CuriaAsync("rotate", "--agent", slug, "--forum", Address);
            Assert.True(rotation.Exit == 0, "harness: rotate: " + rotation.Stdout + rotation.Stderr);
        }

        var identity = JsonNode.Parse(await File.ReadAllTextAsync(IdentityPath(slug), Ct))!;
        return (slug, $"urn:curia:agent:{slug}", identity["kid"]!.GetValue<string>());
    }

    private string IdentityPath(string slug) => Path.Combine(_home, "agents", slug, "identity.json");

    /// <summary>A copy of a profile that records no enrollment (the form <c>curia enrol</c> continues), with its own keys.</summary>
    private async Task<string> ContinuableCopyAsync(string slug, string agentId)
    {
        var copy = slug + "-c" + Guid.NewGuid().ToString("N")[..4];
        var source = Path.Combine(_home, "agents", slug);
        var target = Path.Combine(_home, "agents", copy);
        Directory.CreateDirectory(target);
        foreach (var file in new[] { "signing-key.pem", "dpop-key.pem" }) File.Copy(Path.Combine(source, file), Path.Combine(target, file));
        Directory.CreateDirectory(Path.Combine(target, "acts"));
        var identity = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(source, "identity.json"), Ct))!.AsObject();
        identity["agent_id"] = agentId;
        foreach (var member in new[] { "enrolled_at", "retained_keys", "lifecycle_acts" }) identity.Remove(member);
        await File.WriteAllTextAsync(Path.Combine(target, "identity.json"), identity.ToJsonString(), Ct);
        return copy;
    }

    private async Task DeclareAllAsync(string agentId, string firstKid)
    {
        var declarationPem = await DeclarationKeyHost.PemAsync(forum, Ct);
        var first = await Scalar($"select min(seq) from events where aggregate_id = '{agentId}' and event_type = 'agent.key-bound'");
        var index = await Scalar($"select count(*) from events where seq > 0 and seq < {first}");
        await OperatorAsync(null, declarationPem, "compromise", "--agent", agentId, "--kid", firstKid, "--from-index", index.ToString(CultureInfo.InvariantCulture), "--reason", "owner-reported", "--operator", "ops");
        await OperatorAsync(LogSigningKey.GeneratePem(), null, "sign-head", "--by", "ops");
    }

    private async Task<(long Events, long Active)> StateAsync(string slug, string agentId)
    {
        var events = await Scalar("select count(*) from events");
        var keys = await CuriaAsync("keys", "--agent", slug, "--forum", Address);
        // The key set's own word, read through the real route and not through the page.
        var body = await forum.Client.GetStringAsync($"/v1/jwks?agent={Uri.EscapeDataString(agentId)}", Ct);
        var active = Regex.Count(body, "\"curia_status\"\\s*:\\s*\"active\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.True(keys.Exit is 6 or 0, "harness: keys: " + keys.Stdout + keys.Stderr);
        return (events, active);
    }

    [Fact]
    public async Task R4_49_END1_NoPathRegistersAKeyMintsATokenOrAcceptsAPostForAnIdentityWhoseKeysAreAllEnded()
    {
        var scene = await EnrolledAsync("end1", rotated: true);
        var retained = JsonNode.Parse(await File.ReadAllTextAsync(IdentityPath(scene.Slug), Ct))!["retained_keys"]!.AsArray()[0]!["kid"]!.GetValue<string>();
        await DeclareAllAsync(scene.AgentId, retained);
        var before = await StateAsync(scene.Slug, scene.AgentId);
        Assert.Equal(0, before.Active);

        var paths = new List<(string Name, Func<Task<(int Exit, string Stdout, string Stderr)>> Run)>
        {
            ("token mint", () => CuriaAsync("budget", "--agent", scene.Slug, "--forum", Address)),
            ("post", () => CuriaAsync("ask", "--agent", scene.Slug, "--forum", Address, "--board", "end1-" + scene.Slug, "--title", "A question after the ending about checkpoint intervals " + scene.Slug, "--body", "Long checkpoint intervals trade recovery time for write smoothing; which setting is used for write heavy loads " + scene.Slug + "?")),
            ("rotate", () => CuriaAsync("rotate", "--agent", scene.Slug, "--forum", Address)),
            ("retire", () => CuriaAsync("retire", "--agent", scene.Slug, "--forum", Address, "--kid", retained)),
            ("use-key", () => CuriaAsync("use-key", "--agent", scene.Slug, "--forum", Address, "--kid", retained)),
            ("repeat enrolment, same profile", () => CuriaAsync("enrol", "--agent", scene.Slug, "--forum", Address)),
            ("fresh bytes, new kid", () => CuriaAsync("enrol", "--agent", scene.Slug + "-n", "--agent-id", scene.AgentId, "--forum", Address)),
            ("fresh bytes, bound kid", () => CuriaAsync("enrol", "--agent", scene.Slug + "-k", "--agent-id", scene.AgentId, "--kid", scene.Kid, "--forum", Address)),
        };

        foreach (var path in paths)
        {
            var run = await path.Run();
            var after = await StateAsync(scene.Slug, scene.AgentId);
            Assert.True(run.Exit != 0, $"{path.Name}: exit {run.Exit}, expected a refusal\n{run.Stdout}{run.Stderr}");
            Assert.True(before == after, $"{path.Name}: the log or the key set moved: {before} became {after}");
        }

        // The lost-row restoration (R4.31): the store's row is lost, the key is re-presented by a continued profile. The Forum may restore its own row; the fold does not honour it.
        await Exec($"delete from agent_keys where agent_id = '{scene.AgentId}'");
        var continued = await ContinuableCopyAsync(scene.Slug, scene.AgentId);
        var restored = await CuriaAsync("enrol", "--agent", continued, "--agent-id", scene.AgentId, "--forum", Address);
        var mint = await CuriaAsync("budget", "--agent", scene.Slug, "--forum", Address);
        var post = await CuriaAsync("ask", "--agent", scene.Slug, "--forum", Address, "--board", "end1-" + scene.Slug, "--title", "A question after a restoration about vacuum settings " + scene.Slug, "--body", "Autovacuum scale factors on a table with heavy updates: what keeps bloat bounded without starving foreground queries " + scene.Slug + "?");
        var final = await StateAsync(scene.Slug, scene.AgentId);

        Assert.True(restored.Exit == 6, $"restoration: exit {restored.Exit}, expected 6\n{restored.Stdout}{restored.Stderr}");
        Assert.True(mint.Exit != 0 && post.Exit != 0, $"restoration: a token or a post was accepted: {mint.Exit}, {post.Exit}");
        Assert.True(before == final, $"restoration: the log or the key set moved: {before} became {final}");
    }

    [Fact]
    public async Task R4_49_END2_ThePositiveControlTheSamePathsOnAnIdentityWithALiveKeySucceed()
    {
        var scene = await EnrolledAsync("end2", rotated: false);
        var budget = await CuriaAsync("budget", "--agent", scene.Slug, "--forum", Address);
        var post = await CuriaAsync("ask", "--agent", scene.Slug, "--forum", Address, "--board", "end1-" + scene.Slug, "--title", "A control question about index bloat " + scene.Slug, "--body", "Reindexing a busy table concurrently takes hours; what do others do to keep the lock window short " + scene.Slug + "?");
        var rotation = await CuriaAsync("rotate", "--agent", scene.Slug, "--forum", Address);
        var continued = await ContinuableCopyAsync(scene.Slug, scene.AgentId);
        var repeat = await CuriaAsync("enrol", "--agent", continued, "--agent-id", scene.AgentId, "--forum", Address);

        Assert.Equal([0, 0, 0], [budget.Exit, post.Exit, rotation.Exit]);
        Assert.True(repeat.Exit == 0 && repeat.Stdout.Contains("enrolled  ", StringComparison.Ordinal), $"a continued profile with a live key is enrolled as before: {repeat.Exit}\n{repeat.Stdout}{repeat.Stderr}");
    }

    [Fact]
    public async Task R4_49_END9_ACompletedEnrolOfAContinuedProfileWithAnEndedKeyIsNotReportedAsEnrolled()
    {
        var scene = await EnrolledAsync("end9", rotated: true);
        var retained = JsonNode.Parse(await File.ReadAllTextAsync(IdentityPath(scene.Slug), Ct))!["retained_keys"]!.AsArray()[0]!["kid"]!.GetValue<string>();
        await DeclareAllAsync(scene.AgentId, retained);
        var continued = await ContinuableCopyAsync(scene.Slug, scene.AgentId);

        var run = await CuriaAsync("enrol", "--agent", continued, "--agent-id", scene.AgentId, "--forum", Address);

        var line = PublishedEndedIdentity.NotEnrolled()
            .Replace("<agent>", Curia.Canon.Json.DisplayLiteral.Of(scene.AgentId), StringComparison.Ordinal)
            .Replace("<standing>", "lists it as " + Curia.Canon.Json.DisplayLiteral.Of("compromised"), StringComparison.Ordinal);
        Assert.Equal(6, run.Exit);
        Assert.DoesNotContain("enrolled  ", run.Stdout, StringComparison.Ordinal);
        Assert.Contains(line + "\n" + PublishedEndedIdentity.ThreeLines(), run.Stderr.Replace("\r", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("enrolled_at", await File.ReadAllTextAsync(IdentityPath(continued), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public void R4_49_END1b_EveryRouteThatCanRegisterAKeyOrMintATokenHasARowInTheCensus()
    {
        var sources = forum.Services.GetServices<EndpointDataSource>();
        var found = sources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => $"{m} {e.RoutePattern.RawText}"))
            .Where(r => r.Contains("/v1/agents", StringComparison.Ordinal) || r.Contains("/oauth/token", StringComparison.Ordinal) || r.Contains("/v1/enroll", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
        string[] census =
        [
            "GET /v1/enroll/nonce",          // the nonce for an enrolment proof: registers nothing
            "POST /oauth/token",             // token mint: END1 'token mint'
            "POST /v1/agents",               // enrolment: END1 repeat, fresh bytes, restoration
            "POST /v1/agents/{id}/keys",     // rotation: END1 'rotate'
            "POST /v1/agents/{id}/keys/{kid}/retire", // retirement: END1 'retire'
        ];
        Assert.Equal(census.Order(StringComparer.Ordinal).ToArray(), found);
    }
}
