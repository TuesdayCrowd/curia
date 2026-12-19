using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// KMK15 (iii), errata G140 (R11.161): <see cref="SignatureCheck.Verify"/> compares the signed envelope's author with the attribution the key set was fetched for, so every key-fetching caller must ask the key route for exactly
/// <c>post.Provenance.Author</c> and for no other agent. Recorded at the stub for the two verbs that fetch a key set in this assembly (<c>read</c> through <c>VerifyAllAsync</c>, <c>verify</c> through <c>VerifyAsync</c>);
/// the verifier class and the tool adapter are held beside it.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class KeyRouteAgentTests
{
    private sealed class NonDisposing(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) => base.Dispose(false);
    }

    private static async Task<int> RunAsync(StubLog log, params string[] args)
    {
        var savedHome = Environment.GetEnvironmentVariable("CURIA_CLIENT_HOME");
        var savedFactory = Program.HttpClientFactory;
        try
        {
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", log.Home);
            Program.HttpClientFactory = forum => new HttpClient(new NonDisposing(log.Handler)) { BaseAddress = forum, Timeout = TimeSpan.FromSeconds(30) };
            return (await ConsoleCapture.CaptureAsync(() => Program.RunAsync(args)).ConfigureAwait(false)).Exit;
        }
        finally
        {
            Program.HttpClientFactory = savedFactory;
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", savedHome);
        }
    }

    [Theory]
    [InlineData("read")]
    [InlineData("verify")]
    public async Task KMK15_TheVerbAsksTheKeyRouteForExactlyThePostsAttribution(string verb)
    {
        using var log = new StubLog();

        _ = await RunAsync(log, verb, StubLog.PostId, "--forum", StubLog.Forum.ToString());

        var asked = log.Queries.Where(q => q.Contains("agent=", StringComparison.Ordinal)).Distinct().ToList();
        Assert.NotEmpty(asked);
        Assert.All(asked, q => Assert.Contains("agent=" + Uri.EscapeDataString(StubLog.Author), q, StringComparison.Ordinal));
        Assert.DoesNotContain(asked, q => q.Contains("mallory", StringComparison.Ordinal));
    }
}
