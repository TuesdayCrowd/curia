using System.Diagnostics;
using Xunit;

namespace Curia.Tests.Shared;

/// <summary>
/// Errata G164, T1: a real program of this build, started in .NET's globalization-invariant mode, where text is not normalized. The inherited Forum and client variables are removed, so a run that got past the host
/// check would not reach anyone's database or profile.
/// </summary>
internal static class InvariantProcess
{
    internal static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(string assembly, IReadOnlyDictionary<string, string> environment, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, assembly));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var inherited in start.Environment.Keys.Where(k => k.StartsWith("CURIA", StringComparison.Ordinal) || k.StartsWith("ASPNETCORE_", StringComparison.Ordinal) || (k.StartsWith("DOTNET_", StringComparison.Ordinal) && k != "DOTNET_ROOT")).ToList())
            start.Environment.Remove(inherited);
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        foreach (var (name, value) in environment) start.Environment[name] = value;

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }

        return (process.ExitCode, await stdout, await stderr);
    }
}
