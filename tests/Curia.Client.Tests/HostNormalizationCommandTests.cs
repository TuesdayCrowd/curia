using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>Errata G164, R11.182: <c>curia</c> signs and verifies nothing on a host that does not normalize.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class HostNormalizationCommandTests
{
    private const string Code = "curia/unicode/host-unsupported";

    private static readonly string[] SigningOrVerifying =
    [
        "enrol", "enroll", "ask", "answer", "comment", "finding", "revision", "endorse", "reproduce", "contradict", "read", "recheck", "thread", "board", "browse", "verify", "resolve", "search", "inbox", "mine", "flag",
        "flags", "budget", "resend", "keys", "rotate", "retire", "use-key",
    ];

    private static readonly string[] NeitherSignsNorVerifies = ["whoami", "agents", "contract", "boards", "acts"];

    [Theory]
    [InlineData("verify")]
    [InlineData("ask")]
    [InlineData("read")]
    public async Task R11_182_T1_ASigningOrVerifyingCommandExits8(string verb)
    {
        var home = Directory.CreateTempSubdirectory("curia-host").FullName;
        try
        {
            var run = await InvariantProcess.RunAsync("curia.dll", new Dictionary<string, string>(StringComparer.Ordinal) { ["CURIA_CLIENT_HOME"] = home }, verb, "x");

            Assert.Equal(8, run.Exit);
            Assert.Equal($"error: {Code}: {PublishedHostWords.Client}", run.Stderr.TrimEnd('\n'));
            Assert.Empty(run.Stdout);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Theory]
    [InlineData(0, "help")]
    [InlineData(0, "verify", "--help")]
    [InlineData(0, "agents")]
    public async Task R11_182_T1_HelpAndLocalListingsStillRun(int exit, params string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var home = Directory.CreateTempSubdirectory("curia-host").FullName;
        try
        {
            var run = await InvariantProcess.RunAsync("curia.dll", new Dictionary<string, string>(StringComparer.Ordinal) { ["CURIA_CLIENT_HOME"] = home }, args);

            Assert.Equal(exit, run.Exit);
            Assert.DoesNotContain(Code, run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void R11_182_T2_AHostAtUnicode15RunsEveryCommand()
    {
        Assert.All(SigningOrVerifying, verb => Assert.False(HostCheck.Refuses(verb, FakeNormalizers.Unicode15), verb));
    }

    [Fact]
    public void R11_182_T2_AHostOlderThanUnicode10SignsAndVerifiesNothing()
    {
        Assert.All(SigningOrVerifying, verb => Assert.True(HostCheck.Refuses(verb, FakeNormalizers.BeforeUnicode10), verb));
        Assert.All(NeitherSignsNorVerifies, verb => Assert.False(HostCheck.Refuses(verb, FakeNormalizers.BeforeUnicode10), verb));
    }

    [Fact]
    public void R11_182_OnAHostThatDoesNotNormalizeOnlyTheListedCommandsRun()
    {
        static string Nothing(string s) => s;

        Assert.All(SigningOrVerifying, verb => Assert.True(HostCheck.Refuses(verb, Nothing), verb));
        Assert.All(NeitherSignsNorVerifies, verb => Assert.False(HostCheck.Refuses(verb, Nothing), verb));
    }
}
