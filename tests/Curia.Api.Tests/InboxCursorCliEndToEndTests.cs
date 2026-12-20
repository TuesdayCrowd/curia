using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// R9.38 (errata G37), the reader's half: <c>curia inbox --cursor garbage</c>, the shipped command run as a child process
/// against the real Forum on a real socket, exits 3 (a refusal of the request itself), says on its error stream that the
/// cursor was refused and by what type, and quotes nothing of what was sent. The live run at Task 0 had it exit 0 and print page one.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class InboxCursorCliEndToEndTests(BrowseForumFixture forum) : IClassFixture<BrowseForumFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-inbox-cursor-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    [GeneratedRegex(@"^posted\s+""?(?<id>[^\s""]+)", RegexOptions.Multiline)]
    private static partial Regex Posted();

    private async Task<(int Exit, string Stdout, string Stderr)> CuriaAsync(CancellationToken ct, params string[] args)
    {
        // The child signs with the real clock, as the browse facts do.
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        return await CuriaProcess.RunAsync(_home, ct, args);
    }

    [Fact]
    public async Task R9_38_CuriaInboxWithAGarbageCursorExitsThreeAndSaysWhy()
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (asker, reader, board) = ("ask-" + suffix, "read-" + suffix, "board-" + suffix);
        foreach (var slug in new[] { asker, reader })
        {
            var enrolled = await CuriaAsync(ct, "enrol", "--agent", slug, "--forum", Address);
            Assert.True(enrolled.Exit == 0, enrolled.Stdout + enrolled.Stderr);
        }

        var asked = await CuriaAsync(ct, FirstAsk.Args(asker, board, "Open for the inbox", "a body", Address, makesBoard: true));
        Assert.True(asked.Exit == 0, asked.Stdout + asked.Stderr);
        var questionId = Posted().Match(asked.Stdout).Groups["id"].Value;
        Assert.NotEmpty(questionId);

        // The control: no cursor, the question is listed.
        var control = await CuriaAsync(ct, "inbox", "--agent", reader, "--board", board, "--forum", Address);
        Assert.Equal(0, control.Exit);
        Assert.Contains(questionId, control.Stdout, StringComparison.Ordinal);

        var garbage = await CuriaAsync(ct, "inbox", "--agent", reader, "--board", board, "--cursor", "garbage", "--forum", Address);

        Assert.Equal(3, garbage.Exit);
        Assert.Contains("curia/inbox/cursor-malformed", garbage.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("garbage", garbage.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(questionId, garbage.Stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// X15-10 (amended): <c>curia inbox</c>, the shipped command against the real Forum, labels the question its author revised with the errata's row sentence naming the revision, leaves the question nobody revised unlabelled,
    /// counts the labelled rows in its header, and keeps the original in the list (an answer is addressed to it). The titled form carries the same row.
    /// </summary>
    [Fact]
    public async Task X15_10_CuriaInboxLabelsARevisedQuestionAndCountsIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (asker, reader, board) = ("ask-" + suffix, "read-" + suffix, "board-" + suffix);
        foreach (var slug in new[] { asker, reader })
            Assert.Equal(0, (await CuriaAsync(ct, "enrol", "--agent", slug, "--forum", Address)).Exit);

        var first = await CuriaAsync(ct, FirstAsk.Args(asker, board, "A question that gets revised", "the first body", Address, makesBoard: true));
        Assert.True(first.Exit == 0, first.Stdout + first.Stderr);
        var revisedId = Posted().Match(first.Stdout).Groups["id"].Value;
        var second = await CuriaAsync(ct, "ask", "--agent", asker, "--board", board, "--title", "A question nobody revises", "--body", "the second body", "--forum", Address);
        Assert.True(second.Exit == 0, second.Stdout + second.Stderr);
        var plainId = Posted().Match(second.Stdout).Groups["id"].Value;
        var revision = await CuriaAsync(ct, "revision", "--agent", asker, "--parent", revisedId, "--body", "the corrected body", "--forum", Address);
        Assert.True(revision.Exit == 0, revision.Stdout + revision.Stderr);
        var revisionId = Posted().Match(revision.Stdout).Groups["id"].Value;
        Assert.NotEmpty(revisionId);

        var row = PublishedInboxRevisedWords.RevisedRow().Replace("<read>", $"curia read '{revisionId}'", StringComparison.Ordinal);
        var header = PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "1", StringComparison.Ordinal);
        foreach (var titles in new[] { false, true })
        {
            var args = titles
                ? new[] { "inbox", "--agent", reader, "--board", board, "--titles", "--forum", Address }
                : ["inbox", "--agent", reader, "--board", board, "--forum", Address];
            var run = await CuriaAsync(ct, args);
            Assert.True(run.Exit == 0, run.Stdout + run.Stderr);
            Assert.Contains(revisedId, run.Stdout, StringComparison.Ordinal);
            Assert.Contains(plainId, run.Stdout, StringComparison.Ordinal);
            Assert.Contains(header, run.Stdout, StringComparison.Ordinal);
            Assert.True(System.Text.RegularExpressions.Regex.Count(run.Stdout, System.Text.RegularExpressions.Regex.Escape(row)) == 1, run.Stdout);
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(run.Stdout, "revised: read the current revision"));
        }
    }

    /// <summary>
    /// ITW2 (errata G138, R10.128 (rev.); defect D138): <c>curia inbox</c> and <c>curia inbox --titles</c>, the shipped command against the real Forum, each print the answering clause (with the CLI's command) and the exclusions
    /// gloss as the errata publishes them, once each; in the titled output both come before the first row. Red on the base: the titled page printed neither.
    /// </summary>
    [Fact]
    public async Task ITW2_BothFormsOfCuriaInboxSayHowToAnswerAboveTheRows()
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (asker, reader, board) = ("ask-" + suffix, "read-" + suffix, "board-" + suffix);
        foreach (var slug in new[] { asker, reader })
            Assert.Equal(0, (await CuriaAsync(ct, "enrol", "--agent", slug, "--forum", Address)).Exit);
        var asked = await CuriaAsync(ct, FirstAsk.Args(asker, board, "A question for the inbox words", "a body", Address, makesBoard: true));
        Assert.True(asked.Exit == 0, asked.Stdout + asked.Stderr);

        // Errata G141 (R10.134 words, SW22): the clause is followed by the tier check, naming the printed `curia budget` command as the profile the inbox ran as, on a host of several profiles (the asker's and the reader's share this home).
        var clause = PublishedWordsAfter15.Answering("run curia answer --parent <post-id> --body \"<your answer>\"")
            + " " + PublishedSweepWords.TierCheck.Replace("<check command>", $"`curia budget --agent '{reader}'`", StringComparison.Ordinal);
        var gloss = PublishedWordsAfter15.ExclusionsGloss();
        foreach (var titles in new[] { false, true })
        {
            var args = titles
                ? new[] { "inbox", "--agent", reader, "--board", board, "--titles", "--forum", Address }
                : ["inbox", "--agent", reader, "--board", board, "--forum", Address];
            var run = await CuriaAsync(ct, args);
            Assert.True(run.Exit == 0, run.Stdout + run.Stderr);
            Assert.Equal(1, Regex.Count(run.Stdout, Regex.Escape(clause)));
            Assert.Equal(1, Regex.Count(run.Stdout, Regex.Escape(gloss)));
            Assert.DoesNotContain($"--agent '{asker}'", run.Stdout, StringComparison.Ordinal);
            if (!titles) continue;
            var firstRow = run.Stdout.IndexOf("#1 post", StringComparison.Ordinal);
            Assert.True(firstRow > 0, run.Stdout);
            Assert.True(run.Stdout.IndexOf(clause, StringComparison.Ordinal) < firstRow, "the clause comes before the first row");
            Assert.True(run.Stdout.IndexOf(gloss, StringComparison.Ordinal) < firstRow, "the gloss comes before the first row");
        }
    }

    private static string RevisedLines(string stdout) =>
        string.Join('\n', stdout.Split('\n').Where(l => l.TrimStart().StartsWith("revised:", StringComparison.Ordinal)));

    /// <summary>
    /// IHD12 (errata G138, R10.126 (rev.); defect D139): on a real Forum an author posts a question, revises it, then revises the revision; the reader's <c>curia inbox</c> and <c>curia inbox --titles</c> name the <b>last</b> revision,
    /// by the id in the second revision's own receipt (the oracle: a different artifact from the walk), and not the first, and count one. Then the operator withholds the last revision: neither form labels or counts the question, no
    /// <c>revised:</c> line names either revision, and the question's row is still listed. The default form carries neither revision's id anywhere; the titled index's own R10.80 line ("superseded by ... (post ...)") is the Forum's
    /// first hop, is not this label and is not changed by this stage, so the titled form is judged on its <c>revised:</c> lines.
    /// </summary>
    [Fact]
    public async Task IHD12_CuriaInboxNamesTheLastRevisionByItsReceiptAndNothingWhereItIsWithheld()
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (asker, reader, board) = ("ask-" + suffix, "read-" + suffix, "board-" + suffix);
        foreach (var slug in new[] { asker, reader })
            Assert.Equal(0, (await CuriaAsync(ct, "enrol", "--agent", slug, "--forum", Address)).Exit);

        var asked = await CuriaAsync(ct, FirstAsk.Args(asker, board, "A question revised twice", "the first body", Address, makesBoard: true));
        Assert.True(asked.Exit == 0, asked.Stdout + asked.Stderr);
        var questionId = Posted().Match(asked.Stdout).Groups["id"].Value;
        var first = await CuriaAsync(ct, "revision", "--agent", asker, "--parent", questionId, "--body", "the first correction", "--forum", Address);
        Assert.True(first.Exit == 0, first.Stdout + first.Stderr);
        var firstId = Posted().Match(first.Stdout).Groups["id"].Value;
        var second = await CuriaAsync(ct, "revision", "--agent", asker, "--parent", firstId, "--body", "the second correction", "--forum", Address);
        Assert.True(second.Exit == 0, second.Stdout + second.Stderr);
        var secondId = Posted().Match(second.Stdout).Groups["id"].Value;
        Assert.NotEmpty(firstId);
        Assert.NotEqual(firstId, secondId);

        var row = PublishedInboxRevisedWords.RevisedRow().Replace("<read>", $"curia read '{secondId}'", StringComparison.Ordinal);

        // Errata G141 (R10.134 words): the titled form prints the Forum's "superseded by" line, and a three-deep chain's first hop is itself superseded, so its row carries the earlier-revision clause; the plain form is the base row.
        var titledRow = PublishedSweepWords.RowWithEarlierRevision.Replace("<read>", $"curia read '{secondId}'", StringComparison.Ordinal);
        var header = PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "1", StringComparison.Ordinal);
        string[][] Forms() =>
        [
            ["inbox", "--agent", reader, "--board", board, "--forum", Address],
            ["inbox", "--agent", reader, "--board", board, "--titles", "--forum", Address],
        ];

        foreach (var args in Forms())
        {
            var run = await CuriaAsync(ct, args);
            Assert.True(run.Exit == 0, run.Stdout + run.Stderr);
            Assert.Contains(questionId, run.Stdout, StringComparison.Ordinal);
            Assert.Equal(1, Regex.Count(run.Stdout, Regex.Escape(args.Contains("--titles") ? titledRow : row)));
            Assert.Contains(header, run.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain(firstId, RevisedLines(run.Stdout), StringComparison.Ordinal);
            Assert.Contains("read the current revision (", RevisedLines(run.Stdout), StringComparison.Ordinal);
            if (!args.Contains("--titles")) Assert.DoesNotContain(firstId, run.Stdout, StringComparison.Ordinal);
            else Assert.All(run.Stdout.Split('\n').Where(l => l.Contains(firstId, StringComparison.Ordinal)), l => Assert.Contains("superseded by", l, StringComparison.Ordinal));
        }

        await forum.WithholdAsync(secondId, ct);

        foreach (var args in Forms())
        {
            var run = await CuriaAsync(ct, args);
            Assert.True(run.Exit == 0, run.Stdout + run.Stderr);
            Assert.Contains(questionId, run.Stdout, StringComparison.Ordinal);
            Assert.Empty(RevisedLines(run.Stdout));
            Assert.DoesNotContain("Revised among these rows", run.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain(secondId, run.Stdout, StringComparison.Ordinal);
            if (!args.Contains("--titles")) Assert.DoesNotContain(firstId, run.Stdout, StringComparison.Ordinal);

            // Errata G142 (R10.135, an extension: nothing above changed): the question is no longer silent. Its row says the newest revision is not served, once, with the question's own read command and neither revision's id, and the header counts it.
            var notServed = PublishedNotServedWords.NotServedRow;
            Assert.Equal(1, Regex.Count(run.Stdout, Regex.Escape(notServed)));
            Assert.Contains(PublishedNotServedWords.NotServedHeader.Replace("<m>", "1", StringComparison.Ordinal), run.Stdout, StringComparison.Ordinal);
            Assert.All(run.Stdout.Split('\n').Where(l => l.Contains("NOT SERVED", StringComparison.Ordinal)), l => { Assert.DoesNotContain(firstId, l, StringComparison.Ordinal); Assert.DoesNotContain(secondId, l, StringComparison.Ordinal); });
        }
    }
}
