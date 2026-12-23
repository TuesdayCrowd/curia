using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// The shared scene of errata G139's probes (NCP3 to NCP10): a Forum on a real socket that refuses an enrolment in one of five ways, answers the token endpoint <c>invalid_client</c> and serves ANOTHER holder's
/// key set at <c>/v1/jwks</c>, and the real <c>curia</c> command run in a child process. A leftover profile is made by the real <c>enrol</c> meeting the refusal, never by a fixture with its recording removed (trap 348).
/// </summary>
internal sealed class NeverCompletedKit : IDisposable
{
    internal const string AgentId = "urn:curia:agent:a";

    /// <summary>The five refusals: the state name, the status, the type, the exit the refusal gives, and whether the Forum answers at the nonce (the Forum's own closure) and not at the enrolment.</summary>
    internal static readonly (string Name, int Status, string Type, int Exit, bool AtNonce)[] Refusals =
    [
        ("N1 already-enrolled", 409, "curia/enroll/already-enrolled", 3, false),
        ("N2 identifier-reserved", 409, "curia/enroll/identifier-reserved", 3, false),
        ("N3 edge closed", 403, "curia/edge/enrolment-closed", 4, false),
        ("N4 forum closed", 403, "curia/enrol/closed", 4, true),
        ("N5 proof window", 400, "curia/enroll/proof-window", 3, false),
    ];

    internal const string StrangerKid = "stranger-key-9f3a";

    private static readonly string[] Forbidden = ["do not enrol again", "do not retry", "cannot get a token"];

    private readonly List<string> _homes = [];

    internal NeverCompletedKit()
    {
        Forum = new ListenerForum
        {
            Token = () => (401, Problem("invalid_client", "The client could not be authenticated")),
        };
    }

    internal ListenerForum Forum { get; }

    /// <summary>What the Forum answers at the nonce and the enrolment routes; a refusal is scripted by <see cref="Refuse"/>.</summary>
    internal void Refuse((string Name, int Status, string Type, int Exit, bool AtNonce) refusal) =>
        Forum.Answer = (method, path) => (method, path) switch
        {
            ("GET", "/v1/enroll/nonce") when refusal.AtNonce => (refusal.Status, Problem(refusal.Type, "refused")),
            ("GET", "/v1/enroll/nonce") => (200, """{"nonce":"n1","expires_at":"2099-01-01T00:00:00.0000000+00:00"}"""),
            ("POST", "/v1/agents") => (refusal.Status, Problem(refusal.Type, "refused")),
            ("GET", "/v1/jwks") => (200, StrangerKeySet()),
            _ => (404, Problem("curia/request/no-route", "No route")),
        };

    /// <summary>The Forum lets an enrolment through (a continuation that succeeds).</summary>
    internal void Accept() =>
        Forum.Answer = (method, path) => (method, path) switch
        {
            ("GET", "/v1/enroll/nonce") => (200, """{"nonce":"n1","expires_at":"2099-01-01T00:00:00.0000000+00:00"}"""),
            ("POST", "/v1/agents") => (201, $$"""{"agent_id":"{{AgentId}}","kid":{{SentKid()}},"enrolled_at":"2026-01-01T00:00:00.0000000+00:00","owner_verified":false}"""),
            _ => (404, Problem("curia/request/no-route", "No route")),
        };

    /// <summary>The <c>kid</c> of the enrolment being answered, as the Forum echoes it (errata G159: a receipt naming another is not believed).</summary>
    private string SentKid()
    {
        using var body = System.Text.Json.JsonDocument.Parse(Forum.LastBody);
        return System.Text.Json.JsonSerializer.Serialize(body.RootElement.GetProperty("kid").GetString());
    }

    internal static string Problem(string type, string title) => $$"""{"type":"{{type}}","title":"{{title}}","detail":null}""";

    /// <summary>Another holder's key set: an active key of another kid, and a lifecycle act this profile did not make, so that every finding of the key pages would fire on it.</summary>
    internal static string StrangerKeySet() =>
        KeyActDouble.KeySetJson([new KeyActDouble.Key(StrangerKid, 1)], [0, 1, 5]);

    internal string NewHome()
    {
        var home = System.IO.Directory.CreateTempSubdirectory("curia-g139-").FullName;
        _homes.Add(home);
        return home;
    }

