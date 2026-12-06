using System.Diagnostics.CodeAnalysis;
using Curia.Api.Tests.Fuzz;
using Curia.Canon.Tests.Json;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// CLW4 (errata G84, R11.111, R11.79 (rev.); revised by errata G110, R11.137): <c>curia ask</c> of a body of 300,000 bytes (past the string cap, under the size cap, so the sentence is the string cap's) and then of 1,100,000 bytes (past the size cap, which ADMIT's parse reads first), the real command in a child process against the real Forum on a socket. Until errata G110 the client
/// did not screen R6.39, so the act was signed and sent and the Forum answered 413 <c>curia/request/too-large</c>; now the client runs ADMIT's own check first and refuses it, exit 3 (a refusal of the content, never exit 8), with
/// R10.111's sentence and the Forum's <c>curia/admit/string-too-long</c> type, no request made, and no kept act, so a second identical call is refused the same way. The typed <c>413</c> a client can no longer provoke from the real
/// Forum is held at the client by <c>RequestBoundClientTests</c> and <c>AdmitRefusalClientTests</c> (CCL7) and in the tool by <c>RequestBoundToolTests</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BodyBoundCliTests(KestrelForumFixture forum) : IClassFixture<KestrelForumFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-cli-bound-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    [Fact]
    public async Task R11_137_CLW4_AnActPastTheBoundIsRefusedLocallyAsAContentRefusalThatKeepsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);
        Assert.Equal(0, (await CuriaProcess.RunAsync(_home, ct, "enrol", "--agent", "bound-asker", "--forum", Address)).Exit);
        var bodyFile = Path.Combine(_home, "big.txt");
        await File.WriteAllTextAsync(bodyFile, new string('a', 300_000), ct);
        var board = "bound-" + Guid.NewGuid().ToString("N")[..8];
        string[] Ask() => ["ask", "--agent", "bound-asker", "--board", board, "--title", "A question that is far too long", "--body-file", bodyFile, "--forum", Address, FirstAsk.Flag];

        var first = await CuriaProcess.RunAsync(_home, ct, Ask());
        var acts = await CuriaProcess.RunAsync(_home, ct, "acts", "--agent", "bound-asker");
        var second = await CuriaProcess.RunAsync(_home, ct, Ask());
        var actsAfter = await CuriaProcess.RunAsync(_home, ct, "acts", "--agent", "bound-asker");

        var bigFile = Path.Combine(_home, "bigger.txt");
        await File.WriteAllTextAsync(bigFile, new string('a', 1_100_000), ct);
        var bigger = await CuriaProcess.RunAsync(_home, ct, "ask", "--agent", "bound-asker", "--board", board, "--title", "A question that is far too long", "--body-file", bigFile, "--forum", Address, FirstAsk.Flag);

        var said = first.Stdout + first.Stderr;
        var problems = new List<string>();
        if (first.Exit != 3) problems.Add($"first call: exit {first.Exit}, expected 3 (a refusal of the content)");
        if (!said.Contains(PublishedAdmitWords.StringCap("body", 300_000, PublishedAdmitLimits.StringLength.Bytes!.Value), StringComparison.Ordinal)) problems.Add($"first call: R10.111's string-cap sentence is not on the output:{Environment.NewLine}{said}");
        if (!said.Contains("curia/admit/string-too-long", StringComparison.Ordinal)) problems.Add("first call: the Forum's type is not on the output");
        if (said.Contains(PublishedRequestBound.Sentence(), StringComparison.Ordinal)) problems.Add("first call: the output is the 413 sentence, so the request was sent");
        if (said.Contains("curia resend", StringComparison.Ordinal) || said.Contains("sha256:", StringComparison.Ordinal)) problems.Add("first call: the output offers a resend or names a digest");
        if (acts.Stdout.Contains("sha256:", StringComparison.Ordinal)) problems.Add($"curia acts after the first call lists an act:{Environment.NewLine}{acts.Stdout}");
        if (bigger.Exit != 3 || !(bigger.Stdout + bigger.Stderr).Contains("curia/admit/size-exceeded", StringComparison.Ordinal) || !(bigger.Stdout + bigger.Stderr).Contains(PublishedAdmitWords.Figure(PublishedAdmitLimits.SubmissionSize.Bytes!.Value), StringComparison.Ordinal))
            problems.Add($"a body of 1,100,000 bytes: exit {bigger.Exit}, output {bigger.Stdout}{bigger.Stderr}");
        if (second.Exit != 3) problems.Add($"second call: exit {second.Exit}, expected 3");
        if (actsAfter.Stdout.Contains("sha256:", StringComparison.Ordinal)) problems.Add($"curia acts after the second call lists an act:{Environment.NewLine}{actsAfter.Stdout}");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
