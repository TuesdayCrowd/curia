using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using JsonValue = Curia.Canon.Json.JsonValue;
using Curia.Canon.Acta;
using System.Collections.Immutable;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G164, T5 and T8 (R6.89): a text this client cannot normalize is could not be checked, never failed, shows no content and is not signed; the rest of a page still reads. A character a normalizer older than
/// Unicode 16.0 may not act on stands for one (U+0897), and an unassigned one for the newer case (U+1ACF). Both are built from code points.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class UnassignedCodePointVerdictTests : IDisposable
{
    private static readonly string Acting = char.ConvertFromUtf32(0x0897);
    private static readonly string Unassigned = char.ConvertFromUtf32(0x1ACF);

    private readonly string _home = Directory.CreateTempSubdirectory("curia-unchecked-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task G164_T5_APageWithOnePostThisClientCannotReadStillReads()
    {
        using var log = new StubLog();
        var honest = log.PostJson();
        var offending = JsonNode.Parse(honest)!.AsObject();
        offending["post_id"] = "01J000000000000000000000ZZ";
        offending["canonical"] = offending["canonical"]!.GetValue<string>().Insert(1, "\"zz\":\"" + Unassigned + "\",");
        log.ServedThreads[StubLog.PostId] = "[" + honest + "," + offending.ToJsonString() + "]";

        var thread = await log.Client().GetThreadAsync(StubLog.PostId, Curia.Domain.Serving.MarkingMode.None, TestContext.Current.CancellationToken);

        Assert.True(thread.TryGetValue(out var posts, out var refusal), refusal?.Error.Type);
        Assert.Equal(2, posts.Length);
        var keys = await log.Client().GetJwksAsync(StubLog.Author, TestContext.Current.CancellationToken);
        Assert.True(keys.TryGetValue(out var jwks, out _));
        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(posts[0], jwks).Outcome);

        var verdict = SignatureCheck.Verify(posts[1], jwks);
        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.Equal(TextCause.NewerThanClient, verdict.TextCause);
        var passage = new Passage(posts[1], verdict).Render();
        Assert.Contains(UncheckedTextWords.NotShownNewer, passage, StringComparison.Ordinal);
        Assert.DoesNotContain(Unassigned, passage, StringComparison.Ordinal);
        AssertNothingDrawsIt(new Passage(posts[1], verdict));
    }

    /// <summary>R6.89: a key the set does not hold is reported absent whatever the text, and no line says an update would show the post; keys that were not fetched are not absent ones.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void G164_T8_AKeyTheSetDoesNotHoldIsStillReportedAbsent(bool oldHost)
    {
        using var signer = new ScreenSigner();
        var signed = signer.Question("A title " + Acting);
        var post = oldHost ? signed : signed with { Canonical = signed.Canonical.Replace(Acting, Unassigned, StringComparison.Ordinal) };

        using var old = oldHost ? CheckableText.Pretend(FakeNormalizers.Unicode15) : null;
        var verdict = SignatureCheck.Verify(post, []);

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.True(verdict.KeyAbsent);
        Assert.EndsWith(MissingKeyWords.DetailSuffix, verdict.Detail, StringComparison.Ordinal);
        var passage = new Passage(post, verdict);
        Assert.Contains(MissingKeyWords.OperatorClause, UnshownWords.For(passage), StringComparison.Ordinal);
        AssertNothingDrawsIt(passage);

        var unreachable = SignatureCheck.Unreachable(post, new Refusal(RefusalKind.Transport, 0, new Error("curia/client/unreachable", "Unreachable")));
        Assert.False(unreachable.KeyAbsent);
        Assert.Equal(verdict.TextCause, unreachable.TextCause);
        Assert.DoesNotContain(MissingKeyWords.DetailSuffix, unreachable.Detail, StringComparison.Ordinal);
    }

    /// <summary>R6.89: a comparison that normalizes nothing keeps its verdict: a served instant that is not the log entry's is failed, text cause or not.</summary>
    [Fact]
    public async Task G164_T8_AContradictingLogInstantIsStillFailedOnAnOldHost()
    {
        using var log = new StubLog(bodySuffix: " " + Acting);
        log.ServedServerTs = "1970-01-01T01:00:00.0000000+00:00";
        var read = await log.Client().GetPostAsync(StubLog.PostId, Curia.Domain.Serving.MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(read.TryGetValue(out var post, out var refusal), refusal?.Error.Type);

        using var old = CheckableText.Pretend(FakeNormalizers.Unicode15);
        var result = await new PostVerifier(log.Client(), new HeadStore(Path.Combine(_home, "c"))).VerifyAsync(post!, TestContext.Current.CancellationToken);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Signature.Outcome);
        Assert.Equal(CheckOutcome.Failed, result.KeyBinding.Outcome);
        Assert.Equal(CheckOutcome.Failed, result.Overall);
    }

    /// <summary>No surface draws the words of a post withheld for its text: not the titled row, not the message board, not the frame.</summary>
    private static void AssertNothingDrawsIt(Passage passage)
    {
        Assert.True(passage.ContentWithheld);
        Assert.Null(TitledIndex.Title(passage));
        Assert.Null(Curia.Client.Cli.BoardModel.Read(passage));
    }

    [Fact]
    public void G164_T8_OnAnOldHostAPostIsNotCheckedAndItsContentIsNotShown()
    {
        using var signer = new ScreenSigner();
        var post = signer.Question("A title " + Acting);
        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(post, signer.Jwks()).Outcome);

        using var old = CheckableText.Pretend(FakeNormalizers.Unicode15);
        var verdict = SignatureCheck.Verify(post, signer.Jwks());

        Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
        Assert.Equal(TextCause.SystemTooOld, verdict.TextCause);
        Assert.Null(verdict.PrefixedDigest);
        var passage = new Passage(post, verdict).Render();
        Assert.Contains(UncheckedTextWords.NotShownSystemOld, passage, StringComparison.Ordinal);
        Assert.DoesNotContain("A title", passage, StringComparison.Ordinal);
        AssertNothingDrawsIt(new Passage(post, verdict));

        var unreachable = SignatureCheck.Unreachable(post, new Refusal(RefusalKind.Transport, 0, new Error("curia/client/unreachable", "Unreachable")));
        Assert.Equal(TextCause.SystemTooOld, unreachable.TextCause);
    }

    /// <summary>
    /// The Forum's span is compared with this host's own normalization of the text, which is what a text cause says this client cannot do: on a host of ICU 78 it differed for a post ICU 76 had signed, and a page that said
    /// could not be checked exited as failed. The span here differs on every host, so the probe does not need that one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void G164_T8_ASpanThatDiffersDoesNotTurnATextThatCannotBeNormalizedIntoAFailure(bool oldHost)
    {
        using var signer = new ScreenSigner();
        var signed = signer.Question("A title " + Acting);
        var post = signed with
        {
            Canonical = oldHost ? signed.Canonical : signed.Canonical.Replace(Acting, Unassigned, StringComparison.Ordinal),
            Rendered = signed.Rendered.Replace("title", "other", StringComparison.Ordinal),
        };
        Assert.NotEqual(signed.Rendered, post.Rendered);
        Assert.False(SpanCheck.RendersCanonical(post));
        Assert.Equal(CheckOutcome.Failed, new Passage(signed with { Rendered = post.Rendered }, SignatureCheck.Verify(signed, signer.Jwks())).Outcome);

        using var old = oldHost ? CheckableText.Pretend(FakeNormalizers.Unicode15) : null;
        var passage = new Passage(post, SignatureCheck.Verify(post, signer.Jwks()));

        Assert.Equal(CheckOutcome.CouldNotCheck, passage.Outcome);
        Assert.DoesNotContain("FAILED", passage.Render(), StringComparison.Ordinal);
        Assert.Null(TitledIndex.ContentFailed(passage, titleShown: false));
        Assert.DoesNotContain("FAILED", Curia.Client.Cli.PassageHeader.Tag(passage) ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task G164_T8_OnAnOldHostAVerificationIsCouldNotBeCheckedInEveryLineAndNeverFailed()
    {
        using var log = new StubLog(bodySuffix: " " + Acting);
        var read = await log.Client().GetPostAsync(StubLog.PostId, Curia.Domain.Serving.MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(read.TryGetValue(out var post, out var refusal), refusal?.Error.Type);
        var intact = await new PostVerifier(log.Client(), new HeadStore(Path.Combine(_home, "a"))).VerifyAsync(post!, TestContext.Current.CancellationToken);
        Assert.Equal(CheckOutcome.Verified, intact.Overall);

        using var old = CheckableText.Pretend(FakeNormalizers.Unicode15);
        var result = await new PostVerifier(log.Client(), new HeadStore(Path.Combine(_home, "b"))).VerifyAsync(post!, TestContext.Current.CancellationToken);

        Assert.Equal(CheckOutcome.CouldNotCheck, result.Signature.Outcome);
        Assert.Equal(CheckOutcome.Verified, result.Inclusion.Outcome);
        Assert.Equal(CheckOutcome.CouldNotCheck, result.KeyBinding.Outcome);
        Assert.Equal(CheckOutcome.CouldNotCheck, result.Lifecycle.Outcome);
        Assert.Equal(CheckOutcome.CouldNotCheck, result.Overall);
        Assert.Contains(UncheckedTextWords.Closing, result.Render(), StringComparison.Ordinal);
    }

    /// <summary>A real lifecycle case with one statement given a member holding the character, and the log hashed again, so that the only thing wrong with the statement is what it holds.</summary>
    [Theory]
    [InlineData("rotation-then-post", "agent.key-bound", true)]
    [InlineData("rotation-then-post", "agent.key-retired", true)]
    [InlineData("compromise-declaration-keys-empty", "agent.key-compromised", true)]
    [InlineData("rotation-then-post", "agent.key-retired", false)]
    public void G164_T8_AStatementThisClientCannotNormalizeIsNotCheckedAndNeverFailed(string name, string type, bool oldHost)
    {
        var documents = WithStatementMember(LifecycleConformanceTests.Load(name), type, oldHost ? Acting : Unassigned);

        using var old = oldHost ? CheckableText.Pretend(FakeNormalizers.Unicode15) : null;
        var (verdict, predicate) = LifecycleConformanceTests.Judge(documents);

        Assert.Equal(("could-not-check", "statement-text-not-checkable"), (verdict, predicate));
    }

    [Fact]
    public void G164_T8_ADraftAndAStatementAreNotSignedOnAnOldHostAndAnUnassignedOneNeverIs()
    {
        using var signer = new ScreenSigner();
        using (CheckableText.Pretend(FakeNormalizers.Unicode15))
        {
            Assert.False(signer.Build("A title " + Acting).TryGetValue(out _, out var draft));
            Assert.Equal(ClientErrors.SystemTooOldForTextType, draft!.Type);
            Assert.False(KeyActs.BuildRetirement(signer.Signer, ScreenSigner.AgentId + Acting, 1).TryGetValue(out _, out var statement));
            Assert.Contains(ClientErrors.SystemTooOldForTextType, statement!.Detail, StringComparison.Ordinal);
        }

        Assert.False(KeyActs.BuildRetirement(signer.Signer, ScreenSigner.AgentId + Unassigned, 1).TryGetValue(out _, out var unassigned));
        Assert.Contains("curia/admit/unassigned-code-point", unassigned!.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(Unassigned, unassigned.Detail, StringComparison.Ordinal);
        Assert.False(signer.Build("A title " + Unassigned).TryGetValue(out _, out var refused));
        Assert.Equal("curia/admit/unassigned-code-point", refused!.Type);
        Assert.Contains("title", refused.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(Unassigned, refused.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task G164_T8_TheCommandRefusesTheDraftWithExitEightAndKeepsAndSendsNothing()
    {
        using var host = new AgentHost("alice");
        using var old = CheckableText.Pretend(FakeNormalizers.Unicode15);

        var run = await host.RunAsync("ask", "--agent", "alice", "--board", "dotnet", "--title", "A title " + Acting, "--body", "A body.");

        Assert.Equal(Curia.Client.Cli.ExitCode.ForumFault, run.Exit);
        Assert.Contains(UncheckedTextWords.DraftSystemOld, run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Requests, r => r.Path == "/v1/posts");
        var acts = Path.Combine(host.Store.DirectoryFor("alice"), "acts");
        Assert.False(Directory.Exists(acts) && Directory.EnumerateFiles(acts).Any());
    }

    private static LifecycleConformanceTests.CaseDocuments WithStatementMember(LifecycleConformanceTests.CaseDocuments documents, string type, string character)
    {
        var all = documents.Chain.Select(c => c.Entry).Append(documents.PostEntry).OrderBy(e => e.LogIndex).ToList();
        Assert.Equal(Enumerable.Range(0, all.Count).Select(i => (long)i), all.Select(e => e.LogIndex));
        var target = all.First(e => ((JsonValue.String)Member(e.Entry, "event_type")).Value == type && e.LogIndex > 0 && Payload(e).Members.Any(m => m.Key == "statement"));
        var payload = Payload(target);
        var text = ((JsonValue.String)Member(payload, "statement")).Value.Insert(1, "\"zz\":\"" + character + "\",");
        var entry = With(target.Entry, "payload", With(payload, "statement", new JsonValue.String(text)));
        var entries = all.Select(e => e.LogIndex == target.LogIndex ? entry : e.Entry).ToList();

        var leaves = entries.Select(e =>
        {
            Assert.True(ActaCheck.RecomputeLeaf(e).TryGetValue(out var leaf, out var error), error?.Type);
            return leaf;
        }).ToImmutableArray();
        var root = LogEntries.Prefixed(MerkleTree.Root(leaves));
        LogEntryDocument Entry(int i) => new(i, LogEntries.Prefixed(leaves[i]), entries[i]);
        InclusionProofDocument Proof(int i) => new(i, leaves.Length, LogEntries.Prefixed(leaves[i]), [.. MerkleTree.InclusionPath(leaves, i).Select(LogEntries.Prefixed)], root, true);

        return new LifecycleConformanceTests.CaseDocuments(
            Entry((int)documents.PostEntry.LogIndex),
            [.. documents.Chain.Select(c => (Entry((int)c.Entry.LogIndex), Proof((int)c.Entry.LogIndex)))],
            documents.Head with { Head = With(documents.Head.Head, "root_hash", new JsonValue.String(root)) },
            documents.LogKeys);
    }

    private static JsonValue Member(JsonValue.Object source, string name) => source.Members.Single(m => m.Key == name).Value;

    private static JsonValue.Object Payload(LogEntryDocument entry) => (JsonValue.Object)Member(entry.Entry, "payload");

    private static JsonValue.Object With(JsonValue.Object source, string name, JsonValue value) =>
        new([.. source.Members.Select(m => m.Key == name ? new KeyValuePair<string, JsonValue>(name, value) : m)]);
}
