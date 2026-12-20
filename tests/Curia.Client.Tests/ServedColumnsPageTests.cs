using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Cli.BoardDetail;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G145 (R10.138): the pages. A post served under another board than it is signed with fails on every surface that prints a verdict (the line form, a thread, the screen, the board layout's detail card), shows no
/// content, exits 6, and says which member; the verified line says what stays the Forum's word, in the errata's spans, in the form for a served log index and for none, on the line form and (shorter) on a screen; and
/// <c>curia verify</c> prints the members the envelope names only where the client verified. Every string is read from the errata's spans (<see cref="PublishedColumnWords"/>) and never from the code.
/// <c>read</c>, <c>thread</c> and <c>curia_read</c> print <see cref="Passage.Render"/>, so one probe of it is each of theirs.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedColumnsPageTests : IDisposable
{
    private const string P1 = "01J0PARENT00000000000000P1";

    private readonly ScreenSigner _signer = new();

    public void Dispose() => _signer.Dispose();

    private Passage Verified(long? logIndex = 12, string status = "active", long? retiredAt = null) =>
        ScreenSigner.Passage(_signer.Question("A title", logIndex, kind: "answer", board: "ops", parent: P1), _signer.Jwks(status, retiredAt));

    private static string Screen(Passage passage, int width = 120)
    {
        var screen = Cli.Screen.ForPassages([passage], new ScreenSize(width, 60), 0);
        var logical = new List<string>();
        foreach (var row in screen.Rows)
        {
            if (row is not ScreenRow.Frame frame) continue;
            if (frame.Row.StartsWith(RowWrap.ContinuationPrefix, StringComparison.Ordinal) && logical.Count > 0) logical[^1] += " " + frame.Row[RowWrap.ContinuationPrefix.Length..];
            else logical.Add(frame.Row);
        }

        return string.Join("\n", logical);
    }

    /// <summary>CM6: a post served on another board than it is signed with, on every surface: the failing line, no body, exit 6, the member named.</summary>
    [Fact]
    public void CM6_AReFiledBoardIsFailedOnEveryPage()
    {
        var served = ScreenSigner.Passage(_signer.Question("A title", 12, kind: "answer", board: "ops", parent: P1) with { Board = "design" }, _signer.Jwks());
        var line = "signature NOT VERIFIED: " + PublishedColumnWords.SignatureLine("board \"design\"", "board \"ops\"")["NOT VERIFIED: ".Length..];

        var rendered = served.Render();
        Assert.Contains(line, rendered, StringComparison.Ordinal);
        Assert.Contains(PublishedColumnWords.NotShown, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("A body that is not the title", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("signature verified", rendered, StringComparison.Ordinal);
        Assert.Equal(Curia.Client.Cli.ExitCode.Unverified, Curia.Client.Cli.ExitCode.ForOutcomes(served.Outcome));

        var thread = new Reading([served], new Uri("http://forum.test/contract")).Render();
        Assert.Contains(line, thread, StringComparison.Ordinal);
        Assert.DoesNotContain("A body that is not the title", thread, StringComparison.Ordinal);

        var screen = Screen(served);
        Assert.Contains("no content is shown: " + PublishedColumnWords.BrowseReason, screen, StringComparison.Ordinal);
        Assert.DoesNotContain("A body that is not the title", screen, StringComparison.Ordinal);
        Assert.Contains(PublishedColumnWords.SignatureLine("board \"design\"", "board \"ops\"")["NOT VERIFIED: ".Length..], screen, StringComparison.Ordinal);

        var cards = string.Join("\n", Cards(served).SelectMany(c => c.Rows).Select(r => r.Value));
        Assert.Contains(PublishedColumnWords.SignatureLine("board \"design\"", "board \"ops\"")["NOT VERIFIED: ".Length..], cards, StringComparison.Ordinal);
    }

    /// <summary>CM6, through the reader's own path (<c>Program.VerifyAllAsync</c>, which <c>curia read</c> runs): the Forum's board edited on the wire of a stub whose post verifies.</summary>
    [Fact]
    public async Task CM6_TheReadersOwnPathFailsAWireEditedBoardWithTheMemberNamed()
    {
        using var wire = new AnswersWireHarness();
        wire.Edit(StubLog.PostId, post => post["board"] = "design");

        var passage = await wire.PassageAsync(StubLog.PostId);

        Assert.Equal(CheckOutcome.Failed, passage.Outcome);
        Assert.Contains(PublishedColumnWords.SignatureLine("board \"design\"", "board \"b\"")["NOT VERIFIED: ".Length..], passage.Render(), StringComparison.Ordinal);
        Assert.Equal(Curia.Client.Cli.ExitCode.Unverified, Curia.Client.Cli.ExitCode.ForOutcomes(passage.Outcome));
    }

    /// <summary>WR1a: a log index served: the line form's detail is the errata's first span.</summary>
    [Fact]
    public void WR1a_ALogIndexServedSaysSpanAOnTheLineForm()
    {
        var rendered = Verified(logIndex: 12).Render();

        Assert.Contains($"signature verified locally against kid=\"{ScreenSigner.Kid}\" ({PublishedColumnWords.VerifiedIndexServed})", rendered, StringComparison.Ordinal);
    }

    /// <summary>WR1b: no log index served: the second span, which says no end of the key was looked for.</summary>
    [Fact]
    public void WR1b_NoLogIndexServedSaysSpanBOnTheLineForm()
    {
        var rendered = Verified(logIndex: null).Render();

        Assert.Contains($"signature verified locally against kid=\"{ScreenSigner.Kid}\" ({PublishedColumnWords.VerifiedNoIndex})", rendered, StringComparison.Ordinal);
    }

    /// <summary>WR1c: the <c>WARNING:</c> branch (served bytes not canonical, the signature holding over the re-canonicalized ones) is unchanged and takes no clause.</summary>
    [Fact]
    public void WR1c_TheWarningBranchIsUnchanged()
    {
        var post = _signer.Question("A title", 12, kind: "answer", board: "ops", parent: P1);
        var verdict = SignatureCheck.Verify(post with { Canonical = post.Canonical + "\n" }, _signer.Jwks());

        Assert.Equal(CheckOutcome.Verified, verdict.Outcome);
        Assert.Equal("WARNING: the served canonical form is not canonical; the signature verifies over the recanonicalized bytes, which is not what the Forum sent", verdict.Detail);
        Assert.Equal(verdict.DescribeRead, verdict.DescribeScreen);
    }

    /// <summary>WR1d, the discriminating case for span B: the key set says the key was retired at an index, the Forum serves no log index: verified, and the page says no end was looked for (a page that read span A would be false).</summary>
    [Fact]
    public void WR1d_ARetirementTheKeySetNamesAndNoLogIndexIsVerifiedAndSaysNoEndWasLookedFor()
    {
        var passage = Verified(logIndex: null, status: "retired", retiredAt: 1);

        Assert.Equal(CheckOutcome.Verified, passage.Verdict.Outcome);
        Assert.Contains(PublishedColumnWords.VerifiedNoIndex, passage.Render(), StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedColumnWords.VerifiedIndexServed, passage.Render(), StringComparison.Ordinal);
    }

    /// <summary>WR1e: a key with no window and a <c>server_ts</c> that does not parse: verified, and the clause is still the Forum's word (the vacuous case).</summary>
    [Fact]
    public void WR1e_AKeyWithNoWindowAndAnUnparseableServerTsIsVerifiedAndSaysTheSame()
    {
        var post = _signer.Question("A title", 12, kind: "answer", board: "ops", parent: P1) with { ServerTs = "not a timestamp" };
        var verdict = SignatureCheck.Verify(post, _signer.Jwks());

        Assert.Equal(CheckOutcome.Verified, verdict.Outcome);
        Assert.Contains(PublishedColumnWords.VerifiedIndexServed, verdict.Detail, StringComparison.Ordinal);
    }

    /// <summary>WR1f: the browse screen's signature row, a log index served, is the screen span, and not the line form's.</summary>
    [Fact]
    public void WR1f_TheScreenSaysTheScreenSpanWhereALogIndexIsServed()
    {
        var text = Screen(Verified(logIndex: 12));

        Assert.Contains($"signature verified locally against kid=\"{ScreenSigner.Kid}\" ({PublishedColumnWords.ScreenIndexServed})", text, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedColumnWords.VerifiedIndexServed, text, StringComparison.Ordinal);
    }

    /// <summary>WR1g: and where none is served.</summary>
    [Fact]
    public void WR1g_TheScreenSaysTheScreenSpanWhereNoLogIndexIsServed()
    {
        var text = Screen(Verified(logIndex: null));

        Assert.Contains($"signature verified locally against kid=\"{ScreenSigner.Kid}\" ({PublishedColumnWords.ScreenNoIndex})", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// WR1h (Gate B row f): a verified post the Forum marks disputed prints, on a browse screen, the DISPUTED form with the verdict's screen detail inside the parenthesis (the screen span), and the line form with the
    /// read detail; the screen must not print the line form's span.
    /// </summary>
    [Fact]
    public void WR1h_TheDisputedFormOnAScreenCarriesTheScreenSpanInsideItsParenthesis()
    {
        var verified = Verified(logIndex: 12);
        var disputed = new Passage(verified.Post with { Provenance = verified.Post.Provenance with { DisputedByLogIndex = 7 } }, verified.Verdict);

        Assert.Equal(CheckOutcome.Disputed, disputed.SignatureOutcome);
        Assert.Contains($"DISPUTED: the signature verifies locally against kid=\"{ScreenSigner.Kid}\" ({PublishedColumnWords.ScreenIndexServed}), but the Forum marks this post disputed", disputed.DescribeScreen, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedColumnWords.VerifiedIndexServed, disputed.DescribeScreen, StringComparison.Ordinal);
        Assert.Contains($"({PublishedColumnWords.VerifiedIndexServed}), but the Forum marks this post disputed", disputed.DescribeRead, StringComparison.Ordinal);
    }

    /// <summary>WR2: a window that excludes the stated instant, and a retirement at an index at or before the served one, are not verified, and their pages carry neither span.</summary>
    [Fact]
    public void WR2_AFailedKeyCarriesNeitherSpan()
    {
        var post = _signer.Question("A title", 12, kind: "answer", board: "ops", parent: P1);
        var closed = _signer.Jwks().Select(k => k with { NotAfter = "1969-01-01T00:00:00Z" }).ToImmutableArray();
        var retired = Verified(logIndex: 12, status: "retired", retiredAt: 5);

        foreach (var text in new[] { SignatureCheck.Verify(post, closed).Describe, retired.Render() })
        {
            Assert.DoesNotContain("the Forum's word, not checked against the log", text, StringComparison.Ordinal);
            Assert.Contains("NOT VERIFIED", text, StringComparison.Ordinal);
        }
    }

    /// <summary>WR3: a hand-built verdict's page is what it was: the words are in what <c>Verify</c> builds, not in <c>Describe</c>.</summary>
    [Fact]
    public void WR3_AHandBuiltVerdictsPageIsUnchanged()
    {
        var verdict = new SignatureVerdict(true, "alice-1", "recanonicalized bytes are byte-identical to the served canonical form", "ab", "sha256:ab");

        Assert.Equal("verified locally against kid=\"alice-1\" (recanonicalized bytes are byte-identical to the served canonical form)", verdict.Describe);
        Assert.Equal(verdict.DescribeRead, verdict.DescribeScreen);
    }

    /// <summary>SV1: the line under the post id carries what the envelope names, equal to the errata's span, only where the client's check verified.</summary>
    [Fact]
    public async Task SV1_VerifyPrintsTheSignedMembersUnderThePostId()
    {
        using var log = new StubLog();
        var verifier = new PostVerifier(log.Client(), new HeadStore(Directory.CreateTempSubdirectory("curia-g145-sv-").FullName));
        var result = await verifier.VerifyAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(result.TryGetValue(out var verification, out _));

        var lines = verification!.Render().Split('\n');
        var at = Array.FindIndex(lines, l => l.StartsWith("post       ", StringComparison.Ordinal));
        Assert.Equal(PublishedColumnWords.SignedAs("\"question\"", "\"b\"", "none"), lines[at + 1]);

        var passage = Verified();
        Assert.Equal(PublishedColumnWords.SignedAs("\"answer\"", "\"ops\"", "\"" + P1 + "\""), passage.Verdict.SignedAsLine);
    }

    /// <summary>SV2: no line where the check did not verify: a missing key, a bad signature, a column that differs.</summary>
    [Fact]
    public void SV2_NoSignedAsLineWhereTheClientsCheckDidNotVerify()
    {
        var post = _signer.Question("A title", 12, kind: "answer", board: "ops", parent: P1);

        Assert.Null(SignatureCheck.Verify(post, []).SignedAsLine);
        Assert.Null(SignatureCheck.Verify(post with { Board = "design" }, _signer.Jwks()).SignedAsLine);
        Assert.Null(SignatureCheck.Verify(post with { Signature = _signer.Question("other", 1).Signature }, _signer.Jwks()).SignedAsLine);
    }

    /// <summary>WV1: no sentence the inclusion, key and lifecycle lines print claims a window: none says <c>in force</c>, <c>valid at</c>, <c>validity</c> or <c>window</c> (the signature line's own words are the one place).</summary>
    [Fact]
    public async Task WV1_NoLogLineClaimsTheKeysWindow()
    {
        using var log = new StubLog();
        var verifier = new PostVerifier(log.Client(), new HeadStore(Directory.CreateTempSubdirectory("curia-g145-wv-").FullName));
        var result = await verifier.VerifyAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(result.TryGetValue(out var verification, out _));
        Assert.Equal(CheckOutcome.Verified, verification!.Overall);

        foreach (var line in new[] { verification.Inclusion.Detail, verification.KeyBinding.Detail, verification.Lifecycle.Detail })
            foreach (var word in new[] { "in force", "valid at", "validity", "window" })
                Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase);

        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "src", "Curia.Client"))) root = Path.GetDirectoryName(root);
        foreach (var file in new[] { "ActaCheck.cs", "LifecycleCheck.cs", "LifecycleLineWords.cs" })
        {
            var text = await File.ReadAllTextAsync(Path.Combine(root!, "src", "Curia.Client", file), TestContext.Current.CancellationToken);
            foreach (var word in new[] { "in force at", "valid at", "validity window" })
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
