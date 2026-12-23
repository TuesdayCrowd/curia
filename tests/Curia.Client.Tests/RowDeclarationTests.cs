using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

#pragma warning disable CA2000 // the scene handlers own the case forum, and the run that builds a scene disposes it; the analyzer cannot follow either across the helper

/// <summary>The logs of errata G160's probes, written once for the class.</summary>
public sealed class RowScenes : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("curia-rowscene-").FullName;

    public RowScenes()
    {
        Before = GenerateEnvelopeFixtures.LifecycleCases.WriteDeclaredBeforeScene(_root);
        OtherKey = GenerateEnvelopeFixtures.LifecycleCases.WriteOtherKeyScene(_root);
        LaterAbove = GenerateEnvelopeFixtures.LifecycleCases.WriteDeclaredLaterScene(_root, 3);
        LaterBelow = GenerateEnvelopeFixtures.LifecycleCases.WriteDeclaredLaterScene(_root, 1);
        Fork = GenerateEnvelopeFixtures.LifecycleCases.WriteForkScene(_root);
        Marked = GenerateEnvelopeFixtures.LifecycleCases.WriteMarkScene(_root);
    }

    internal string Before { get; }

    internal string OtherKey { get; }

    internal string LaterAbove { get; }

    internal string LaterBelow { get; }

    internal string Fork { get; }

    internal string Marked { get; }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

