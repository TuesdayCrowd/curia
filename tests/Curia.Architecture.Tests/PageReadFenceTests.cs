using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.RegularExpressions;
using Curia.Application.Reads;
using Curia.Domain.Primitives.Boundary;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// BW4 (errata G93, R11.113 (rev. 7)): no route that serves a page reads an author's posts. The one unbounded read of an identity's posts is the caller's posture read, <c>AgentRead</c>'s, and it is a reasoned row; every
/// other consumer of a read set under <c>Reads/</c> names no clause keyed by an actor, and the clause that read every post of each author with its stream (<c>PostStreamsBy</c>) does not exist. A page that reads what its
/// authors wrote elsewhere pays for it per request and shows it nowhere in its output, which is why this is a fence over the source and not a comparison of answers.
///
/// <para>It is a source scan of <c>src/Curia.Application/Reads</c> and, for the clause that was removed, of all of <c>src/</c>, comment lines excluded. Its positive control is the reasoned row: the scan must find <c>AgentRead</c>'s two calls.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class PageReadFenceTests
{
    /// <summary>(file, the actor-keyed clauses it may name, reason). The clause definitions and their references are not consumers.</summary>
    private static readonly (string File, string Reason)[] Allowed =
    [
        ("src/Curia.Application/Reads/AgentRead.cs", "the caller's posture read: Table 11's counts are folded from every post the caller wrote (R7.7); not a page, and the caller pays for its own posts (brief section 7; the exact bounded form is a stored counters table and its own stage). Also, by errata G108's ruling 5, the one place a window of the caller's OWN posts is named (OwnPostsWindow): it pages by a keyset position and a limit, ordered by events_post_actor, and is the only actor-keyed clause that pages; MineRead takes its clause from there and names none"),
        ("src/Curia.Application/Reads/ReadPlan.cs", "the closed list that defines the clauses"),
        ("src/Curia.Application/Reads/WholeLogPlanReader.cs", "the reference reader of the closed list"),
    ];

    /// <summary>
    /// The factories of the closed list that take an actor (errata G108, Amendment 1 ruling 5): every public static method of <see cref="ReadClause"/> that returns a clause and has a parameter named <c>actor</c> or of type
    /// <see cref="AgentId"/>, read from the type and never from a list of names, so a clause added under any name (<c>PostsByAuthor</c>, say) is found by what it takes and not by what it is called.
    /// </summary>
    private static string[] ActorFactories() =>
        [.. typeof(ReadClause).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => typeof(ReadClause).IsAssignableFrom(m.ReturnType) && m.GetParameters().Any(p => p.Name == "actor" || p.ParameterType == typeof(AgentId)))
            .Select(m => m.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static Regex ActorKeyed(string[] names) =>
        new(@"\b(" + string.Join('|', names.SelectMany(n => new[] { n, n + "Clause" })) + @"|PostStreamsBy|PostStreamsByClause)\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Could not find a 'src' directory above " + AppContext.BaseDirectory);
    }

    private static IEnumerable<(string Relative, int Line, string Text)> CodeLines(string root, string under)
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, under), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                yield return (relative, i + 1, lines[i]);
            }
        }
    }

    [Fact]
    public void BW4_NoRouteThatServesAPageNamesAClauseKeyedByAnActor()
    {
        var root = RepositoryRoot();
        var names = ActorFactories();

        // Non-vacuity: the closed list's actor-keyed factories include the one this stage added and the ones the posture read has always used, by what they take.
        foreach (var expected in new[] { "PostsBy", "AcceptancesBy", "QuestionsBy", "FindingsBy", "OwnPosts" })
            Assert.True(names.Contains(expected, StringComparer.Ordinal), $"the closed list has no actor-keyed factory {expected}: {string.Join(", ", names)}");

        var keyed = ActorKeyed(names);
        var found = new List<string>();
        var control = 0;
        foreach (var (relative, line, text) in CodeLines(root, "src/Curia.Application/Reads"))
        {
            if (!keyed.IsMatch(text)) continue;
            if (Allowed.Any(a => a.File == relative))
            {
                if (relative.EndsWith("AgentRead.cs", StringComparison.Ordinal)) control++;
                continue;
            }

            found.Add($"{relative}:{line}: {text.Trim()}");
        }

        Assert.True(control >= 1, "the positive control found no actor-keyed clause in AgentRead.cs: the scan reads nothing");
        Assert.True(found.Count == 0, "a page's read names a clause keyed by an actor:\n" + string.Join("\n", found));
    }

    [Fact]
    public void BW4_TheClauseThatReadEveryPostOfEachAuthorDoesNotExist()
    {
        var root = RepositoryRoot();
        var found = CodeLines(root, "src").Where(l => l.Text.Contains("PostStreamsBy", StringComparison.Ordinal)).Select(l => $"{l.Relative}:{l.Line}").ToArray();
        Assert.True(found.Length == 0, "PostStreamsBy exists in: " + string.Join(", ", found));
    }
}