    internal static Task<(int Exit, string Stdout, string Stderr)> RunAsync(string home, params string[] args) => CliHome.RunInAsync(home, args);

    /// <summary>A leftover profile <c>b</c> made by the real <c>enrol</c> meeting <paramref name="refusal"/>; the precondition that it records no enrolment and the refusal's own exit are asserted here, so a probe over it cannot be vacuous.</summary>
    internal async Task<string> LeftoverAsync((string Name, int Status, string Type, int Exit, bool AtNonce) refusal)
    {
        Refuse(refusal);
        var home = NewHome();
        var (exit, _, stderr) = await RunAsync(home, "enrol", "--agent", "b", "--agent-id", AgentId, "--forum", Forum.Address.ToString().TrimEnd('/'));
        Assert.True(exit == refusal.Exit, $"{refusal.Name}: enrol exited {exit}, expected {refusal.Exit}: {stderr}");
        Assert.True(new ProfileStore(home).ReadProfile("b").TryGetValue(out var profile, out var error), error?.Title);
        Assert.True(ProfileEnrolment.NeverCompleted(profile!), $"{refusal.Name}: the leftover records an enrolment");
        Assert.Null(profile!.EnrolledAt);
        return home;
    }

    internal static string ProfileDirectory(string home, string slug = "b") => new ProfileStore(home).DirectoryFor(slug);

    /// <summary>The Footnote span the errata publishes, filled for the leftover profile <c>b</c> of <paramref name="home"/>.</summary>
    internal string ExpectedCommand => $"curia enrol --agent 'b' --agent-id '{AgentId}' --forum '{Forum.Address.ToString().TrimEnd('/')}'";

    /// <summary>
    /// The Footnote span filled for the leftover profile <c>b</c> of <paramref name="home"/>. <c>&lt;next command&gt;</c> is the sentence <c>Next command, new identity</c> with the eight hexadecimal digits the <paramref name="page"/> printed
    /// (a run draws them at random: the pattern is matched, then the value used).
    /// </summary>
    internal string ExpectedFootnote(string home, string page)
    {
        var hex = Regex.Match(page, "--agent 'b-([0-9a-f]{8})'", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
        Assert.Equal(8, hex.Length);
        var identity = PublishedEnrolmentWords.NextCommandNewIdentity
            .Replace("<command>", $"curia enrol --agent 'b-{hex}' --agent-id '{AgentId}-{hex}' --forum '{Forum.Address.ToString().TrimEnd('/')}'", StringComparison.Ordinal);
        return PublishedEnrolmentWords.Footnote
            .Replace("<next command>", identity, StringComparison.Ordinal)
            .Replace("<command>", ExpectedCommand, StringComparison.Ordinal)
            .Replace("<directory>", "\"" + ProfileDirectory(home) + "\"", StringComparison.Ordinal);
    }

    internal int Reads(string path) => Forum.Requests.Count(r => r.EndsWith(" " + path, StringComparison.Ordinal));

    internal static void AssertNoRefusedWords(string text)
    {
        foreach (var phrase in Forbidden) Assert.DoesNotContain(phrase, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SIGNING KEY NOT LIVE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("FOREIGN", text, StringComparison.Ordinal);
        Assert.DoesNotContain("COMPROMISE DECLARED", text, StringComparison.Ordinal);
        Assert.DoesNotContain(StrangerKid, text, StringComparison.Ordinal);
    }

    internal static int Count(string text, string part) => Regex.Count(text, Regex.Escape(part), RegexOptions.CultureInvariant);

    /// <summary>A profile that recorded its enrolment, as <c>enrol</c> completing it does, signing with a kid the stranger's key set does not list (G125's shape).</summary>
    internal string EnrolledHome(string slug = "b")
    {
        var home = NewHome();
        var store = new ProfileStore(home);
        Assert.True(store.Create(slug, AgentId, "held-kid-1", Forum.Address).TryGetValue(out var agent, out var error), error?.Title);
        using (agent) store.RecordEnrollment(agent!.Profile, "2026-01-01T00:00:00Z");
        return home;
    }

    public void Dispose()
    {
        Forum.Dispose();
        foreach (var home in _homes) System.IO.Directory.Delete(home, recursive: true);
    }
}
