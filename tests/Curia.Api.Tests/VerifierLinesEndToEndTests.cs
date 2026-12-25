using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using Curia.Client;
using Curia.Domain.Content;
using Curia.OperatorTool;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// UV8, errata G144 (R6.82, R10.137, R11.165): the stage's end-to-end, a real Forum on a real socket, the shipped <c>curia</c> binary as a child process and the <b>real</b> <c>curia-testis</c>. States are rows appended
/// through the Forum's own event store, never an edit of <c>events</c>: <b>v</b> an honestly enrolled identity's post (the control); <b>m</b> a post alice signed, served as bob, whose key set holds alice's key under alice's
/// <c>kid</c> (the planted state of G140, so the real verifier exits 0 for it: <b>m is a state an honest Forum does not produce</b>). A forwarding proxy in front of the Forum counts the key-route requests and, for
/// <c>m</c>, answers 503 for bob's key set (a stand-in for a refusing Forum, not a Forum's page). The expected lines are the errata's spans; the exits are literals.
/// Each test has its own Forum and database: UV8 drops the key store's constraint, after which no agent can enrol there.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Scratch listener owned by the test's using.")]
[SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A proxy's accept loop ends when its listener closes.")]
public sealed class VerifierLinesEndToEndTests : IAsyncLifetime
{
    private static readonly string LogKeyPem = LogSigningKey.GeneratePem();

    private readonly string _agents = Directory.CreateTempSubdirectory("curia-uv8-agents-").FullName;
    private readonly string _home = Directory.CreateTempSubdirectory("curia-uv8-home-").FullName;
    private readonly List<IDisposable> _owned = [];
    private readonly MissingKeyKestrelFixture _forum = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Address => _forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    public ValueTask InitializeAsync() => _forum.InitializeAsync();

    public async ValueTask DisposeAsync()
    {
        foreach (var owned in _owned) owned.Dispose();
        Directory.Delete(_agents, recursive: true);
        Directory.Delete(_home, recursive: true);
        await _forum.DisposeAsync();
    }

    private EnrolledAgent NewAgent(string stem)
    {
        var slug = $"{stem}-{Guid.NewGuid().ToString("N")[..8]}";
        Assert.True(new ProfileStore(_agents).Create(slug, $"urn:curia:agent:{slug}", $"{slug}-k", _forum.Client.BaseAddress!).TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        return agent!;
    }

    private async Task<EnrolledAgent> EnrolledAsync(string stem)
    {
        var agent = NewAgent(stem);
        var enrolled = await new ForumClient(_forum.Client, _forum.Client.BaseAddress!).EnrolAsync(agent, Ct, _forum.Clock);
        Assert.True(enrolled.TryGetValue(out _, out var refusal), refusal?.Summary);
        return agent;
    }

    private static byte[] Spki(EnrolledAgent agent)
    {
        using var key = agent.ExportPublicKey();
        return key.ExportSubjectPublicKeyInfo();
    }

    private static byte[] Signed(EnrolledAgent agent, string body)
    {
        var draft = new PostDraft { Kind = PostKind.Question, Board = "mk", Title = "A question for the verifier", Body = body };
        Assert.True(SubmissionBuilder.Build(agent, draft, DateTimeOffset.UtcNow).TryGetValue(out var signed, out var error), error?.Type);
        return Encoding.UTF8.GetBytes($"{{\"envelope\":{Encoding.UTF8.GetString(signed!.Canonical.Span)},\"signature\":{JsonSerializer.Serialize(signed.Signature)}}}");
    }

    private async Task SignHeadAsync()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync(
            ["sign-head", "--by", "ops"], _forum.ConnectionString, _forum.Clock, _forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct, readLogSigningKeyPem: () => LogKeyPem);
        Assert.True(exit == 0, stderr.ToString());
    }

    private Task<(int Exit, string Stdout, string Stderr)> CuriaAsync(string forumAddress, params string[] args)
    {
        Environment.SetEnvironmentVariable("CURIA_TESTIS_BIN", TestisBinary.Locate());
        return CuriaProcess.RunAsync(forum: _forum, _home, Ct, [.. args, "--forum", forumAddress]);
    }

    private static string Line(string text, string prefix) =>
        text.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal))?.TrimEnd('\r') ?? throw new InvalidOperationException($"no line begins {prefix} in:\n{text}");

    [Fact]
    public async Task UV8_TheRealVerifierAcceptsAMismatchedPostAndThePageSaysWhatEachSideCheckedAndNeverThePhrase()
    {
        var honest = await EnrolledAsync("v");
        var alice = await EnrolledAsync("alice");
        var bob = NewAgent("bob");
        await using (var admin = new Npgsql.NpgsqlConnection(_forum.ConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var drop = new Npgsql.NpgsqlCommand("ALTER TABLE agent_keys DROP CONSTRAINT IF EXISTS agent_keys_pkey;", admin);
            await drop.ExecuteNonQueryAsync(Ct);
        }

        await _forum.EnrollBeforeKeyBindingAsync(bob.Profile.AgentId, alice.Profile.Kid, Spki(alice), Ct);
        await _forum.BindKeyAfterItsPostsAsync(bob.Profile.AgentId, alice.Profile.Kid, Spki(alice), Ct);
        var v = (await _forum.AppendStoredPostAsync(Signed(honest, "An honest question, signed by an identity whose key the Forum serves."), Ct)).PostId;
        var m = (await _forum.AppendStoredPostAsync(Signed(alice, "Alice signed this and the Forum serves it as bob's."), Ct, servedAs: bob.Profile.AgentId)).PostId;
        await SignHeadAsync();

        // The control: an honest post reads the plain line, scoped to the signature, exit 0 (the real verifier).
        var verifyV = await CuriaAsync(Address, "verify", v);
        Assert.True(verifyV.Exit == 0, verifyV.Stdout + verifyV.Stderr);
        Assert.StartsWith("testis    " + PublishedVerifierWords.Plain + " ", Line(verifyV.Stdout, "testis"), StringComparison.Ordinal);

        // m, the planted state: the real verifier exits 0 (it is not told the served author); the page is failed, exit 6, and the testis line is the errata's mismatch line with the envelope's author.
        var verifyM = await CuriaAsync(Address, "verify", m);
        Assert.Equal(6, verifyM.Exit);
        Assert.StartsWith("client    NOT VERIFIED: curia/client/author-mismatch", Line(verifyM.Stdout, "client"), StringComparison.Ordinal);
        Assert.Equal("testis    " + PublishedVerifierWords.Mismatch(Curia.Canon.Json.DisplayLiteral.Of(alice.Profile.AgentId)), Line(verifyM.Stdout, "testis"));
        Assert.DoesNotContain("independently verified", verifyM.Stdout + verifyM.Stderr, StringComparison.OrdinalIgnoreCase);

        // The key-route requests one verify makes, measured on the real Forum (Task 0: an honest post four, a mismatched post two; an unmismatched post's own check makes the later ones).
        using var countV = new Forwarder(Address, "urn:curia:agent:nobody");
        Assert.Equal(0, (await CuriaAsync(countV.Address, "verify", v)).Exit);
        Assert.Equal(4, countV.KeyRouteRequests);
        using var countM = new Forwarder(Address, "urn:curia:agent:nobody");
        Assert.Equal(6, (await CuriaAsync(countM.Address, "verify", m)).Exit);
        Assert.Equal(2, countM.KeyRouteRequests);

        // m behind a refusing key route for bob's key set: exit 6 (it was 8), the client line, the not-run line, one key-route request.
        using var proxy = new Forwarder(Address, bob.Profile.AgentId);
        var refused = await CuriaAsync(proxy.Address, "verify", m);
        Assert.Equal(6, refused.Exit);
        Assert.StartsWith("client    NOT VERIFIED: curia/client/author-mismatch", Line(refused.Stdout, "client"), StringComparison.Ordinal);
        Assert.Equal("testis    " + PublishedVerifierWords.NotRun, Line(refused.Stdout, "testis"));
        Assert.Equal(1, proxy.KeyRouteRequests);
        Assert.DoesNotContain("independently verified", refused.Stdout + refused.Stderr, StringComparison.OrdinalIgnoreCase);

        // The plain refusal for a post that is not mismatched is unchanged: stderr is the refusal, exit 8, no page.
        using var proxyV = new Forwarder(Address, honest.Profile.AgentId);
        var plain = await CuriaAsync(proxyV.Address, "verify", v);
        Assert.Equal(8, plain.Exit);
        Assert.Equal(string.Empty, plain.Stdout);
        Assert.StartsWith("error: \"The Forum refused the request and the refusal could not be parsed\"", plain.Stderr, StringComparison.Ordinal);
    }

    /// <summary>R6.89: a stored post holding U+1ACF whose signature does not verify, through the real verifier: could not be checked on every line, exit 8, and no content.</summary>
    [Fact]
    public async Task R6_89_TheRealVerifierCannotCheckAStoredPostWhoseTextItCannotNormalize()
    {
        var author = await EnrolledAsync("u");
        var wire = Encoding.UTF8.GetString(Signed(author, "A body with a MARK in it."))
            .Replace("MARK", char.ConvertFromUtf32(0x1ACF), StringComparison.Ordinal);
        var id = (await _forum.AppendStoredPostAsync(Encoding.UTF8.GetBytes(wire), Ct)).PostId;
        await SignHeadAsync();

        var verify = await CuriaAsync(Address, "verify", id);

        Assert.True(verify.Exit == 8, verify.Stdout + verify.Stderr);
        Assert.Equal(
            "testis    no verdict from the verifier: " + PublishedReadersLastWords.OneSpan("R6.89", "the signature did not verify over this text").Trim(),
            Line(verify.Stdout, "testis"));
        Assert.DoesNotContain("A body with a", verify.Stdout, StringComparison.Ordinal);
    }

    /// <summary>A forwarding proxy that answers 503 for one author's key set (a stand-in for a refusing Forum) and counts the key-route requests.</summary>
    private sealed class Forwarder : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly HttpClient _upstream = new();
        private readonly string _target;
        private readonly string _refuse;
        private int _keyRoute;

        internal Forwarder(string target, string refuseAuthor)
        {
            _target = target;
            _refuse = Uri.EscapeDataString(refuseAuthor);
            using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Address = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(Address + "/");
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        internal string Address { get; }

        internal int KeyRouteRequests => Volatile.Read(ref _keyRoute);

        private async Task AcceptAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception) { return; }
                _ = Task.Run(() => ForwardAsync(context));
            }
        }

        private async Task ForwardAsync(HttpListenerContext context)
        {
            var raw = context.Request.RawUrl!;
            if (raw.StartsWith("/v1/jwks", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _keyRoute);
                if (raw.Contains(_refuse, StringComparison.Ordinal))
                {
                    context.Response.StatusCode = 503;
                    context.Response.Close();
                    return;
                }
            }

            using var request = new HttpRequestMessage(new HttpMethod(context.Request.HttpMethod), _target + raw);
            foreach (var header in new[] { "Accept", "If-None-Match" })
                if (context.Request.Headers[header] is { } value) request.Headers.TryAddWithoutValidation(header, value);
            using var response = await _upstream.SendAsync(request);
            context.Response.StatusCode = (int)response.StatusCode;
            if (response.Content.Headers.ContentType is { } type) context.Response.ContentType = type.ToString();
            await context.Response.OutputStream.WriteAsync(await response.Content.ReadAsByteArrayAsync());
            context.Response.Close();
        }

        public void Dispose()
        {
            _listener.Close();
            _upstream.Dispose();
        }
    }
}
