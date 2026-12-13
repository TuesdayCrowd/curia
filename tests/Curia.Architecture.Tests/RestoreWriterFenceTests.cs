using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RWF1 to RWF3 (errata G122, R12.24, Task 5): what the repair's writer can say to the database. The claim that it never updates or deletes is carried by the application role's grants and by RWR1 to RWR5; this
/// is the floor under it: the writer's SQL literals hold exactly one INSERT, into <c>events</c>, naming the six columns and never <c>seq</c>, and no other statement but SELECT, and a row of the proven type is
/// made by one place only.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RestoreWriterFenceTests
{
    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Curia.sln not found above the test binaries");
    }

    private static string[] SqlLiterals()
    {
        var text = File.ReadAllText(Path.Combine(Repo(), "src", "Curia.Infrastructure", "PostgresRestoreWriter.cs"));
        return [.. Regex.Matches(text, "\\$?@?\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => m.Groups[1].Value)];
    }

    [Fact]
    public void RWF1_TheWritersSqlHoldsExactlyOneInsertIntoEventsNamingTheSixColumnsAndNeverSeq()
    {
        var inserts = SqlLiterals().Where(l => l.Contains("INSERT INTO", StringComparison.Ordinal)).ToArray();
        var insert = Assert.Single(inserts);
        Assert.Contains("events", insert, StringComparison.Ordinal);
        Assert.Contains("(event_id, event_type, aggregate_id, actor_id, payload, server_ts)", insert, StringComparison.Ordinal);
        Assert.DoesNotContain("seq", insert[(insert.IndexOf('(', StringComparison.Ordinal))..(insert.IndexOf(')', StringComparison.Ordinal) + 1)], StringComparison.Ordinal);
        Assert.DoesNotContain("leaf_hash", insert, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UPDATE ")]
    [InlineData("DELETE ")]
    [InlineData("TRUNCATE")]
    [InlineData("DROP ")]
    [InlineData("ALTER ")]
    [InlineData("CREATE ")]
    [InlineData("OVERRIDING")]
    public void RWF2_TheWriterNamesNoStatementButInsertAndSelect(string keyword)
    {
        Assert.DoesNotContain(SqlLiterals(), l => l.Contains(keyword, StringComparison.Ordinal));
    }

    [Fact]
    public void RWF3_ProvenRowsAreMadeByTheClosureAlone()
    {
        var src = Path.Combine(Repo(), "src");
        var makers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && File.ReadAllText(f).Contains("new ProvenRows(", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).ToArray();
        Assert.Equal(["GapClosure.cs"], makers);
    }
}
