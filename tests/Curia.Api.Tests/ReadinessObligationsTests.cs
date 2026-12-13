using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// RDO1 to RDO5 (errata G122, R11.110 (add.), Task 8): readiness R18. The operator tool is replaced by a script that prints a summary line and exits as told, so what is under test is readiness's reading of the verb's exit,
/// not the verb. Without the flag the row is a PASS that says it was not asked; an open obligation FAILs and says not to announce; a verb that could not run is NOT CHECKED and never PASS.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReadinessObligationsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static async Task<(int Exit, string Row)> R18Async(int? fakeExit, bool withFlag = true, bool withDatabase = true)
    {
        var dir = Path.Combine(Path.GetTempPath(), "rdo-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        var fake = Path.Combine(dir, "operator.sh");
        await File.WriteAllTextAsync(fake, $"#!/bin/sh\necho 'restore-obligations  open 2  done 1'\nexit {fakeExit ?? 0}\n", Ct);
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in (string[])["-I", Path.Combine(Repo(), "tools", "deploy", "readiness.py"), "--origin", "http://127.0.0.1:1", "--allow-http", "--only", "R18", "--timeout", "2", "--operator-cmd", "sh " + fake])
            start.ArgumentList.Add(a);
        if (withFlag) { start.ArgumentList.Add("--restore-obligations"); start.ArgumentList.Add(Path.Combine(dir, "obligations.json")); }
        start.Environment.Remove("CURIA_EVENTS_POSTGRES");
        if (withDatabase) start.Environment["CURIA_EVENTS_POSTGRES"] = "Host=nowhere";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("python3 is required (this fails, never skips)");
        var stdout = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, stdout.Split('\n').First(l => l.StartsWith("R18", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RDO1_WithoutTheFlagItIsAPassThatSaysItWasNotAskedAndCannotTellWhetherTheLogWasRepaired()
    {
        var (_, row) = await R18Async(null, withFlag: false);
        Assert.Contains("PASS", row, StringComparison.Ordinal);
        Assert.Contains("was not given", row, StringComparison.Ordinal);
        Assert.Contains("cannot tell whether this log was ever repaired", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RDO2_AllObligationsDoneIsAPass()
    {
        var (_, row) = await R18Async(0);
        Assert.Contains("PASS", row, StringComparison.Ordinal);
        Assert.Contains("restore-obligations exit 0", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RDO3_AnOpenObligationFailsNamesTheCountAndTheCommandAndSaysNotToAnnounce()
    {
        var (exit, row) = await R18Async(7);
        Assert.Contains("FAIL", row, StringComparison.Ordinal);
        Assert.Contains("open 2", row, StringComparison.Ordinal);
        Assert.Contains("do not announce this Forum", row, StringComparison.Ordinal);
        Assert.Contains("curia-operator restore-obligations", row, StringComparison.Ordinal);
        Assert.NotEqual(0, exit);
    }

    [Fact]
    public async Task RDO4_AVerbThatCouldNotReadTheDatabaseOrTheFileIsNotCheckedAndNeverAPass()
    {
        var (_, eight) = await R18Async(8);
        Assert.Contains("NOT CHECKED", eight, StringComparison.Ordinal);
        var (_, two) = await R18Async(2);
        Assert.Contains("NOT CHECKED", two, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RDO5_WithoutTheDatabaseVariableItIsNotChecked()
    {
        var (_, row) = await R18Async(0, withDatabase: false);
        Assert.Contains("NOT CHECKED", row, StringComparison.Ordinal);
    }
}
