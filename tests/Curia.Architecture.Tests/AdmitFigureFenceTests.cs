using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Canon.Tests.Json;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// CCL9 (errata G110, R11.137): a client that mirrors the Forum's cap by typing the number has two sources of one fact, and one that calls the Forum's own function has one. No numeric literal equal to one of R6.39's four figures
/// (read from the white paper by <c>PublishedAdmitLimits</c>, never from <c>AdmitLimits</c>) appears in code under <c>src/Curia.Client</c>, <c>src/Curia.Client.Cli</c> or <c>src/Curia.Mcp</c>, except the reasoned rows below; and the one
/// call exists (a positive half, so that a fence over a client with no check is red and not green by absence): <c>AdmitCheck</c> parses with <c>AdmitLimits.Default</c> and <c>SubmissionBuilder</c> calls it. Derived from the
/// source text, and so the same in both configurations.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class AdmitFigureFenceTests
{
    private static readonly string[] Projects = ["Curia.Client", "Curia.Client.Cli", "Curia.Mcp"];

    /// <summary>Each exception is a file, a fragment of the line's text and the reason; a row that matches no line is itself a failure, so a stale row cannot hide a literal.</summary>
    private static readonly (string File, string Line, string Reason)[] Reasoned =
    [
        ("Curia.Client/ClientJson.cs", "MaxBytes: 16 * 1024 * 1024,", "a response's bound (16 MiB), spelled with a binary prefix; not the submission's"),
        ("Curia.Client/ClientJson.cs", "MaxDepth: 32,", "a response's depth bound, which the comment above it says is deliberately not AdmitLimits.Default; a response is another document"),
        ("Curia.Client/ClientJson.cs", "MaxStringBytes: 4 * 1024 * 1024);", "a response's string bound (4 MiB)"),
        ("Curia.Client/LifecycleCheck.cs", "public const int MaxEntriesBeforePost = 1024;", "a count of log entries the lifecycle check reads before a post, not a member count of a submission"),
        ("Curia.Client/LifecycleCheck.cs", "has more than 1,024 entries before the post", "the same count, in the words of a check that could not be made"),
        ("Curia.Client/PostVerifier.cs", "has more than 1,024 entries before the post", "the same count, in the words of a check that could not be made"),
        ("Curia.Client/PostVerifier.cs", "has more than 1,024 entries between the post and the declaration", "the same count, between a post and a declaration"),
        ("Curia.Mcp/ToolText.cs", "than 1,024 entries before the post", "the same count, in a tool's words"),
    ];

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("no 'src' above " + AppContext.BaseDirectory);
    }

    private static string[] Figures() =>
    [
        PublishedAdmitLimits.Depth.Magnitude.ToString(System.Globalization.CultureInfo.InvariantCulture),
        PublishedAdmitLimits.MembersPerObject.Magnitude.ToString(System.Globalization.CultureInfo.InvariantCulture),
        PublishedAdmitLimits.SubmissionSize.Bytes!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        PublishedAdmitLimits.StringLength.Bytes!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    ];

    private static IEnumerable<(string Relative, int Number, string Text)> CodeLines()
    {
        var root = Root();
        foreach (var project in Projects)
        {
            var src = Path.Combine(root, "src", project);
            foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(Path.Combine(root, "src"), file).Replace('\\', '/');
                if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal)) continue;
                var number = 0;
                foreach (var line in File.ReadLines(file))
                {
                    number++;
                    yield return (relative, number, line);
                }
            }
        }
    }

    /// <summary>
    /// One line split into the code a number can be typed in (outside strings, and inside the holes of an interpolated string) and the text of its string literals, where a figure can be typed as words' digits ("262,144").
    /// A literal that spans lines (a raw string) is not read; no client holds one near a figure, and the positive half would not see it either.
    /// </summary>
    private static (string Code, string Text) Split(string line)
    {
        var code = new System.Text.StringBuilder();
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
            if (c is not '"')
            {
                code.Append(c);
                continue;
            }

            var interpolated = i > 0 && line[i - 1] == '$';
            code.Append("\"\"");
            for (i++; i < line.Length && line[i] != '"'; i++)
            {
                if (line[i] == '\\' && i + 1 < line.Length) { i++; continue; }
                if (interpolated && line[i] == '{')
                {
                    if (i + 1 < line.Length && line[i + 1] == '{') { i++; continue; }
                    var depth = 1;
                    code.Append(' ');
                    for (i++; i < line.Length && depth > 0; i++)
                    {
                        if (line[i] == '{') depth++;
                        else if (line[i] == '}') { depth--; if (depth == 0) break; }
                        code.Append(line[i]);
                    }

                    code.Append(' ');
                    continue;
                }

                text.Append(line[i]);
            }
        }

        return (code.ToString(), text.ToString());
    }

    [Fact]
    public void R11_137_CCL9_NoClientTypesAFigureOfR639()
    {
        var figures = Figures();
        Assert.Equal(4, figures.Length);
        Assert.All(figures, f => Assert.True(long.Parse(f, System.Globalization.CultureInfo.InvariantCulture) > 0));

        var unexplained = new List<string>();
        var used = new HashSet<int>();
        var scanned = 0;
        foreach (var (relative, number, text) in CodeLines())
        {
            scanned++;
            var (code, words) = Split(text);
            var typed = Literal().Matches(code).Select(m => m.Value.Replace("_", string.Empty, StringComparison.Ordinal))
                .Concat(Grouped().Matches(words).Select(m => m.Value.Replace(",", string.Empty, StringComparison.Ordinal)));
            foreach (var value in typed)
            {
                if (!figures.Contains(value)) continue;
                var row = Array.FindIndex(Reasoned, r => relative.EndsWith(r.File, StringComparison.Ordinal) && text.Contains(r.Line, StringComparison.Ordinal));
                if (row >= 0) used.Add(row);
                else unexplained.Add($"{relative}:{number}: {text.Trim()}");
            }
        }

        Assert.True(scanned > 1000, $"the scan read {scanned} lines; the fence is looking at the wrong tree");
        var stale = Enumerable.Range(0, Reasoned.Length).Where(i => !used.Contains(i)).Select(i => Reasoned[i].File + ": " + Reasoned[i].Line).ToArray();
        Assert.True(unexplained.Count == 0, "a figure of R6.39 is typed in a client:" + Environment.NewLine + string.Join(Environment.NewLine, unexplained));
        Assert.True(stale.Length == 0, "a reasoned row matches no line (delete it):" + Environment.NewLine + string.Join(Environment.NewLine, stale));
    }

    [Fact]
    public void R11_137_CCL9_TheOneCallExistsAndTheBuilderMakesIt()
    {
        var root = Root();
        var check = File.ReadAllText(Path.Combine(root, "src", "Curia.Client", "AdmitCheck.cs"));
        var builder = File.ReadAllText(Path.Combine(root, "src", "Curia.Client", "SubmissionBuilder.cs"));

        Assert.Contains("JsonReader.ParseAuthored(", check, StringComparison.Ordinal);
        Assert.Contains("AdmitLimits.Default", check, StringComparison.Ordinal);
        Assert.Contains("AdmitCheck.", builder, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"(?<![\w,])\d{1,3}(,\d{3})+(?![\w,])", RegexOptions.CultureInvariant)]
    private static partial Regex Grouped();

    [GeneratedRegex(@"(?<![\w.])\d[\d_]*(?![\w.])", RegexOptions.CultureInvariant)]
    private static partial Regex Literal();
}
