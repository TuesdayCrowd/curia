using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Retrieval;
using Curia.Domain;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// SS12 (errata G88, FSI35): the production search type keeps no member that takes a whole log. The base's <c>HybridSearch.Search(VerifiedLog, ...)</c> is the oracle's, in the test project, and a signature that took a
/// <see cref="VerifiedLog"/>, an <see cref="IEventReader"/> or a list of every event would be the whole-log read coming back through the type that ranks. <see cref="SearchRead"/> may hold a <see cref="VerifiedLog"/>
/// (one over its own slice, which answers only what the read was made for) and nothing else of these. Falsified by restoring a member that takes one.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SearchReadFenceTests
{
    private static readonly Type[] WholeLog = [typeof(VerifiedLog), typeof(IEventReader), typeof(IReadOnlyList<AppendedEvent>), typeof(IReadOnlyCollection<AppendedEvent>), typeof(ImmutableArray<AppendedEvent>)];

    [Fact]
    public void SS12_NoMemberOfTheSearchTypesTakesAWholeLog()
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var offenders = new List<string>();
        foreach (var type in new[] { typeof(HybridSearch), typeof(SearchRead) })
        {
            foreach (var method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
                foreach (var parameter in method.GetParameters())
                    if (WholeLog.Contains(parameter.ParameterType) && !(type == typeof(SearchRead) && parameter.ParameterType == typeof(VerifiedLog)))
                        offenders.Add($"{type.Name}.{method.Name}({parameter.Name})");

            // The positive control: the fence reads members at all (the types are not empty to it).
            Assert.NotEmpty(type.GetMethods(All));
        }

        Assert.True(offenders.Count == 0, "a search type takes a whole log: " + string.Join(", ", offenders));
    }

    /// <summary>SS12: the search route's reader is the positioned one: <c>SearchAsync</c> holds no <see cref="IEventReader"/> parameter, so it cannot reach a whole read through its own signature.</summary>
    [Fact]
    public void SS12_TheSearchRouteHoldsNoWholeLogReaderParameter()
    {
        var endpoints = typeof(Curia.Api.Program).Assembly.GetType("Curia.Api.ForumEndpoints") ?? throw new InvalidOperationException("ForumEndpoints not found");
        var search = endpoints.GetMethod("SearchAsync", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) ?? throw new InvalidOperationException("SearchAsync not found");
        Assert.DoesNotContain(search.GetParameters(), p => p.ParameterType == typeof(IEventReader));
        Assert.Contains(search.GetParameters(), p => p.ParameterType == typeof(IPositionedEventReader));
    }
}
