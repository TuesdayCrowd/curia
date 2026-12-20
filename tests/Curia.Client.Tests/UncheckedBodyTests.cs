using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G143 (R10.136, R11.164): a post whose signature was not accepted, could not be checked or is disputed shows no content on a reader's page, one
/// <c>content   NOT SHOWN:</c> line says why, and no exit moves. UB1 (the matrix), UB2 (the words, read from the errata), UB3 (cause totality), UB4 ("below" is true).
/// Rows 3 to 12 are states an honest Forum does not produce: they are built here at the client's level from a real key and a key set authored in the test.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class UncheckedBodyTests : IDisposable
{
    private readonly ScreenSigner _signer = new();
    private readonly ScreenSigner _donor = new("donor-1", "https://agents.example/donor");
    private readonly ScreenSigner _other = new("other-1", "https://agents.example/other");

    public void Dispose()
    {
        _signer.Dispose();
        _donor.Dispose();
        _other.Dispose();
    }

    private static string[] Lines(string page) => page.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string[] NotShown(string page) => [.. Lines(page).Where(l => l.StartsWith("content   NOT SHOWN:", StringComparison.Ordinal))];

    public static TheoryData<int> RowNumbers() => [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

    [Theory]
    [MemberData(nameof(RowNumbers))]
    public void UB1_APostWhoseSignatureWasNotAcceptedShowsNoContentAndNoExitMoves(int number)
    {
        var row = UncheckedBodyRows.All(_signer, _donor, _other).Single(r => r.Number == number);
        var page = row.Passage.Render();

        Assert.Equal(row.Exit, ExitCode.ForOutcomes(row.Passage.Outcome));
        if (row.Shown)
        {
            Assert.Contains(row.Marker, page, StringComparison.Ordinal);
            Assert.Empty(NotShown(page));
        }
        else
        {
            // Gate B ruling 4: no byte of a withheld body is on the page, the signature line included (row 9's parser complaint no longer quotes the served form).
            Assert.DoesNotContain(row.Marker, page, StringComparison.Ordinal);
            Assert.DoesNotContain(UncheckedBodyRows.Plant, page, StringComparison.Ordinal);
            Assert.DoesNotContain("A body that is not the title", page, StringComparison.Ordinal);
            Assert.DoesNotContain("CURIA-UNTRUSTED", page, StringComparison.Ordinal);
            Assert.Single(NotShown(page));
        }
    }

    [Theory]
    [MemberData(nameof(RowNumbers))]
    public void UB2_TheNotShownLineIsTheErratasForTheCause(int number)
    {
        var row = UncheckedBodyRows.All(_signer, _donor, _other).Single(r => r.Number == number);
        if (row.Words is null) return;

        Assert.Equal(row.Words, Assert.Single(NotShown(row.Passage.Render())));
    }

    [Fact]
    public void UB2_TheSentencesSayOnlyWhatIsTrueOfTheirCause()
    {
        Assert.DoesNotContain("did not verify", PublishedUnshownWords.Failed, StringComparison.Ordinal);
        Assert.Contains(PublishedMissingKeyWords.DetailSuffix, PublishedUnshownWords.NoSuchKey, StringComparison.Ordinal);
        Assert.DoesNotContain("cannot be repaired", PublishedUnshownWords.NoSuchKey, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cannot come back", PublishedUnshownWords.NoSuchKey, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("5 minutes or more", PublishedUnshownWords.NotFetched, StringComparison.Ordinal);
        Assert.Contains("do not read it in a loop", PublishedUnshownWords.NotFetched, StringComparison.Ordinal);
        foreach (var forbidden in new[] { "will not help", "will be shown", "will show" })
            Assert.DoesNotContain(forbidden, PublishedUnshownWords.NotFetched, StringComparison.Ordinal);
        Assert.DoesNotContain("will not help", PublishedUnshownWords.Window, StringComparison.Ordinal);
        Assert.DoesNotContain("will not help", PublishedUnshownWords.NoCause, StringComparison.Ordinal);
    }

    [Fact]
    public void UB2_AVerdictWithNoCauseRendersTheGenericLineAndNoRetryClaim()
    {
        var post = _signer.Question(UncheckedBodyRows.Plant + "N", 1);
        var page = new Passage(post, new SignatureVerdict(false, "k", "d", CouldNotCheck: true)).Render();

        Assert.Equal(PublishedUnshownWords.NoCause, Assert.Single(NotShown(page)));
        Assert.DoesNotContain("will not help", page, StringComparison.Ordinal);
    }

    [Fact]
    public void UB3_EveryCouldNotBeCheckedVerdictRecordsExactlyOneCause()
    {
        var rows = UncheckedBodyRows.All(_signer, _donor, _other);
        foreach (var number in new[] { 10, 11, 12 })
        {
            var v = rows.Single(r => r.Number == number).Passage.Verdict;
            Assert.True(v.CouldNotCheck);
            Assert.Equal(1, new[] { v.KeyAbsent, v.KeysUnreachable, v.WindowNotEvaluable }.Count(b => b));
        }

        Assert.True(rows.Single(r => r.Number == 10).Passage.Verdict.KeyAbsent);
        Assert.True(rows.Single(r => r.Number == 11).Passage.Verdict.KeysUnreachable);
        Assert.True(rows.Single(r => r.Number == 12).Passage.Verdict.WindowNotEvaluable);

        // Not a could-not-be-checked verdict: Unreachable's author-mismatch return is failed, with no cause flag.
        var mismatched = _signer.Question(UncheckedBodyRows.Plant + "M", 1) with { Provenance = _signer.Question("x", 1).Provenance with { Author = "https://agents.example/mallory" } };
        var v8 = SignatureCheck.Unreachable(mismatched, new Refusal(RefusalKind.Transport, 0, new Curia.Domain.Primitives.Error("t", "t", "t")));
        Assert.True(v8.AuthorMismatch);
        Assert.False(v8.CouldNotCheck || v8.KeyAbsent || v8.KeysUnreachable || v8.WindowNotEvaluable);
    }

    [Theory]
    [InlineData(MarkingMode.None)]
    [InlineData(MarkingMode.DelimitersOnly)]
    [InlineData(MarkingMode.Datamark)]
    public void UB4_BelowIsTrueAndAWithheldPageHasNoDerivedContentLines(MarkingMode marking)
    {
        foreach (var row in UncheckedBodyRows.All(_signer, _donor, _other))
        {
            var post = row.Passage.Post with
            {
                Rendered = Datamarking.Render(row.Passage.Post.Canonical, marking),
                Provenance = row.Passage.Post.Provenance with { Marking = marking, MarkingToken = marking == MarkingMode.Datamark ? Datamarking.DefaultControlToken : null, MarkingCaveat = null },
            };
            var page = new Passage(post, row.Passage.Verdict).Render();
            var lines = Lines(page);
            for (var i = 0; i < lines.Length; i++)
                if (lines[i].Contains("below", StringComparison.Ordinal))
                    Assert.Contains(lines.Skip(i + 1), l => l == Datamarking.OpenDelimiter);

            if (!row.Passage.ContentWithheld) continue;
            foreach (var forbidden in new[] { "inside the block below", "refs      ", "code      ", "token=U+", "NOT A DELIMITED SPAN:", "Shown below" })
                Assert.DoesNotContain(forbidden, page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void UB1_AWithheldPostWhoseForumSpanIsAlsoNotTheRenderingSaysBothAndWritesNeitherSpanNorRendering()
    {
        var post = _signer.Question(UncheckedBodyRows.Plant + "13", 1) with { Signature = _signer.Question("another", 5, 1).Signature };
        post = post with { Rendered = Datamarking.Render(SpanCheckTests.Envelope("The Forum's words " + UncheckedBodyRows.Plant + "13"), MarkingMode.None) };
        var passage = ScreenSigner.Passage(post, _signer.Jwks());
        Assert.Equal(CheckOutcome.Failed, passage.SignatureOutcome);
        Assert.False(SpanCheck.RendersCanonical(post));

        var page = passage.Render();
        var lines = Lines(page);
        var span = Array.IndexOf(lines, PublishedUnshownWords.SpanLine);
        Assert.True(span >= 0, page);
        Assert.Equal(PublishedUnshownWords.Failed, lines[span + 1]);
        Assert.DoesNotContain(UncheckedBodyRows.Plant, page, StringComparison.Ordinal);
        Assert.DoesNotContain("Shown below", page, StringComparison.Ordinal);
        Assert.Equal(6, ExitCode.ForOutcomes(passage.Outcome));
    }

    [Fact]
    public void UB1_AWithheldPostWhoseForumSpanHasNoDelimitersQuotesNothingOfIt()
    {
        var post = _signer.Question(UncheckedBodyRows.Plant + "14", 1) with { Signature = _signer.Question("another", 5, 1).Signature, Rendered = "undelimited " + UncheckedBodyRows.Plant + "14" };
        var passage = ScreenSigner.Passage(post, _signer.Jwks());
        Assert.Equal(CheckOutcome.Failed, passage.SignatureOutcome);

        var page = passage.Render();
        Assert.DoesNotContain(UncheckedBodyRows.Plant, page, StringComparison.Ordinal);
        Assert.DoesNotContain("NOT A DELIMITED SPAN:", page, StringComparison.Ordinal);
        Assert.Single(NotShown(page));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void UB18_ADisputedRowsNoTitleSentenceSendsTheReaderToAPageThatSaysWhyThereIsNoContent(int number)
    {
        // F2 (gate B): the pointer must be true of the page it names; curia read of a disputed post writes the signature line and a NOT SHOWN line, not the words.
        var row = UncheckedBodyRows.All(_signer, _donor, _other).Single(r => r.Number == number);
        Assert.Equal(CheckOutcome.Disputed, row.Passage.SignatureOutcome);

        var sentence = TitledIndex.NoTitle(row.Passage).Text;
        Assert.DoesNotContain("read it with curia read", sentence, StringComparison.Ordinal);
        Assert.Contains("curia read shows its signature line and why no content is shown", sentence, StringComparison.Ordinal);
        Assert.Contains("verify it with curia verify", sentence, StringComparison.Ordinal);

        // and the page it names does say so
        Assert.Single(NotShown(row.Passage.Render()));
    }

    /// <summary>
    /// UB17 (gate B ruling 1d; a SOURCE-TEXT probe over <c>Passage.cs</c>, not an IL one, which the fence of <c>ServedFieldPrinterFenceTests</c> cannot be for a read inside a method it lists as Bounded): every line of <c>Passage.cs</c> that reads one of the six
    /// served getters a store writer can choose (<c>Post.Board</c>, <c>Post.Parent</c>, <c>Post.Kind</c>, <c>Post.ServerTs</c>, <c>Provenance.Author</c>, <c>Provenance.Owner</c>) hands it to a <c>ServedValue</c> door on that line or to one of the three
    /// wording classes that only choose a sentence by it, and no interpolation hole is one of them bare.
    /// </summary>
    [Fact]
    public void UB17_PassageCsReadsEachServedGetterOnlyThroughAServedValueDoor()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var lines = File.ReadAllLines(Path.Combine(dir!.FullName, "src", "Curia.Client", "Passage.cs"));

        var getter = new System.Text.RegularExpressions.Regex(@"\b(Post|post)\.(Board|Parent|Kind|ServerTs)\b|\bProvenance\.(Author|Owner)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        var bareHole = new System.Text.RegularExpressions.Regex(@"\{\s*(Post\.(Board|Parent|Kind|ServerTs)|Post\.Provenance\.(Author|Owner)|Provenance\.(Author|Owner))\s*(:[^}]*)?\}", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        string[] choosers = ["AcceptedStatementFor(", "AnswerStanding.PassageLine(", "RevisedWords."];

        var read = lines.Where(l => getter.IsMatch(l) && !l.TrimStart().StartsWith("///", StringComparison.Ordinal) && !l.TrimStart().StartsWith("//", StringComparison.Ordinal)).ToArray();
        Assert.True(read.Length >= 8, $"{read.Length} lines read a served getter; the probe expects the frame's own six and the sentence choosers");

        var bare = read.Where(l => !l.Contains("ServedValue.", StringComparison.Ordinal) && !choosers.Any(c => l.Contains(c, StringComparison.Ordinal))).ToArray();
        Assert.True(bare.Length == 0, "A served getter is read without a ServedValue door on its line:\n" + string.Join("\n", bare));
        Assert.DoesNotContain(lines, l => bareHole.IsMatch(l));
    }
}
