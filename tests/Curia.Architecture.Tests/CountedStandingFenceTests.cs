using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// PL10 and PL20's fences (errata G94, R11.125): no route reads the caller's posts. The counted read holds none (its accessor refuses in a counted read), the only caller of the accessor is none, and the only construction of the clause that
/// reads every post of an actor is <c>AgentRead</c>'s fold arm, which only a ledger that does not cover the log takes. Held on the IL of the shipped assemblies, so that a caller written as a method group, a lambda or a call across assemblies is seen.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CountedStandingFenceTests
{
    private const string AgentRead = "Curia.Application.Reads.AgentRead";
    private const string ReadClauseType = "Curia.Application.Reads.ReadClause";

    private static IEnumerable<(string CallerType, string CallerMethod, string CalleeType, string CalleeMember)> Sites() =>
        Shipped.ShippedAssemblies().SelectMany(path => IlCallSites.CallSites(path));

    [Fact]
    public void PL10_NoCodeReadsTheCallersPostsFromARead()
    {
        var sites = Sites().ToArray();
        // The positive control: the scan sees the accessors beside it, so a silent scan would fail here.
        Assert.Contains(sites, s => s.CalleeType == AgentRead && s.CalleeMember == "get_PostInstants");
        Assert.Contains(sites, s => s.CalleeType == AgentRead && s.CalleeMember == "OwnPostWithDigest");

        var readers = sites.Where(s => s.CalleeType == AgentRead && s.CalleeMember == "get_Posts" && s.CallerType != AgentRead).Select(s => $"{s.CallerType}.{s.CallerMethod}").ToArray();
        Assert.True(readers.Length == 0, "AgentRead.Posts is read by " + string.Join(", ", readers));
    }

    [Fact]
    public void PL10_PL20_TheClauseThatReadsEveryPostOfAnActorIsNamedByTheFoldArmAlone()
    {
        var sites = Sites().ToArray();
        Assert.Contains(sites, s => s.CalleeType == ReadClauseType && s.CalleeMember == "PostsBy");

        var namers = sites.Where(s => s.CalleeType == ReadClauseType && s.CalleeMember == "PostsBy").Select(s => $"{s.CallerType}::{s.CallerMethod}").Distinct().ToArray();
        Assert.True(namers.All(n => n.StartsWith(AgentRead, StringComparison.Ordinal)), "PostsBy is named outside AgentRead: " + string.Join(", ", namers));
    }
}
