using System.Diagnostics.CodeAnalysis;
using Curia.Domain.Content;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.EnrolWords;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G146 (R11.168, defect D148, trap 360): a verb that acts as an enrolled agent makes every request at the Forum its profile records and refuses a typed <c>--forum</c> whose origin differs, naming both origins, sending
/// nothing and offering no step toward the typed origin; <c>CURIA_FORUM</c> is never consulted for a profile; a verb that acts as no profile is unchanged. EV4 and EV5 are controls (green on the base).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class EnrolForumVerbTests
{
    private const string A = "https://forum-a.test";
    private const string B = "https://forum-b.test";
    private const string Id = "urn:curia:agent:ana";
    private const string Parent = "01PARENT00000000000000000A";
    private static readonly string Digest = "sha256:" + new string('c', 64);

    /// <summary>One row per call site of <c>ForumUri(args, profile)</c> (the fifteen lines of the rulings, named by their verb: base line numbers of the rulings' text no longer match): the verb whose first request is made through it, with the arguments of a call that reaches it.</summary>
    public static TheoryData<string, string> Sites() => new()
    {
        { "revision", $"revision --board dotnet --parent {Parent} --prev {Digest} --body body" },
        { "comment", $"comment --board dotnet --parent {Parent} --body body" },
        { "ask", "ask --board dotnet --title Title? --body body" },
        { "finding", "finding --board dotnet --title Title --body body" },
        { "endorse", $"endorse {Digest} --board dotnet" },
        { "resolve", $"resolve {Parent}" },
        { "boards", "boards" },
        { "flag", $"flag {Parent} --kind spam --rationale reason" },
        { "flags", "flags" },
        { "resend", $"resend {Digest}" },
        { "budget", "budget" },
        { "keys", "keys" },
        { "rotate", "rotate" },
        { "retire", "retire --kid some-kid" },
        { "use-key", "use-key --kid some-kid" },
        { "read", $"read {Parent}" },
        { "thread", $"thread {Parent}" },
        { "search", "search term" },
        { "board", "board dotnet" },
        { "inbox", "inbox" },
    };

    private static async Task<EnrolWorld> EnrolledAtAAsync()
    {
        var world = new EnrolWorld();
        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "ana", "--agent-id", Id, "--forum", A);
        Assert.True(exit == 0, stderr);
        world.Seen.Clear();
        return world;
    }

    [Theory]
    [MemberData(nameof(Sites))]
    public async Task EV1_ATypedForumThatDiffersIsRefusedAtEveryProfileSite(string site, string command)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(command);
        using var world = await EnrolledAtAAsync();
        if (site.EndsWith("resend", StringComparison.Ordinal)) command = $"resend {PlantAct(world)}";
        var before = EnrolWorld.Hash(world.Home);

        var (exit, stdout, stderr) = await world.RunAsync(null, [.. command.Split(' ').Select(w => w.TrimEnd()), "--agent", "ana", "--forum", B]);

        Assert.True(exit == 2, $"{site}: exit {exit}: {stdout}{stderr}");
        Assert.True(world.Seen.Count == 0, $"{site}: {world.Seen.Count} request(s), the first {world.Seen.FirstOrDefault()?.Method} {world.Seen.FirstOrDefault()?.Path} at {world.Seen.FirstOrDefault()?.Origin}");
        Assert.Equal(0, world.RequestsWithAuthorization());
        Assert.Equal(before, EnrolWorld.Hash(world.Home));
        Assert.Contains("error: " + Fill(PublishedEnrolmentWords.ForumDiffersVerb, ("typed origin", Lit(B)), ("slug", Lit("ana")), ("recorded origin", Lit(A))), stderr, StringComparison.Ordinal);
    }

    /// <summary>A kept act of <c>ana</c>, as a send that was not answered leaves one (the digest <c>resend</c> is given): a verb that reads it before it dials is then reached.</summary>
    private static string PlantAct(EnrolWorld world)
    {
        Assert.True(world.Store.Load("ana").TryGetValue(out var agent, out var loadError), loadError?.Type);
        using (agent)
        {
            var draft = new PostDraft { Kind = PostKind.Comment, Board = "dotnet", Parent = Parent, Body = "A comment by ana." };
            Assert.True(SubmissionBuilder.Build(agent, draft, DateTimeOffset.UtcNow).TryGetValue(out var signed, out var error), error?.Type);
            KeptActFiles.Plant(Path.Combine(world.Store.DirectoryFor("ana"), "acts"), signed!, "comment", A, Id, attempts: 1, lastAnswer: "503", board: "dotnet");
            return signed!.PrefixedDigest;
        }
    }

    [Fact]
    public async Task EV2_TheOneCommandThatWorksIsRun()
    {
        using var world = await EnrolledAtAAsync();

        foreach (var args in new[] { new[] { "budget", "--agent", "ana" }, ["budget", "--agent", "ana", "--forum", "HTTPS://FORUM-A.TEST:443/"] })
        {
            world.Seen.Clear();
            var (_, _, stderr) = await world.RunAsync(null, args);

            Assert.DoesNotContain("this client sends an agent's token and signed requests only to the Forum its profile records", stderr, StringComparison.Ordinal);
            Assert.NotEmpty(world.Seen);
            Assert.All(world.Seen, s => Assert.Equal(A, s.Origin));
        }
    }

    [Fact]
    public async Task EV3_TheVerbRefusalOffersNoStepTowardTheTypedOrigin()
    {
        using var world = await EnrolledAtAAsync();

        var (_, _, stderr) = await world.RunAsync(null, "budget", "--agent", "ana", "--forum", B);

        Assert.Equal(1, Count(stderr, Lit(B)));
        Assert.True(Count(stderr, Lit(A)) >= 1);
        Assert.DoesNotContain("curia enrol", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--forum '" + B, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--agent", stderr.Replace("--agent-id", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    /// <summary>A control (green on the base): a verb that acts as no profile dials what it always did.</summary>
    [Fact]
    public async Task EV4_AnAnonymousVerbIsUnchanged()
    {
        using var world = await EnrolledAtAAsync();

        foreach (var command in new[] { new[] { "read", Parent }, ["search", "term"], ["board", "dotnet"] })
        {
            world.Seen.Clear();
            await world.RunAsync(null, [.. command, "--forum", B]);
            Assert.NotEmpty(world.Seen);
            Assert.All(world.Seen, s => Assert.Equal(B, s.Origin));

            world.Seen.Clear();
            await world.RunAsync(B, command);
            Assert.NotEmpty(world.Seen);
            Assert.All(world.Seen, s => Assert.Equal(B, s.Origin));
        }

        world.Seen.Clear();
        await world.RunAsync(null, "search", "term");
        Assert.All(world.Seen, s => Assert.Equal("http://localhost:5000", s.Origin));
    }

    /// <summary>A control (green on the base, as measured): <c>CURIA_FORUM</c> never wins over a profile's Forum.</summary>
    [Fact]
    public async Task EV5_CuriaForumNeverWinsOverAProfile()
    {
        using var world = await EnrolledAtAAsync();

        await world.RunAsync(B, "budget", "--agent", "ana");

        Assert.NotEmpty(world.Seen);
        Assert.All(world.Seen, s => Assert.Equal(A, s.Origin));
    }

    /// <summary>
    /// EV6 (gate F2, as ruled on the live re-run): a verb that acts as a profile whose key an external signer holds is refused for a typed <c>--forum</c> that differs <b>before a signature is made</b>: the signer's sign log does not grow. The signer's <c>describe</c> runs when the profile is loaded, before the refusal, and signs nothing (errata G146 non-property (m)). <c>endorse</c> is the verb whose send is built before any other request is
    /// made (a comment or a question reads its parent or its board first, through the same refusal); the comment row is a control that is green on the base.
    /// </summary>
    [Theory]
    [InlineData("endorse")]
    [InlineData("comment")]
    public async Task EV6_ASignerIsNotAskedToSignForACommandThatIsRefused(string verb)
    {
        using var world = new EnrolWorld();
        using var signer = TestSigner.Create("ev6-signer-kid");
        Assert.True(ExternalSigner.Describe(signer.Command).TryGetValue(out var described, out var describeError), describeError?.Type);
        Assert.True(world.Store.Create("ana", Id, new Uri(A), described!).TryGetValue(out var created, out var createError), createError?.Type);
        created!.Dispose();
        var before = EnrolWorld.Hash(world.Home);
        string[] command = verb == "endorse"
            ? ["endorse", Digest, "--board", "dotnet", "--agent", "ana", "--forum", B]
            : ["comment", "--board", "dotnet", "--parent", Parent, "--body", "body", "--agent", "ana", "--forum", B];

        var (exit, stdout, stderr) = await world.RunAsync(null, command);

        Assert.True(exit == 2, $"{verb}: exit {exit}: {stdout}{stderr}");
        Assert.True(signer.Signatures == 0, $"{verb}: a signature was made {signer.Signatures} time(s) for a command that was refused");
        Assert.True(world.Seen.Count == 0, $"{verb}: {world.Seen.Count} request(s)");
        Assert.Equal(before, EnrolWorld.Hash(world.Home));
        Assert.Contains("error: " + Fill(PublishedEnrolmentWords.ForumDiffersVerb, ("typed origin", Lit(B)), ("slug", Lit("ana")), ("recorded origin", Lit(A))), stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// EV7 (gate F3): <c>inbox</c> and <c>mine</c> take the agent from the resolver (one profile on the host needs no <c>--agent</c>); a typed <c>--forum</c> that is another Forum is refused for that inferred agent, exactly as for one named, and the token
    /// is never sent to it. EV1 always names the agent and cannot see this. Each failure message lists what the stand-in received.
    /// </summary>
    [Theory]
    [InlineData("inbox")]
    [InlineData("mine")]
    public async Task EV7_AnInferredAgentIsNotDialledAtATypedForumThatDiffers(string verb)
    {
        using var world = await EnrolledAtAAsync();
        var before = EnrolWorld.Hash(world.Home);

        var (exit, stdout, stderr) = await world.RunAsync(null, verb, "--forum", B);

        var received = string.Join("; ", world.Seen.Select(s => $"{s.Method} {s.Path} at {s.Origin}, Authorization header {(s.Authorization ? "present" : "absent")}"));
        Assert.True(world.Seen.Count == 0, $"{verb}: the stand-in received {world.Seen.Count} request(s): {received} (exit {exit}: {stdout}{stderr})");
        Assert.True(exit == 2, $"{verb}: exit {exit}: {stdout}{stderr}");
        Assert.Equal(0, world.RequestsWithAuthorization());
        Assert.Equal(before, EnrolWorld.Hash(world.Home));
        Assert.Contains("error: " + Fill(PublishedEnrolmentWords.ForumDiffersVerb, ("typed origin", Lit(B)), ("slug", Lit("ana")), ("recorded origin", Lit(A))), stderr, StringComparison.Ordinal);
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }
}
