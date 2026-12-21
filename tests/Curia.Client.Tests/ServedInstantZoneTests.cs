using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G148 (R6.31 (rev. 2)): a verdict on a served instant does not depend on the reader's time zone. .NET reads the machine's zone once per process, so one process cannot be run under four zones: each probe here
/// starts a child process of this test assembly (the shape of <c>HeadStoreLockTests.RunChildAsync</c>: the host from <c>DOTNET_HOST_PATH</c>, else <c>dotnet</c>; one fact selected by <c>-method</c>; 60 s, killed with its tree)
/// with <c>TZ</c> in its environment, and compares what the children report. The parent asserts each child's own offset first: a host with no tz database reads every zone as UTC and the probe would be quiet.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedInstantZoneTests
{
    private const string OutVariable = "CURIA_IS1_OUT";

    /// <summary>The four zones and the offset each must report from the child (UTC, Tokyo, Los Angeles in January, Kolkata).</summary>
    private static readonly (string Zone, string Offset)[] Zones =
    [
        ("Asia/Tokyo", "09:00:00"),
        ("UTC", "00:00:00"),
        ("America/Los_Angeles", "-08:00:00"),
        ("Asia/Kolkata", "05:30:00"),
    ];

    private const string UntilZ = "2026-01-01T00:00:00Z";
    private const string From = "1970-01-01T00:00:00.0000000+00:00";

    /// <summary>The child. It returns at once when its variable is unset (a normal run: the parent's assertions carry the information); otherwise it verifies one post three ways and writes one line each.</summary>
    [Fact]
    public void IS1_Child_ReportsTheVerdictUnderThisProcessesZone()
    {
        if (Environment.GetEnvironmentVariable(OutVariable) is not { Length: > 0 } path) return;

        using var signer = new ScreenSigner();
        var post = signer.Question("t");
        var key = signer.Jwks()[0] with { NotBefore = From, NotAfter = UntilZ };
        var lines = new List<string>
        {
            $"TZ={Environment.GetEnvironmentVariable("TZ")} local={TimeZoneInfo.Local.Id} offset={TimeZoneInfo.Local.GetUtcOffset(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))}",
        };
        foreach (var (name, served) in new[] { ("offsetless", "2026-01-01T00:30:00"), ("Z", "2026-01-01T00:30:00Z"), ("plus09", "2026-01-01T09:30:00+09:00") })
        {
            var verdict = SignatureCheck.Verify(post with { ServerTs = served }, [key]);
            lines.Add($"{name} outcome={verdict.Outcome} detail={verdict.Detail}");
        }

        File.WriteAllLines(path, lines);
    }

    [Fact]
    public async Task IS1_TheVerdictOnAnOffsetLessInstantIsTheSameInEveryZone_AndTheControlsAreFailedInEveryZone()
    {
        var reports = new Dictionary<string, string[]>();
        foreach (var (zone, offset) in Zones)
        {
            var lines = await RunChildAsync(zone);
            Assert.True(lines.Length == 4, $"{zone}: the child wrote {lines.Length} lines");
            Assert.True(lines[0].EndsWith($"offset={offset}", StringComparison.Ordinal), $"{zone}: the child's own offset is not {offset} (a host with no tz database?): {lines[0]}");
            reports[zone] = lines;
        }

        // The control, both sides: the same instant with an offset is past the key's end in every zone, spelled with Z or +09:00.
        foreach (var (zone, lines) in reports)
        {
            Assert.True(lines[2].Contains("outcome=Failed", StringComparison.Ordinal), $"{zone}: {lines[2]}");
            Assert.True(lines[3].Contains("outcome=Failed", StringComparison.Ordinal), $"{zone}: {lines[3]}");
        }

        // The offset-less instant: could not be checked, and the same bytes in every zone.
        var outcomes = string.Join(", ", reports.Select(r => $"{r.Key} {r.Value[1].Split(' ')[1]}"));
        Assert.True(reports.Values.All(l => l[1].StartsWith("offsetless outcome=CouldNotCheck ", StringComparison.Ordinal)), $"the offset-less instant's outcome by zone: {outcomes}");

        Assert.Single(reports.Values.Select(l => l[1]).Distinct(StringComparer.Ordinal));
    }

    private static async Task<string[]> RunChildAsync(string zone)
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), "curia-is1-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } set
                ? set
                : Environment.ProcessPath is { } self && string.Equals(Path.GetFileNameWithoutExtension(self), "dotnet", StringComparison.Ordinal) ? self : "dotnet";

            var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Curia.Client.Tests.dll"));
            start.ArgumentList.Add("-method");
            start.ArgumentList.Add($"{typeof(ServedInstantZoneTests).FullName}.{nameof(IS1_Child_ReportsTheVerdictUnderThisProcessesZone)}");
            start.ArgumentList.Add("-noColor");
            start.Environment["TZ"] = zone;
            start.Environment[OutVariable] = path;

            using var child = Process.Start(start) ?? throw new InvalidOperationException($"{host} did not start for {zone}");
            var output = child.StandardOutput.ReadToEndAsync(ct);
            var error = child.StandardError.ReadToEndAsync(ct);
            try
            {
                await child.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
            }
            catch (TimeoutException)
            {
                child.Kill(entireProcessTree: true);
                throw;
            }

            var text = await output + await error;
            Assert.True(File.Exists(path), $"{zone}: the child exited {child.ExitCode} and wrote no file (a misspelled method name selects no test and exits 0): {text}");
            return await File.ReadAllLinesAsync(path, ct);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ---- IS7e: whoami's enrolled line, the real command, one process per zone ----

    private static async Task<(int Exit, string Stdout)> WhoamiAsync(string zone, string enrolledAt)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("curia-is7e-").FullName;
        try
        {
            var store = new ProfileStore(home);
            Assert.True(store.Create("b", "urn:curia:agent:b", "b-1", new Uri("http://forum.test")).TryGetValue(out var agent, out var error), error?.Type);
            using (agent) store.RecordEnrollment(agent!.Profile, enrolledAt);

            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "curia.dll"));
            start.ArgumentList.Add("whoami");
            start.ArgumentList.Add("--agent");
            start.ArgumentList.Add("b");
            start.Environment["CURIA_CLIENT_HOME"] = home;
            start.Environment["TZ"] = zone;
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
            _ = await stderr;
            return (process.ExitCode, (await stdout).Replace(home, "<home>", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task IS7e_WhoamiNamesAnOffsetLessEnrolledAtAndSaysNoAge_ByteEqualInTwoZones()
    {
        var tokyo = await WhoamiAsync("Asia/Tokyo", "2026-01-01T00:30:00");
        var utc = await WhoamiAsync("UTC", "2026-01-01T00:30:00");

        Assert.Equal(0, tokyo.Exit);
        Assert.Contains("\nenrolled  \"2026-01-01T00:30:00\"\n", "\n" + tokyo.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("day(s) ago", tokyo.Stdout, StringComparison.Ordinal);
        Assert.Equal(tokyo.Stdout, utc.Stdout);
    }

    [Fact]
    public async Task IS7e_Control_WhoamiPrintsTodaysLineForAnInstantWithAnOffset()
    {
        var (exit, stdout) = await WhoamiAsync("Asia/Tokyo", "2026-01-01T00:00:00Z");

        Assert.Equal(0, exit);
        Assert.Matches("enrolled  \"2026-01-01T00:00:00Z\"  \\(\\d+ day\\(s\\) ago\\)", stdout);
    }
}
