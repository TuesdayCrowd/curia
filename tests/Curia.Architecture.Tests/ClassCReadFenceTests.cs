using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RL4's call-site half (errata G87, seventh part, R9.83, R9.84, R11.122): the two class C routes read plans and name no whole-log read or fold. A source scan, the fence's positive control being the names it requires: the list of boards
/// reads <c>BoardsRead.ReadAsync</c> and the inbox its reader's own <c>AgentRead.ReadAsync</c> and then <c>InboxRead.ReadAsync</c>; neither names a whole read, a verifier over a whole list, the corpus fold, the board fold or the Acta's fold.
/// The behavioural half is RL4's counting wrapper. A fence row that counts call sites cannot tell a lambda from a local function, which is why there are two halves.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ClassCReadFenceTests
{
    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Could not find a 'src' directory above " + AppContext.BaseDirectory);
    }

    private static string Method(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        var to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.True(from > 0 && to > from, $"the method {start} was not found: the positive control of this fence");
        return text[from..to];
    }

    [Fact]
    public void RL4_TheClassCRoutesNameAPlanAndNoWholeLogReadOrFold()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "src/Curia.Api/ForumEndpoints.cs"));
        var boards = Method(text, "private static async Task<IResult> ListBoardsAsync(", "private static async Task<IResult> ListBoardAsync(");
        var inbox = Method(text, "private static async Task<IResult> InboxAsync(", "/// <summary>\n    /// R9.7's page size, validated rather than clamped.");

        string[] banned = ["ReadEventsAsync(", ".ReadAllAsync(", ".OfLog(", "ActaOf(", ".Standings()", ".Moderation()", "SearchProjector.", "InboxSelector.", "NamedFilters.ServedBoards", "PostProjector.Fold(", "PostureQuery.Of("];
        foreach (var name in banned)
        {
            Assert.False(boards.Contains(name, StringComparison.Ordinal), $"ListBoardsAsync names {name}, a whole-log read or fold (errata G87, seventh part)");
            Assert.False(inbox.Contains(name, StringComparison.Ordinal), $"InboxAsync names {name}, a whole-log read or fold (errata G87, seventh part)");
        }

        Assert.Contains("BoardsRead.ReadAsync", boards, StringComparison.Ordinal);
        Assert.Contains("AgentRead.ReadAsync", inbox, StringComparison.Ordinal);
        Assert.Contains("InboxRead.ReadAsync", inbox, StringComparison.Ordinal);

        // the reader's own read set comes first and the selection second: the order is the pair RL9c holds, between the two reads
        Assert.True(inbox.IndexOf("AgentRead.ReadAsync", StringComparison.Ordinal) < inbox.IndexOf("InboxRead.ReadAsync", StringComparison.Ordinal), "the inbox's selection precedes the reader's own read");
    }

    /// <summary>The whole-log folds the routes left are the oracles of the tests: no production file but their own and the plan reader's reference names them.</summary>
    [Fact]
    public void RL1_TheWholeLogFoldsTheRoutesLeftHaveNoProductionCallerButTheirOwnFile()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(file);
            if (!relative.EndsWith("Projections/InboxSelection.cs", StringComparison.Ordinal) && text.Contains("InboxSelector.SelectHonoured(", StringComparison.Ordinal)) offenders.Add(relative + " InboxSelector.SelectHonoured");
            if (!relative.EndsWith("Projections/NamedFilters.cs", StringComparison.Ordinal) && text.Contains("NamedFilters.ServedBoards(", StringComparison.Ordinal)) offenders.Add(relative + " NamedFilters.ServedBoards");
        }

        Assert.True(offenders.Count == 0, "a production file names a whole-log fold only the tests' oracles call: " + string.Join("; ", offenders));
    }
}
