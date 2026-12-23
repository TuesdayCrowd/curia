using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>One request a stand-in Forum received (errata G146): the origin it was made at, its method and path, whether it carried an <c>Authorization</c> header, and what the command had printed when it arrived.</summary>
internal sealed record EnrolSeen(string Origin, string Method, string Path, bool Authorization, string StdoutSoFar);

/// <summary>
/// A Forum as <c>curia enrol</c> meets it at one origin, for the probes of errata G146 (R11.107 (rev. 2), R11.168): the nonce route, the enrolment route verified by <see cref="EnrollProofVerifier"/> for <b>this origin's</b> audience, a
/// closed mode (the Forum's own <c>403</c> at the nonce), scripted refusals, a mode that drops the answer to one enrolment, and the receipt in the Forum's own spelling. <b>The receipt's <c>enrolled_at</c> is copied from the
/// recorded real answer (the stage's <c>TASK0.md</c> part 2: six fractional digits and <c>+00:00</c>), never typed</b> (trap 348); <c>EF14</c> holds the stub to that shape.
/// </summary>
internal sealed class OriginForum
{
    /// <summary>The <c>enrolled_at</c> a real Forum answered, copied from the recorded run.</summary>
    internal const string RecordedEnrolledAt = "2026-12-20T20:31:19.838162+00:00";

    private readonly HashSet<string> _current = new(StringComparer.Ordinal);
    private readonly Queue<(int Status, string Type)> _script = new();
    private int _issued;

    internal OriginForum(string origin)
    {
        Origin = origin;
        Verifier = new EnrollProofVerifier(origin + "/v1/agents", () => DateTimeOffset.UtcNow, _current.Contains);
    }

    internal string Origin { get; }

    internal EnrollProofVerifier Verifier { get; }

    /// <summary>The Forum's own closure: the nonce is a <c>403</c> of type <c>curia/enrol/closed</c>.</summary>
    internal bool Closed { get; set; }

    /// <summary>Nothing answers: every request fails at the transport.</summary>
    internal bool Unreachable { get; set; }

    /// <summary>The token endpoint refuses the client (<c>invalid_client</c>), as a Forum does for a key it does not hold: a token verb's refusal then ends with the never-completed footnote.</summary>
    internal bool RefuseToken { get; set; }

    /// <summary>The next enrolment is registered and its answer is lost (a transport failure after the Forum recorded it).</summary>
    internal bool DropNextAnswer { get; set; }

    /// <summary>The Forum's own rule for an identifier (the published refusals of R4.51): given the agent id, the status and type it refuses with, or null to accept it. Applied before anything is registered.</summary>
    internal Func<string, (int Status, string Type)?>? RefuseIdentifier { get; set; }

    internal int Registered { get; private set; }

    internal void Refuse(int status, string type) => _script.Enqueue((status, type));

    internal HttpResponseMessage Handle(HttpRequestMessage request)
    {
        if (Unreachable) throw new HttpRequestException("Connection refused (stand-in)");

        var path = request.RequestUri!.AbsolutePath;
        if (path == "/oauth/token")
            return RefuseToken ? ScriptedForum.Problem(401, "invalid_client", "The client could not be authenticated") : ScriptedForum.Json(200, ScriptedForum.TokenJson);

        if (request.Method == HttpMethod.Get && path == "/v1/enroll/nonce")
        {
            if (Closed) return ScriptedForum.Problem(403, "curia/enrol/closed", "Enrolment is closed");
            var nonce = "g146-nonce-" + (++_issued);
            _current.Add(nonce);
            return ScriptedForum.Json(200, $$"""{"nonce":"{{nonce}}","expires_at":"2099-01-01T00:00:00.0000000+00:00"}""");
        }

        if (request.Method == HttpMethod.Post && path == "/v1/agents")
        {
            var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()).RootElement;
            var proof = body.TryGetProperty("proof", out var p) ? p.GetString() : null;

            if (_script.TryDequeue(out var scripted)) return ScriptedForum.Problem(scripted.Status, scripted.Type, "A refusal");

            if (RefuseIdentifier?.Invoke(body.GetProperty("agent_id").GetString()!) is { } byRule) return ScriptedForum.Problem(byRule.Status, byRule.Type, "A refusal");

            var slug = Verifier.Verify(
                body.GetProperty("agent_id").GetString()!,
                body.GetProperty("alg").GetString()!,
                body.GetProperty("kid").GetString()!,
                Convert.FromBase64String(body.GetProperty("public_key").GetString()!),
                proof);
            if (slug is not null) return ScriptedForum.Problem(400, "curia/enroll/" + slug);

            Registered++;
            if (DropNextAnswer)
            {
                DropNextAnswer = false;
                throw new HttpRequestException("The answer was lost (stand-in)");
            }

            return ScriptedForum.Json(201,
                $$"""{"agent_id":"{{body.GetProperty("agent_id").GetString()}}","kid":"{{body.GetProperty("kid").GetString()}}","enrolled_at":"{{RecordedEnrolledAt}}","owner_verified":false}""");
        }

        return ScriptedForum.Problem(404, "curia/posts/not-found", "No such post");
    }
}

