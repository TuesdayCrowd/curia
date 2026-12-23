using System.Diagnostics;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// <c>/bin/sh</c>, as an oracle for what a shell makes of a line this client prints (R10.65, errata
/// G17). It knows nothing of the rule it checks, which is the point: a check computed from the
/// implementation would agree with the implementation.
/// </summary>
internal static class PosixShell
{
    /// <summary>What <paramref name="script"/> printed, one line per element; the script must succeed.</summary>
    internal static List<string> Run(string script)
    {
        var start = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);

        using var shell = Process.Start(start) ?? throw new InvalidOperationException("/bin/sh did not start");
        var stderr = shell.StandardError.ReadToEndAsync();
        var stdout = shell.StandardOutput.ReadToEnd();
        shell.WaitForExit();
        Assert.True(shell.ExitCode == 0, $"/bin/sh exited {shell.ExitCode}: {stderr.Result}");

        return [.. stdout.Split('\n')[..^1]];
    }

    /// <summary>The arguments a shell passes to <c>curia</c> when it runs <paramref name="command"/>.</summary>
    internal static string[] Argv(string command) =>
        [.. Run("curia() { for a in \"$@\"; do printf '%s\\n' \"$a\"; done; }; " + command)];

    /// <summary>
    /// Many spans in ONE shell (errata G153's feed table spawned one shell per span, which timed out under the solution-wide run's load). Each span is evaluated in a forked subshell
    /// (<c>( eval '&lt;span&gt;' )</c>, so a span that does not parse spoils only itself) with <c>curia</c> a function that prints every argument as <c>&lt;byte length&gt;:&lt;argument&gt;</c> and a line
    /// <c>END:&lt;status&gt;</c> after the span, read back by the byte length, never by splitting on spaces or lines. LIKE <see cref="Argv"/> this EVALUATES the span (it is how a shell reads what the
    /// client printed, which is the point): a hostile value that was not quoted would run. Nothing escapes the test directory: the shell's working directory is a fresh temporary one, and every file a span
    /// created in it is returned, so a hostile <c>$(touch pwned)</c> is caught there and never left in the repository.
    /// The script reaches the shell as a FILE, not as an argument (Linux refuses one argument over 128 KiB) and not on standard input (a span could read the rest of it); the file has a directory of its own,
    /// because everything in the working directory is reported as something a span created.
    /// </summary>
    internal static (List<(int Status, string[] Args)> Results, List<string> Created) ArgvMany(IReadOnlyList<string> spans)
    {
        var script = new System.Text.StringBuilder("export LC_ALL=C\ncuria() { for a in \"$@\"; do printf '%s:%s\\n' \"${#a}\" \"$a\"; done; }\nrun() { ( eval \"$1\" ) 2>/dev/null; printf 'END:%s\\n' \"$?\"; }\n");
        foreach (var span in spans) script.Append("run '").Append(span.Replace("'", "'\\''", StringComparison.Ordinal)).Append("'\n");

        var directory = Directory.CreateTempSubdirectory("curia-posix-shell-").FullName;
        var scriptDirectory = Directory.CreateTempSubdirectory("curia-posix-script-").FullName;
        try
        {
            var scriptFile = Path.Combine(scriptDirectory, "spans.sh");
            File.WriteAllText(scriptFile, script.ToString());
            var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = directory };
            start.ArgumentList.Add(scriptFile);
            using var shell = Process.Start(start) ?? throw new InvalidOperationException("/bin/sh did not start");
            var stderr = shell.StandardError.ReadToEndAsync();
            using var memory = new MemoryStream();
            shell.StandardOutput.BaseStream.CopyTo(memory);
            shell.WaitForExit();
            Assert.True(shell.ExitCode == 0, $"/bin/sh exited {shell.ExitCode}: {stderr.Result}");

            var bytes = memory.ToArray();
            var results = new List<(int, string[])>();
            var args = new List<string>();
            var at = 0;
            while (at < bytes.Length)
            {
                if (bytes[at] == (byte)'E')
                {
                    var end = Array.IndexOf(bytes, (byte)'\n', at);
                    results.Add((int.Parse(System.Text.Encoding.ASCII.GetString(bytes, at + 4, end - at - 4), System.Globalization.CultureInfo.InvariantCulture), [.. args]));
                    args.Clear();
                    at = end + 1;
                    continue;
                }

                var colon = Array.IndexOf(bytes, (byte)':', at);
                var length = int.Parse(System.Text.Encoding.ASCII.GetString(bytes, at, colon - at), System.Globalization.CultureInfo.InvariantCulture);
                args.Add(System.Text.Encoding.UTF8.GetString(bytes, colon + 1, length));
                at = colon + 1 + length + 1;
            }

            Assert.Equal(spans.Count, results.Count);
            return (results, [.. Directory.EnumerateFileSystemEntries(directory).Select(e => Path.GetFileName(e) ?? e)]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            Directory.Delete(scriptDirectory, recursive: true);
        }
    }
}
