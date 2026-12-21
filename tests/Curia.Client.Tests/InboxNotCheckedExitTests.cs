using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// IHD11b (errata G138, R10.131): <c>curia inbox</c> exits 8 where a row's current revision could not be looked up, and 0 where every row resolved; the row says so in the errata's words with its own read command, in the default form and
/// in <c>--titles</c>. The verb is run for real over the stub's listener, so the exit is the process's own. <b>Oracles.</b> The errata's span; the exit codes of the documented table (8: a check could not be run).
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class InboxNotCheckedExitTests
{
    private const string Digest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Row = "01IHDCLIQUESTION0000000Q1";
    private const string Plain = "01IHDCLIQUESTION0000000Q2";
    private const string R1 = "01IHDCLIREVISION00000000R1";

    private static async Task<(int Exit, string Stdout)> RunAsync(bool titled, HttpStatusCode? faultOnRevision)
    {
        using var log = new StubLog(forum: StubLogListener.Reserve());
        var question = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "A question", Body = "Body" };
        log.ServePost(Row, question, log.SignDraft(question), [new Successor(Digest, R1)]);
        log.ServePost(Plain, question, log.SignDraft(question), []);
        var revision = new PostDraft { Kind = PostKind.Revision, Board = "b", Parent = Row, Prev = Digest, Body = "Revised" };
        log.ServePost(R1, revision, log.SignDraft(revision), []);
        if (faultOnRevision is { } status) log.RefusedPosts[R1] = (status, "curia/test/fault");
        log.InboxJson = "{\"results\":[" + log.ServedPosts[Row] + "," + log.ServedPosts[Plain] + "],\"next_cursor\":null,\"open_before_exclusions\":2,\"excluded_as_own\":0,\"excluded_as_already_answered\":0}";

        using var listener = new StubLogListener(log);
        var args = new List<string> { "inbox", "--agent", "alice", "--forum", listener.Address.ToString() };
        if (titled) args.Add("--titles");
        var run = await CliHome.RunInAsync(log.Store.Root, [.. args]);
        return (run.Exit, run.Stdout);
    }

    /// <summary>IHD11b: a faulted hop is exit 8 in both forms, with the errata's sentence and the row's own read command; the header counts nothing.</summary>
    [Theory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IHD11b_ANotCheckedRowExitsEightAndSaysSo(bool titled)
    {
        var (exit, stdout) = await RunAsync(titled, HttpStatusCode.ServiceUnavailable);

        Assert.Equal(8, exit);
        Assert.Contains(PublishedInboxRevisedWords.RevisedRowNotChecked().Replace("<read>", $"curia read '{Row}'", StringComparison.Ordinal), stdout, StringComparison.Ordinal);

        // The label line names no revision. The titled index's own R10.80 line ("superseded by ... (post <first hop>)") is the Forum's pointer, not this label, and is not changed here; the default form carries no such line.
        Assert.DoesNotContain(R1, string.Join('\n', stdout.Split('\n').Where(l => l.TrimStart().StartsWith("revised:", StringComparison.Ordinal))), StringComparison.Ordinal);
        if (!titled) Assert.DoesNotContain(R1, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Revised among these rows", stdout, StringComparison.Ordinal);
    }

    /// <summary>IHD11b: the control, every row resolved: exit 0, the head named, counted once.</summary>
    [Theory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IHD11b_AResolvedPageExitsZero(bool titled)
    {
        var (exit, stdout) = await RunAsync(titled, null);

        Assert.Equal(0, exit);
        Assert.Contains(PublishedInboxRevisedWords.RevisedRow().Replace("<read>", $"curia read '{R1}'", StringComparison.Ordinal), stdout, StringComparison.Ordinal);
        Assert.Contains(PublishedInboxRevisedWords.RevisedHeader().Replace("<n>", "1", StringComparison.Ordinal), stdout, StringComparison.Ordinal);

        var revised = stdout.Split('\n').Where(l => l.TrimStart().StartsWith("revised:", StringComparison.Ordinal)).ToArray();
        Assert.Single(revised);
        Assert.Contains("read the current revision (", revised[0], StringComparison.Ordinal);
        Assert.Contains(R1, revised[0], StringComparison.Ordinal);
    }

    /// <summary>R10.131 (exit): 6 stays 6 and 10 stays 10 (a limit the agent is told to wait out); anything else is a check that was not run, 8.</summary>
    [Theory]
    [InlineData(6, 6)]
    [InlineData(10, 10)]
    [InlineData(9, 8)]
    [InlineData(4, 8)]
    [InlineData(0, 8)]
    public void R10_131_TheExitAfterANotCheckedRowKeepsTheWorseOnes(int exit, int expected) =>
        Assert.Equal(expected, Curia.Client.Cli.ExitCode.WithNotRun(exit));
}
