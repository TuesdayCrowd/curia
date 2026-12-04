using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// PL29 (errata G94, amendment 3): no reader's cost has a coefficient on the number of moderation records as such. Search, the inbox and the duplicate refusal do not name the clause that reads every record
/// (<c>ReadClause.ModerationSubjects</c>); the docs statements take no list of the posts a record names and the store has no method that reads one; the serving rule is the guarded one and no overload of it takes a
/// subject set; the index the probes ride is among the indexes the Forum checks at start. Held on the IL of the shipped assemblies, so a call written as a method group, a lambda or across
/// a type is found. The list of boards (<c>BoardsRead</c>) was the one reader left that read every record (measured: +26.7 ms at 100 records, amendment 3's register item) and is converted by the same remedy, so there is no exception.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ModerationVolumeFenceTests
{
    private const string ReadClauseType = "Curia.Application.Reads.ReadClause";
    private const string SearchRead = "Curia.Application.Reads.SearchRead";
    private const string InboxRead = "Curia.Application.Reads.InboxRead";
    private const string DuplicateRead = "Curia.Application.Reads.DuplicateRead";
    private const string BoardsRead = "Curia.Application.Reads.BoardsRead";

    private static IEnumerable<(string CallerType, string CallerMethod, string CalleeType, string CalleeMember)> Sites() =>
        Shipped.ShippedAssemblies().SelectMany(path => IlCallSites.CallSites(path));

    private static Type Load(string assemblyName, string typeName) =>
        Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, assemblyName + ".dll")).GetType(typeName, throwOnError: true)!;

    [Fact]
    public void PL29_NoReaderNamesTheClauseThatReadsEveryRecord()
    {
        var sites = Sites().ToArray();

        // The positive control: the scan sees the clause's own constructor call sites at all (the clause is a factory the scan can name), so a scan that read nothing is red.
        Assert.Contains(sites, s => s.CalleeType == ReadClauseType && s.CalleeMember == "Heads");

        // The clause is read by no reader (search, the inbox, the duplicate refusal and, since amendment 3's remedy, the list of boards): a plan that names it grows with the number of moderation records.
        var namers = sites.Where(s => s.CalleeType == ReadClauseType && s.CalleeMember == "ModerationSubjects").Select(s => s.CallerType).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.True(namers.Length == 0, "ReadClause.ModerationSubjects is named by " + string.Join(", ", namers));
        _ = (SearchRead, InboxRead, DuplicateRead, BoardsRead);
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
