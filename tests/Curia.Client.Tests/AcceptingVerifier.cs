namespace Curia.Client.Tests;

/// <summary>
/// A stand-in for <c>curia-testis</c> that accepts whatever it is given, set as <c>CURIA_TESTIS_BIN</c> for one run: <c>curia verify</c> counts the verifier's outcome in its exit, so a probe of that
/// exit needs one, and this assembly must not need the Rust build. The real binary is held by its own tests; this stands for its acceptance only.
/// </summary>
internal sealed class AcceptingVerifier : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("curia-testis-standin-").FullName;
    private readonly string? _saved = Environment.GetEnvironmentVariable("CURIA_TESTIS_BIN");

    /// <param name="exit">The stand-in's exit: 0 accepts; 1 is a signature the verifier rejects.</param>
    internal AcceptingVerifier(int exit = 0)
    {
        var path = Path.Combine(_directory, "accept.sh");
        File.WriteAllText(path, $"#!/bin/sh\necho stand-in\necho stand-in >&2\nexit {exit}\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("CURIA_TESTIS_BIN", path);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CURIA_TESTIS_BIN", _saved);
        Directory.Delete(_directory, recursive: true);
    }
}
