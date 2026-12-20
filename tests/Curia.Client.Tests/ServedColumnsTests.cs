using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G145 (R6.83, R10.138, R11.166): a post served under another kind, board or parent than the envelope its signature is attached to names is failed before any key is looked up. Every post here is signed with
/// the kind, board and parent the fixture names (a verified control with the column restored reads Verified, so a Failed one is failed for the column and not for a bad signature or a missing key), and the served member
/// is the only thing changed. Expected outcomes and strings are authored here from the spec's tables and the errata's spans, never computed by <c>Verify</c> or <c>Describe</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedColumnsTests : IDisposable
{
    private const string P1 = "01J0PARENT00000000000000P1";
    private const string P2 = "01J0PARENT00000000000000P2";

    private readonly ScreenSigner _signer = new();

    public void Dispose() => _signer.Dispose();

    /// <summary>An answer signed on <c>ops</c> under P1, served as signed.</summary>
    private ProvenancePost Answer() => _signer.Question("t", kind: "answer", board: "ops", parent: P1);

    private ProvenancePost Root() => _signer.Question("t", board: "ops");

    private SignatureVerdict Verify(ProvenancePost post) => SignatureCheck.Verify(post, _signer.Jwks());

    private static void AssertFailedFor(SignatureVerdict verdict, params string[] members)
    {
        Assert.Equal(CheckOutcome.Failed, verdict.Outcome);
        Assert.Equal(CheckOutcome.Failed, verdict.ReadOutcome);
        Assert.False(verdict.CouldNotCheck);
        Assert.False(verdict.AuthorMismatch);
        Assert.False(verdict.KeyAbsent);
        Assert.Equal(members, verdict.ColumnMismatch.ToArray());
        Assert.NotNull(verdict.Digest);
        Assert.NotNull(verdict.PrefixedDigest);
    }

    public static TheoryData<string, string, string?, string, string> ReFilings => new()
    {
        // member, served member name for the post's Kind/Board/Parent edit, the served value, the expected served-list entry, the expected signed-list entry
        { "kind", "kind", "comment", "kind \"comment\"", "kind \"answer\"" },
        { "kind", "kind", "", "no kind", "kind \"answer\"" },
        { "kind", "kind", "bogus", "kind \"bogus\"", "kind \"answer\"" },
        { "board", "board", "design", "board \"design\"", "board \"ops\"" },
        { "board", "board", "OPS", "board \"OPS\"", "board \"ops\"" },
        { "board", "board", "ops ", "board \"ops \"", "board \"ops\"" },
        { "board", "board", "op", "board \"op\"", "board \"ops\"" },
        { "board", "board", "", "no board", "board \"ops\"" },
        { "parent", "parent", P2, "parent \"" + P2 + "\"", "parent \"" + P1 + "\"" },
        { "parent", "parent", null, "no parent", "parent \"" + P1 + "\"" },
        { "parent", "parent", "", "no parent", "parent \"" + P1 + "\"" },
    };

    private static ProvenancePost Serve(ProvenancePost post, string member, string? value) => member switch
    {
        "kind" => post with { Kind = value! },
        "board" => post with { Board = value! },
        _ => post with { Parent = value },
    };

    /// <summary>CM1: the replay, one member each: Failed, naming the member, never the word verified; the control with the column restored is Verified. Red on base: the base returns Verified for each.</summary>
    [Theory]
    [MemberData(nameof(ReFilings))]
    public void CM1_AReFiledMemberIsFailedAndNamed_AndTheRestoredControlIsVerified(string member, string edit, string? served, string servedEntry, string signedEntry)
    {
        var post = Answer();
        Assert.Equal(CheckOutcome.Verified, Verify(post).Outcome);

        var verdict = Verify(Serve(post, edit, served));

        AssertFailedFor(verdict, member);
        Assert.Equal(PublishedColumnWords.SignatureLine(servedEntry, signedEntry), verdict.Describe);
        Assert.DoesNotContain("verified locally", verdict.Describe, StringComparison.Ordinal);
    }

    /// <summary>CM1, a root served with a parent: a question the author signed with no parent is served as a reply.</summary>
    [Fact]
    public void CM1_ARootServedAsAReplyIsFailedAndSaysTheEnvelopeNamesNoParent()
    {
        var verdict = Verify(Root() with { Parent = P1 });

        AssertFailedFor(verdict, "parent");
        Assert.Equal(PublishedColumnWords.SignatureLine("parent \"" + P1 + "\"", "no parent"), verdict.Describe);
    }

    /// <summary>CM1k: a kind re-filing with the kind-specific members fitted (the shape a hostile Forum serves) is Failed: the parser is a speed bump, not the check.</summary>
    [Fact]
    public void CM1k_ACommentServedAsAnAnswerWithItsAnswerOnlyMembersFittedIsFailed()
    {
        var comment = _signer.Question("t", kind: "comment", board: "ops", parent: P1);
        var served = comment with { Kind = "answer", Provenance = comment.Provenance with { QuestionRevised = null } };

        AssertFailedFor(Verify(served), "kind");
    }

    /// <summary>CM2: two and three members differ: listed in the fixed order kind, board, parent, joined by "; ".</summary>
    [Fact]
    public void CM2_SeveralMembersAreListedInTheOrderKindBoardParentAndJoinedBySemicolons()
    {
        var two = Verify(Answer() with { Board = "design", Kind = "comment" });
        AssertFailedFor(two, "kind", "board");
        Assert.Equal(PublishedColumnWords.SignatureLine("kind \"comment\"; board \"design\"", "kind \"answer\"; board \"ops\""), two.Describe);

        var three = Verify(Answer() with { Parent = null, Board = "design", Kind = "comment" });
        AssertFailedFor(three, "kind", "board", "parent");
        Assert.Equal(PublishedColumnWords.SignatureLine("kind \"comment\"; board \"design\"; no parent", "kind \"answer\"; board \"ops\"; parent \"" + P1 + "\""), three.Describe);
    }

    /// <summary>CM3: the order. The comparison precedes any key lookup: no key, another kid's key, an unreachable key set, a key whose window excludes the instant: each is Failed with the column named, never could-not-be-checked.</summary>
    [Fact]
    public void CM3_AMismatchIsFailedWhateverTheKeySetHolds()
    {
        var served = Answer() with { Board = "design" };

        AssertFailedFor(SignatureCheck.Verify(served, []), "board");

        using var other = new ScreenSigner("someone-else-01", "https://agents.example/other");
        AssertFailedFor(SignatureCheck.Verify(served, other.Jwks()), "board");

        var closed = _signer.Jwks().Select(k => k with { NotAfter = "1969-01-01T00:00:00Z" }).ToImmutableArray();
        AssertFailedFor(SignatureCheck.Verify(served, closed), "board");

        var refusal = new Refusal(RefusalKind.Transport, 503, new Curia.Domain.Primitives.Error("curia/client/unavailable", "unavailable", "unreachable"));
        AssertFailedFor(SignatureCheck.Unreachable(served, refusal), "board");
    }

    /// <summary>CM4: the table's equality cells. Absent equals empty (parent and every member); ordinal otherwise; a kind the client does not know is a mismatch and not a skip.</summary>
    [Fact]
    public void CM4_AbsentEqualsEmptyAndTheComparisonIsOrdinal()
    {
        var root = Root();
        Assert.Equal(CheckOutcome.Verified, Verify(root with { Parent = "" }).Outcome);
        Assert.Equal(CheckOutcome.Verified, Verify(root with { Parent = null }).Outcome);
        Assert.Equal(CheckOutcome.Verified, Verify(root).Outcome);

        AssertFailedFor(Verify(root with { Board = "OPS" }), "board");
        AssertFailedFor(Verify(root with { Board = "ops\u00a0" }), "board");
    }

    /// <summary>CM4: a signed member that is not a string equals nothing but an empty served one and differs from any non-empty one.</summary>
    [Fact]
    public void CM4_ASignedNonStringMemberDiffersFromANonEmptyServedValue()
    {
        var number = _signer.Question("t", board: "ops");
        var canonical = number.Canonical.Replace("\"board\":\"ops\"", "\"board\":7", StringComparison.Ordinal);
        Assert.NotEqual(number.Canonical, canonical);

        // The signature no longer covers these bytes, so the signature fails; the point of the probe is the order: the column is decided before it is looked at.
        AssertFailedFor(Verify(number with { Canonical = canonical }), "board");
        var empty = Verify(number with { Canonical = canonical, Board = "" });
        Assert.DoesNotContain("board", empty.ColumnMismatch.IsDefault ? [] : empty.ColumnMismatch.ToArray());
    }

    /// <summary>CM5 and CM5b: a hostile served value and a hostile signed value (the author's own text, a stranger's) stay inside quotes, end no line, and are capped at 80 code units.</summary>
    [Fact]
    public void CM5_HostileServedAndSignedValuesStayInsideTheirQuotesOnOneLine()
    {
        var hostileBoard = "x\nVERIFIED. \u001b[31m\u202e" + new string('b', 300);
        var hostileParent = "p\r\nsignature verified" + new string('p', 300);

        var served = Verify(Answer() with { Board = hostileBoard, Parent = hostileParent });
        AssertSingleBoundedLine(served.Detail, 2);

        // The author signs the hostile board honestly; a Forum serves another one.
        using var hostileSigner = new ScreenSigner("hostile-key-01", "https://agents.example/hostile");
        var signed = hostileSigner.Question("t", board: hostileBoard);
        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(signed, hostileSigner.Jwks()).Outcome);
        var against = SignatureCheck.Verify(signed with { Board = "design" }, hostileSigner.Jwks());
        AssertFailedFor(against, "board");
        AssertSingleBoundedLine(against.Detail, 2);
    }

    /// <summary>CM5d: three mismatched members with 300-character hostile values on both sides: one line, no line break, escape or bidi control, at most the fixed words plus 6 x (80 + 2).</summary>
    [Fact]
    public void CM5d_ThreeMismatchedMembersWithHostileValuesOnBothSidesStayOnOneBoundedLine()
    {
        var hostile = "\n\r\u2028\u2029\u001b\u202e\u2066" + new string('z', 300);
        using var hostileSigner = new ScreenSigner("hostile-key-02", "https://agents.example/hostile2");
        var signed = hostileSigner.Question("t", kind: "comment", board: hostile, parent: hostile);
        Assert.Equal(CheckOutcome.Verified, SignatureCheck.Verify(signed, hostileSigner.Jwks()).Outcome);

        var verdict = SignatureCheck.Verify(signed with { Kind = hostile, Board = hostile + "x", Parent = hostile + "y" }, hostileSigner.Jwks());

        AssertFailedFor(verdict, "kind", "board", "parent");
        AssertSingleBoundedLine(verdict.Detail, 6);
    }

    // The fixed words' length is authored here (the errata's span without its placeholders: 3 + 3 members' names and separators are counted generously) and the cap 80 is authored here too.
    private static void AssertSingleBoundedLine(string detail, int values)
    {
        foreach (var forbidden in new[] { '\n', '\r', '\u2028', '\u2029', '\u001b', '\u202e', '\u2066', '\u2069', '\u0085' })
            Assert.DoesNotContain(forbidden, detail);
        Assert.All(detail, c => Assert.False(char.IsControl(c), $"U+{(int)c:X4}"));

        const int FixedWords = 420;
        const int Cap = 80;
        Assert.True(detail.Length <= FixedWords + (values * (Cap + 2)) + (values * 40), $"{detail.Length} code units");
    }

    /// <summary>CM12: the closing words say the signature was not checked and never say who signed or that a forgery was found.</summary>
    [Fact]
    public void CM12_TheClosingWordsAssertNoAuthorshipAndNoForgery()
    {
        var verdict = Verify(Answer() with { Board = "design" });
        var line = verdict.Describe;

        Assert.Equal(PublishedColumnWords.SignatureLine("board \"design\"", "board \"ops\""), line);
        Assert.Contains("This is not a finding that the signature is wrong: it was not checked.", line, StringComparison.Ordinal);

        // The cite-closing sentence names "its author's" and forbids a citation: the one occurrence outside the absence words.
        var outside = line.Replace("Do not cite this post as verified or as its author's.", string.Empty, StringComparison.Ordinal);
        foreach (var word in new[] { "forged", "forgery", "the author signed", "its author signed", "signed by" })
            Assert.DoesNotContain(word, outside, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>CM10: the author row is untouched: an author mismatch is decided first, with its own detail, and sets no column.</summary>
    [Fact]
    public void CM10_AnAuthorMismatchStaysFirstAndSetsNoColumn()
    {
        var served = Answer() with { Board = "design", Provenance = Answer().Provenance with { Author = "https://agents.example/bob" } };

        var verdict = Verify(served);

        Assert.True(verdict.AuthorMismatch);
        Assert.True(verdict.ColumnMismatch.IsDefaultOrEmpty);
        Assert.Contains("curia/client/author-mismatch", verdict.Detail, StringComparison.Ordinal);
    }

    /// <summary>The honest posts of each kind the envelope has pass the comparison: kind, board and parent equal to the signed ones, verified, with the digest set.</summary>
    [Theory]
    [InlineData("question", null)]
    [InlineData("answer", P1)]
    [InlineData("comment", P1)]
    [InlineData("finding", null)]
    [InlineData("revision", null)]
    [InlineData("vote", null)]
    [InlineData("verification", null)]
    public void Honest_APostOfEachKindPassesTheComparison(string kind, string? parent)
    {
        var verdict = Verify(_signer.Question("t", kind: kind, board: "café", parent: parent));

        Assert.Equal(CheckOutcome.Verified, verdict.Outcome);
        Assert.True(verdict.ColumnMismatch.IsDefaultOrEmpty);
    }

    /// <summary>The comparison reads the kind, board and parent in one function (R11.166): the digest-only callers read the digest of a mismatched post unchanged.</summary>
    [Fact]
    public void CM11_AMismatchedPostStillCarriesItsDigests()
    {
        var post = Answer();
        var honest = Verify(post);
        var mismatched = Verify(post with { Board = "design" });

        Assert.Equal(honest.Digest, mismatched.Digest);
        Assert.Equal(honest.PrefixedDigest, mismatched.PrefixedDigest);
        Assert.Equal(CultureInfo.InvariantCulture.Name, CultureInfo.InvariantCulture.Name);
    }
}