/// <summary>
/// A client home and the stand-in Forums a command reaches through the <c>Program.HttpClientFactory</c> seam, one per origin: <see cref="RunAsync"/> runs the real command in process with <c>CURIA_CLIENT_HOME</c> at the home and
/// <c>CURIA_FORUM</c> as the probe says, and every request is recorded with the origin it was made at. The caller is in the <c>console</c> collection.
/// </summary>
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "A response the handler returns is disposed by the HttpClient that reads it.")]
internal sealed class EnrolWorld : HttpMessageHandler
{
    private readonly Dictionary<string, OriginForum> _forums = new(StringComparer.Ordinal);
    private Func<string>? _stdout;

    internal EnrolWorld()
    {
        Home = Directory.CreateTempSubdirectory("curia-g146-").FullName;
    }

    internal string Home { get; }

    internal ProfileStore Store => new(Home);

    internal List<EnrolSeen> Seen { get; } = [];

    /// <summary>The stand-in at <paramref name="origin"/> (<c>https://forum-a.test</c>), made on first use.</summary>
    internal OriginForum Forum(string origin)
    {
        if (!_forums.TryGetValue(origin, out var forum)) _forums[origin] = forum = new OriginForum(origin);
        return forum;
    }

    /// <summary>
    /// A profile that never completed its enrolment, stored as a client from before R4.52 (errata G155) made it: <c>curia enrol</c> now refuses to create one with such a name, and continues one that exists without
    /// re-checking it. A test whose subject is what the Forum answers such a name seeds it here and runs <c>enrol</c> again.
    /// </summary>
    internal void SeedProfile(string slug, string agentId, string forum)
    {
        Xunit.Assert.True(Store.Create(slug, agentId, slug + "-kid", new Uri(forum)).TryGetValue(out var made, out var error), error?.Title);
        made!.Dispose();
    }

    internal int RequestsAt(string origin) => Seen.Count(s => string.Equals(s.Origin, origin, StringComparison.Ordinal));

    internal int RequestsWithAuthorization() => Seen.Count(s => s.Authorization);

    /// <summary>Runs <c>curia</c> with <paramref name="args"/>; <paramref name="ambient"/> is <c>CURIA_FORUM</c> (null removes it).</summary>
    internal async Task<(int Exit, string Stdout, string Stderr)> RunAsync(string? ambient, params string[] args) => await RunInAsync(Home, ambient, args).ConfigureAwait(false);

    internal async Task<(int Exit, string Stdout, string Stderr)> RunInAsync(string home, string? ambient, params string[] args)
    {
        var savedHome = Environment.GetEnvironmentVariable("CURIA_CLIENT_HOME");
        var savedForum = Environment.GetEnvironmentVariable("CURIA_FORUM");
        var savedFactory = Program.HttpClientFactory;
        var (savedOut, savedError) = (Console.Out, Console.Error);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", home);
            Environment.SetEnvironmentVariable("CURIA_FORUM", ambient);
            Program.HttpClientFactory = forum => new HttpClient(new NonDisposing(this)) { BaseAddress = forum, Timeout = TimeSpan.FromSeconds(30) };
            _stdout = stdout.ToString;
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var exit = await Program.RunAsync(args).ConfigureAwait(false);
            return (exit, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            _stdout = null;
            Console.SetOut(savedOut);
            Console.SetError(savedError);
            Program.HttpClientFactory = savedFactory;
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", savedHome);
            Environment.SetEnvironmentVariable("CURIA_FORUM", savedForum);
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var origin = uri.GetLeftPart(UriPartial.Authority);
        Seen.Add(new EnrolSeen(origin, request.Method.Method, uri.AbsolutePath, request.Headers.Authorization is not null, _stdout?.Invoke() ?? string.Empty));
        return Task.FromResult(Forum(origin).Handle(request));
    }

    /// <summary>A hash of every file under <paramref name="directory"/>: its path and its bytes, so any file written, changed or removed changes it.</summary>
    internal static string Hash(string directory)
    {
        if (!Directory.Exists(directory)) return "(absent)";
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(directory, file) + "\n"));
            sha.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    internal string Listing() => string.Join('\n', Directory.EnumerateFileSystemEntries(Home, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Home, f)).Order(StringComparer.Ordinal));

    internal string IdentityText(string slug) => File.ReadAllText(Path.Combine(Store.DirectoryFor(slug), "identity.json"));

    internal AgentProfile Profile(string slug)
    {
        Assert.True(Store.ReadProfile(slug).TryGetValue(out var profile, out var error), error?.Title);
        return profile!;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Directory.Exists(Home)) Directory.Delete(Home, recursive: true);
        base.Dispose(disposing);
    }

    private sealed class NonDisposing(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) => base.Dispose(false);
    }
}

/// <summary>The page values a probe fills the spans of R10.139 words with: display literals as the client writes them.</summary>
internal static class EnrolWords
{
    internal const string UsageTemplate = "curia enrol --agent <name> --forum <origin>";

    internal static string Lit(string value) => DisplayLiteral.Of(value);

    internal static string Fill(string span, params (string Name, string Value)[] values)
    {
        foreach (var (name, value) in values) span = span.Replace("<" + name + ">", value, StringComparison.Ordinal);
        return span;
    }
}
