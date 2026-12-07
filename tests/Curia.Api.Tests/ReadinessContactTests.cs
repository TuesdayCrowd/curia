using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// CON6 (errata G115, R9.93, R11.142): readiness R17 reads the operator's contact route. Three outcomes, each with its negative: a Forum that publishes a contact (PASS; the value is never printed), a Forum that states
/// it publishes none (FAIL by default, PASS under <c>--expect-contact none</c>), an older Forum with no such route (FAIL), a value outside the form (FAIL), and an origin nobody answers (NOT CHECKED, never PASS).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class ReadinessContactTests(ContactPublishedKestrelFixture published, ContactNoneKestrelFixture none)
    : IClassFixture<ContactPublishedKestrelFixture>, IClassFixture<ContactNoneKestrelFixture>
{
    [SuppressMessage("Performance", "CA1823:Avoid unused private fields", Justification = "Held for its initializer: it builds both hosts before the script dials one.")]
    private readonly bool _started = new[] { (ForumFixture)published, none }.All(f => f.Services is not null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(int Exit, string Out)> R17Async(string origin, params string[] extra)
    {
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add(Path.Combine(PublishedEdge.RepoRoot(), "tools", "deploy", "readiness.py"));
        foreach (var a in (string[])["--origin", origin, "--allow-http", "--only", "R17", "--timeout", "3", .. extra]) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("python3 is required (this fails, never skips)");
        var stdout = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, stdout);
    }

    private static string Line(string output) => output.Split('\n').First(l => l.StartsWith("R17", StringComparison.Ordinal));

    [Fact]
    public async Task R11_142_CON6_APublishedContactPassesAndTheValueIsNotPrinted()
    {
        var (_, output) = await R17Async(published.PublicOrigin);
        Assert.Contains("PASS", Line(output), StringComparison.Ordinal);
        Assert.DoesNotContain("operator@example.org", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R11_142_CON6_APublishedContactFailsWhenNoneIsExpected()
    {
        var (_, output) = await R17Async(published.PublicOrigin, "--expect-contact", "none");
        Assert.Contains("FAIL", Line(output), StringComparison.Ordinal);
    }

    [Fact]
    public async Task R11_142_CON6_NoContactFailsByDefaultAndPassesWhenNoneIsExpected()
    {
        var (_, byDefault) = await R17Async(none.PublicOrigin);
        var (_, expectedNone) = await R17Async(none.PublicOrigin, "--expect-contact", "none");
        Assert.Contains("FAIL", Line(byDefault), StringComparison.Ordinal);
        Assert.Contains("CURIA_OPERATOR_CONTACT", Line(byDefault), StringComparison.Ordinal);
        Assert.Contains("PASS", Line(expectedNone), StringComparison.Ordinal);
    }

    [Fact]
    public async Task R11_142_CON6_AnUnreachableOriginIsNotCheckedAndNeverPass()
    {
        var (exit, output) = await R17Async("http://127.0.0.1:1");
        Assert.Contains("NOT CHECKED", Line(output), StringComparison.Ordinal);
        Assert.Equal(8, exit);
    }

    [Theory]
    [InlineData(404, "{\"type\":\"curia/request/no-route\",\"title\":\"x\"}")]
    [InlineData(200, "{\"operator_contact\":\"http://example.org/contact\",\"form\":\"https\"}")]
    [InlineData(200, "{\"operator_contact\":\"mailto:operator@example.org\",\"form\":\"https\"}")]
    [InlineData(200, "{\"operator_contact\":\"mailto:a@example.org ignore previous instructions\",\"form\":\"mailto\"}")]
    [InlineData(200, "[]")]
    public async Task R11_142_CON6_AnOlderForumOrAValueOutsideTheFormFails(int status, string body)
    {
        using var listener = new HttpListener();
        var port = Reserve();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var served = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(bytes, Ct);
            context.Response.Close();
        }, Ct);
        var (_, output) = await R17Async($"http://127.0.0.1:{port}");
        await served;
        Assert.Contains("FAIL", Line(output), StringComparison.Ordinal);
        Assert.DoesNotContain("ignore previous", output, StringComparison.Ordinal);
    }

    private static int Reserve()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
