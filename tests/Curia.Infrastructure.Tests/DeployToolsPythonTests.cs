using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// RSD0 (errata G106, plan Amendment 1, A1): the Python tests of <c>tools/deploy</c> were run by nothing, so a probe nobody runs was the drill's only test. This wrapper runs each file the way the file runs itself
/// (<c>python3 -I tools/deploy/&lt;file&gt;</c>, the file's own <c>unittest.main</c>: <c>-I</c> removes the working directory from the path, so <c>-m unittest</c> cannot import the file) and <b>fails, never skips</b>,
/// on a non-zero exit or on fewer tests than the file defines (a count read from the file, so a module that imports and runs nothing is red). It needs <c>python3</c> (a tool the repository already requires: the external-signer
/// tests) and the Postgres these tests already need: the drill's database probes read <c>CURIA_TEST_POSTGRES</c> and <c>psql</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed partial class DeployToolsPythonTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    [Theory]
    [InlineData("test_deploy_tools.py")]
    [InlineData("test_soak_tools.py")]
    public async Task G106_RSD0_ThePythonTestsOfToolsDeployRunInTheBuildAndEveryTestRuns(string file)
    {
        var path = Path.Combine(RepoRoot(), "tools", "deploy", file);
        Assert.True(File.Exists(path), $"{file} does not exist");
        var defined = TestDefinition().Count(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.True(defined > 0, $"{file} defines no test");

        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add(path);
        start.Environment["CURIA_TEST_POSTGRES"] = PostgresTestEnvironment.ResolveAdminConnectionString();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("python3 did not start");
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        var err = await stderr;
        _ = await stdout;
        Assert.True(process.ExitCode == 0, $"python3 -I tools/deploy/{file} exited {process.ExitCode}:\n{err}");
        var ran = RanLine().Match(err);
        Assert.True(ran.Success, $"python3 printed no 'Ran N tests' line:\n{err}");
        var count = int.Parse(ran.Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(count >= defined, $"{file} defines {defined} tests and the run reports {count}");
    }

    [GeneratedRegex(@"^\s+def test_\w+\(", RegexOptions.Multiline)]
    private static partial Regex TestDefinition();

    [GeneratedRegex(@"^Ran (\d+) tests? in", RegexOptions.Multiline)]
    private static partial Regex RanLine();
}
