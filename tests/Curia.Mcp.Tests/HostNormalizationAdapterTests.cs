using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>Errata G164, R11.182: <c>curia-mcp</c> does not start on a host that does not normalize.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class HostNormalizationAdapterTests
{
    [Fact]
    public async Task R11_182_T1_TheAdapterDoesNotStartOnAHostThatDoesNotNormalize()
    {
        var run = await InvariantProcess.RunAsync("curia-mcp.dll", new Dictionary<string, string>(StringComparer.Ordinal));

        Assert.Equal(1, run.Exit);
        Assert.Equal($"curia/unicode/host-unsupported: {PublishedHostWords.Client}", run.Stderr.TrimEnd('\n'));
        Assert.Empty(run.Stdout);
    }
}
