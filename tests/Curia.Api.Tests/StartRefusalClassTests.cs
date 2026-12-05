using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Curia.Domain.Primitives;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G99, R11.130, SR9: whether an error a start check was handed is a refusal or a fault is decided by its <c>Type</c> and by no word of its title or detail, by the one function both hosted services that hand an error to
/// <c>Main</c> call (<c>SearchIndexStartService</c> and <c>EmbeddingReconcileService</c>). The rows carry messages that say the opposite of their type. Read by reflection so the probe compiles, and fails, on a tree
/// that has no such type.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class StartRefusalClassTests
{
    private static MethodInfo Decide()
    {
        var type = typeof(Program).Assembly.GetType("Curia.Api.StartRefusedException");
        Assert.True(type is not null, "Curia.Api.StartRefusedException does not exist (R11.130)");
        return type!.GetMethod("IsRefusal", BindingFlags.Public | BindingFlags.Static, [typeof(Error)])
            ?? throw new Xunit.Sdk.XunitException("StartRefusedException.IsRefusal(Error) does not exist");
    }

    [Fact]
    public void R11_130_SR9_RefusalAgainstFaultIsDecidedByTheTypeAlone()
    {
        var decide = Decide();
        var rows = new (string Type, string Words, bool Refusal)[]
        {
            ("curia/search-index/not-applied", "The store could not be asked", true),
            ("curia/search-index/tokenizer-changed", "db/0008 is not applied", true),
            ("curia/search-index/version-digests-differ", "The store could not be asked", true),
            ("curia/search-index/incomplete", "", true),
            ("curia/store/unavailable", "db/0008 is not applied", false),
            ("curia/store/unavailable", "not applied; tables=absent", false),
            ("curia/embedding/model-fault", "db/0008 is not applied", false),
            ("curia/anything/else", "not applied", false),
            ("", "not applied", false),
        };
        var failures = new List<string>();
        foreach (var (type, words, refusal) in rows)
            if ((bool)decide.Invoke(null, [new Error(type, words, words)])! != refusal) failures.Add($"{type} / {words}: expected {(refusal ? "refusal" : "fault")}");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
