using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// A stage after errata G126, SAB7's fence: an abandonment statement changes nothing the Forum serves or folds, so only <c>restore-obligations</c> and <c>abandon-agent</c> (and the statement's own file) may name the
/// statement reader or its header <c>typ</c>. A route, a fold or a projector that read it would make a file a person holds into something the Forum decides by.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe IDs they name verbatim.")]
public sealed class AbandonmentFenceTests
{
    private static readonly string[] Allowed =
    [
        "src/Curia.Application/Credentials/AbandonmentStatements.cs",
        "src/Curia.Application/Projections/AbandonmentWording.cs",
        "src/Curia.Operator/RestoreObligations.cs",
        "src/Curia.Operator/AbandonAgent.cs",
    ];

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void SAB7_OnlyRestoreObligationsAndAbandonAgentNameTheStatementReaderOrItsTyp()
    {
        var root = Root();
        var named = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("AbandonmentStatements", StringComparison.Ordinal) || File.ReadAllText(f).Contains("curia-operator-abandon+jws", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(Allowed.Where(a => named.Contains(a)).OrderBy(f => f, StringComparer.Ordinal), named);
        Assert.Contains("src/Curia.Operator/RestoreObligations.cs", named);
        Assert.Contains("src/Curia.Operator/AbandonAgent.cs", named);
    }
}
