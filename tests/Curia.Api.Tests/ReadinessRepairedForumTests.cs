using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G126 (R11.149): readiness reads the repaired Forum's two checks as the operator tool states them. R18 passes with a warning naming each identity on exit 9 (so the report exits 9), fails on 7, and the worst
/// of several files (one per repair) wins; R10, given each file, passes without a warning when the audit says every skipped row is superseded or orphaned, and fails as before on an unexplained one. The operator tool
/// is a script that prints what the real one prints, so what is under test is only how the script reads it.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReadinessRepairedForumTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static async Task<(int Exit, string Row)> RunAsync(string only, string script, params string[] files)
    {
        var dir = Path.Combine(Path.GetTempPath(), "rrf-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        var fake = Path.Combine(dir, "operator.sh");
        await File.WriteAllTextAsync(fake, "#!/bin/sh\n" + script + "\n", Ct);
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in (string[])["-I", Path.Combine(Repo(), "tools", "deploy", "readiness.py"), "--origin", "http://127.0.0.1:1", "--allow-http", "--only", only, "--timeout", "2", "--operator-cmd", "sh " + fake])
            start.ArgumentList.Add(a);
        foreach (var f in files) { start.ArgumentList.Add("--restore-obligations"); start.ArgumentList.Add(Path.Combine(dir, f)); }
        start.Environment["CURIA_EVENTS_POSTGRES"] = "Host=nowhere";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("python3 is required (this fails, never skips)");
        var stdout = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, stdout.Split('\n').First(l => l.StartsWith(only, StringComparison.Ordinal)));
    }

    private const string AgentOpen =
        "echo 'obligation 3  open  agent.enrolled  subject \"urn:curia:agent:lost\"  a root for a new identifier does not exist yet  owed by an agent: x'\n"
        + "echo 'restore-obligations  open 1  done 2  open operator 0  open agent 1'\nexit 9";

    [Fact]
    public async Task SRC6_ExitNineIsAPassThatWarnsAndNamesTheIdentity()
    {
        var (_, row) = await RunAsync("R18", AgentOpen, "a.json");

        Assert.Contains("PASS", row, StringComparison.Ordinal);
        Assert.Contains("warning: ", row, StringComparison.Ordinal);
        Assert.Contains("\"urn:curia:agent:lost\"", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SRC6_ExitSevenStillFailsAndAnExitTheScriptDoesNotKnowIsNotCheckedNeverAPass()
    {
        var (sevenExit, seven) = await RunAsync("R18", "echo 'restore-obligations  open 1  done 0  open operator 1  open agent 0'\nexit 7", "a.json");
        var (_, three) = await RunAsync("R18", "exit 3", "a.json");

        Assert.Contains("FAIL", seven, StringComparison.Ordinal);
        Assert.NotEqual(0, sevenExit);
        Assert.Contains("NOT CHECKED", three, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SRC6_WithSeveralFilesTheWorstVerdictWinsAndEachFileIsRead()
    {
        var script = "case \"$*\" in *b.json*) echo 'restore-obligations  open 1  done 0  open operator 1  open agent 0'; exit 7;; *) echo 'restore-obligations  open 0  done 1  open operator 0  open agent 0'; exit 0;; esac";
        var (_, row) = await RunAsync("R18", script, "a.json", "b.json");
        var (_, clean) = await RunAsync("R18", script, "a.json", "a2.json");

        Assert.Contains("FAIL", row, StringComparison.Ordinal);
        Assert.Contains("PASS", clean, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SSU6_WithTheFileASupersededOrOrphanedRowIsACleanPassNamingTheCountsAndWithoutTheFileASkipIsAFail()
    {
        var script = "case \"$*\" in *--obligations*) echo 'honoured 14  skipped 0  superseded 4  orphaned 1'; echo 'superseded  log_index=12  type=moderation.applied  aggregate=\"x\"  by obligation 2'; exit 0;; "
            + "*) echo 'honoured 14  skipped 4'; exit 7;; esac";
        var (_, with) = await RunAsync("R10", script, "a.json");
        var (_, without) = await RunAsync("R10", script);

        Assert.Contains("PASS", with, StringComparison.Ordinal);
        Assert.DoesNotContain("warning: ", with, StringComparison.Ordinal);
        Assert.Contains("1 skipped row(s) superseded", with, StringComparison.Ordinal);
        Assert.Contains("FAIL", without, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SSU6_EveryFileIsPassedToTheAuditAndAnUnexplainedSkipStillFailsWithTheFile()
    {
        var (_, row) = await RunAsync("R10", "case \"$*\" in *a.json*b.json*) echo 'honoured 14  skipped 1  superseded 2  orphaned 0'; exit 7;; *) echo 'honoured 14  skipped 0'; exit 0;; esac", "a.json", "b.json");

        Assert.Contains("FAIL", row, StringComparison.Ordinal);
        Assert.Contains("skipped 1", row, StringComparison.Ordinal);
    }
}
