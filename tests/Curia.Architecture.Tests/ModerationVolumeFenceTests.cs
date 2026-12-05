using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// PL29 (errata G94, amendment 3) and MOD1 (errata G103): no reader's cost has a coefficient on the number of moderation records as such. The closed clause list holds no clause that reads every record (MOD1, by reflection:
/// the name test PL29 had passes for any clause nothing names and was removed with the clause it named); the docs statements take no list of the posts a record names and the store has no method that reads one; the serving rule is
/// the guarded one and no overload of it takes a subject set; the index the probes ride is among the indexes the Forum checks at start. The cost itself is held by PL30, PL35 and MOD3, which derive from the database.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ModerationVolumeFenceTests
{
    private const string ReadClauseType = "Curia.Application.Reads.ReadClause";
    private const string SearchRead = "Curia.Application.Reads.SearchRead";

    private static Type Load(string assemblyName, string typeName) =>
        Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, assemblyName + ".dll")).GetType(typeName, throwOnError: true)!;

    /// <summary>
    /// MOD1 (errata G103, R11.113 (rev. 9)): the closed list of read clauses holds no clause that reads every moderation record. Held by reflection over the shipped assembly and not by a call-site name, so a clause that is
    /// not named by anything cannot be put back by a rename the name test above would pass. The positive control is that the clauses a reader does name exist, so a scan over nothing is red.
    /// </summary>
    [Fact]
    public void MOD1_TheClauseListHoldsNoClauseThatReadsEveryModerationRecord()
    {
        var clause = Load("Curia.Application", ReadClauseType);
        var scope = Load("Curia.Application", "Curia.Application.Reads.ReadScope");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        // Positive controls: the scan sees the factories and the nested clause types, and the scope's coverage members.
        Assert.Contains(clause.GetMethods(all), m => m.Name == "Heads");
        Assert.Contains(clause.GetMethods(all), m => m.Name == "BoardDiscussionOutside");
        Assert.Contains(clause.GetNestedTypes(all), t => t.Name == "HeadsClause");
        Assert.Contains(scope.GetProperties(all), p => p.Name == "CoversHeads");

        Assert.DoesNotContain(clause.GetMethods(all), m => m.Name == "ModerationSubjects");
        Assert.DoesNotContain(clause.GetNestedTypes(all), t => t.Name == "ModerationSubjectsClause");
        Assert.DoesNotContain(scope.GetProperties(all), p => p.Name == "CoversModerationSubjects");
    }

    [Fact]
    public void PL29_TheStoreHasNoMethodThatReadsEveryRecordsSubjectAndTheStatementsTakeNoSubjectList()
    {
        var docs = Load("Curia.Infrastructure", "Curia.Infrastructure.PostgresDocsReader");
        var plans = Load("Curia.Infrastructure", "Curia.Infrastructure.PostgresPlanReader");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        // Positive controls: the scan finds the statements it is about to say take no list.
        Assert.Contains(docs.GetMethods(all), m => m.Name == "Statement");
        Assert.Contains(docs.GetMethods(all), m => m.Name == "AggregateStatements");

        Assert.DoesNotContain(docs.GetMethods(all), m => m.Name == "SubjectsAsync");
        Assert.DoesNotContain(plans.GetMethods(all), m => m.Name == "SubjectsAsync");

        foreach (var method in docs.GetMethods(all).Where(m => m.Name is "Statement" or "AggregateStatements" or "RunAsync"))
            Assert.DoesNotContain(method.GetParameters(), p => p.ParameterType == typeof(IReadOnlyList<string>) || p.ParameterType == typeof(string[]) || p.ParameterType == typeof(IEnumerable<string>));
    }

    [Fact]
    public void PL29_TheGuardedServingRuleTakesTheSliceAndNoOverloadOfItTakesASubjectSet()
    {
        var search = Load("Curia.Application", SearchRead);
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var overloads = search.GetMethods(all).Where(m => m.Name == "ServableOf").ToArray();
        Assert.NotEmpty(overloads);

        foreach (var overload in overloads)
            Assert.True(overload.GetParameters().Select(p => p.ParameterType.Name).SequenceEqual(["VerifiedLog", "LogSlice"]), "an overload of ServableOf that is not (VerifiedLog, LogSlice): " + overload);

        // There is no subject-set rule left: the list of boards decides its named docs by the same guarded rule.
        Assert.DoesNotContain(search.GetMethods(all), m => m.Name is "ServableOfSubjects" or "SubjectsOf" or "SubjectsOfEvents");
    }

    [Fact]
    public void PL29_TheIndexTheProbesRideIsOneTheForumChecksAtStart()
    {
        var plan = Load("Curia.Application", ReadClauseType);
        var indexes = (IReadOnlyList<string>)plan.GetProperty("ReadIndexes", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        Assert.Contains("events_moderation_subject", indexes);
    }
}
