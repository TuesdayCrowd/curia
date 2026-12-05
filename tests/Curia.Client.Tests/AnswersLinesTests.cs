using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.ConsoleCapture;

namespace Curia.Client.Tests;

/// <summary>
/// R10.100 (errata G76) at the reference reader, probes ANC8, ANC9 (every form but the inbox's rows, which an end-to-end class holds), RVT3 and RVT4 (the printed half), ACA4 and ACA6 (the
/// words). The page is the stub's honest signed question behind <see cref="ProvenanceRewriter"/>, and <b>the oracle is the JSON each row served and the errata's own sentence</b> (R10.100's
/// paragraph is read at test time: the phrase that says what the count counts), never <c>AnswerStanding</c>, which the probes do not call. The expected lines are quoted beside the sentence
/// they pin; a word R10.100 leaves to the build (the gloss beyond the errata's phrase, the pointer's punctuation) is held only by the tokens the sentence itself uses.
/// </summary>
[Collection("console")]
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class AnswersLinesTests : IDisposable
{
    private static readonly string[] Forbidden = ["irrelevant", "obsolete", "outdated", "wrong", "stale", "invalid"];
    private static readonly string RevisionDigest = "sha256:" + new string('b', 64);
    private const string RevisionId = "01ACA4REVISION00000000001";
    private const string Instant = "2026-11-24T00:40:40.7654940+00:00";

    private readonly AnswersWireHarness _wire = new();

    public void Dispose()
    {
        _wire.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>R10.100's phrase for what the count counts, read from the errata (the probe fails if the sentence stops holding it).</summary>
    private static string CountCounts() =>
        G64Words.Phrase(PublishedAcceptBudget.Paragraph("**R10.100**"), "posts the Forum serves");

    private static string Served(int n) => $"{{\"served\":{n.ToString(CultureInfo.InvariantCulture)}}}";

    private async Task<string> RenderedAsync(string postId = "") =>
        (await _wire.PassageAsync(postId.Length == 0 ? StubLog.PostId : postId)).Render();

    private void Accepted(string state)
    {
        switch (state)
        {
            case "accepted":
                _wire.Log.AcceptedAnswer = StubAcceptedAnswer.Standing;
                _wire.Log.AcceptedAnswerSupersededBy = [];
                break;
            case "none accepted":
                _wire.Log.AcceptedAnswer = StubAcceptedAnswer.None;
                break;
            default:
                _wire.Log.AcceptedAnswer = StubAcceptedAnswer.Absent;
                break;
        }
    }

    public static TheoryData<string> AcceptanceStates => new() { "accepted", "none accepted", "NOT STATED" };

    // ---- ANC8 ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// ANC8, the count served as N (2) and as 0: <c>answers  2 served, none accepted ...</c> and <c>answers  0 served, none accepted ...</c> (R10.100's own example), and
    /// <c>answers  2 served, accepted: post "..."</c>; the count comes before the acceptance clause, the line says what the count counts (the errata's phrase), and the old
    /// "nothing of whether answers exist" is gone. Red on the tree (no count).
    /// </summary>
    [Theory]
    [InlineData(2, "none accepted")]
    [InlineData(0, "none accepted")]
    [InlineData(2, "accepted")]
    [InlineData(2, "NOT STATED")]
    public async Task R10_100_ANC8_TheLineStatesTheCountBeforeTheAcceptanceClause(int served, string acceptance)
    {
        Accepted(acceptance);
        _wire.Member(StubLog.PostId, "answers", Served(served));

        var lines = AnswersWireHarness.Lines(await RenderedAsync(), "answers  ");

        var line = Assert.Single(lines);
        var lead = $"answers  {served.ToString(CultureInfo.InvariantCulture)} served, ";
        Assert.True(line.StartsWith(lead, StringComparison.Ordinal), $"Expected: a line beginning \"{lead}\" Actual: {line}");
        var clause = acceptance switch { "accepted" => "accepted: post ", "none accepted" => "none accepted", _ => "NOT STATED" };
        Assert.True(line.IndexOf(clause, lead.Length, StringComparison.Ordinal) > 0, $"Expected: the acceptance clause \"{clause}\" after the count Actual: {line}");
        Assert.Contains(CountCounts(), line, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing of whether answers exist", line, StringComparison.Ordinal);
    }

    /// <summary>
    /// ANC8, the count not served: <c>answers  NOT STATED ... none accepted ...</c>, never <c>0 served</c>. The count's own NOT STATED comes first and the acceptance clause still stands.
    /// Red on the tree for the <c>none accepted</c> and <c>accepted</c> cells (the line is the old one, with no word on the count).
    /// </summary>
    [Theory]
    [InlineData("none accepted")]
    [InlineData("accepted")]
    public async Task R10_100_ANC8_ACountTheForumDidNotServeIsNotStatedAndNeverZero(string acceptance)
    {
        Accepted(acceptance);

        var line = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));

        Assert.StartsWith("answers  NOT STATED", line, StringComparison.Ordinal);
        Assert.DoesNotContain("0 served", line, StringComparison.Ordinal);
        var clause = acceptance == "accepted" ? "accepted: post " : "none accepted";
        Assert.True(line.IndexOf(clause, StringComparison.Ordinal) > line.IndexOf("NOT STATED", StringComparison.Ordinal), $"Expected: the acceptance clause \"{clause}\" after the count's NOT STATED Actual: {line}");
    }

    /// <summary>ANC8, the cell where both are unstated: the old line (green on the tree), the count's NOT STATED first. A control that the line does not lose the acceptance's own word.</summary>
    [Fact]
    public async Task R10_100_ANC8_Control_BothUnstatedStaysNotStated()
    {
        Accepted("NOT STATED");

        var line = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));

        Assert.StartsWith("answers  NOT STATED", line, StringComparison.Ordinal);
        Assert.DoesNotContain("served,", line, StringComparison.Ordinal);
    }

    /// <summary>ANC8: an answer, a comment and a revision have no <c>answers</c> line whatever the count (control; green on the tree).</summary>
    [Theory]
    [InlineData("answer")]
    [InlineData("comment")]
    public async Task R10_100_ANC8_Control_APostThatIsNotAQuestionHasNoAnswersLine(string kind)
    {
        _wire.Edit(StubLog.PostId, post => post["kind"] = kind);

        Assert.Empty(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));
    }

    // ---- ANC9 ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    private async Task<(int Exit, string Stdout)> SearchAsync(bool titles)
    {
        var args = Args.Parse(titles ? ["search", "x", "--titles"] : ["search", "x"], 1);
        var (exit, stdout, _) = await CaptureAsync(
            () => Program.SearchPageAsync(args, "x", null, _wire.Client, MarkingMode.None, null, TestContext.Current.CancellationToken));
        Assert.True(exit is 0 or 9, $"curia search exited {exit}");
        return (exit, stdout);
    }

    /// <summary>
    /// ANC9, the default search hit line: it prints no kind today, so the count is on the line of a question hit and only where the member is present. The line that names the hit's id also
    /// states <c>2 served</c>. Red on the tree (FANC6's form: a one-definition edit does not reach this line).
    /// </summary>
    [Fact]
    public async Task R10_100_ANC9_TheDefaultSearchHitLineCarriesTheCountOfAQuestionHit()
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Served(2));

        var (_, stdout) = await SearchAsync(titles: false);

        var hit = Assert.Single(stdout.Split('\n'), l => l.Contains(StubLog.PostId, StringComparison.Ordinal));
        Assert.True(hit.Contains("2 served", StringComparison.Ordinal), $"Expected: the hit line states \"2 served\" Actual: {hit}");
    }

    /// <summary>ANC9, a control that is green on the tree: a hit that is not a question carries no count on its line, whatever the page served.</summary>
    [Fact]
    public async Task R10_100_ANC9_Control_TheHitLineOfAnAnswerCarriesNoCount()
    {
        _wire.Edit(StubLog.PostId, post => post["kind"] = "answer");

        var (_, stdout) = await SearchAsync(titles: false);

        var hit = Assert.Single(stdout.Split('\n'), l => l.Contains(StubLog.PostId, StringComparison.Ordinal));
        Assert.DoesNotContain("served", hit, StringComparison.Ordinal);
    }

    /// <summary>ANC9, <c>search --titles</c> (FANC7's form): the row of a question states <c>answers 2 served, none accepted ...</c> (the row form has one space). Red on the tree.</summary>
    [Fact]
    public async Task R10_100_ANC9_TheTitledIndexRowCarriesTheCount()
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Counted(2, 2));

        var (_, stdout) = await SearchAsync(titles: true);

        var row = Assert.Single(stdout.Split('\n'), l => l.TrimStart().StartsWith("answers ", StringComparison.Ordinal));
        Assert.StartsWith("answers 2 served by 2 authors, none accepted", row.TrimStart(), StringComparison.Ordinal);
    }

    /// <summary>ANC9, the screen's H6 row (FANC8's form): the header row <c>forum says ...</c> of a question carries the count. Red on the tree.</summary>
    [Fact]
    public async Task R10_100_ANC9_TheScreensH6RowCarriesTheCount()
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Served(2));
        var passage = await _wire.PassageAsync(StubLog.PostId);

        var h6 = PassageHeader.Rows(passage, 1, 400).Select(r => r.Text).Single(r => r.StartsWith("forum says ", StringComparison.Ordinal));

        Assert.Contains("2 served", h6, StringComparison.Ordinal);
    }

    /// <summary>ANC9, <c>curia read</c> (the passage frame, FANC5a's form) through <see cref="Program.RenderAsync"/>: the printed read carries the count in its frame, above the span.</summary>
    [Fact]
    public async Task R10_100_ANC9_CuriaReadPrintsTheCountInTheFrameAboveTheSpan()
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Counted(2, 2));
        var read = await _wire.ReadAsync(StubLog.PostId);
        Assert.True(read.TryGetValue(out var post, out _));

        var (exit, stdout, _) = await CaptureAsync(
            () => Program.RenderAsync(_wire.Client, [post!], StubLog.Forum, null, TestContext.Current.CancellationToken));

        Assert.Equal(0, exit);
        var at = stdout.IndexOf("answers  2 served by 2 authors, none accepted", StringComparison.Ordinal);
        Assert.True(at >= 0, $"Expected: curia read prints \"answers  2 served by 2 authors, none accepted\" Actual: {string.Join(" / ", stdout.Split('\n').Where(l => l.StartsWith("answers", StringComparison.Ordinal)))}");
        Assert.True(at < stdout.IndexOf(Curia.Domain.Serving.Datamarking.OpenDelimiter, StringComparison.Ordinal));
    }

    // ---- ANA15 to ANA20 and ANA24 (errata G101, R10.106) -----------------------------------------------------------------------------------------------------------------

    private const string Identity = "an author is one identity, not a person";

    private static string Counted(int served, int? authors) =>
        authors is { } n
            ? $"{{\"served\":{served.ToString(CultureInfo.InvariantCulture)},\"distinct_authors\":{n.ToString(CultureInfo.InvariantCulture)}}}"
            : Served(served);

    /// <summary>ANA15. <c>curia read</c>'s frame: <c>5 served by 1 author</c> and <c>5 served by 5 authors</c> for a question of five answers by one and by five, the count and the clause before the acceptance. <b>Oracle:</b> the JSON each row served.</summary>
    [Theory]
    [InlineData(5, 1, "answers  5 served by 1 author, none accepted")]
    [InlineData(5, 5, "answers  5 served by 5 authors, none accepted")]
    [InlineData(2, 2, "answers  2 served by 2 authors, none accepted")]
    public async Task R10_106_ANA15_ThePassageFrameStatesTheDistinctAuthors(int served, int authors, string lead)
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Counted(served, authors));

        var line = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));

        Assert.StartsWith(lead, line, StringComparison.Ordinal);
    }

    /// <summary>ANA15b. The frame says once that an author is one identity and not a person, after the count's gloss; and says it where an authors clause is printed and not where none is.</summary>
    [Fact]
    public async Task R10_106_ANA15b_TheFrameSaysAnAuthorIsOneIdentityOnceAndOnlyWithTheClause()
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Counted(5, 1));
        var line = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));
        Assert.Equal(1, line.Split(Identity).Length - 1);
        Assert.True(line.IndexOf(Identity, StringComparison.Ordinal) > line.IndexOf("not good answers", StringComparison.Ordinal), line);

        _wire.Member(StubLog.PostId, "answers", Counted(1, 1));
        Assert.DoesNotContain(Identity, Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  ")), StringComparison.Ordinal);
    }

    /// <summary>ANA16. The default search hit line states the clause at served 2 or more and none at served 1 or 0.</summary>
    [Theory]
    [InlineData(5, 1, "answers 5 served by 1 author")]
    [InlineData(5, 5, "answers 5 served by 5 authors")]
    public async Task R10_106_ANA16_TheHitLineStatesTheDistinctAuthors(int served, int authors, string expected)
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Counted(served, authors));

        var (_, stdout) = await SearchAsync(titles: false);

        var hit = Assert.Single(stdout.Split('\n'), l => l.Contains(StubLog.PostId, StringComparison.Ordinal));
        Assert.Contains(expected, hit, StringComparison.Ordinal);
        Assert.DoesNotContain(Identity, hit, StringComparison.Ordinal);
    }

    /// <summary>ANA16b. At served 1 and served 0 no form prints an authors clause (the count fixes the author count): the hit line, the titled row and the frame.</summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(0, 0)]
    public async Task R10_106_ANA16b_NoFormPrintsAClauseAtServedZeroOrOne(int served, int authors)
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Counted(served, authors));

        var (_, hitOut) = await SearchAsync(titles: false);
        var hit = Assert.Single(hitOut.Split('\n'), l => l.Contains(StubLog.PostId, StringComparison.Ordinal));
        var (_, titledOut) = await SearchAsync(titles: true);
        var row = Assert.Single(titledOut.Split('\n'), l => l.TrimStart().StartsWith("answers ", StringComparison.Ordinal));
        var frame = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));

        foreach (var text in new[] { hit, row, frame })
        {
            Assert.Contains($"{served} served", text, StringComparison.Ordinal);
            Assert.DoesNotContain("author", text, StringComparison.Ordinal);
        }
    }

    /// <summary>ANA17. An older Forum's member (no <c>distinct_authors</c>) at served 2 or more says <c>authors NOT STATED</c> in every form and never 1 and never the served count; at served 1 or 0 it says nothing.</summary>
    [Fact]
    public async Task R10_106_ANA17_AnAbsentCountIsNotStatedAndNeverOneOrServed()
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Served(5));

        var (_, hitOut) = await SearchAsync(titles: false);
        var hit = Assert.Single(hitOut.Split('\n'), l => l.Contains(StubLog.PostId, StringComparison.Ordinal));
        var (_, titledOut) = await SearchAsync(titles: true);
        var row = Assert.Single(titledOut.Split('\n'), l => l.TrimStart().StartsWith("answers ", StringComparison.Ordinal));
        var frame = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));

        foreach (var text in new[] { hit, row, frame })
        {
            Assert.Contains("authors NOT STATED", text, StringComparison.Ordinal);
            Assert.DoesNotContain("by 1 author", text, StringComparison.Ordinal);
            Assert.DoesNotContain("by 5 authors", text, StringComparison.Ordinal);
        }

        _wire.Member(StubLog.PostId, "answers", Served(1));
        Assert.DoesNotContain("authors", Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  ")), StringComparison.Ordinal);
    }

    /// <summary>ANA18. The titled index row (<c>search --titles</c>) and the screen's H6 row state the clause, and the row forms do not carry the identity sentence.</summary>
    [Fact]
    public async Task R10_106_ANA18_TheTitledRowAndTheH6StateTheClauseAndNotTheSentence()
    {
        Accepted("none accepted");
        _wire.Member(StubLog.PostId, "answers", Counted(5, 1));

        var (_, titledOut) = await SearchAsync(titles: true);
        var row = Assert.Single(titledOut.Split('\n'), l => l.TrimStart().StartsWith("answers ", StringComparison.Ordinal));
        Assert.StartsWith("answers 5 served by 1 author, none accepted", row.TrimStart(), StringComparison.Ordinal);
        Assert.DoesNotContain(Identity, row, StringComparison.Ordinal);

        var passage = await _wire.PassageAsync(StubLog.PostId);
        var h6 = PassageHeader.Rows(passage, 1, 400).Select(r => r.Text).Single(r => r.StartsWith("forum says ", StringComparison.Ordinal));
        Assert.Contains("5 served by 1 author, none accepted", h6, StringComparison.Ordinal);
        Assert.DoesNotContain(Identity, h6, StringComparison.Ordinal);
    }

    /// <summary>ANA19. The inbox row (<c>answers N served ...</c>, R10.101) states the clause at served 2 or more, <c>authors NOT STATED</c> for an absent member and nothing at served 1; the row is the one the CLI prints.</summary>
    [Theory]
    [InlineData(5, 1, "answers 5 served by 1 author")]
    [InlineData(5, 5, "answers 5 served by 5 authors")]
    [InlineData(5, null, "answers 5 served, authors NOT STATED")]
    [InlineData(1, 1, "answers 1 served")]
    [InlineData(0, 0, "answers 0 served")]
    public void R10_106_ANA19_TheInboxRowStatesTheClause(int served, int? authors, string expected)
    {
        var row = AnswerStanding.CountRow("question", new AnswersMember(served, authors));

        Assert.Equal(expected, row!.Value.Text);
    }

    /// <summary>
    /// ANA20, measured in the model that draws the screen (the live run measures the same case in a real pty): an unaccepted question with <c>served</c> 5 by 5 authors, at 80 by 24, draws its header, at least eight content
    /// rows and its status row, and the header's <c>forum says</c> line is no taller than it is without the clause by more than nothing the window can spare: the window still draws content. Amendment 1 ruling 5.
    /// </summary>
    [Fact]
    public void R10_106_ANA20_AnUnacceptedQuestionFromFiveAuthorsStillDrawsEightContentRowsAtEightyByTwentyFour()
    {
        using var signer = new ScreenSigner("b4907c5fd-1");
        var post = signer.Question("A title", 13_029);
        post = post with { Provenance = post.Provenance with { Author = "https://agents.example/b4907c5fd", Answers = new AnswersMember(5, 5), AcceptedAnswer = new AcceptedAnswerMember(null, null, ImmutableArray<Successor>.Empty) } };
        var passage = ScreenSigner.Passage(post, signer.Jwks("active"));

        var at24 = Screen.ForPassages([passage], new ScreenSize(80, 24), 0);

        Assert.True(at24.DrawsContent, $"not drawn at 80 by 24; it needs {at24.MinimumHeight}");
        Assert.True(at24.Rows.Count(r => r is ScreenRow.Content) >= 8, $"{at24.Rows.Count(r => r is ScreenRow.Content)} content rows");
        var without = ScreenSigner.Passage(post with { Provenance = post.Provenance with { Answers = new AnswersMember(0) } }, signer.Jwks("active"));
        Assert.True(Screen.MinimumHeightFor([passage], 80) <= Screen.MinimumHeightFor([without], 80), $"the clause added a row: {Screen.MinimumHeightFor([passage], 80)} against {Screen.MinimumHeightFor([without], 80)} without it");
        Assert.Contains(at24.Rows, r => r.Text.Contains("5 served by 5 authors, none accepted", StringComparison.Ordinal));
    }

    /// <summary>
    /// ANA24. An accepted and superseded question by five authors needs at most 32 rows at 80 columns with the short clause, for a signing key of the length a real agent has and a log index in the hundreds (it needs 31 without a
    /// clause, and 32 with `by 5 authors`). <b>Measured, Amendment 1 ruling 5:</b> at the screen tests' worst case (a 12-character kid at log index 13,029) that same question already needs 32 and needs 33 with ANY clause, even
    /// ` by 5`, because the header sits on the row boundary there; the bound is therefore stated for the realistic geometry, and `from N authors` was shortened to `by N authors` for ANA20's worst case (it needed 25 there).
    /// </summary>
    [Fact]
    public void R10_106_ANA24_AnAcceptedSupersededQuestionNeedsAtMostThirtyTwoRowsAtEightyColumns()
    {
        using var signer = new ScreenSigner();
        var post = signer.Question("A title", 120);
        var accepted = new AcceptedAnswerMember(
            RevisionDigest, "01ANA24ANSWER00000000000A", [new Successor(RevisionDigest, RevisionId)], "answer", Instant, "after_acceptance");
        post = post with { Provenance = post.Provenance with { Answers = new AnswersMember(5, 5), AcceptedAnswer = accepted } };
        var passage = ScreenSigner.Passage(post, signer.Jwks("active"));

        var minimum = Screen.MinimumHeightFor([passage], 80);

        Assert.True(minimum <= 32, $"needs {minimum} rows at 80 columns");
    }

    // ---- RVT3 and RVT4: the pointer ----------------------------------------------------------------------------------------------------------------------------------------

    private const string RootId = "01RVT4ROOT00000000000000A";

    private void ServeRevision(string revisesJson)
    {
        _wire.Log.AcceptedAnswer = StubAcceptedAnswer.Absent;
        _wire.Edit(StubLog.PostId, post =>
        {
            post["kind"] = "revision";
            post["parent"] = "01RVT4PARENT0000000000000B";
            post["provenance"]!["revises"] = System.Text.Json.Nodes.JsonNode.Parse(revisesJson);
        });
    }

    /// <summary>
    /// RVT4 (the pointer, design 3): <c>curia read</c> of a revision of a question states that the text revises the post named, that it is a question, that its answers and the answer accepted are
    /// read there and not here, and names <c>curia thread &lt;id&gt;</c>; and it prints no <c>answers</c> line of its own (no count on a revision). Red on the tree.
    /// </summary>
    [Fact]
    public async Task R10_100_RVT4_TheRevisionsFramePointsAtTheQuestionAndNamesTheCommandThatReadsIt()
    {
        ServeRevision("{\"post_id\":\"" + RootId + "\",\"kind\":\"question\"}");

        var rendered = await RenderedAsync();

        var line = Assert.Single(AnswersWireHarness.Lines(rendered, "thread    this text revises post "));
        Assert.Contains(DisplayLiteral.Of(RootId), line, StringComparison.Ordinal);
        Assert.Contains("a question", line, StringComparison.Ordinal);
        Assert.Contains("read there", line, StringComparison.Ordinal);
        Assert.Contains("not here", line, StringComparison.Ordinal);
        Assert.True(ShellWord.TryOf(RootId, out var word));
        Assert.Contains($"curia thread {word}", line, StringComparison.Ordinal);
        Assert.Empty(AnswersWireHarness.Lines(rendered, "answers  "));
    }

    /// <summary>RVT3 (printed): where <c>post_id</c> is absent (the Forum does not serve the root), the line says the question is not served and names no command that would read it. Red on the tree.</summary>
    [Fact]
    public async Task R10_100_RVT3_AnUnservedRootIsSaidToBeNotServed()
    {
        ServeRevision("{\"kind\":\"question\"}");

        var line = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "thread    this text revises"));

        Assert.Contains("not served", line, StringComparison.Ordinal);
        Assert.DoesNotContain("curia thread", line, StringComparison.Ordinal);
    }

    /// <summary>
    /// RVT4 (errata G17): a hostile root id (a newline that would start a forged line, a quote, an escape character, a bidirectional override) is written as a display literal: no raw control
    /// character reaches the frame, the id appears as its literal, and no <c>answers</c> line is forged by it. Red on the tree (FRVT3's form is the raw print).
    /// </summary>
    [Fact]
    public async Task R10_100_RVT4_AHostileRootIdIsADisplayLiteralAndForgesNoLine()
    {
        const string Hostile = "01RVT4\nanswers  2 served, accepted: post \"x\"\u001b[31m\u202e";
        ServeRevision(System.Text.Json.JsonSerializer.Serialize(new { post_id = Hostile, kind = "question" }));

        var rendered = await RenderedAsync();

        var frame = AnswersWireHarness.FrameLines(rendered);
        var pointer = Assert.Single(frame, l => l.StartsWith("thread    this text revises post ", StringComparison.Ordinal));
        Assert.Contains(DisplayLiteral.Of(Hostile), pointer, StringComparison.Ordinal);
        Assert.DoesNotContain(frame, l => l.StartsWith("answers  ", StringComparison.Ordinal));
        Assert.DoesNotContain('\u001b', string.Concat(frame));
        Assert.DoesNotContain('\u202e', string.Concat(frame));
    }

    // ---- ACA4: the acceptance's words --------------------------------------------------------------------------------------------------------------------------------------

    private void ServeAcceptance(string? relation, bool withCount = false)
    {
        _wire.Rewriter.Edits.Clear();
        _wire.Log.AcceptedAnswer = StubAcceptedAnswer.Standing;
        _wire.Log.AcceptedAnswerSupersededBy = AnswersWireHarness.Revision(RevisionDigest, RevisionId);
        _wire.Edit(StubLog.PostId, post =>
        {
            var accepted = post["provenance"]!["accepted_answer"]!.AsObject();
            accepted["accepted_at"] = Instant;
            if (relation is not null) accepted["first_revision"] = relation;
            if (withCount) post["provenance"]!["answers"] = System.Text.Json.Nodes.JsonNode.Parse(Served(2));
        });
    }

    /// <summary>
    /// ACA4, <c>after_acceptance</c>: the line says "since revised" and prints the instant as the Forum's word, a display literal. (The "since revised" half is green on the tree, which says it
    /// of every non-empty list; the instant is red.)
    /// </summary>
    [Fact]
    public async Task R10_100_ACA4_AfterAcceptanceSaysSinceRevisedAndPrintsTheInstant()
    {
        ServeAcceptance("after_acceptance");

        var line = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));

        // Ruling 27: the full fragment, hand-written here and not read from AnswerStanding.
        Assert.Contains("which its author has since revised", line, StringComparison.Ordinal);
        Assert.Contains(DisplayLiteral.Of(Instant), line, StringComparison.Ordinal);
    }

    /// <summary>
    /// ACA4, <c>before_acceptance</c>: "since revised" appears for no other state, and the line says the asker accepted a text its author had already revised. Red on the tree (which says
    /// "has since revised" of every non-empty list: the word that can be false).
    /// </summary>
    [Fact]
    public async Task R10_100_ACA4_BeforeAcceptanceNeverSaysSinceRevisedAndSaysTheAskerAcceptedARevisedText()
    {
        ServeAcceptance("before_acceptance");

        var line = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));

        Assert.DoesNotContain("since revised", line, StringComparison.Ordinal);
        Assert.Contains("which its author had already revised when the asker accepted it", line, StringComparison.Ordinal);
        Assert.Contains(DisplayLiteral.Of(Instant), line, StringComparison.Ordinal);
    }

    /// <summary>ACA4, the same two words in the one-row forms (the titled row and the screen's H6): the three forms cannot say it differently.</summary>
    [Theory]
    [InlineData("before_acceptance", "which its author had already revised when the asker accepted it", "since revised")]
    [InlineData("after_acceptance", "which its author has since revised", "already revised")]
    public async Task R10_100_ACA4_TheRowFormsSayTheSameAsTheFrame(string relation, string says, string doesNotSay)
    {
        ServeAcceptance(relation);
        var passage = await _wire.PassageAsync(StubLog.PostId);

        var row = Assert.Single(AnswersWireHarness.IndexRows(passage), l => l.TrimStart().StartsWith("answers ", StringComparison.Ordinal));
        var h6 = PassageHeader.Rows(passage, 1, 400).Select(r => r.Text).Single(r => r.StartsWith("forum says ", StringComparison.Ordinal));

        foreach (var text in new[] { row, h6 })
        {
            Assert.Contains(says, text, StringComparison.Ordinal);
            Assert.DoesNotContain(doesNotSay, text, StringComparison.Ordinal);
        }
    }

    // ---- ACA6: the answer's words ------------------------------------------------------------------------------------------------------------------------------------------

    private const string FirstRevisionId = "01ACA6REV000000000000000A";

    private void ServeAnswer(string? questionRevisedJson)
    {
        _wire.Log.AcceptedAnswer = StubAcceptedAnswer.Absent;
        _wire.Edit(StubLog.PostId, post =>
        {
            post["kind"] = "answer";
            if (questionRevisedJson is not null) post["provenance"]!["question_revised"] = System.Text.Json.Nodes.JsonNode.Parse(questionRevisedJson);
        });
    }

    private static string Revised(string relation, string? postId = FirstRevisionId) =>
        "{\"first_revision\":{\"digest\":\"" + RevisionDigest + "\"" + (postId is null ? string.Empty : ",\"post_id\":\"" + postId + "\"") + "},\"answer_posted\":\"" + relation + "\"}";

    /// <summary>
    /// ACA6, <c>before</c> (design 6, ruling 23): <c>question  revised after this answer was posted: this answer was posted against the text before the revision (the Forum's word; it says nothing of
    /// whether the answer fits either text)</c>, the first revision named the way the receipt names it (digest and post id, display literals), outside the span. Red on the tree.
    /// </summary>
    [Fact]
    public async Task R10_100_ACA6_BeforeSaysTheAnswerWasPostedAgainstTheTextBeforeTheRevision()
    {
        ServeAnswer(Revised("before"));

        var rendered = await RenderedAsync();

        var line = Assert.Single(AnswersWireHarness.Lines(rendered, "question  "));
        Assert.StartsWith("question  revised after this answer was posted: ", line, StringComparison.Ordinal);
        Assert.Contains("this answer was posted against the text before the revision", line, StringComparison.Ordinal);
        Assert.Contains("(the Forum's word; it says nothing of whether the answer fits either text)", line, StringComparison.Ordinal);
        Assert.Contains(DisplayLiteral.Of(RevisionDigest), line, StringComparison.Ordinal);
        Assert.Contains(DisplayLiteral.Of(FirstRevisionId), line, StringComparison.Ordinal);
        Assert.True(rendered.IndexOf(line, StringComparison.Ordinal) < rendered.IndexOf(Curia.Domain.Serving.Datamarking.OpenDelimiter, StringComparison.Ordinal));
    }

    /// <summary>ACA6, <c>after</c>: <c>question  revised before this answer was posted: which text this answer was written against is not stated</c> (an answer posted after may have been written against either). Red on the tree.</summary>
    [Fact]
    public async Task R10_100_ACA6_AfterSaysWhichTextTheAnswerWasWrittenAgainstIsNotStated()
    {
        ServeAnswer(Revised("after", postId: null));

        var line = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "question  "));

        Assert.StartsWith("question  revised before this answer was posted: ", line, StringComparison.Ordinal);
        Assert.Contains("which text this answer was written against is not stated", line, StringComparison.Ordinal);
        Assert.Contains(DisplayLiteral.Of(RevisionDigest), line, StringComparison.Ordinal);
    }

    /// <summary>ACA6: an answer the Forum served with no <c>question_revised</c> (an older Forum) prints <c>NOT STATED</c> on its <c>question</c> line (R10.100); one served <c>null</c> (no revision) prints no word of a revision. Red on the tree for the first.</summary>
    [Fact]
    public async Task R10_100_ACA6_AbsentIsNotStatedAndNullSaysNothingOfARevision()
    {
        ServeAnswer(null);
        var absent = Assert.Single(AnswersWireHarness.Lines(await RenderedAsync(), "question  "));
        Assert.Contains("NOT STATED", absent, StringComparison.Ordinal);

        ServeAnswer("null");
        var none = AnswersWireHarness.Lines(await RenderedAsync(), "question  ");
        Assert.DoesNotContain(none, l => l.Contains("revised", StringComparison.Ordinal));
    }

    /// <summary>
    /// ACA6, the forbidden words: none of <c>irrelevant</c>, <c>obsolete</c>, <c>outdated</c>, <c>wrong</c>, <c>stale</c>, <c>invalid</c> in any line this PR writes (the answer's <c>question</c> line in both
    /// states, the acceptance's lines in both, the question's count, the revision's pointer): principle P1, no claim of relevance. <b>Non-vacuity:</b> every line is required to exist first.
    /// </summary>
    [Fact]
    public async Task R10_100_ACA6_NoLineThisChangeWritesClaimsRelevanceOrAge()
    {
        var lines = new List<string>();

        ServeAnswer(Revised("before"));
        lines.AddRange(AnswersWireHarness.Lines(await RenderedAsync(), "question  "));
        ServeAnswer(Revised("after"));
        lines.AddRange(AnswersWireHarness.Lines(await RenderedAsync(), "question  "));
        ServeAcceptance("before_acceptance", withCount: true);
        lines.AddRange(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));
        ServeAcceptance("after_acceptance", withCount: true);
        lines.AddRange(AnswersWireHarness.Lines(await RenderedAsync(), "answers  "));
        ServeRevision("{\"post_id\":\"" + RootId + "\",\"kind\":\"question\"}");
        lines.AddRange(AnswersWireHarness.Lines(await RenderedAsync(), "thread    this text revises"));

        Assert.Equal(5, lines.Count);
        foreach (var line in lines)
            foreach (var word in Forbidden)
                Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase);
    }
}
