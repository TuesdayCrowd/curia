using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G142 (R10.135): <c>curia inbox</c> and <c>curia inbox --titles</c>, run for real over the stub's listener, say where a question's newest revision is not served, in the revised row's slot and under a label no line-prefix
/// test for `revised` matches; count such rows in a header line of their own; exit 0 for them and 8, unchanged, for a row that could not be checked beside them. The F-404 and F-digest shapes are read on both pages. The expected
/// texts are the errata's spans. In-process, so the class is in the <c>console</c> collection (trap 353).
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InboxNotServedCliTests
{
    private const string Digest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Revised = "01NSCMJQVESTJPN000000000Q1";
    private const string NotServed = "01NSCMJQVESTJPN000000000Q2";
    private const string Plain = "01NSCMJQVESTJPN000000000Q3";
    private const string Unchecked = "01NSCMJQVESTJPN000000000Q4";
    private const string ForkFirstHop404 = "01NSCMJQVESTJPN000000000Q5";
    private const string ForkDigest = "01NSCMJQVESTJPN000000000Q6";
    private const string R1 = "01NSCMJREVJSJPN000000000R1";
    private const string R2 = "01NSCMJREVJSJPN000000000R2";
    private const string R3 = "01NSCMJREVJSJPN000000000R3";
    private const string R4 = "01NSCMJREVJSJPN000000000R4";
    private const string R5 = "01NSCMJREVJSJPN000000000R5";

    private static ImmutableArray<Successor> Served(params string[] ids) => [.. ids.Select(id => new Successor(Digest, id))];

    private static void ServeQuestion(StubLog log, string id, ImmutableArray<Successor> list)
    {
        var question = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "Title " + id, Body = "Body " + id };
        log.ServePost(id, question, log.SignDraft(question), list);
    }

    private static void ServeRevision(StubLog log, string id, string parent, ImmutableArray<Successor> list)
    {
        var revision = new PostDraft { Kind = PostKind.Revision, Board = "b", Parent = parent, Prev = Digest, Body = "Revised " + id };
        log.ServePost(id, revision, log.SignDraft(revision), list);
    }

    /// <summary>Q1 revised once (the control); Q2 revised and the revision answered 404; Q3 unrevised; optionally Q4 whose revision faults; Q5 and Q6 forks whose second first hop is unserved (404, digest alone).</summary>
    private static async Task<(int Exit, string Stdout)> RunAsync(bool titled, bool withFault, params string[] rows)
    {
        using var log = new StubLog(forum: StubLogListener.Reserve());
        ServeQuestion(log, Revised, Served(R1));
        ServeRevision(log, R1, Revised, []);
        ServeQuestion(log, NotServed, Served(R2));
        log.RefusedPosts[R2] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        ServeQuestion(log, Plain, []);
        ServeQuestion(log, Unchecked, Served(R3));
        if (withFault) log.RefusedPosts[R3] = (HttpStatusCode.ServiceUnavailable, "curia/test/fault");
        ServeQuestion(log, ForkFirstHop404, Served(R4, R5));
        ServeRevision(log, R4, ForkFirstHop404, []);
        log.RefusedPosts[R5] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        ServeQuestion(log, ForkDigest, [new Successor(Digest, R4), new Successor(Digest, null)]);
        log.InboxJson = "{\"results\":[" + string.Join(",", rows.Select(r => log.ServedPosts[r])) + "],\"next_cursor\":null,\"open_before_exclusions\":" + rows.Length + ",\"excluded_as_own\":0,\"excluded_as_already_answered\":0}";

        using var listener = new StubLogListener(log);
        var args = new List<string> { "inbox", "--agent", "alice", "--forum", listener.Address.ToString() };
        if (titled) args.Add("--titles");
        var run = await CliHome.RunInAsync(log.Store.Root, [.. args]);
        return (run.Exit, run.Stdout);
    }

    private static string Read(string id) => $"curia read '{id}'";

    private static string NotServedRow(string id) => PublishedNotServedWords.NotServedRow;

    private static string[] Lines(string stdout) => stdout.Split('\n');

    /// <summary>NSC1: a not-served row is on both pages once, the exit is 0, the header counts it, and the revised header is not printed where no row is revised.</summary>
    [Theory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R10_135_NSC1_ANotServedRowIsPrintedAndTheExitIsZero(bool titled)
    {
        var (exit, stdout) = await RunAsync(titled, false, NotServed, Plain);

        Assert.Equal(0, exit);
        Assert.Equal(1, Lines(stdout).Count(l => l.Trim() == NotServedRow(NotServed)));
        Assert.Contains(PublishedNotServedWords.NotServedHeader.Replace("<m>", "1", StringComparison.Ordinal), stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Revised among these rows", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(R2, Lines(stdout).Single(l => l.Contains("NOT SERVED", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    /// <summary>NSC2: the label's slot, read against a control: the not-served row is where a revised row is (plain: the line under its question's line, three spaces in; titled: the same distance from its question's header), and no line trimmed of leading space that begins `revised` is a not-served row, on either page.</summary>
    [Theory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R10_135_NSC2_TheLabelIsInTheRevisedRowsSlotAndNoLinePrefixTestForRevisedMatchesIt(bool titled)
    {
        var (_, stdout) = await RunAsync(titled, false, Revised, NotServed, Plain);
        var lines = Lines(stdout);

        int Anchor(string id) => Array.FindIndex(lines, l => l.Contains(id, StringComparison.Ordinal) && !l.TrimStart().StartsWith("revised", StringComparison.Ordinal) && !l.Contains("NOT SERVED", StringComparison.Ordinal) && !l.Contains("superseded by", StringComparison.Ordinal));
        var control = Array.FindIndex(lines, l => l.Trim().StartsWith("revised: read the current revision", StringComparison.Ordinal));
        var notServed = Array.FindIndex(lines, l => l.Trim().StartsWith("newest revision NOT SERVED:", StringComparison.Ordinal));

        Assert.True(control > 0 && notServed > 0);
        Assert.Equal(control - Anchor(Revised), notServed - Anchor(NotServed));
        Assert.True(control > Anchor(Revised) && notServed > Anchor(NotServed), "a row is under its own question's line, not above it");
        Assert.Equal(lines[control].Length - lines[control].TrimStart().Length, lines[notServed].Length - lines[notServed].TrimStart().Length);
        Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("revised", StringComparison.Ordinal) && l.Contains("NOT SERVED", StringComparison.Ordinal));
        Assert.Equal(1, lines.Count(l => l.TrimStart().StartsWith("revised", StringComparison.Ordinal)));
        if (!titled) Assert.StartsWith("   newest revision NOT SERVED:", lines[notServed], StringComparison.Ordinal);
    }

    /// <summary>NSC3: a not-served row and a row that could not be checked on one page exit 8, as the not-checked row alone does; the not-served row is still printed.</summary>
    [Theory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R10_135_NSC3_ANotCheckedRowBesideANotServedOneStillExitsEight(bool titled)
    {
        var (exit, stdout) = await RunAsync(titled, true, NotServed, Unchecked);

        Assert.Equal(8, exit);
        Assert.Contains(NotServedRow(NotServed), stdout, StringComparison.Ordinal);
        Assert.Contains(PublishedInboxRevisedWords.RevisedRowNotChecked().Replace("<read>", Read(Unchecked), StringComparison.Ordinal), stdout, StringComparison.Ordinal);
    }

    /// <summary>NSC4: the titled page keeps the Forum's own `superseded by` line for the not-served question and prints the new row under it; the plain page prints none of the Forum's line.</summary>
    [Fact(Timeout = 60000)]
    public async Task R10_135_NSC4_TheTitledPageKeepsTheForumsLineAndTheRowFollowsIt()
    {
        var (_, titledOut) = await RunAsync(true, false, NotServed);
        var lines = Lines(titledOut);
        var forum = Array.FindIndex(lines, l => l.TrimStart().StartsWith("superseded by", StringComparison.Ordinal));
        var row = Array.FindIndex(lines, l => l.TrimStart().StartsWith("newest revision NOT SERVED:", StringComparison.Ordinal));

        Assert.True(forum >= 0 && row > forum);
        Assert.Contains(R2, lines[forum], StringComparison.Ordinal);
    }

    /// <summary>NSC5: the F-404 and F-digest shapes on both pages: the head named with the base row and the end clause, the sweep's clause absent, the first hop that is not served named nowhere on the row.</summary>
    [Theory(Timeout = 60000)]
    [InlineData(false, ForkFirstHop404)]
    [InlineData(true, ForkFirstHop404)]
    [InlineData(false, ForkDigest)]
    [InlineData(true, ForkDigest)]
    public async Task R10_135_NSC5_AnUnservedFirstHopGivesTheBaseRowPlusTheEndClauseOnBothPages(bool titled, string row)
    {
        var (exit, stdout) = await RunAsync(titled, false, row);

        var expected = PublishedInboxRevisedWords.RevisedRow().Replace("<read>", Read(R4), StringComparison.Ordinal) + PublishedNotServedWords.BranchClause;
        Assert.Equal(0, exit);
        Assert.Equal(1, Lines(stdout).Count(l => l.Trim() == expected));
        Assert.DoesNotContain("first revisions the Forum lists", stdout, StringComparison.Ordinal);
        Assert.Contains(PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "1", StringComparison.Ordinal), stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Newest revision not served among", stdout, StringComparison.Ordinal);
    }
}
