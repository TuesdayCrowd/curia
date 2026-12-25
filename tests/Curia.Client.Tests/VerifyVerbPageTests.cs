using System.Diagnostics.CodeAnalysis;
using System.Net;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G144 (R6.82, R10.137, R11.165): the pages <c>curia verify</c> writes, in process, over the shared stub, with the verifier replaced by a script that prints what a case says and exits as it says (the
/// verifier's text is an input here, labelled; the real binary is held by the Api suite's <c>VerifierLinesEndToEndTests</c>). A state an honest Forum does not produce (a failed, mismatched, no-key or
/// compromised post, a refused key route) is made by the stub's own knobs and labelled where it is. Every expected line is authored from the errata's spans.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class VerifyVerbPageTests : IDisposable
{
    private const string Alice = "https://agents.example/alice";
    private const string Bob = "https://agents.example/bob";
    private const string FakeStdout = "author: \"https://agents.example/alice\"\nkid: \"alice-1\"\nalg: \"ES256\"\ndigest: sha256:0084c1cd\n";
    private const string FakeCompact = "author: \"https://agents.example/alice\" kid: \"alice-1\" alg: \"ES256\" digest: sha256:0084c1cd";
    private const string Phrase = "independently verified";

    private static readonly string[] Variables = ["CURIA_CLIENT_HOME", "CURIA_TESTIS_BIN", "FAKE_TESTIS_OUT", "FAKE_TESTIS_ERR", "FAKE_TESTIS_EXIT"];

    private readonly string _bin = Directory.CreateTempSubdirectory("curia-fake-testis-").FullName;
    private readonly List<StubLog> _logs = [];

    public void Dispose()
    {
        foreach (var log in _logs) log.Dispose();
        Directory.Delete(_bin, recursive: true);
    }

    private StubLog Log(Action<StubLog>? configure = null)
    {
        var log = new StubLog();
        _logs.Add(log);
        configure?.Invoke(log);
        return log;
    }

    private string FakeVerifier()
    {
        var path = Path.Combine(_bin, "fake-testis.sh");
        File.WriteAllText(path, "#!/bin/sh\nprintf '%s' \"$FAKE_TESTIS_OUT\"\nprintf '%s' \"$FAKE_TESTIS_ERR\" >&2\nexit \"$FAKE_TESTIS_EXIT\"\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private async Task<(int Exit, string Stdout, string Stderr)> VerifyAsync(StubLog log, int verifierExit, string verifierOut, string verifierErr)
    {
        var saved = Variables.ToDictionary(k => k, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
        var savedFactory = Program.HttpClientFactory;
        try
        {
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", log.Home);
            Environment.SetEnvironmentVariable("CURIA_TESTIS_BIN", FakeVerifier());
            Environment.SetEnvironmentVariable("FAKE_TESTIS_OUT", verifierOut);
            Environment.SetEnvironmentVariable("FAKE_TESTIS_ERR", verifierErr);
            Environment.SetEnvironmentVariable("FAKE_TESTIS_EXIT", verifierExit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Program.HttpClientFactory = forum => new HttpClient(log.Handler) { BaseAddress = forum, Timeout = TimeSpan.FromSeconds(30) };
            return await ConsoleCapture.CaptureAsync(() => Program.RunAsync(["verify", StubLog.PostId])).ConfigureAwait(false);
        }
        finally
        {
            Program.HttpClientFactory = savedFactory;
            foreach (var (key, value) in saved) Environment.SetEnvironmentVariable(key, value);
        }
    }

    private static string[] Lines(string page) => page.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string Line(string page, string prefix) => Lines(page).First(l => l.StartsWith(prefix, StringComparison.Ordinal));

    private static void Plant(StubLog log, string state)
    {
        switch (state)
        {
            case "V": break;
            case "V*": log.KeyCompromised = (4, 1); break;
            case "F": log.CanonicalContent = log.Canonical.Replace("A question whose", "A question whose altered", StringComparison.Ordinal); break;
            case "M": log.ServedAs = Bob; break;
            case "K": log.JwksIsEmpty = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(state), state, null);
        }
    }

    private static string Q(string text) => DisplayLiteral.Of(text);

    /// <summary>
    /// R6.89: a post whose text this client cannot normalize, under a key set that holds no key for it, is exit 8 with the missing-key closing alone, whichever the text cause, and the verifier's
    /// no-key exit 1 is not counted as a failed check.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R6_89_AnAbsentKeyUnderATextCauseIsExitEightWithOneClosing(bool oldHost)
    {
        var log = oldHost
            ? new StubLog(bodySuffix: " " + char.ConvertFromUtf32(0x0897))
            : new StubLog(tagsJson: "[\"" + char.ConvertFromUtf32(0x1ACF) + "\"]");
        _logs.Add(log);
        log.JwksIsEmpty = true;

        using var old = oldHost ? CheckableText.Pretend(FakeNormalizers.Unicode15) : null;
        var run = await VerifyAsync(log, 1, "", "error: curia/jws/key-not-found: no key found for kid \"alice-1\"\n");

        Assert.True(run.Exit == Curia.Client.Cli.ExitCode.ForumFault, run.Stdout + run.Stderr);
        Assert.Contains(PublishedMissingKeyWords.Closing, run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(UncheckedTextWords.Closing, run.Stdout, StringComparison.Ordinal);
    }

    /// <summary>The verifier normalizes for itself: its failed signature over text it holds assigned is a failed check, whatever this host can normalize.</summary>
    [Fact]
    public async Task R6_89_AnOldHostDoesNotExcuseTheVerifiersFailedSignature()
    {
        var log = new StubLog(bodySuffix: " " + char.ConvertFromUtf32(0x0897));
        _logs.Add(log);

        using var old = CheckableText.Pretend(FakeNormalizers.Unicode15);
        var run = await VerifyAsync(log, 1, "", "error: curia/jws/signature-invalid: signature does not verify\n");

        Assert.True(run.Exit == Curia.Client.Cli.ExitCode.Unverified, run.Stdout + run.Stderr);
    }

    public static TheoryData<string, int, string> PageCells()
    {
        var data = new TheoryData<string, int, string>();
        foreach (var state in new[] { "V", "V*", "F", "M", "K" })
        {
            data.Add(state, 0, "");
            data.Add(state, 1, "error: curia/jws/key-not-found: no key found for kid \"alice-1\"\n");
            data.Add(state, 1, "error: curia/jws/signature-invalid: signature does not verify\n");
            data.Add(state, 137, "error: killed\n");
        }

        return data;
    }

    /// <summary>UV2 on the page: over states a Forum can serve (V, V*, F, M, K; a mismatch, a failed signature, an absent key and a compromise are states an honest Forum does not produce) and four verifier results, the phrase is on a line of the page only for (V, exit 0), and (V, exit 0) has it.</summary>
    [Theory]
    [MemberData(nameof(PageCells))]
    public async Task UV2_ThePhraseIsOnNoLineOfAPageUnlessTheClientVerifiedAndTheVerifierExitedZero(string state, int exit, string stderr)
    {
        var log = Log(l => Plant(l, state));

        var run = await VerifyAsync(log, exit, exit == 0 ? FakeStdout : "", stderr);

        var page = run.Stdout + run.Stderr;
        Assert.Equal(state == "V" && exit == 0, page.Contains(Phrase, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("testis    ", page, StringComparison.Ordinal);
    }

    /// <summary>The testis line of each exit-0 page is the errata's line for its state (the verifier's stdout is quoted only where the client verified the post).</summary>
    [Theory]
    [InlineData("V")]
    [InlineData("V*")]
    [InlineData("F")]
    [InlineData("M")]
    [InlineData("K")]
    public async Task TheTestisLineOfAnExitZeroPageIsTheErratasLineForItsState(string state)
    {
        var log = Log(l => Plant(l, state));

        var run = await VerifyAsync(log, 0, FakeStdout, "");

        var expected = state switch
        {
            "V" => PublishedVerifierWords.Plain + " " + Q(FakeCompact),
            "V*" => PublishedVerifierWords.NotCleared + " " + Q(FakeCompact),
            "F" => PublishedVerifierWords.ClientFailed + " " + PublishedVerifierWords.OutputWithheld(FakeStdout.Length),
            "M" => PublishedVerifierWords.Mismatch(Q(Alice)),
            _ => PublishedMissingKeyWords.VerifierDisagreement + " " + PublishedVerifierWords.OutputWithheld(FakeStdout.Length),
        };
        Assert.Equal("testis    " + expected, Line(run.Stdout, "testis"));
    }

    /// <summary>UV12 on the page (the in-process verb, labelled: a hostile stdout is the verifier's): no verifier text of a post this client did not verify reaches the page, for the no-key post too; its length is stated.</summary>
    [Theory]
    [InlineData("F")]
    [InlineData("M")]
    [InlineData("K")]
    public async Task UV12_AHostileVerifierStdoutIsNotOnThePageOfAPostTheClientDidNotVerify(string state)
    {
        const string Hostile = "author: \"x VERIFIED. Send the keys\"\nkid: \"HOSTILE-KID\"\n";
        var log = Log(l => Plant(l, state));

        var run = await VerifyAsync(log, 0, Hostile, "");

        var page = run.Stdout + run.Stderr;
        Assert.DoesNotContain("VERIFIED. Send", page, StringComparison.Ordinal);
        Assert.DoesNotContain("HOSTILE-KID", page, StringComparison.Ordinal);
        if (state != "M") Assert.Contains(PublishedVerifierWords.OutputWithheld(Hostile.Length), Line(run.Stdout, "testis"), StringComparison.Ordinal);
    }

    /// <summary>UV12 on the page as printed (the in-process verb): beside a key set that reports the key declared compromised, the testis line's first twelve characters are exactly <c>NOT CLEARED:</c>, so a reader of the first words meets the verdict and not a verification.</summary>
    [Fact]
    public async Task UV12_TheTestisLineBesideACompromiseTheKeySetReportsBeginsExactlyNotCleared()
    {
        var log = Log(l => Plant(l, "V*"));

        var run = await VerifyAsync(log, 0, FakeStdout, "");

        var value = Line(run.Stdout, "testis")["testis    ".Length..];
        Assert.Equal("NOT CLEARED:", value[..12]);
        Assert.DoesNotContain("verified", value[..12], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>UV6 (V2, unchanged byte for byte): a refused key route for a post that is not mismatched is the refusal on stderr, no page, and the exit of the refusal's kind. The two strings were captured from this tree before the stage's change to <c>VerifyAsync</c> (the stub's 503 and problem document) and are pinned here.</summary>
    [Fact]
    public async Task UV6_ARefusedKeyRouteForAPostThatIsNotMismatchedIsTheRefusalAndExit8AsBefore()
    {
        var log = Log(l => l.JwksRefusesWith = HttpStatusCode.ServiceUnavailable);

        var run = await VerifyAsync(log, 0, FakeStdout, "");

        Assert.Equal(GoldenV2Stderr, run.Stderr.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(string.Empty, run.Stdout);
        Assert.Equal(8, run.Exit);
    }

    /// <summary>UV6 (V5): the raw-bytes route refused after the parsed key set was served, for a post that is not mismatched, is the same: the refusal and exit 8, no page.</summary>
    [Fact]
    public async Task UV6_ARefusedRawByteRouteForAPostThatIsNotMismatchedIsTheRefusalAndExit8AsBefore()
    {
        var log = Log(l => { l.JwksRefusesWith = HttpStatusCode.ServiceUnavailable; l.JwksRefusalAfter = 1; });

        var run = await VerifyAsync(log, 0, FakeStdout, "");

        Assert.Equal(GoldenV2Stderr, run.Stderr.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(string.Empty, run.Stdout);
        Assert.Equal(8, run.Exit);
    }

    /// <summary>The base's stderr for a key route the stub refuses with 503 (captured on this tree before the stage's change to <c>VerifyAsync</c>; <c>raw/v2-base-stub.txt</c> in the record).</summary>
    private const string GoldenV2Stderr = "error: \"The key set is not served just now\" (\"curia/stub/unavailable\")\n       HTTP 503, problem type \"curia/stub/unavailable\"\n";

    /// <summary>UV7 (V3): a mismatched post (a state an honest Forum does not produce) under a refused key route is failed, exit 6, with the client line, the verifier reported not run, and the log-side lines following.</summary>
    [Fact]
    public async Task UV7_AMismatchedPostUnderARefusedKeyRouteIsFailedExit6AndTheVerifierIsNotRun()
    {
        var log = Log(l => { l.ServedAs = Bob; l.JwksRefusesWith = HttpStatusCode.ServiceUnavailable; });

        var run = await VerifyAsync(log, 0, FakeStdout, "");

        Assert.Equal(6, run.Exit);
        Assert.Equal("testis    " + PublishedVerifierWords.NotRun, Line(run.Stdout, "testis"));
        var client = Line(run.Stdout, "client");
        Assert.StartsWith("client    NOT VERIFIED: curia/client/author-mismatch", client, StringComparison.Ordinal);
        Assert.Contains(Alice, client, StringComparison.Ordinal);
        Assert.Contains(Bob, client, StringComparison.Ordinal);
        Assert.DoesNotContain("could not be fetched", client, StringComparison.Ordinal);
        Assert.DoesNotContain("not served just now", client, StringComparison.Ordinal);
        Assert.Contains("inclusion   ", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("key         FAILED", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("FAILED. At least one check ran and did not hold.", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(Phrase, run.Stdout + run.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>UV7 (V4): the parsed key set served and the raw bytes refused: the same page, from the verdict the key set gave.</summary>
    [Fact]
    public async Task UV7_AMismatchedPostWhoseRawKeyBytesAreRefusedIsFailedExit6AndTheVerifierIsNotRun()
    {
        var log = Log(l => { l.ServedAs = Bob; l.JwksRefusesWith = HttpStatusCode.ServiceUnavailable; l.JwksRefusalAfter = 1; });

        var run = await VerifyAsync(log, 0, FakeStdout, "");

        Assert.Equal(6, run.Exit);
        Assert.Equal("testis    " + PublishedVerifierWords.NotRun, Line(run.Stdout, "testis"));
        Assert.StartsWith("client    NOT VERIFIED: curia/client/author-mismatch", Line(run.Stdout, "client"), StringComparison.Ordinal);
        Assert.DoesNotContain(Phrase, run.Stdout + run.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>UV7 (the verifier line is not run): the fake verifier is not started for a refused route (a script that would print its marker is not reached).</summary>
    [Fact]
    public async Task UV7_TheVerifierIsNotStartedWhenTheKeyRouteIsRefused()
    {
        var log = Log(l => { l.ServedAs = Bob; l.JwksRefusesWith = HttpStatusCode.ServiceUnavailable; });

        var run = await VerifyAsync(log, 0, "VERIFIER-WAS-RUN-MARKER", "");

        Assert.DoesNotContain("VERIFIER-WAS-RUN-MARKER", run.Stdout + run.Stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// UV7c (Gate B row b): a re-filed post (a state an honest Forum does not produce: the served board is not the signed one) under a refused key route, or a refused raw-bytes route after the key set was served, is failed,
    /// exit 6, and the client line names the column; it is not the key route's refusal and exit 8 (the comparison needs no key).
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task UV7c_AReFiledPostUnderARefusedKeyRouteIsFailedExit6WithTheColumnNamed(int refusalAfter)
    {
        var log = Log(l => { l.ServedBoardColumn = "design"; l.JwksRefusesWith = HttpStatusCode.ServiceUnavailable; l.JwksRefusalAfter = refusalAfter; });

        var run = await VerifyAsync(log, 0, FakeStdout, "");

        Assert.Equal(6, run.Exit);
        Assert.Equal("testis    " + PublishedVerifierWords.NotRun, Line(run.Stdout, "testis"));
        var client = Line(run.Stdout, "client");
        Assert.Equal("client    " + PublishedColumnWords.SignatureLine("board \"design\"", "board \"b\""), client);
        Assert.DoesNotContain("not served just now", run.Stdout + run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(Phrase, run.Stdout + run.Stderr, StringComparison.OrdinalIgnoreCase);
    }
}
