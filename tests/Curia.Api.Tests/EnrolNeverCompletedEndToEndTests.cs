using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Curia.Client;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// NCP14 (errata G139, R10.132, R11.107 (rev.)): the shipped <c>curia</c> command, run as a child process, against the real Forum on a real socket. Three facts: a refusal that leaves a profile, which is marked and then completed
/// once the Forum lets it in; a refusal for what the profile names, whose later pages carry no word of another holder's key; and an answer the client lost, which the client cannot tell from a refusal and so never says "do not enrol again" about.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class EnrolNeverCompletedEndToEndTests(EnrolmentOpenKestrelFixture open, EnrolmentClosedKestrelFixture closed)
    : IClassFixture<EnrolmentOpenKestrelFixture>, IClassFixture<EnrolmentClosedKestrelFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-g139-e2e-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private Task<(int Exit, string Stdout, string Stderr)> RunAsync(ForumFixture forum, params string[] args) => CuriaProcess.RunAsync(forum, _home, Ct, args);

    private string Identity(string slug) => Path.Combine(new ProfileStore(_home).DirectoryFor(slug), "identity.json");

    /// <summary>The Footnote span filled for the profile; <c>&lt;next command&gt;</c> is <c>Next command, new identity</c> with the eight hexadecimal digits the <paramref name="page"/> printed (errata G146: matched by pattern, then used).</summary>
    private string Footnote(string slug, string agentId, string forum, string page)
    {
        var hex = System.Text.RegularExpressions.Regex.Match(page, $"--agent '{slug}-([0-9a-f]{{8}})'", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
        Assert.Equal(8, hex.Length);
        var origin = new Uri(forum).GetLeftPart(UriPartial.Authority);
        return PublishedEnrolmentWords.Footnote
            .Replace("<next command>", PublishedEnrolmentWords.NextCommandNewIdentity.Replace("<command>", $"curia enrol --agent '{slug}-{hex}' --agent-id '{agentId}-{hex}' --forum '{origin}'", StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("<command>", $"curia enrol --agent '{slug}' --agent-id '{agentId}' --forum '{origin}'", StringComparison.Ordinal)
            .Replace("<directory>", "\"" + new ProfileStore(_home).DirectoryFor(slug) + "\"", StringComparison.Ordinal);
    }

    private static string Hash(string directory) =>
        string.Join('\n', Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => Path.GetRelativePath(directory, f) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));

    private static void AssertNoRefusedWords(string text)
    {
        foreach (var phrase in new[] { "do not enrol again", "do not retry", "cannot get a token" })
            Assert.DoesNotContain(phrase, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NCP14_1_ARefusedProfileIsMarkedThenCompletedOnceTheForumLetsItIn()
    {
        _ = open.Services;
        _ = closed.Services;
        var slug = "g139a" + Guid.NewGuid().ToString("N")[..6];
        var agentId = "urn:curia:agent:" + slug;

        var refused = await RunAsync(closed, "enrol", "--agent", slug, "--forum", closed.PublicOrigin);
        Assert.Equal(4, refused.Exit);
        Assert.Contains("Enrolment is closed at this Forum", refused.Stderr, StringComparison.Ordinal);

        var whoami = await RunAsync(closed, "whoami", "--agent", slug);
        Assert.Contains("NOT COMPLETED", whoami.Stdout, StringComparison.Ordinal);
        Assert.Contains("ENROLMENT NOT COMPLETED", (await RunAsync(closed, "agents")).Stdout, StringComparison.Ordinal);

        var budget = await RunAsync(closed, "budget", "--agent", slug);
        Assert.Contains(Footnote(slug, agentId, closed.PublicOrigin, budget.Stderr), budget.Stderr, StringComparison.Ordinal);
        AssertNoRefusedWords(budget.Stderr);
        Assert.Equal(8, budget.Exit);

        // The Forum opens: the same profile is pointed at it (the operator's act is a different Forum configuration here, so the profile's Forum member is the one thing edited).
        var identity = JsonNode.Parse(await File.ReadAllTextAsync(Identity(slug), Ct))!.AsObject();
        identity["forum"] = open.PublicOrigin;
        await File.WriteAllTextAsync(Identity(slug), identity.ToJsonString(), Ct);

        var continued = await RunAsync(open, "enrol", "--agent", slug, "--forum", open.PublicOrigin);
        Assert.True(continued.Exit == 0, continued.Stdout + continued.Stderr);
        Assert.Contains("continuing an enrollment", continued.Stdout, StringComparison.Ordinal);

        var after = await RunAsync(open, "whoami", "--agent", slug);
        Assert.Matches("enrolled  \"[^\"]+\"  \\(", after.Stdout);
        Assert.DoesNotContain("NOT COMPLETED", after.Stdout, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync(open, "budget", "--agent", slug)).Exit);
    }

    [Fact]
    public async Task NCP14_2_ANamesRefusalLeavesAProfileWhosePagesCarryNoWordOfTheOtherHoldersKey()
    {
        _ = open.Services;
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var (a, b, c) = ("g139a" + suffix, "g139b" + suffix, "g139c" + suffix);
        var agentA = "urn:curia:agent:" + a;

        Assert.Equal(0, (await RunAsync(open, "enrol", "--agent", a, "--forum", open.PublicOrigin)).Exit);
        var aKid = JsonNode.Parse(await File.ReadAllTextAsync(Identity(a), Ct))!["kid"]!.GetValue<string>();

        var names = await RunAsync(open, "enrol", "--agent", b, "--agent-id", agentA, "--forum", open.PublicOrigin);
        Assert.Equal(3, names.Exit);
        Assert.Contains("already-enrolled", names.Stderr, StringComparison.Ordinal);

        var budget = await RunAsync(open, "budget", "--agent", b);
        Assert.Contains(Footnote(b, agentA, open.PublicOrigin, budget.Stderr), budget.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("SIGNING KEY NOT LIVE", budget.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(aKid, budget.Stderr, StringComparison.Ordinal);
        AssertNoRefusedWords(budget.Stderr);
        var keys = await RunAsync(open, "keys", "--agent", b);
        Assert.DoesNotContain(aKid, keys.Stdout + keys.Stderr, StringComparison.Ordinal);
        Assert.Equal(8, keys.Exit);

        var before = Hash(new ProfileStore(_home).DirectoryFor(b));
        var other = await RunAsync(open, "enrol", "--agent", b, "--agent-id", "urn:curia:agent:" + c, "--forum", open.PublicOrigin);
        Assert.Equal(2, other.Exit);
        Assert.Contains("records no completed enrolment", other.Stderr, StringComparison.Ordinal);
        Assert.Equal(before, Hash(new ProfileStore(_home).DirectoryFor(b)));

        var fresh = await RunAsync(open, "enrol", "--agent", c, "--agent-id", "urn:curia:agent:" + c, "--forum", open.PublicOrigin);
        Assert.True(fresh.Exit == 0, fresh.Stdout + fresh.Stderr);
    }

    [Fact]
    public async Task NCP14_3_ALostAnswerIsAProfileTheClientCannotTellFromARefusalAndTheTokenStillWorks()
    {
        _ = open.Services;
        var slug = "g139l" + Guid.NewGuid().ToString("N")[..6];

        Assert.Equal(0, (await RunAsync(open, "enrol", "--agent", slug, "--forum", open.PublicOrigin)).Exit);
        var identity = JsonNode.Parse(await File.ReadAllTextAsync(Identity(slug), Ct))!.AsObject();
        Assert.True(identity.Remove("enrolled_at"));
        await File.WriteAllTextAsync(Identity(slug), identity.ToJsonString(), Ct);

        var whoami = await RunAsync(open, "whoami", "--agent", slug);
        Assert.Contains("NOT COMPLETED", whoami.Stdout, StringComparison.Ordinal);
        AssertNoRefusedWords(whoami.Stdout);

        // The client does not preflight: the Forum knows the key, so the token verb works.
        var budget = await RunAsync(open, "budget", "--agent", slug);
        Assert.True(budget.Exit == 0, budget.Stdout + budget.Stderr);

        var again = await RunAsync(open, "enrol", "--agent", slug, "--forum", open.PublicOrigin);
        Assert.True(again.Exit == 0, again.Stdout + again.Stderr);
        Assert.Contains("continuing an enrollment", again.Stdout, StringComparison.Ordinal);
        AssertNoRefusedWords(again.Stdout + again.Stderr);
        Assert.DoesNotContain("NOT COMPLETED", (await RunAsync(open, "whoami", "--agent", slug)).Stdout, StringComparison.Ordinal);
    }
}
