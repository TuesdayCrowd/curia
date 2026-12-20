using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G142 (R10.135, R11.163; register item 479): the inbox's row for a question whose newest revision the Forum lists and does not serve, the clause for a row that names a head and has another branch unserved, the header's
/// own count and the two statements the help and the tool's description carry, from the errata's spans and never from the code (<see cref="PublishedNotServedWords"/>, <see cref="PublishedInboxRevisedWords"/>,
/// <see cref="PublishedSweepWords"/>). <b>Oracles.</b> The spans; the Forum's own lists, served by the stub log, three posts deep or a fork; the row texts written out whole in section 2.3a of the stage's spec. A probe over words is
/// a probe over words and not a proof about a renderer (R10.18).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InboxNotServedWordsTests : IDisposable
{
    private const string Digest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string QuestionId = "01NSWORDSQ000000000000000A";
    private const string R1A = "01NSWORDSR1A00000000000001";
    private const string R1B = "01NSWORDSR1B00000000000001";
    private const string R2A = "01NSWORDSR2A00000000000002";
    private const string R2B = "01NSWORDSR2B00000000000002";
    private const string R2P = "01NSWORDSR2P00000000000002";
    private readonly StubLog _log = new();

    public void Dispose()
    {
        _log.Dispose();
        GC.SuppressFinalize(this);
    }

    private static ImmutableArray<Successor> Served(params string[] ids) => [.. ids.Select(id => new Successor(Digest, id))];

    private InboxPage Page(ImmutableArray<Successor> firstHop, string id = QuestionId)
    {
        var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "T", Body = "B" };
        _log.ServePost(id, draft, _log.SignDraft(draft), firstHop);
        var parsed = JsonReader.Parse(Encoding.UTF8.GetBytes("{\"results\":[" + _log.ServedPosts[id] + "]}"), ClientJson.Limits);
        Assert.True(parsed.TryGetValue(out var value, out var error), error?.Type);
        Assert.True(ForumDocuments.ReadInbox(value!).TryGetValue(out var page, out var readError), readError?.Type);
        return page!;
    }

    private void ServeRevision(string id, params string[] successors)
    {
        var draft = new PostDraft { Kind = PostKind.Revision, Board = "b", Parent = QuestionId, Prev = Digest, Body = "B" + id };
        _log.ServePost(id, draft, _log.SignDraft(draft), Served(successors));
    }

    private async Task<RowRevision> ResolveAsync(InboxPage page) =>
        (await RevisionHeads.ResolveAsync(_log.Client(), page.Results, MarkingMode.None, TestContext.Current.CancellationToken)).Single();

    private static string CliRead(string id) => "curia read '" + id + "'";

    /// <summary>The row of <paramref name="revision"/> as <paramref name="form"/> prints it: the form's own read command and whether it prints the Forum's "superseded by" line above the row.</summary>
    private static string Row(InboxForm form, RowRevision revision, string rowId = QuestionId) =>
        InboxWording.RowLine(revision, rowId, form == InboxForm.Tool ? InboxWording.ToolRead : CliRead, form != InboxForm.Plain)!.Value.Text;

    private static string Read(InboxForm form, string id) => form == InboxForm.Tool ? InboxWording.ToolRead(id) : CliRead(id);

    public static TheoryData<InboxForm> Forms => new() { InboxForm.Plain, InboxForm.Titled, InboxForm.Tool };

    private static readonly string[] Verdicts = ["OK", "verified", "safe", "trusted", "\u2713", "\u2714"];

    private static string Stripped(string row) => row;

    /// <summary>The spans, whole: the vocabulary probe's rule for a row (no withheld outside R10.91's clause, no replaced, no restore, review, quarantine or moderat, no verdict, no `revised`), as a list of what is found.</summary>
    private static List<string> NotServedRowFaults(string row)
    {
        var faults = new List<string>();
        var rest = row;
        foreach (var word in new[] { "withheld", "recheck", "marked", "replaced", "restor", "review", "pending", "wait", "until", "quarantin", "moderat", "author" })
            if (rest.Contains(word, StringComparison.OrdinalIgnoreCase)) faults.Add(word);
        foreach (var verdict in Verdicts)
            if (rest.Contains(verdict, StringComparison.Ordinal)) faults.Add(verdict);
        if (rest.Contains("revised", StringComparison.OrdinalIgnoreCase)) faults.Add("revised");
        return faults;
    }

    private static List<string> ClauseFaults(string text, bool forkClause)
    {
        var faults = new List<string>();
        var rest = Stripped(text);
        foreach (var word in new[] { "withheld", "replaced", "restor", "review", "quarantin", "moderat" })
            if (rest.Contains(word, StringComparison.OrdinalIgnoreCase)) faults.Add(word);
        if (forkClause)
            foreach (var word in new[] { "author", "newer" })
                if (rest.Contains(word, StringComparison.OrdinalIgnoreCase)) faults.Add(word);
        foreach (var verdict in Verdicts)
            if (rest.Contains(verdict, StringComparison.Ordinal)) faults.Add(verdict);
        return faults;
    }

    /// <summary>NS1: each constant is the errata's span, so a drift of either fails.</summary>
    [Fact]
    public void R10_135_NS1_EveryConstantIsTheErratasSpan()
    {
        Assert.Equal(InboxWording.NotServedRowTemplate, PublishedNotServedWords.NotServedRow);
        Assert.Equal(InboxWording.NotServedBranchClause, PublishedNotServedWords.BranchClause);
        Assert.Equal(InboxWording.NotServedHeaderTemplate, PublishedNotServedWords.NotServedHeader);
        Assert.Equal(InboxWording.NotServedListingStatement, PublishedNotServedWords.ListingStatement);
        Assert.Equal(InboxWording.ExitStatement, PublishedNotServedWords.ExitStatement);
    }

    /// <summary>NS2: the row, on every form, is the span with the row's own question's read command, carries no id or digest and does not open `revised`.</summary>
    [Theory]
    [MemberData(nameof(Forms))]
    public void R10_135_NS2_TheNotServedRowIsTheSpanWithTheRowsOwnReadCommand(InboxForm form)
    {
        var row = Row(form, RowRevision.NotServed);

        Assert.Equal(PublishedNotServedWords.NotServedRow, row);
        Assert.StartsWith("newest revision NOT SERVED:", row, StringComparison.Ordinal);
        foreach (var forbidden in new[] { "<", "\"", "curia read", "curia_read", "sha256", QuestionId, R1A, R1B, R2A, R2B, R2P })
            Assert.DoesNotContain(forbidden, row, StringComparison.Ordinal);
    }

    /// <summary>NS3: the vocabulary of the five reader spans (C1 to C3): nothing the walk did not see, no verdict, no revision in the row, no `above` in the header.</summary>
    [Fact]
    public void R10_135_NS3_TheFiveSpansSayNothingTheWalkDidNotSee()
    {
        Assert.Empty(NotServedRowFaults(PublishedNotServedWords.NotServedRow));
        Assert.Empty(ClauseFaults(PublishedNotServedWords.BranchClause, forkClause: true));
        Assert.Empty(ClauseFaults(PublishedNotServedWords.NotServedHeader, forkClause: false));
        Assert.DoesNotContain("above", PublishedNotServedWords.NotServedHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ClauseFaults(PublishedNotServedWords.ListingStatement, forkClause: false));
        Assert.Empty(ClauseFaults(PublishedNotServedWords.ExitStatement, forkClause: false));
    }

    /// <summary>NS4: the vocabulary probe is shown to fail on a bad row, on a bad fork clause and on a bad header (a probe never seen to fail proves nothing).</summary>
    [Theory]
    [InlineData("has been withheld", "withheld")]
    [InlineData("replaced by its author", "replaced")]
    [InlineData("and is under review", "review")]
    [InlineData("and has been restored", "restor")]
    [InlineData("so it is verified", "verified")]
    [InlineData("run curia read; recheck of its digest says whether it is withheld", "recheck")]
    [InlineData("(one is marked \"not served\")", "marked")]
    [InlineData("and a decision is pending", "pending")]
    [InlineData("wait for the Forum to serve it", "wait")]
    [InlineData("until the Forum serves a current revision", "until")]
    public void R10_135_NS4_TheVocabularyProbeFailsOnABadRow(string added, string fault)
    {
        var bad = PublishedNotServedWords.NotServedRow + " " + added;
        Assert.Contains(fault, NotServedRowFaults(bad));
        Assert.Contains("newer", ClauseFaults(PublishedNotServedWords.BranchClause + "; a newer text may exist", forkClause: true));
        Assert.Contains("author", ClauseFaults(PublishedNotServedWords.BranchClause + "; the author's branch", forkClause: true));
        Assert.Contains("withheld", ClauseFaults(PublishedNotServedWords.NotServedHeader + " Some is withheld.", forkClause: false));
        Assert.Contains("revised", NotServedRowFaults("revised: " + PublishedNotServedWords.NotServedRow));
    }

    /// <summary>NS5: the row quotes nothing of R10.91's definition of a digest-only entry and names no page that would carry it; R10.91's own definition stays pinned by its own probes.</summary>
    [Fact]
    public void R10_135_NS5_TheRowQuotesNothingOfTheDefinitionOfADigestOnlyEntry()
    {
        var row = PublishedNotServedWords.NotServedRow;

        Assert.DoesNotContain(Supersession.DigestOnlyWords, row, StringComparison.Ordinal);
        Assert.DoesNotContain("recheck", row, StringComparison.Ordinal);
    }

    /// <summary>
    /// NS12: the row ends with the move the page offers, typed here as a literal (a different artifact from the errata's span), and the listing statement ends the same way; "answer another row" moves a reader is the cold read's
    /// business and not a probe's.
    /// </summary>
    [Fact]
    public void R10_135_NS12_TheRowEndsWithTheMoveThePageOffers()
    {
        Assert.EndsWith("there is no current text here to answer from; if your task is this question, say that its current text could not be read, otherwise answer another row if the page lists one", PublishedNotServedWords.NotServedRow, StringComparison.Ordinal);
        Assert.EndsWith("there is no current text here to answer from; if your task is this question, say that its current text could not be read, otherwise answer another row if the page lists one", InboxWording.NotServedRowTemplate, StringComparison.Ordinal);
        Assert.EndsWith("otherwise answer another row.", PublishedNotServedWords.ListingStatement, StringComparison.Ordinal);
    }

    /// <summary>
    /// NS13 (security re-read, Ruling 2b): on every form the row ends with the exception paired with the move, typed here as a literal (a different artifact from the errata's span); the listing statement ends with the same exception
    /// in the help of `curia inbox`, from the one definition.
    /// </summary>
    [Theory]
    [MemberData(nameof(Forms))]
    public void R10_135_NS13_TheRowPairsTheExceptionForTheReaderWhoseTaskIsThisQuestionWithTheMove(InboxForm form)
    {
        Assert.EndsWith("if your task is this question, say that its current text could not be read, otherwise answer another row if the page lists one", Row(form, RowRevision.NotServed), StringComparison.Ordinal);
        Assert.EndsWith("so do not answer it from the text you can read; if your task is this question, say that its current text could not be read, otherwise answer another row.", PublishedNotServedWords.ListingStatement, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(Row(form, RowRevision.NotServed), "if your task is this question"));
    }

    /// <summary>NS6: the header's count is of the not-served rows alone, in a row-by-row mix; the revised header over the same rows is the base's (a row is in one number at most).</summary>
    [Fact]
    public void R10_135_NS6_TheHeaderCountsOnlyTheNotServedRows()
    {
        var named = new RowRevision(RevisionState.Named, [R1A]);
        ImmutableArray<RowRevision> rows = [RowRevision.NotServed, named, RowRevision.NotChecked, RowRevision.None, RowRevision.NotServed, new RowRevision(RevisionState.Named, [R1A], false, 2)];

        Assert.Equal(PublishedNotServedWords.NotServedHeader.Replace("<m>", "2", StringComparison.Ordinal), InboxWording.NotServedHeader(rows)!.Value.Text);
        Assert.Equal(PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "2", StringComparison.Ordinal), InboxWording.RevisedHeader(rows)!.Value.Text);
        Assert.Null(InboxWording.NotServedHeader([named, RowRevision.None, RowRevision.NotChecked]));
        Assert.Null(InboxWording.NotServedHeader([]));
        Assert.Null(InboxWording.NotServedHeader(default));
    }

    /// <summary>NS7: a page of one not-served row and no revised row has the not-served header and no revised one, and the header's words point at no line above them.</summary>
    [Fact]
    public void R10_135_NS7_APageWithNoRevisedRowHasTheNotServedHeaderAlone()
    {
        ImmutableArray<RowRevision> rows = [RowRevision.NotServed];

        Assert.Null(InboxWording.RevisedHeader(rows));
        Assert.NotNull(InboxWording.NotServedHeader(rows));
        Assert.DoesNotContain("above", InboxWording.NotServedHeader(rows)!.Value.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Revised among these rows", InboxWording.NotServedHeader(rows)!.Value.Text, StringComparison.Ordinal);
    }

    /// <summary>NS8: a row line is one state's row and never two: the revised row, the not-served row, the not-checked row or nothing; and no not-served row begins `revised` on any form.</summary>
    [Theory]
    [MemberData(nameof(Forms))]
    public void R10_135_NS8_ARowLineIsOneStatesRowAndNeverTwo(InboxForm form)
    {
        Func<string, string> read = form == InboxForm.Tool ? InboxWording.ToolRead : CliRead;
        var listsFirstHop = form != InboxForm.Plain;
        var named = new RowRevision(RevisionState.Named, [R1A]);

        Assert.Null(InboxWording.RowLine(RowRevision.None, QuestionId, read, listsFirstHop));
        Assert.StartsWith("revised: read the current revision", InboxWording.RowLine(named, QuestionId, read, listsFirstHop)!.Value.Text, StringComparison.Ordinal);
        Assert.StartsWith("revised: NOT CHECKED", InboxWording.RowLine(RowRevision.NotChecked, QuestionId, read, listsFirstHop)!.Value.Text, StringComparison.Ordinal);
        Assert.StartsWith("newest revision NOT SERVED:", InboxWording.RowLine(RowRevision.NotServed, QuestionId, read, listsFirstHop)!.Value.Text, StringComparison.Ordinal);
        Assert.Null(InboxWording.RevisedRow(RowRevision.NotServed, read, listsFirstHop));
        Assert.Null(InboxWording.NotServedRow(named));
        Assert.Null(InboxWording.NotServedRow(RowRevision.NotChecked));
    }

    /// <summary>NS9: the listing statement and the exit statement are the errata's spans and are in the help of `curia inbox`.</summary>
    [Fact]
    public void R10_135_NS9_TheHelpCarriesTheListingStatementAndTheExitStatement()
    {
        var help = string.Join(' ', Help.For("inbox")!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(PublishedNotServedWords.ListingStatement, help, StringComparison.Ordinal);
        Assert.Contains(PublishedNotServedWords.ExitStatement, help, StringComparison.Ordinal);
        Assert.Contains(PublishedInboxRevisedWords.ListingStatement(), help, StringComparison.Ordinal);
    }

    private static string B => PublishedInboxRevisedWords.RevisedRow();

    private static string W => PublishedSweepWords.RowWithEarlierRevision;

    private static string E => PublishedNotServedWords.BranchClause;

    /// <summary>
    /// NS10: the composition, every form against the four <c>Named</c> combinations of the stage's table, the expectation written out as a literal concatenation of three errata spans (never built by <c>RevisedRow</c>):
    /// B on the plain form, W only on the titled and tool forms and only where the flag is true, E after W or B and never between, E wherever a branch is unserved.
    /// </summary>
    [Fact]
    public async Task R10_135_NS10_TheRowsComposeAsBWAndETextuallyOnEveryForm()
    {
        // (false, 0): Q to R1a, a head. (true, 0): Q to R1a to R2a. (false, 1): Q to {R1a head, R1b answered 404}. (true, 1): Q to {R1a to R2a, R1b digest-only}.
        ServeRevision(R1A);
        var oneHop = await ResolveAsync(Page(Served(R1A)));
        ServeRevision(R1B, R2A);
        ServeRevision(R2A);
        var twoHops = await ResolveAsync(Page(Served(R1B)));
        _log.RefusedPosts[R2P] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        var unservedFirstHop404 = await ResolveAsync(Page(Served(R1A, R2P)));
        var unservedFirstHopDigestOnly = await ResolveAsync(Page([new Successor(Digest, R1A), new Successor(Digest, null)]));
        ServeRevision(R2B, R2A);
        var servedTwoHopBesideUnserved = await ResolveAsync(Page([new Successor(Digest, R2B), new Successor(Digest, null)]));

        Assert.Equal((false, 0), (oneHop.FirstHopSuperseded, oneHop.UnservedBranches));
        Assert.Equal((true, 0), (twoHops.FirstHopSuperseded, twoHops.UnservedBranches));
        Assert.Equal((false, 1), (unservedFirstHop404.FirstHopSuperseded, unservedFirstHop404.UnservedBranches));
        Assert.Equal((false, 1), (unservedFirstHopDigestOnly.FirstHopSuperseded, unservedFirstHopDigestOnly.UnservedBranches));
        Assert.Equal((true, 1), (servedTwoHopBesideUnserved.FirstHopSuperseded, servedTwoHopBesideUnserved.UnservedBranches));

        foreach (var form in new[] { InboxForm.Plain, InboxForm.Titled, InboxForm.Tool })
        {
            var titledOrTool = form != InboxForm.Plain;
            string Expected(string template, params string[] heads) => template.Replace("<read>", string.Join(", ", heads.Select(h => Read(form, h))), StringComparison.Ordinal);

            Assert.Equal(Expected(B, R1A), Row(form, oneHop));
            Assert.Equal(titledOrTool ? Expected(W, R2A) : Expected(B, R2A), Row(form, twoHops));
            Assert.Equal(Expected(B + E, R1A), Row(form, unservedFirstHop404));
            Assert.Equal(Expected(B + E, R1A), Row(form, unservedFirstHopDigestOnly));
            Assert.Equal(titledOrTool ? Expected(W + E, R2A) : Expected(B + E, R2A), Row(form, servedTwoHopBesideUnserved));
        }
    }

    /// <summary>
    /// NS11: the rows whole, as section 2.3a of the stage's spec writes them, so that one place compares the composed sentence against its sources by eye: the not-checked row, the not-served row, B, W, and B + E and W + E for
    /// the fork Q to {R1a to R2a, R1b unserved}.
    /// </summary>
    [Fact]
    public async Task R10_135_NS11_TheSixRowsAreTheTextsOfTheSpecWhole()
    {
        const string notChecked = "revised: NOT CHECKED, the current revision could not be looked up (the Forum did not answer); run <read> and follow its revisions before you answer; your answer goes to this question, not to the revision";
        const string notServed = "newest revision NOT SERVED: the Forum lists a newer revision of this question and does not serve it, so the question's current text cannot be read from here and, on the Forum's own list, the text you can read is not the current one; do not answer it from that text; there is no current text here to answer from; if your task is this question, say that its current text could not be read, otherwise answer another row if the page lists one";
        const string b = "revised: read the current revision (<read>) before you answer; your answer goes to this question, not to the revision";
        const string w = "revised: read the current revision (<read>) before you answer; the \"superseded by\" line above shows the first revisions the Forum lists, and a revision read here can be a later one the Forum lists after one of them, so read the ones named here and not an id on that line that is not named here; your answer goes to this question, not to the revision";
        const string e = "; another branch of the chain ends at a revision the Forum lists and does not serve, so the Forum does not show that a text named here is the current one";

        ServeRevision(R1A, R2A);
        ServeRevision(R2A);
        var fork = await ResolveAsync(Page([new Successor(Digest, R1A), new Successor(Digest, null)]));

        foreach (var form in new[] { InboxForm.Plain, InboxForm.Titled, InboxForm.Tool })
        {
            var titledOrTool = form != InboxForm.Plain;
            Assert.Equal(notChecked.Replace("<read>", Read(form, QuestionId), StringComparison.Ordinal), Row(form, RowRevision.NotChecked));
            Assert.Equal(notServed, Row(form, RowRevision.NotServed));
            Assert.Equal(b.Replace("<read>", Read(form, R1A), StringComparison.Ordinal), Row(form, new RowRevision(RevisionState.Named, [R1A])));
            Assert.Equal((titledOrTool ? w : b).Replace("<read>", Read(form, R1A), StringComparison.Ordinal), Row(form, new RowRevision(RevisionState.Named, [R1A], true)));
            Assert.Equal(((titledOrTool ? w : b) + e).Replace("<read>", Read(form, R2A), StringComparison.Ordinal), Row(form, fork));
        }

        Assert.Equal(b + e, B + E);
        Assert.Equal(w + e, W + E);
        Assert.Equal(notServed, PublishedNotServedWords.NotServedRow);
    }
}
