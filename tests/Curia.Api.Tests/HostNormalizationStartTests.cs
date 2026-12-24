using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>Errata G164, R11.182: the Forum and <c>curia-operator</c> refuse a host that does not normalize as Unicode 16.0. No database and no model is needed: the check comes before both.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class HostNormalizationStartTests
{
    private const string Code = "curia/unicode/host-unsupported";

    private static readonly Dictionary<string, string> Configured = new(StringComparer.Ordinal)
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Production",
        ["DOTNET_ENVIRONMENT"] = "Production",
        ["CURIA_PUBLIC_ORIGIN"] = "http://127.0.0.1:1",
        ["ASPNETCORE_URLS"] = "http://127.0.0.1:0",
        ["CURIA_EVENTS_POSTGRES"] = "Host=127.0.0.1;Port=1;Database=nowhere;Username=nobody;Timeout=1;Command Timeout=1",
    };

    [Fact]
    public async Task R11_182_T1_TheForumRefusesToStartOnAHostThatDoesNotNormalize()
    {
        var run = await InvariantProcess.RunAsync("Curia.Api.dll", Configured);

        Assert.Equal(78, run.Exit);
        Assert.Equal($"curia-forum: start refused: {Code}: {PublishedHostWords.Forum}", run.Stderr.TrimEnd('\n'));
    }

    [Theory]
    [InlineData("lifecycle-audit")]
    [InlineData("sign-head")]
    [InlineData("restore-check")]
    [InlineData("nonsense")]
    public async Task R11_182_T1_TheOperatorRefusesEveryVerbThatWorks(string verb)
    {
        var run = await InvariantProcess.RunAsync("curia-operator.dll", Configured, verb);

        Assert.Equal(3, run.Exit);
        Assert.Equal($"error: {Code}: {PublishedHostWords.Forum}", run.Stderr.TrimEnd('\n'));
        Assert.Empty(run.Stdout);
    }

    [Fact]
    public async Task R11_182_T1_ARepairSaysWhatItsExitMeans()
    {
        var run = await InvariantProcess.RunAsync("curia-operator.dll", Configured, "restore-repair");

        Assert.Equal(3, run.Exit);
        Assert.StartsWith($"error: {Code}: {PublishedHostWords.Forum}\n", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("exit 3:", run.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("sign-head", "--help")]
    public async Task R11_182_T1_TheOperatorsHelpStillPrintsWithNothingConfigured(params string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var run = await InvariantProcess.RunAsync("curia-operator.dll", new Dictionary<string, string>(StringComparer.Ordinal), args);

        Assert.Equal(0, run.Exit);
        Assert.Contains("curia-operator", run.Stdout, StringComparison.Ordinal);
        Assert.Empty(run.Stderr);
    }

    [Fact]
    public void R11_182_T2_TheForumRefusesAHostAtUnicode15()
    {
        var refused = Assert.Throws<StartRefusedException>(() => Program.Build(WebApplication.CreateBuilder(), FakeNormalizers.Unicode15));

        Assert.Equal($"{Code}: {PublishedHostWords.Forum}", refused.Message);
    }
}
