using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Mcp;
using Curia.OperatorTool;
using Curia.Tests.Shared;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>A Forum on a real socket whose database this class alone writes: the test drops the <c>kid</c> primary key of <c>agent_keys</c> to hold one kid under two identities (a state an honest Forum cannot reach).</summary>
public sealed class MissingKeyKestrelFixture : ForumFixture
{
    public MissingKeyKestrelFixture() => UseReservedKestrelPort();
}

/// <summary>
/// KMK12, errata G140 (R6.81, R10.133, R11.161): the stage's end-to-end, a real Forum on a real socket, the shipped <c>curia</c> binary as a child process and <c>curia-mcp</c>'s tools. The states are rows appended through the
/// Forum's own event store (so each leaf is consistent and a head can be signed over them), never an edit of <c>events</c>: <b>a</b> a root-only identity's post (no key served); <b>b</b> an identity with one key and a post
/// signed under another key that is not registered; <b>d</b> a post whose stored signature does not verify; <b>v</b> an honestly enrolled identity's post; <b>m</b> a post alice signed, served as bob, whose key set holds alice's
/// key under alice's <c>kid</c>; <b>m'</b> the same served as carol, whose key set holds only her own. <b>a, b, d, m and m' are states an honest Forum does not produce</b>; they were appended by a test. The expected words are the
/// errata's spans and the exits are literals.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MissingKeyEndToEndTests(MissingKeyKestrelFixture forum) : IClassFixture<MissingKeyKestrelFixture>, IDisposable
{
    private static readonly string LogKeyPem = LogSigningKey.GeneratePem();

    private readonly string _agents = Directory.CreateTempSubdirectory("curia-kmk12-agents-").FullName;
    private readonly string _home = Directory.CreateTempSubdirectory("curia-kmk12-home-").FullName;
    private readonly List<IDisposable> _owned = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        Directory.Delete(_agents, recursive: true);
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private EnrolledAgent NewAgent(string stem, string? agentId = null, string? kid = null)
    {
        var slug = $"{stem}-{Guid.NewGuid().ToString("N")[..8]}";
        Assert.True(
            new ProfileStore(_agents).Create(slug, agentId ?? $"https://agents.example/{slug}", kid ?? $"{slug}-k", forum.Client.BaseAddress!).TryGetValue(out var agent, out var error),
            error?.Detail);
        _owned.Add(agent!);
        return agent!;
    }

    private async Task<EnrolledAgent> EnrolledAsync(string stem)
    {
        var agent = NewAgent(stem);
        var enrolled = await new ForumClient(forum.Client, forum.Client.BaseAddress!).EnrolAsync(agent, Ct, forum.Clock);
        Assert.True(enrolled.TryGetValue(out _, out var refusal), refusal?.Summary);
        return agent;
    }

    private static byte[] Spki(EnrolledAgent agent)
    {
        using var key = agent.ExportPublicKey();
        return key.ExportSubjectPublicKeyInfo();
    }

    private static (byte[] Wire, string Signature) Signed(EnrolledAgent agent, PostKind kind, string body, string? parent = null, string title = "A question for the key set")
    {
        var draft = new PostDraft { Kind = kind, Board = "mk", Title = kind == PostKind.Question ? title : null, Body = body, Parent = parent };
        Assert.True(SubmissionBuilder.Build(agent, draft, DateTimeOffset.UtcNow).TryGetValue(out var signed, out var error), error?.Type);
        var wire = $"{{\"envelope\":{Encoding.UTF8.GetString(signed!.Canonical.Span)},\"signature\":{JsonSerializer.Serialize(signed.Signature)}}}";
        return (Encoding.UTF8.GetBytes(wire), signed.Signature);
    }

    private static byte[] WithSignature(byte[] wire, string was, string now) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Replace(was, now, StringComparison.Ordinal));

    private static string Flip(string signature) => signature[..^2] + (signature[^2] == 'A' ? "B" : "A") + signature[^1];

    private async Task<string> StoreAsync(byte[] wire, string? servedAs = null) => (await forum.AppendStoredPostAsync(wire, Ct, servedAs)).PostId;

    private async Task DropKidKeyAsync()
    {
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var drop = new NpgsqlCommand("ALTER TABLE agent_keys DROP CONSTRAINT IF EXISTS agent_keys_pkey;", admin);
        await drop.ExecuteNonQueryAsync(Ct);
    }

    private Task<(int Exit, string Stdout, string Stderr)> CuriaAsync(params string[] args)
    {
        Environment.SetEnvironmentVariable("CURIA_TESTIS_BIN", TestisBinary.Locate());
        return CuriaProcess.RunAsync(forum, _home, Ct, [.. args, "--forum", Address]);
    }

    private async Task SignHeadAsync()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync(
            ["sign-head", "--by", "ops"], forum.ConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct, readLogSigningKeyPem: () => LogKeyPem);
        Assert.True(exit == 0, stderr.ToString());
    }

    private async Task<string> McpAsync(string tool, string postId)
    {
        var client = new ForumClient(forum.Client, forum.Client.BaseAddress!);
        var tools = new ForumTools(client, MarkingMode.Datamark, new HeadStore(_home));
        await using var session = await McpProtocolSession.StartAsync(tools, agentId: null);
        var answer = await session.CallAsync(tool, new Dictionary<string, object?> { ["postId"] = postId });
        Assert.False(answer.IsError, answer.Text);
        return answer.Text;
    }

    private static string First(string text) => text.Split('\n')[0].TrimEnd('\r');

    private static string Line(string text, string prefix) =>
        text.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal)) ?? throw new InvalidOperationException($"no line begins {prefix} in:\n{text}");

    [Fact]
    public async Task KMK12_EveryVerbAndEveryToolReadsTheSameOutcomeAndSaysARetryWillNotHelpOnlyForAMissingKey()
    {
        // Every honest enrolment first: the enrolment route upserts on the kid, which the one dropped constraint (below) would stop it from doing.
        var honest = await EnrolledAsync("v");
        var rotated = await EnrolledAsync("b");
        var forged = await EnrolledAsync("d");
        var alice = await EnrolledAsync("alice");
        var carol = await EnrolledAsync("carol");
        var forged2 = await EnrolledAsync("d2");
        await DropKidKeyAsync();

        // v: an honestly enrolled identity's post.
        var v = await StoreAsync(Signed(honest, PostKind.Question, "An honest question, signed by an identity whose key the Forum serves.").Wire);

        // a: a root-only identity (an enrolment naming a kid and binding none): its post is a hand-signed row.
        var lost = NewAgent("a");
        await forum.EnrollBeforeKeyBindingAsync(lost.Profile.AgentId, lost.Profile.Kid, Spki(lost), Ct);
        var a = await StoreAsync(Signed(lost, PostKind.Question, "A post whose author has no key served.").Wire);

        // b: one registered key, and a post signed under another key the Forum does not hold.
        var other = NewAgent("b2", rotated.Profile.AgentId, rotated.Profile.Kid + "-unregistered");
        var b = await StoreAsync(Signed(other, PostKind.Question, "A post signed under a key this author's set does not name.").Wire);

        // d: the stored signature does not verify under the key the set serves.
        var (forgedWire, forgedSignature) = Signed(forged, PostKind.Question, "A post whose signature was altered after it was made.");
        var d = await StoreAsync(WithSignature(forgedWire, forgedSignature, Flip(forgedSignature)));

        // m: alice's signed post served as bob; bob's key set holds alice's key under alice's kid (a store written by hand). m': served as carol, whose set holds only her own.
        var bob = NewAgent("bob");
        await forum.EnrollBeforeKeyBindingAsync(bob.Profile.AgentId, alice.Profile.Kid, Spki(alice), Ct);
        await forum.BindKeyAfterItsPostsAsync(bob.Profile.AgentId, alice.Profile.Kid, Spki(alice), Ct);
        var m = await StoreAsync(Signed(alice, PostKind.Question, "Alice signed this and the Forum serves it as bob's.").Wire, servedAs: bob.Profile.AgentId);
        var mPrime = await StoreAsync(Signed(alice, PostKind.Question, "Alice signed this and the Forum serves it as carol's.").Wire, servedAs: carol.Profile.AgentId);

        // Threads: a question by an honest identity with comments by a root-only identity, and by one whose stored signature was altered.
        var root = await StoreAsync(Signed(honest, PostKind.Question, "The root of a thread of three.", title: "A thread of three").Wire);
        var lost2 = NewAgent("a2");
        await forum.EnrollBeforeKeyBindingAsync(lost2.Profile.AgentId, lost2.Profile.Kid, Spki(lost2), Ct);
        await StoreAsync(Signed(lost2, PostKind.Comment, "A comment by an identity with no key served.", parent: root).Wire);
        var (commentWire, commentSignature) = Signed(forged2, PostKind.Comment, "A comment whose signature was altered after it was made.", parent: root);
        await StoreAsync(WithSignature(commentWire, commentSignature, Flip(commentSignature)));
        var root2 = await StoreAsync(Signed(honest, PostKind.Question, "The root of a thread of two.", title: "A thread of two").Wire);
        var lost3 = NewAgent("a3");
        await forum.EnrollBeforeKeyBindingAsync(lost3.Profile.AgentId, lost3.Profile.Kid, Spki(lost3), Ct);
        await StoreAsync(Signed(lost3, PostKind.Comment, "A comment by a second identity with no key served.", parent: root2).Wire);

        await SignHeadAsync();

        // read, one post each.
        foreach (var (name, id, exit, word) in new[] { ("a", a, 8, "COULD NOT BE CHECKED"), ("b", b, 8, "COULD NOT BE CHECKED"), ("d", d, 6, "NOT VERIFIED"), ("v", v, 0, "verified") })
        {
            var read = await CuriaAsync("read", id);
            Assert.True(read.Exit == exit, $"read {name}: exit {read.Exit}\n{read.Stdout}{read.Stderr}");
            Assert.Contains($"signature {word}", read.Stdout, StringComparison.Ordinal);
            Assert.Equal(exit == 8, read.Stdout.Contains(PublishedMissingKeyWords.DetailSuffix, StringComparison.Ordinal));
        }

        foreach (var (name, id) in new[] { ("m", m), ("m'", mPrime) })
        {
            var read = await CuriaAsync("read", id);
            Assert.True(read.Exit == 6, $"read {name}: exit {read.Exit}\n{read.Stdout}{read.Stderr}");
            Assert.Contains("signature NOT VERIFIED: curia/client/author-mismatch", read.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("signature verified", read.Stdout, StringComparison.Ordinal);
        }

        // thread: (v, a, d) exits 6; (v, a) exits 8.
        Assert.Equal(6, (await CuriaAsync("thread", root)).Exit);
        Assert.Equal(8, (await CuriaAsync("thread", root2)).Exit);

        // verify: a is could not be checked, with both lines, the closing and exit 8; d is failed, exit 6; m is failed on the client line, exit 6.
        var verifyA = await CuriaAsync("verify", a);
        Assert.True(verifyA.Exit == 8, verifyA.Stdout + verifyA.Stderr);
        Assert.Contains("client    COULD NOT BE CHECKED: curia/client/no-key-for-post", verifyA.Stdout, StringComparison.Ordinal);
        Assert.Contains(PublishedMissingKeyWords.DetailSuffix, Line(verifyA.Stdout, "client"), StringComparison.Ordinal);
        Assert.StartsWith("testis    " + PublishedMissingKeyWords.VerifierNoKey, Line(verifyA.Stdout, "testis"), StringComparison.Ordinal);
        Assert.Contains(PublishedMissingKeyWords.Closing, verifyA.Stdout, StringComparison.Ordinal);

        var verifyD = await CuriaAsync("verify", d);
        Assert.Equal(6, verifyD.Exit);
        Assert.Contains("INDEPENDENT VERIFICATION FAILED", Line(verifyD.Stdout, "testis"), StringComparison.Ordinal);

        foreach (var id in new[] { m, mPrime })
        {
            var verify = await CuriaAsync("verify", id);
            Assert.Equal(6, verify.Exit);
            Assert.Contains("client    NOT VERIFIED: curia/client/author-mismatch", verify.Stdout, StringComparison.Ordinal);
        }

        // curia-mcp: the first lines, and isError false (McpAsync asserts it).
        var mcpReadA = await McpAsync("curia_read", a);
        Assert.Equal(PublishedMissingKeyWords.ReadFirstLine.Replace("<id>", Curia.Canon.Json.DisplayLiteral.Of(a), StringComparison.Ordinal), First(mcpReadA));
        Assert.Equal(PublishedMissingKeyWords.VerifyFirstLine, First(await McpAsync("curia_verify", a)));
        Assert.StartsWith("signature FAILED for post", First(await McpAsync("curia_read", d)), StringComparison.Ordinal);
        Assert.StartsWith("signature FAILED for post", First(await McpAsync("curia_read", m)), StringComparison.Ordinal);
        Assert.StartsWith("signature VERIFIED for post", First(await McpAsync("curia_read", v)), StringComparison.Ordinal);

        // a titled page lists the missing-key post with the errata's no-title line.
        var board = await CuriaAsync("board", "mk", "--titles", "--limit", "100");
        Assert.Contains(PublishedMissingKeyWords.NoTitle, board.Stdout, StringComparison.Ordinal);
        Assert.Equal(6, board.Exit);
    }
}
