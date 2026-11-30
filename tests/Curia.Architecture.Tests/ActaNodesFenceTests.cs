using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.RegularExpressions;
using Curia.Application.Reads;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// AN15 (errata G89, R6.70 to R6.72, CS-6, CS-7): the fences of the stored subtrees. The writer (the append and the backfill) derives a node by <c>MerkleNodes.Append</c> and the auditor by <c>MerkleNodes.All</c>, and no source
/// file references both; the pure node functions are BCL-only and live in Canon; nothing outside Infrastructure names the table in a statement; a page's node reader holds no static state; and the read clauses name the table's indexes.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class ActaNodesFenceTests
{
    [GeneratedRegex(@"\b(?:FROM|INTO|JOIN|UPDATE|TABLE|DELETE)\s+[^\s;]*acta_nodes\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Statement();

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no src directory above " + AppContext.BaseDirectory);
    }

    private static IEnumerable<(string Relative, string Text)> Sources(string under)
    {
        var root = Root();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, under), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)) continue;
            yield return (relative, File.ReadAllText(file));
        }
    }

    private static string CodeOf(string text) =>
        string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("///", StringComparison.Ordinal) && !l.TrimStart().StartsWith('*')));

    [Fact]
    public void AN15_NothingOutsideInfrastructureNamesTheNodeTableInAStatement()
    {
        var sources = Sources("src").ToList();
        Assert.Contains(sources, s => s.Relative.EndsWith("ActaNodeWriter.cs", StringComparison.Ordinal) && Statement().IsMatch(s.Text));   // the positive control: the pattern finds the writer's own statement

        var outside = sources.Where(s => !s.Relative.StartsWith("src/Curia.Infrastructure/", StringComparison.Ordinal) && Statement().IsMatch(CodeOf(s.Text))).Select(s => s.Relative).ToArray();
        Assert.True(outside.Length == 0, "a statement over acta_nodes outside Curia.Infrastructure: " + string.Join(", ", outside));
    }

    /// <summary>
    /// AR10 (errata G91): the snapshot seam of an Acta route's plan (<c>ActaNodeDiagnostics.Between</c>) is a probe's. No production source assigns it, and the only reader of it is the Postgres plan reader, which calls it between
    /// two statements of one transaction; a Forum that set it would run a caller's code inside a read.
    /// </summary>
    [Fact]
    public void AR10_NoProductionSourceSetsTheSnapshotSeamAndOnlyThePlanReaderCallsIt()
    {
        var sources = Sources("src").ToList();
        var assigned = sources.Where(s => Regex.IsMatch(CodeOf(s.Text), @"\bBetween\s*=[^=>]", RegexOptions.CultureInvariant) && !s.Relative.EndsWith("ActaNodeDiagnostics.cs", StringComparison.Ordinal)).Select(s => s.Relative).ToArray();
        Assert.True(assigned.Length == 0, "a production source assigns the snapshot seam: " + string.Join(", ", assigned));

        var readers = sources.Where(s => CodeOf(s.Text).Contains(".Between", StringComparison.Ordinal) || CodeOf(s.Text).Contains("?.Between", StringComparison.Ordinal)).Select(s => s.Relative).ToArray();
        Assert.Equal(["src/Curia.Infrastructure/PostgresPlanReader.cs"], readers);   // the positive control: the one reader exists, and no other
    }

    [Fact]
    public void AN15_NoSourceFileDerivesNodesByBothTheWritersFunctionAndTheAuditors()
    {
        var uses = Sources("src").Where(s => !s.Relative.StartsWith("src/Curia.Canon/", StringComparison.Ordinal))
            .Select(s => (s.Relative, Append: CodeOf(s.Text).Contains("MerkleNodes.Append(", StringComparison.Ordinal), All: CodeOf(s.Text).Contains("MerkleNodes.All(", StringComparison.Ordinal)))
            .ToList();

        Assert.Contains(uses, u => u.Append);   // the writer exists
        Assert.Contains(uses, u => u.All);      // and the auditor
        Assert.Empty(uses.Where(u => u.Append && u.All).Select(u => u.Relative));

        // The writer's files are the append's; the auditor's are the audit and the backfill (which derives by the auditor's function, from recomputed leaves, and inserts what the audit finds absent).
        Assert.All(uses.Where(u => u.Append), u => Assert.EndsWith("ActaNodeWriter.cs", u.Relative, StringComparison.Ordinal));
        Assert.DoesNotContain(uses, u => u.All && u.Relative.EndsWith("ActaNodeWriter.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(uses, u => u.All && u.Relative.EndsWith("PostgresEventStore.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void AN15_ThePureNodeFunctionsAreBclOnlyAndLiveInCanon()
    {
        foreach (var name in new[] { "MerkleNodes.cs", "MerkleNodeTree.cs" })
        {
            var path = Path.Combine(Root(), "src/Curia.Canon/Acta", name);
            Assert.True(File.Exists(path), name + " is not in Curia.Canon/Acta");
            var usings = File.ReadLines(path).Where(l => l.StartsWith("using ", StringComparison.Ordinal)).Select(l => l["using ".Length..].TrimEnd(';')).ToArray();
            Assert.NotEmpty(usings);
            Assert.All(usings, u => Assert.True(u.StartsWith("System", StringComparison.Ordinal), $"{name} uses {u}: a pure Canon type references the BCL only (CS-6)"));
        }
    }

    [Fact]
    public void AN15_ThePageAndItsNodeRequestHoldNoStaticState()
    {
        foreach (var type in new[] { typeof(PageActa), typeof(ActaNodeRequest), typeof(ServedPageRead), typeof(ActaProofs) })
        {
            var fields = type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !f.IsLiteral && !(f.IsInitOnly && (f.FieldType.IsPrimitive || f.FieldType == typeof(string)))).ToArray();
            Assert.True(fields.Length == 0, $"{type.Name} holds a static field: {string.Join(", ", fields.Select(f => f.Name))}: a node held across requests would serve a stale proof after an append");
        }
    }

    [Fact]
    public void AN15_TheReadClausesNameTheTablesTwoIndexes()
    {
        Assert.Contains("acta_nodes_pkey", ReadClause.ReadIndexes);
        Assert.Contains("acta_nodes_seq", ReadClause.ReadIndexes);
        Assert.Equal(ReadClause.NodeIndex, "acta_nodes_pkey");
        Assert.Equal(ReadClause.NodeSeqIndex, "acta_nodes_seq");
    }
}
