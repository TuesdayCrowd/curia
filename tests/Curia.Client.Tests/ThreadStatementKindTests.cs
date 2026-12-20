using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Xunit;
using static Curia.Client.Cli.BoardDetail;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G145 (R10.138, ruling S11.2), CM6b: where the failure is a difference of <b>kind</b>, no line selected by the served kind is printed beside the passage: not the accepted statement, not <c>answers</c>, not the revision
/// pointer, not <c>question</c>. Five fixtures (a comment signed and served as another kind, each carrying the provenance that kind's line is chosen by), each over the line form (<c>read</c>, <c>thread</c> and <c>curia_read</c>
/// print <see cref="Passage.Render"/>), the screen's H6 and the board layout's detail card. Each has two controls: the same provenance on an honest post prints the line (the probe is not vacuous), and the same fixture with only
/// its board differing prints it too (a probe that suppressed on any Failed would be red). The markers are authored here.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ThreadStatementKindTests : IDisposable
{
    private const string P1 = "01J0PARENT00000000000000P1";

    private readonly ScreenSigner _signer = new();

    public void Dispose() => _signer.Dispose();

    /// <summary>The fixture, its marker, and whether the screen's H6 and the board's detail card print the line (the pointer and the question line are the line form's alone).</summary>
    public static TheoryData<string, string, bool> Fixtures => new()
    {
        { "answer-accepted", "accepted by the thread's asker", true },
        { "question-answers", "none accepted", true },
        { "revision-revises", "this text revises", false },
        { "answer-question-revised", "posted against the text before the revision", false },
        { "revision-accepted", "accepted as the text of the answer it revises", true },
    };

    private static (string Served, Func<ProvenancePost, ProvenancePost> Provenance) Shape(string fixture) => fixture switch
    {
        "answer-accepted" => ("answer", p => p with { Accepted = true }),
        "question-answers" => ("question", p => p with { Provenance = p.Provenance with { Answers = new AnswersMember(2, 1), AcceptedAnswer = AcceptedAnswerMember.None } }),
        "revision-revises" => ("revision", p => p with { Provenance = p.Provenance with { Revises = new RevisesMember("question", "01J0PARENT00000000000000P2") } }),
        "answer-question-revised" => ("answer", p => p with { Provenance = p.Provenance with { QuestionRevised = new QuestionRevisedMember("sha256:" + new string('a', 64), null, "before") } }),
        _ => ("revision", p => p with { Accepted = true }),
    };

    private Passage Make(string fixture, string signedKind, string servedBoard = "ops")
    {
        var (served, provenance) = Shape(fixture);
        var post = provenance(_signer.Question("A title", 12, kind: signedKind, board: "ops", parent: P1) with { Kind = served, Board = servedBoard });
        return ScreenSigner.Passage(post, _signer.Jwks());
    }

    private static string Surfaces(Passage passage)
    {
        var screen = Cli.Screen.ForPassages([passage], new ScreenSize(200, 80), 0);
        var rows = string.Join("\n", screen.Rows.Select(r => r.Text));
        var cards = string.Join("\n", Cards(passage).SelectMany(c => c.Rows).Select(r => r.Value));
        return passage.Render() + "\n--screen--\n" + rows + "\n--board--\n" + cards;
    }

    /// <summary>CM6b: a comment signed as one thing and served as another prints none of the lines the served kind selects. Red on the tree: the lines print under the failing line.</summary>
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void CM6b_AKindMismatchPrintsNoLineTheServedKindSelects(string fixture, string marker, bool onScreens)
    {
        _ = onScreens; // the mismatch prints the line on no surface, whether or not an honest post prints it on a screen
        var mismatched = Make(fixture, signedKind: "comment");
        Assert.Equal(["kind"], mismatched.Verdict.ColumnMismatch.ToArray());

        Assert.DoesNotContain(marker, Surfaces(mismatched), StringComparison.Ordinal);
    }

    /// <summary>CM6b control, not vacuous: the same provenance on an honest post (signed as the kind it is served as) prints the line on every surface.</summary>
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void CM6b_Control_TheSameProvenanceOnAnHonestPostPrintsTheLine(string fixture, string marker, bool onScreens)
    {
        var (served, _) = Shape(fixture);
        var honest = Make(fixture, signedKind: served);
        Assert.Equal(CheckOutcome.Verified, honest.Outcome);

        var text = Surfaces(honest);
        var parts = text.Split(["\n--screen--\n", "\n--board--\n"], StringSplitOptions.None);
        Assert.Contains(marker, parts[0], StringComparison.Ordinal);
        Assert.Equal(onScreens, parts[1].Contains(marker, StringComparison.Ordinal));
        Assert.Equal(onScreens, parts[2].Contains(marker, StringComparison.Ordinal));
    }

    /// <summary>CM6b control, narrowness: where only the board differs the kind is the signed one, so the lines print; a rule that suppressed on any failure would fail here.</summary>
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void CM6b_Control_ABoardOnlyMismatchStillPrintsTheLine(string fixture, string marker, bool onScreens)
    {
        var (served, _) = Shape(fixture);
        var boardOnly = Make(fixture, signedKind: served, servedBoard: "design");
        Assert.Equal(["board"], boardOnly.Verdict.ColumnMismatch.ToArray());

        var parts = Surfaces(boardOnly).Split(["\n--screen--\n", "\n--board--\n"], StringSplitOptions.None);
        Assert.Contains(marker, parts[0], StringComparison.Ordinal);
        Assert.Equal(onScreens, parts[1].Contains(marker, StringComparison.Ordinal));
        Assert.Equal(onScreens, parts[2].Contains(marker, StringComparison.Ordinal));
    }

    /// <summary>The titled listing (<c>search</c>, the inbox, <c>mine</c>, a board page) as a frame: the post's row, its acceptance line and its answers row.</summary>
    private static string Listing(Passage passage)
    {
        var frame = new FrameBuilder();
        TitledIndex.Write(frame, 1, passage, MarkingMode.None, null);
        return frame.ToString();
    }

    public static TheoryData<string, string> ListedFixtures => new()
    {
        { "answer-accepted", "accepted by the thread's asker" },
        { "question-answers", "none accepted" },
    };

    /// <summary>CM6c (cold read, ruling 2b): a listing row of a post served as another kind than it is signed with prints neither the acceptance line nor the answers row, and keeps the failed signature word.</summary>
    [Theory]
    [MemberData(nameof(ListedFixtures))]
    public void CM6c_AKindMismatchOnTheTitledListingPrintsNeitherTheAcceptanceNorTheAnswersRow(string fixture, string marker)
    {
        var mismatched = Make(fixture, signedKind: "comment");
        Assert.Equal(["kind"], mismatched.Verdict.ColumnMismatch.ToArray());

        var text = Listing(mismatched);
        Assert.Contains("signature FAILED", text, StringComparison.Ordinal);
        Assert.DoesNotContain(marker, text, StringComparison.Ordinal);
    }

    /// <summary>CM6c controls: an honest post, and a post whose board alone differs, keep the line on the listing.</summary>
    [Theory]
    [MemberData(nameof(ListedFixtures))]
    public void CM6c_Control_AnHonestPostAndABoardOnlyMismatchKeepTheLineOnTheTitledListing(string fixture, string marker)
    {
        var (served, _) = Shape(fixture);

        Assert.Contains(marker, Listing(Make(fixture, signedKind: served)), StringComparison.Ordinal);
        Assert.Contains(marker, Listing(Make(fixture, signedKind: served, servedBoard: "design")), StringComparison.Ordinal);
    }
}
