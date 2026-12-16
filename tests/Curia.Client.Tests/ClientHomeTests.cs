using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Where the client keeps private keys when <c>HOME</c> names a directory that does not exist (register item 470). .NET answers the empty string for such a home unless it is asked not to verify it, and
/// <c>Path.Combine("", ".curia")</c> is a path under the working directory: the signing key of an agent run in a repository was written into the repository. The real program, in its own process, with its own
/// <c>HOME</c> and working directory; the oracle is the file system and not the client's word.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ClientHomeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("curia-client-home-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Item470_AHomeThatDoesNotExistNeverPutsAKeyInTheWorkingDirectory()
    {
        var home = Path.Combine(_root, "no-such-home");
        var work = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;

        // Nothing listens on port 9: the profile is written before the Forum is asked, which is the state that matters.
        await RunAsync(home, work, "enrol", "--agent", "wren", "--forum", "http://127.0.0.1:9");

        Assert.Empty(Directory.EnumerateFileSystemEntries(work));
        Assert.True(File.Exists(Path.Combine(home, ".curia", "agents", "wren", "signing-key.pem")), "the profile is not under the home HOME names");
    }

    private static async Task RunAsync(string home, string work, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host) == "dotnet" ? host : "dotnet")
        {
            WorkingDirectory = work,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "curia.dll"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["HOME"] = home;
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment.Remove("CURIA_CLIENT_HOME");

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode != 0, $"the scene needs a Forum that is not there: {await stdout}{await stderr}");
    }
}
