using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// KCR5 (errata G104, R6.76): every append of a <c>log.key</c>, <c>log.declaration-key</c> or <c>log.operator-key</c> entry passes the guard <c>KeyClassGuard.For</c> builds, so that a fourth publisher, or a
/// publisher edited to drop its guard, fails the build and not a race a probe has to catch. The sites are an enumerated list with one reasoned row each; a source file outside the list that appends an entry of the
/// three types fails and names the file. A source scan of <c>src/</c> outside <c>bin</c> and <c>obj</c>, comment lines excluded, so it reads the same in Debug and in Release (CS-7's two configurations do not change it).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class KeyClassGuardFenceTests
{
    /// <summary>(file, the text that names the entry type the site appends, the call that must carry the guard, the reason).</summary>
    private static readonly (string File, string TypeToken, string Appender, string Reason)[] Sites =
    [
        ("src/Curia.Application/Credentials/PublishDeclarationKey.cs", "EventType.Create(LogEntries.DeclarationKeyType)", "_events.AppendAsync(", "the operator's declaration-key publisher (R6.62)"),
        ("src/Curia.Application/Credentials/PublishOperatorKey.cs", "EventType.Create(LogEntries.OperatorKeyType)", "_events.AppendAsync(", "the operator's operator-key publisher (R6.66)"),
        ("src/Curia.Operator/Program.cs", "LogEntries.KeyType,", "var published = await AppendAsync(", "sign-head's first-use log.key append: its head append names no key type and its other appends write acts and heads"),
    ];

    [GeneratedRegex(@"LogEntries\.(?:Key|DeclarationKey|OperatorKey)Type\b", RegexOptions.CultureInvariant)]
    private static partial Regex KeyType();

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Could not find a 'src' directory above " + AppContext.BaseDirectory);
    }

    private static string CallFrom(string text, int start)
    {
        var end = text.IndexOf(';', start);
        return text[start..(end < 0 ? text.Length : end)];
    }

    [Fact]
    public void KCR5_EveryAppendOfAKeyEntryIsGuardedByTheKeyClassGuard()
    {
        var root = RepositoryRoot();
        var problems = new List<string>();

        foreach (var (file, typeToken, appender, reason) in Sites)
        {
            var path = Path.Combine(root, file);
            if (!File.Exists(path))
            {
                problems.Add($"{file} has a row and no file (stale: {reason})");
                continue;
            }

            var text = File.ReadAllText(path);
            var typeAt = text.IndexOf(typeToken, StringComparison.Ordinal);
            if (typeAt < 0)
            {
                problems.Add($"{file} names no '{typeToken}' (a stale row, or the append moved: {reason})");
                continue;
            }

            // The append of the key entry is the first call of that name within reach of where its type is named (a publisher names the type before the call, sign-head inside it): it must carry the guard in its own arguments.
            var windowStart = Math.Max(0, typeAt - 400);
            var appendAt = text.IndexOf(appender, windowStart, StringComparison.Ordinal);
            if (appendAt < 0 || appendAt > typeAt + 3000)
            {
                problems.Add($"{file} has no '{appender}' near where the key entry's type is named");
                continue;
            }

            var call = CallFrom(text, appendAt);
            if (!call.Contains("KeyClassGuard.For(", StringComparison.Ordinal))
                problems.Add($"{file}: the append of a key entry does not pass KeyClassGuard.For(...): {reason}");
        }

        var listed = Sites.Select(s => s.File).ToHashSet(StringComparer.Ordinal);
        var scanned = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)) continue;
            scanned++;
            if (listed.Contains(relative)) continue;
            var appendsAKey = File.ReadLines(file)
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("///", StringComparison.Ordinal))
                .Any(l => l.Contains("EventType.Create(", StringComparison.Ordinal) && KeyType().IsMatch(l));
            if (appendsAKey) problems.Add($"{relative} creates an event of a key type and is in no row of the fence (a new publisher passes KeyClassGuard.For and is listed with its reason)");
        }

        Assert.True(scanned > 150, $"the scan read {scanned} source files under src/");
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
