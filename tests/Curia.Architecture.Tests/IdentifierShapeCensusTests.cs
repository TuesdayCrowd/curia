using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// Errata G155 (R4.52 to R4.54): the writer of the two events that bind a value is not judged, so it is held to who calls it and who writes them. Two censuses of the <b>source</b> under <c>src/</c> (not IL: a C#
/// constant is inlined, so IL cannot tell a writer from a reader). <c>IdentifierShapeMentions.tsv</c> holds a row per line that names <c>agent.enrolled</c> or <c>agent.key-bound</c>, marked <c>read</c> or
/// <c>write</c> by a person who read it (a comment is <c>read</c>), and a row per line that calls a <c>RecordAsync</c>.
///
/// <para><b>What it does not see.</b> A type string built from parts; and <c>restore-repair</c>'s writer, which copies rows a signed head covers, naming no type (errata G122) and so is not judged: the values in it
/// were already in a log.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class IdentifierShapeCensusTests
{
    private static readonly string[] Writers = ["src/Curia.Application/Credentials/EnrollAgent.cs", "src/Curia.Application/Credentials/RotateKey.cs"];

    private static readonly string[] TypeRoles = ["read", "write"];
    private static readonly string[] RecordRoles = ["enrolment", "another"];

    [GeneratedRegex("""\bEnrolledType\b|\bKeyBoundType\b|"agent\.enrolled"|"agent\.key-bound" """, RegexOptions.IgnorePatternWhitespace | RegexOptions.NonBacktracking)]
    private static partial Regex Mention();

    [GeneratedRegex(@"\.RecordAsync\(", RegexOptions.NonBacktracking)]
    private static partial Regex Record();

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no Curia.sln above " + AppContext.BaseDirectory);
    }

    private sealed record Row(string Kind, string File, int Count, string Role, string Line);

    private static List<Row> Rows() =>
    [
        .. System.IO.File.ReadAllLines(Path.Combine(Root(), "tests", "Curia.Architecture.Tests", "IdentifierShapeMentions.tsv"))
            .Where(l => l.Length > 0 && l[0] != '#')
            .Select(l => l.Split('\t'))
            .Select(c =>
            {
                Assert.True(c.Length == 6 && c[5].Length > 0, "a row is kind, file, count, role, line, reason: " + string.Join('|', c));
                return new Row(c[0], c[1], int.Parse(c[2], CultureInfo.InvariantCulture), c[3], c[4]);
            }),
    ];

    private static Dictionary<(string File, string Line), int> Found(Regex pattern)
    {
        var root = Root();
        var found = new Dictionary<(string, string), int>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var file = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (file.Contains("/obj/", StringComparison.Ordinal) || file.Contains("/bin/", StringComparison.Ordinal)) continue;
            foreach (var line in System.IO.File.ReadAllLines(path))
                if (pattern.IsMatch(line))
                    found[(file, line.Trim())] = found.GetValueOrDefault((file, line.Trim())) + 1;
        }

        return found;
    }

    private static void Agree(string kind, Regex pattern)
    {
        var found = Found(pattern);
        var listed = Rows().Where(r => r.Kind == kind).ToDictionary(r => (r.File, r.Line), r => r.Count);
        var unlisted = found.Where(f => listed.GetValueOrDefault(f.Key) != f.Value).Select(f => $"{f.Key.File} x{f.Value}: {f.Key.Line}").ToList();
        var absent = listed.Keys.Where(k => !found.ContainsKey(k)).Select(k => $"{k.File}: {k.Line}").ToList();
        Assert.True(unlisted.Count == 0 && absent.Count == 0, "unlisted:\n" + string.Join('\n', unlisted) + "\nlisted and not there:\n" + string.Join('\n', absent));
    }

    [Fact]
    public void R4_53_S7_EveryMentionOfTheTwoEventTypesIsAReadRowOrOneOfTheTwoWriters()
    {
        var found = Found(Mention());

        // Non-empty controls: an empty scan cannot pass.
        Assert.True(found.Keys.Select(k => k.File).Distinct(StringComparer.Ordinal).Count() >= 20, "fewer than 20 files mention the two types: the scan is looking in the wrong place");
        foreach (var writer in Writers) Assert.Contains(found.Keys, k => k.File == writer);

        Agree("type", Mention());
        var rows = Rows().Where(r => r.Kind == "type").ToList();
        Assert.All(rows, r => Assert.Contains(r.Role, TypeRoles));
        Assert.All(rows.Where(r => r.Role == "write"), r => Assert.Contains(r.File, Writers));
        Assert.All(Writers, w => Assert.Contains(rows, r => r.File == w && r.Role == "write"));
    }

    [Fact]
    public void R4_53_S7_OnlyEnrollIdentityRecordsAnEnrolment()
    {
        Assert.Contains(Found(Record()).Keys, k => k.File == "src/Curia.Application/Credentials/EnrollIdentity.cs");

        Agree("record", Record());
        var enrolments = Rows().Where(r => r.Kind == "record" && r.Role == "enrolment").ToList();
        Assert.All(Rows().Where(r => r.Kind == "record"), r => Assert.Contains(r.Role, RecordRoles));
        Assert.Equal("src/Curia.Application/Credentials/EnrollIdentity.cs", Assert.Single(enrolments).File);
    }
}
