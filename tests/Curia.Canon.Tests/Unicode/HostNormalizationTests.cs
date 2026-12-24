using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Unicode;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Canon.Tests.Unicode;

/// <summary>Errata G164, R11.182: the host's normalizer is judged by what it does.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class HostNormalizationTests
{
    [Fact]
    public void R11_182_TheBuildHostNormalizesAndComposesUnicode16()
    {
        Assert.True(HostNormalization.Normalizes());
        Assert.True(HostNormalization.ComposesUnicode16());
    }

    [Fact]
    public void R11_182_T2_AHostAtUnicode15NormalizesAndDoesNotComposeUnicode16()
    {
        Assert.True(HostNormalization.Normalizes(FakeNormalizers.Unicode15));
        Assert.False(HostNormalization.ComposesUnicode16(FakeNormalizers.Unicode15));
    }

    [Fact]
    public void R11_182_T2_AHostOlderThanUnicode10DoesNotNormalize()
    {
        Assert.False(HostNormalization.Normalizes(FakeNormalizers.BeforeUnicode10));
        Assert.False(HostNormalization.ComposesUnicode16(FakeNormalizers.BeforeUnicode10));
    }

    [Fact]
    public void R11_182_AHostThatChangesNothingDoesNotNormalize()
    {
        Assert.False(HostNormalization.Normalizes(s => s));
        Assert.False(HostNormalization.ComposesUnicode16(s => s));
    }

    [Fact]
    public void R11_182_ANormalizerThatThrowsIsAFailure()
    {
        static string Throws(string s) => throw new InvalidOperationException();
        Assert.False(HostNormalization.Normalizes(Throws));
        Assert.False(HostNormalization.ComposesUnicode16(Throws));
    }
}