/// <summary>
/// Errata G160 (R6.86): a declaration index the key set's row names for the post's key is followed, and <c>curia verify</c> never says verified over one it did not apply. Each probe drives the real
/// command over a stand-in that serves a scene's log, a post built from the log's own record, and a key set whose post-key row is edited.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class RowDeclarationTests(RowScenes scenes) : IClassFixture<RowScenes>
{
    private const string K1 = "conformance-ed25519-minimal";
    private const string K2 = "conformance-ed25519-second";

    private static RowForum NewScene(string directory, string kid, RowEdits edits)
    {
        return RowForum.Over(directory, kid, edits);
    }

    private sealed record Run(int Exit, string Lifecycle, string Key, IReadOnlyList<string> Requests);

    private static async Task<Run> RunAsync(string directory, string kid, RowEdits edits, string verb = "verify")
    {
        using var scene = NewScene(directory, kid, edits);
        using var verifier = new AcceptingVerifier();
        var home = Directory.CreateTempSubdirectory("curia-rowhome-").FullName;
        var savedHome = Environment.GetEnvironmentVariable("CURIA_CLIENT_HOME");
        var savedFactory = Program.HttpClientFactory;
        try
        {
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", home);
            Program.HttpClientFactory = forum => new HttpClient(scene, disposeHandler: false) { BaseAddress = forum, Timeout = TimeSpan.FromSeconds(120) };
            string[] args = [verb, scene.PostId, "--forum", "http://forum.test"];
            // A first verification has no retained head to compare with and says could not be checked (R6.53): one run retains it, and the second is measured.
            if (verb == "verify")
            {
                await ConsoleCapture.CaptureAsync(() => Program.RunAsync(args)).ConfigureAwait(false);
                scene.Requests.Clear();
            }

            var run = await ConsoleCapture.CaptureAsync(() => Program.RunAsync(args)).ConfigureAwait(false);
            var lines = (run.Stdout.Length > 0 ? run.Stdout : run.Stderr).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            string Line(string name) => lines.FirstOrDefault(l => l.StartsWith(name + " ", StringComparison.Ordinal)) ?? "no " + name + " line:\n" + string.Join('\n', lines);
            return new Run(run.Exit, Line("lifecycle"), Line("key"), scene.Requests.ToList());
        }
        finally
        {
            Program.HttpClientFactory = savedFactory;
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", savedHome);
            Directory.Delete(home, recursive: true);
        }
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string PastHead(long index, long size) => PublishedLifecycleWords.Fill(PublishedLifecycleWords.RowPastHead, ("<i>", Text(index)), ("<N>", Text(size)));

    private static string NotBacked(long index) => PublishedLifecycleWords.Fill(PublishedLifecycleWords.RowNotBacked, ("<i>", Text(index)));

    private static int Fetches(Run run, long index) => run.Requests.Count(p => p == "/v1/log/entries/" + Text(index));

    private static bool Asks(Run run, long index) => run.Requests.Any(p => p == "/v1/log/entries/" + Text(index) || p == "/v1/log/proof/" + Text(index));

    /// <summary>The scene of V1: the list omits the declaration at 4, which is before the post at 5.</summary>
    private static readonly RowEdits Tail = new() { Listed = [0, 1, 2] };

    /// <summary>The mark scene's lifecycle leaves; the post is at 25, the declaration at 32, tree size 33.</summary>
    private static readonly RowEdits OfMarkScene = new() { Listed = [7, 8, 27, 28, 32] };

    [Fact]
    public async Task V1_ATailDeclarationBeforeThePostIsAppliedAsReadSaysIt()
    {
        var read = await RunAsync(scenes.Before, K2, Tail with { Row = 4 }, "read");
        var verify = await RunAsync(scenes.Before, K2, Tail with { Row = 4 });

        Assert.Equal(6, read.Exit);
        Assert.Equal(6, verify.Exit);
        Assert.Contains("declared compromised by the declaration at log index 4, before the post at 5", verify.Lifecycle, StringComparison.Ordinal);
        Assert.Equal(1, Fetches(verify, 4));
        Assert.Contains("is a rotation, and the lifecycle line shows that the author's lifecycle does not verify", verify.Key, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V1_ADeclarationAlreadyListedIsFetchedOnce()
    {
        var verify = await RunAsync(scenes.Before, K2, new RowEdits { Listed = [0, 1, 2, 4], Row = 4 });

        Assert.Equal(6, verify.Exit);
        Assert.Equal(1, Fetches(verify, 4));
    }

    [Fact]
    public async Task V1_AListedEntryBeforeThePostThatTheRowNamesIsNotFetchedAgain()
    {
        var verify = await RunAsync(scenes.Before, K2, Tail with { Row = 2 });

        Assert.Equal(8, verify.Exit);
        Assert.EndsWith(NotBacked(2), verify.Lifecycle, StringComparison.Ordinal);
        // The key line and the lifecycle line each read leaf 2: the row adds no third read.
        Assert.Equal(Fetches(await RunAsync(scenes.Before, K2, Tail), 2), Fetches(verify, 2));
    }

    [Fact]
    public async Task V2_ANamedEntryThatIsNotServedIsNeverVerified()
    {
        var entry = await RunAsync(scenes.Before, K2, Tail with { Row = 4, EntryNotServed = 4 });
        var proof = await RunAsync(scenes.Before, K2, Tail with { Row = 4, ProofNotServed = 4 });
        var offHead = await RunAsync(scenes.Before, K2, Tail with { Row = 4, EntryNotServed = 4, ProofOffHead = 4 });

        Assert.Equal(8, entry.Exit);
        Assert.Contains("the lifecycle entry at leaf 4 could not be fetched", entry.Lifecycle, StringComparison.Ordinal);
        Assert.Equal(8, proof.Exit);
        Assert.Contains("a proof for the lifecycle entry at leaf 4 could not be fetched", proof.Lifecycle, StringComparison.Ordinal);
        Assert.Equal(6, offHead.Exit);
    }

    [Fact]
    public async Task V3_ADeclarationOfAnotherKeyOnlyDoesNotBackTheRow()
    {
        var verify = await RunAsync(scenes.OtherKey, K1, new RowEdits { Listed = [0, 1, 2, 5], Row = 5 });

        Assert.Equal(8, verify.Exit);
        Assert.EndsWith(NotBacked(5), verify.Lifecycle, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(33)]
    [InlineData(40)]
    public async Task V4_ARowNamingAnIndexPastTheHeadIsNotVerified_AndNothingIsAskedOfIt(int index)
    {
        var verify = await RunAsync(scenes.Marked, K1, OfMarkScene with { Row = index });

        Assert.Equal(8, verify.Exit);
        Assert.EndsWith(PastHead(index, 33), verify.Lifecycle, StringComparison.Ordinal);
        Assert.False(Asks(verify, index));
    }

    [Theory]
    [InlineData(26)]
    [InlineData(27)]
    [InlineData(28)]
    public async Task V5_ARowNamingAnEntryAfterThePostThatIsNoDeclarationIsNeverVerified(int index)
    {
        var verify = await RunAsync(scenes.Marked, K1, OfMarkScene with { Row = index });

        Assert.Equal(8, verify.Exit);
        if (index > 26) Assert.EndsWith(NotBacked(index), verify.Lifecycle, StringComparison.Ordinal);
        else Assert.Contains("none of the five a reader can fold", verify.Lifecycle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V6_ADeclarationFromAfterThePostLeavesItVerified_AndOneFromBeforeItDisputed()
    {
        var above = await RunAsync(scenes.LaterAbove, K1, new RowEdits { Listed = [0, 1, 3], Row = 6 });
        var below = await RunAsync(scenes.LaterBelow, K1, new RowEdits { Listed = [0, 1, 3], Row = 6 });

        Assert.Equal(0, above.Exit);
        Assert.Equal(9, below.Exit);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(99)]
    public async Task V7_AnEntryThatWouldRepairTheChainIsNotAdded(int index)
    {
        // The list omits the rotation that binds the post's key, so the fold says it binds no key for the post.
        var without = await RunAsync(scenes.Before, K2, new RowEdits { Listed = [0, 1, 2], Unlisted = [2] });
        var named = await RunAsync(scenes.Before, K2, new RowEdits { Listed = [0, 1, 2], Unlisted = [2], Row = index });

        Assert.Equal(8, without.Exit);
        Assert.Equal(without.Exit, named.Exit);
        WholeText.Same(without.Lifecycle, named.Lifecycle);
        Assert.Equal(without.Requests, named.Requests);
    }

    [Fact]
    public async Task V7_EveryLifecycleSceneThatDoesNotVerifyReadsTheSameWithARowPointerAdded()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "conformance", "lifecycle"))) directory = directory.Parent;
        var compared = 0;
        var differ = new List<string>();
        foreach (var scene in Directory.EnumerateDirectories(Path.Combine(directory!.FullName, "conformance", "lifecycle")).Order(StringComparer.Ordinal))
        {
            using var expected = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(scene, "expected.json"), TestContext.Current.CancellationToken));
            if (expected.RootElement.GetProperty("verdict").GetString() == "verified") continue;

            using var meta = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(scene, "meta.json"), TestContext.Current.CancellationToken));
            var post = meta.RootElement.GetProperty("post_index").GetInt64();
            var plain = await VerifierAsync(scene, null);
            foreach (var index in new[] { post, 1000L })
            {
                var named = await VerifierAsync(scene, index);
                if (named is null) continue;
                compared++;
                if (plain!.Value.Check != named.Value.Check || !plain.Value.Requests.SequenceEqual(named.Value.Requests, StringComparer.Ordinal))
                    differ.Add($"{Path.GetFileName(scene)} row {Text(index)}: {plain.Value.Check} then {named.Value.Check}");
            }
        }

        Assert.Empty(differ);
        Assert.True(compared > 70, "scenes compared: " + compared.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The lifecycle check and requests of one conformance case, with <paramref name="row"/> added to the post key's row where it names no declaration; null where there is no such row.</summary>
    private static async Task<(Check Check, List<string> Requests)?> VerifierAsync(string directory, long? row)
    {
        using var inner = new LifecycleCaseForum(directory);
        var post = inner.Post();
        var added = false;
        using var handler = new AddRow(inner, post.Signature, row, () => added = true);
        using var http = new HttpClient(handler, disposeHandler: false) { BaseAddress = LifecycleCaseForum.Forum };
        var home = Directory.CreateTempSubdirectory("curia-rowheads-").FullName;
        try
        {
            var result = await new PostVerifier(new ForumClient(http, LifecycleCaseForum.Forum), new HeadStore(home)).VerifyAsync(post, TestContext.Current.CancellationToken);
            return row is not null && !added ? null : (result.Lifecycle, inner.Requests);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private sealed class AddRow(HttpMessageHandler inner, string signature, long? index, Action added) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (index is null || request.RequestUri!.AbsolutePath != "/v1/jwks") return response;

            var header = Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(signature.AsSpan(0, signature.IndexOf('.', StringComparison.Ordinal))));
            var kid = JsonNode.Parse(header)!["kid"]!.GetValue<string>();
            var document = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!.AsObject();
            var row = document["keys"]!.AsArray().FirstOrDefault(k => k!["kid"]!.GetValue<string>() == kid)?.AsObject();
            if (row is null || row.ContainsKey("curia_compromised_log_index")) return response;

            row["curia_compromised_log_index"] = index.Value;
            added();
            response.Content = new StringContent(document.ToJsonString(), Encoding.UTF8, "application/json");
            return response;
        }
    }

    [Theory]
    [InlineData(33)]
    [InlineData(24)]
    public async Task V8_AMarkedPostKeepsTheMarksSentenceOverARowThatIsNotSettled(int row)
    {
        var marked = await RunAsync(scenes.Marked, K1, OfMarkScene with { Row = row, Mark = "-1" });

        Assert.Equal(8, marked.Exit);
        if (row == 33) Assert.EndsWith(PublishedLifecycleWords.Fill(PublishedLifecycleWords.MarkNotBacked, ("<N>", "-1")), marked.Lifecycle, StringComparison.Ordinal);
        else Assert.Contains("none of the five a reader can fold", marked.Lifecycle, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(24, false)]
    [InlineData(24, true)]
    [InlineData(2, false)]
    public async Task V13_ADisputedReachedThroughTheMarkStandsOverAJunkRow(int row, bool notServed)
    {
        var verify = await RunAsync(scenes.Marked, K1, OfMarkScene with { Row = row, Mark = "32", EntryNotServed = notServed ? row : null });

        Assert.Equal(9, verify.Exit);
        Assert.False(Asks(verify, row));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(5, false)]
    public async Task V14_AnotherEntryServedForTheNamedIndexDoesNotBackIt(int index, bool listed)
    {
        var verify = await RunAsync(scenes.LaterAbove, K1, new RowEdits { Listed = listed ? [0, 1, 3, 5] : [0, 1, 3], Row = index, Substitute = (index, 6) });

        Assert.Equal(8, verify.Exit);
        if (!listed) Assert.EndsWith(NotBacked(index), verify.Lifecycle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V14_ADeclarationServedForAnIndexBeforeThePostIsNeverVerified()
    {
        var verify = await RunAsync(scenes.Before, K2, Tail with { Row = 3, Substitute = (3, 4) });

        Assert.NotEqual(0, verify.Exit);
    }

    [Fact]
    public async Task V15_TheHeadCoversTheIndexBelowItsTreeSizeOnly()
    {
        var at = await RunAsync(scenes.Marked, K1, OfMarkScene with { Row = 33 });
        var below = await RunAsync(scenes.Marked, K1, OfMarkScene with { Row = 32 });

        Assert.EndsWith(PastHead(33, 33), at.Lifecycle, StringComparison.Ordinal);
        Assert.Equal(9, below.Exit);
    }

    [Fact]
    public void V11_TheTwoSentencesAreTheErratas()
    {
        Assert.Equal(PastHead(5, 33), LifecycleLineWords.RowPastHead(5, 33));
        Assert.Equal(NotBacked(5), LifecycleLineWords.RowNotBacked(5));
    }

    [Fact]
    public async Task V16_ARowNamingThePostsOwnIndexIsNotVerified()
    {
        var verify = await RunAsync(scenes.Before, K2, Tail with { Row = 5 });

        Assert.Equal(8, verify.Exit);
    }

    [Theory]
    [InlineData(2, "names 2 as the entry before it", "lifecycle entry 3 names 1 as the entry before it, and the entry before it is 2")]
    [InlineData(4, "another agent's", "the entry is not the author's")]
    public async Task V17_AnAddedEntryThatBreaksTheChainOrIsNotTheAuthorsFails(int index, string what, string sentence)
    {
        var verify = await RunAsync(scenes.Fork, K2, new RowEdits { Listed = [0, 1, 3], Row = index });

        Assert.True(verify.Exit == 6, what + ": " + verify.Lifecycle);
        Assert.Contains(sentence, verify.Lifecycle, StringComparison.Ordinal);
    }
}
