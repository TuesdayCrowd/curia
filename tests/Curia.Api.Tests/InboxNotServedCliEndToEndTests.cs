using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Api.Tests.Fuzz;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G142 (R10.135, R11.163, R12.27; register item 479), the end-to-end half: on a real Forum on a real socket, with the real <c>curia</c> command in a child process and the tool in process, a question whose newest
/// revision the operator's record withholds or quarantines says so on the plain page, the titled page and the tool block, and the other rows say what they said before. Seven questions on one board: <b>QA</b> revised twice,
/// the second withheld; <b>QB</b> whose first revision is withheld; <b>QC</b> a fork whose second branch's revision is withheld; <b>QD</b> revised once; <b>QE</b> revised twice, both served; <b>QF</b> unrevised; <b>QG</b> a fork
/// whose second branch's first revision is withheld. <b>Built with one hand-signed revision each for QC and QG:</b> <c>curia revision</c> refuses a post the Forum lists as superseded, so the second revision of the question that
/// makes a fork is signed by hand over the client library (<see cref="ReadersLastWordsScene.ReviseAsync"/>, as the sweep's <c>ForkAsync</c> does: the first revision is withheld, the second is hand-signed, the first is
/// restored); every other post is the real command's. Each form is its own test, so a broken form does not hide another. <b>P1 and P2 hand-sign too, and say so:</b> they are states the shipped clients do not send, which the
/// moderator's sentence (R12.27 words) claims of the Forum. The expected row texts are the errata's spans; the ids are the receipts the command printed; the page is the program's own.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class InboxNotServedCliEndToEndTests(KestrelForumFixture forum) : IClassFixture<KestrelForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"^posted\s+""?(?<id>[^\s""]+)", RegexOptions.Multiline)]
    private static partial Regex Posted();

    [GeneratedRegex(@"^digest\s+(?<d>sha256:[0-9a-f]{64})", RegexOptions.Multiline)]
    private static partial Regex DigestLine();

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string Fill(string template, string read) => template.Replace("<read>", read, StringComparison.Ordinal);

    private static string Cli(string id) => $"curia read '{id}'";

    private static string Tool(string id) => $"curia_read \"{id}\"";

    private static string Base(string id, Func<string, string> read) => Fill(PublishedInboxRevisedWords.RevisedRow(), read(id));

    private static string Earlier(string id, Func<string, string> read) => Fill(PublishedSweepWords.RowWithEarlierRevision, read(id));

    private static string NotServed(string id, Func<string, string> read) => PublishedNotServedWords.NotServedRow;

    private sealed class Scene(ReadersLastWordsScene scene, RlwAgent asker, RlwAgent reader, string board)
    {
        private bool _first = true;

        internal ReadersLastWordsScene Inner => scene;

        internal RlwAgent Asker => asker;

        internal RlwAgent Reader => reader;

        internal string Board => board;

        internal async Task<string> CliPostedAsync(params string[] args)
        {
            var run = await scene.CuriaAsync(args);
            Assert.True(run.Exit == 0, run.Stdout + run.Stderr);
            var id = Posted().Match(run.Stdout).Groups["id"].Value;
            Assert.NotEmpty(id);
            return id;
        }

        internal async Task<string> AskAsync(string title)
        {
            var id = await CliPostedAsync(FirstAsk.Args(asker.Slug, board, title + " " + ReadersLastWordsScene.Suffix(), "A body about " + title, scene.Address, makesBoard: _first));
            _first = false;
            return id;
        }

        internal Task<string> ReviseAsync(string parent, string body) =>
            CliPostedAsync("revision", "--agent", asker.Slug, "--parent", parent, "--body", body + " " + ReadersLastWordsScene.Suffix(), "--forum", scene.Address);

        internal async Task<string> DigestOfAsync(string id)
        {
            var digest = DigestLine().Match((await scene.CuriaAsync("read", id, "--agent", asker.Slug, "--forum", scene.Address)).Stdout).Groups["d"].Value;
            Assert.NotEmpty(digest);
            return digest;
        }

        /// <summary>The page the reader's <c>curia inbox</c> prints, plain or titled.</summary>
        internal async Task<string> InboxAsync(bool titled)
        {
            var args = new List<string> { "inbox", "--agent", reader.Slug, "--board", board, "--forum", scene.Address };
            if (titled) args.Add("--titles");
            var run = await scene.CuriaAsync([.. args]);
            Assert.True(run.Exit == 0, run.Stdout + run.Stderr);
            return run.Stdout;
        }

        /// <summary>The tool's blocks, first block first, each as its text.</summary>
        internal async Task<string[]> ToolBlocksAsync()
        {
            var tool = await reader.Tools.InboxAsync(board, null, null, null, Ct);
            Assert.NotEqual(true, tool.IsError);
            return [.. tool.Content.Select(b => b switch
            {
                TextContentBlock t => t.Text,
                EmbeddedResourceBlock { Resource: TextResourceContents r } => r.Text,
                _ => string.Empty,
            })];
        }
    }

    private async Task<(Scene S, ReadersLastWordsScene Inner)> NewSceneAsync()
    {
        var inner = new ReadersLastWordsScene(forum);
        var warmup = "warm-" + ReadersLastWordsScene.Suffix();
        var asker = await inner.T1Async("asker", warmup);
        var reader = await inner.T1Async("reader", warmup + "-r");
        return (new Scene(inner, asker, reader, "board-" + ReadersLastWordsScene.Suffix()), inner);
    }

    /// <summary>One hand-signed revision, the second revision of a question, makes a fork: the first is withheld so the Forum's revised-once gate lets it in, and restored after.</summary>
    private async Task<(string R1a, string R1b)> ForkAsync(Scene s, string q)
    {
        var r1a = await s.ReviseAsync(q, "First branch");
        var digest = await s.DigestOfAsync(q);
        await forum.WithholdAsync(r1a, Ct);
        var r1b = await s.Inner.ReviseAsync(s.Asker, s.Board, new RlwPost(q, digest), "Second branch (hand-signed) " + ReadersLastWordsScene.Suffix());
        await forum.RestoreAsync(r1a, Ct);
        return (r1a, r1b.Id);
    }

    private sealed record Seven(string Qa, string Qa1, string Qa2, string Qb, string Qb1, string Qc, string Qc1a, string Qc1b, string Qc2b, string Qd, string Qd1, string Qe, string Qe2, string Qf, string Qg, string Qg1a, string Qg1b);

    private async Task<Seven> BuildSevenAsync(Scene s)
    {
        var qa = await s.AskAsync("qa");
        var qa1 = await s.ReviseAsync(qa, "qa first");
        var qa2 = await s.ReviseAsync(qa1, "qa second");
        await forum.WithholdAsync(qa2, Ct);

        var qb = await s.AskAsync("qb");
        var qb1 = await s.ReviseAsync(qb, "qb first");
        await forum.WithholdAsync(qb1, Ct);

        var qc = await s.AskAsync("qc");
        var (qc1a, qc1b) = await ForkAsync(s, qc);
        var qc2b = await s.ReviseAsync(qc1b, "qc second of the second branch");
        await forum.WithholdAsync(qc2b, Ct);

        var qd = await s.AskAsync("qd");
        var qd1 = await s.ReviseAsync(qd, "qd first");

        var qe = await s.AskAsync("qe");
        var qe1 = await s.ReviseAsync(qe, "qe first");
        var qe2 = await s.ReviseAsync(qe1, "qe second");

        var qf = await s.AskAsync("qf");

        var qg = await s.AskAsync("qg");
        var (qg1a, qg1b) = await ForkAsync(s, qg);
        await forum.WithholdAsync(qg1b, Ct);

        return new Seven(qa, qa1, qa2, qb, qb1, qc, qc1a, qc1b, qc2b, qd, qd1, qe, qe2, qf, qg, qg1a, qg1b);
    }

    /// <summary>The expected row of each question: (plain, titled and tool).</summary>
    private static Dictionary<string, (Func<Func<string, string>, string> Plain, Func<Func<string, string>, string> Titled)> Expected(Seven q)
    {
        var e = PublishedNotServedWords.BranchClause;
        return new()
        {
            [q.Qa] = (r => NotServed(q.Qa, r), r => NotServed(q.Qa, r)),
            [q.Qb] = (r => NotServed(q.Qb, r), r => NotServed(q.Qb, r)),
            [q.Qc] = (r => Base(q.Qc1a, r) + e, r => Earlier(q.Qc1a, r) + e),
            [q.Qd] = (r => Base(q.Qd1, r), r => Base(q.Qd1, r)),
            [q.Qe] = (r => Base(q.Qe2, r), r => Earlier(q.Qe2, r)),
            [q.Qg] = (r => Base(q.Qg1a, r) + e, r => Base(q.Qg1a, r) + e),
        };
    }

    private static readonly string RevisedHeader4 = PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "4", StringComparison.Ordinal);

    private static readonly string NotServedHeader2 = PublishedNotServedWords.NotServedHeader.Replace("<m>", "2", StringComparison.Ordinal);

    /// <summary>Every <paramref name="form"/> line check, shared by the two CLI forms: the row of each question is on exactly one line and is in the question's own slot, and the counts and labels are the spec's.</summary>
    private static void AssertCliPage(string stdout, bool titled, Seven q)
    {
        var raw = Lines(stdout);
        var lines = raw.Select(l => l.Trim()).ToArray();
        var rowsExpected = Expected(q);
        foreach (var distinct in rowsExpected.Values.Select(f => titled ? f.Titled(Cli) : f.Plain(Cli)).Distinct(StringComparer.Ordinal))
            Assert.True(lines.Count(l => l == distinct) == rowsExpected.Values.Count(f => (titled ? f.Titled(Cli) : f.Plain(Cli)) == distinct),
                $"{(titled ? "titled" : "plain")}: the line\n{distinct}\nis not on the page once for each question that has it:\n{stdout}");

        foreach (var (question, form) in rowsExpected)
        {
            var row = titled ? form.Titled(Cli) : form.Plain(Cli);

            // The row is in the question's own slot: plain, the line directly under the question's line; titled, after the question's header line and before the next question's.
            if (titled)
            {
                var header = Array.FindIndex(lines, l => l.StartsWith('#') && l.Contains(question, StringComparison.Ordinal));
                var next = Array.FindIndex(lines, header + 1, l => l.StartsWith('#'));
                var at = Array.FindIndex(lines, Math.Max(header, 0), l => l == row);
                Assert.True(header >= 0 && at > header && (next < 0 || at < next), $"titled: the row of {question} is not in its own block");
            }
            else
            {
                var own = Array.FindIndex(lines, l => l.StartsWith('"' + question + '"', StringComparison.Ordinal));
                Assert.True(own >= 0 && lines[own + 1] == row, $"plain: the row of {question} is not directly under its line");
                Assert.Matches(@"^ {3}\S", raw[own + 1]);
            }
        }

        Assert.Contains(RevisedHeader4, stdout, StringComparison.Ordinal);
        Assert.Contains(NotServedHeader2, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(lines, l => l.StartsWith("revised", StringComparison.Ordinal) && l.Contains("NOT SERVED", StringComparison.Ordinal));
        Assert.Equal(4, lines.Count(l => l.StartsWith("revised: read the current revision", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(l => l.StartsWith("newest revision NOT SERVED:", StringComparison.Ordinal)));

        // No not-served row names a revision, and QF, the unrevised control, has no row at all.
        foreach (var line in lines.Where(l => l.StartsWith("newest revision NOT SERVED:", StringComparison.Ordinal)))
        {
            foreach (var revision in new[] { q.Qa1, q.Qa2, q.Qb1, q.Qa, q.Qb })
                Assert.DoesNotContain(revision, line, StringComparison.Ordinal);

            // The row promises no second page: it names no read command, so there is no page for a promise about a mark to be false of.
            Assert.DoesNotContain("curia read", line, StringComparison.Ordinal);
            Assert.DoesNotContain("marked", line, StringComparison.Ordinal);
        }
        if (titled)
            Assert.All(lines.Where(l => l.Contains(q.Qa1, StringComparison.Ordinal)), l => Assert.Contains("superseded by", l, StringComparison.Ordinal));
        else
            Assert.DoesNotContain(q.Qa1, stdout, StringComparison.Ordinal);

        var qfAt = Array.FindIndex(lines, l => l.Contains(q.Qf, StringComparison.Ordinal));
        Assert.True(qfAt >= 0 && !lines.Skip(qfAt + 1).Take(1).Any(l => l.Contains("revised", StringComparison.OrdinalIgnoreCase) || l.Contains("NOT SERVED", StringComparison.Ordinal)));
    }

    /// <summary>NSE1 (plain): the plain page over the seven questions.</summary>
    [Fact]
    public async Task R10_135_NSE1_ThePlainPageSaysTheNewestRevisionIsNotServedAndLeavesOtherRowsAlone()
    {
        var (s, inner) = await NewSceneAsync();
        using (inner)
        {
            var q = await BuildSevenAsync(s);
            AssertCliPage(await s.InboxAsync(false), false, q);
        }
    }

    /// <summary>NSE2 (titled): the titled page over the same seven questions.</summary>
    [Fact]
    public async Task R10_135_NSE2_TheTitledPageSaysTheNewestRevisionIsNotServedAndLeavesOtherRowsAlone()
    {
        var (s, inner) = await NewSceneAsync();
        using (inner)
        {
            var q = await BuildSevenAsync(s);
            AssertCliPage(await s.InboxAsync(true), true, q);
        }
    }

    /// <summary>NSE3 (tool): the tool block over the same seven questions: each row in its own question's block, the header lines labelled `revised` and `unserved`, no other line of the first block beginning `revised`.</summary>
    [Fact]
    public async Task R10_135_NSE3_TheToolBlockSaysTheNewestRevisionIsNotServedAndLeavesOtherRowsAlone()
    {
        var (s, inner) = await NewSceneAsync();
        using (inner)
        {
            var q = await BuildSevenAsync(s);
            var blocks = await s.ToolBlocksAsync();

            foreach (var (question, form) in Expected(q))
            {
                var row = form.Titled(Tool);
                var own = blocks.Skip(1).Where(b => b.Contains(question, StringComparison.Ordinal) && Lines(b).Any(l => l.Trim() == row)).ToArray();
                Assert.True(own.Length == 1, $"tool: expected the row of {question} in exactly one block\n{row}");
                Assert.Single(Lines(own[0]), l => l.Trim().StartsWith('#') && l.Contains(question, StringComparison.Ordinal));
            }

            var first = Lines(blocks[0]);
            Assert.Single(first, l => l.StartsWith("revised", StringComparison.Ordinal));
            Assert.Contains("revised   " + RevisedHeader4, first);
            Assert.Contains("unserved  " + NotServedHeader2, first);
            var all = blocks.SelectMany(b => Lines(b)).Select(l => l.Trim()).ToArray();
            Assert.Equal(2, all.Count(l => l.StartsWith("newest revision NOT SERVED:", StringComparison.Ordinal)));
            Assert.Equal(4, all.Count(l => l.StartsWith("revised: read the current revision", StringComparison.Ordinal)));
            Assert.DoesNotContain(blocks.Skip(1).Single(b => b.Contains(q.Qf, StringComparison.Ordinal)), "NOT SERVED", StringComparison.Ordinal);
        }
    }

    /// <summary>NSE4 (quarantine): a question whose newest revision an operator quarantines reads not-served on every form, and after the restore reads revised again; a quarantine reads as a withhold does.</summary>
    [Fact]
    public async Task R10_135_NSE4_AQuarantinedNewestRevisionReadsNotServedAndARestoreBringsTheRevisedRowBack()
    {
        var (s, inner) = await NewSceneAsync();
        using (inner)
        {
            var q = await s.AskAsync("quarantined");
            var r1 = await s.ReviseAsync(q, "first");
            var r2 = await s.ReviseAsync(r1, "second");
            await forum.QuarantineAsync(r2, Ct);

            foreach (var titled in new[] { false, true })
                Assert.Equal(1, Lines(await s.InboxAsync(titled)).Count(l => l.Trim() == NotServed(q, Cli)));
            Assert.Contains(Lines(string.Join('\n', await s.ToolBlocksAsync())), l => l.Trim() == NotServed(q, Tool));

            await forum.RestoreAsync(r2, Ct);

            Assert.Equal(1, Lines(await s.InboxAsync(false)).Count(l => l.Trim() == Base(r2, Cli)));
            Assert.Equal(1, Lines(await s.InboxAsync(true)).Count(l => l.Trim() == Earlier(r2, Cli)));
            Assert.DoesNotContain("newest revision NOT SERVED", await s.InboxAsync(false), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// NSE5 (P1; R12.27 words): withhold R2, then <b>hand-sign</b> a revision of R1, the last text that can be read: a state the shipped clients do not send (<c>curia revision</c> refuses it), which the Forum accepts. The row becomes the
    /// revised row naming the new head, with the end clause, on every form; after the restore of R2 the chain is forked.
    /// </summary>
    [Fact]
    public async Task R10_135_NSE5_ARevisionOfTheLastReadableTextTurnsTheRowRevisedAndARestoreLeavesAFork()
    {
        var (s, inner) = await NewSceneAsync();
        using (inner)
        {
            var q = await s.AskAsync("p1");
            var r1 = await s.ReviseAsync(q, "first");
            var r2 = await s.ReviseAsync(r1, "second");
            var r1Digest = await s.DigestOfAsync(r1);
            await forum.WithholdAsync(r2, Ct);
            Assert.Equal(1, Lines(await s.InboxAsync(false)).Count(l => l.Trim() == NotServed(q, Cli)));

            var refused = await s.Inner.CuriaAsync("revision", "--agent", s.Asker.Slug, "--parent", r1, "--body", "client path " + ReadersLastWordsScene.Suffix(), "--forum", s.Inner.Address);
            Assert.NotEqual(0, refused.Exit);
            var r3 = await s.Inner.ReviseAsync(s.Asker, s.Board, new RlwPost(r1, r1Digest), "Hand-signed revision of the last readable text " + ReadersLastWordsScene.Suffix());

            var e = PublishedNotServedWords.BranchClause;
            Assert.Equal(1, Lines(await s.InboxAsync(false)).Count(l => l.Trim() == Base(r3.Id, Cli) + e));
            Assert.Equal(1, Lines(await s.InboxAsync(true)).Count(l => l.Trim() == Earlier(r3.Id, Cli) + e));
            Assert.Equal(1, Lines(string.Join('\n', await s.ToolBlocksAsync())).Count(l => l.Trim() == Earlier(r3.Id, Tool) + e));

            await forum.RestoreAsync(r2, Ct);
            var read = await s.Inner.CuriaAsync("read", r1, "--agent", s.Asker.Slug, "--forum", s.Inner.Address);
            Assert.Contains("FORKED", read.Stdout, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// NSE6 (P2; R12.27 words): withhold R2, then <b>hand-sign</b> a revision R4 of R2 itself, a state the shipped clients do not send. The Forum accepts it, serves it by its id (it reads and verifies), and no chain walk reaches
    /// it: the inbox pages (plain, titled and the tool's blocks) are byte-identical before and after, and the question's row is still the not-served row.
    /// </summary>
    [Fact]
    public async Task R10_135_NSE6_ARevisionOfTheWithheldPostItselfIsAcceptedServedByIdAndInvisibleToTheInbox()
    {
        var (s, inner) = await NewSceneAsync();
        using (inner)
        {
            var q = await s.AskAsync("p2");
            var r1 = await s.ReviseAsync(q, "first");
            var r2 = await s.ReviseAsync(r1, "second");
            var r2Digest = await s.DigestOfAsync(r2);
            await forum.WithholdAsync(r2, Ct);

            var plain = await s.InboxAsync(false);
            var titled = await s.InboxAsync(true);
            var tool = string.Join("\n----\n", await s.ToolBlocksAsync());
            Assert.Equal(1, Lines(plain).Count(l => l.Trim() == NotServed(q, Cli)));

            var r4 = await s.Inner.ReviseAsync(s.Asker, s.Board, new RlwPost(r2, r2Digest), "Hand-signed revision of the withheld post itself " + ReadersLastWordsScene.Suffix());

            var read = await s.Inner.CuriaAsync("read", r4.Id, "--agent", s.Reader.Slug, "--forum", s.Inner.Address);
            Assert.Equal(0, read.Exit);
            Assert.Contains("signature verified", read.Stdout, StringComparison.Ordinal);
            Assert.Equal(plain, await s.InboxAsync(false));
            Assert.Equal(titled, await s.InboxAsync(true));
            Assert.Equal(tool, string.Join("\n----\n", await s.ToolBlocksAsync()));
        }
    }
}
