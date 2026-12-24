using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// One hit of the printed-command census (errata G153, R10.144, SPEC 15.4): a source line of one of the three client assemblies that holds a printed command, a door call, a template
/// or a tool call, with its statement, the member that holds it and how the scanner classed it. <see cref="Class"/> is <c>constant</c>, <c>door</c> or <c>shell-word</c> when the scanner
/// closed it mechanically and <c>unclassified</c> when a human has to have read it (a row of <c>PrintedCommandExceptions.tsv</c>).
/// </summary>
internal sealed record CensusHit(string Group, string File, int Line, string Patterns, string Text, string Statement, string Type, string Member, string Class, string Reason)
{
    /// <summary>The first 12 hex digits of SHA-256 over the statement, comments removed (they are by the scan), runs of white space one space, UTF-8: a content hash, not a line number.</summary>
    /// <summary>The enclosing type and member, <c>Type::Member</c>, as a text rule over the file's own declarations.</summary>
    internal string Where => Type + "::" + Member;

    internal string Hash => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Regex.Replace(Statement, @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(5)).Trim())))[..12];
}

/// <summary>
/// The census scanner. It is the .NET form of <c>sweep-printed-commands.py</c> (PR1's script, P7 version): over the <c>*.cs</c> files of <c>src/Curia.Client</c>, <c>src/Curia.Client.Cli</c> and
/// <c>src/Curia.Mcp</c> (not <c>bin</c>, <c>obj</c>), a line with its <c>//</c> comment removed outside string literals is a hit when it holds
/// P1 a command head <c>curia[-operator|-testis|-mcp] &lt;verb&gt;</c> and, on it or one of the three following lines before the next <c>;</c>, a hole or a join (P2: <c>{</c> not <c>{{</c>, <c>" +</c>, <c>+ "</c>,
/// <c>string.Format(</c>, <c>string.Concat(</c>, <c>string.Join(</c>, <c>.Replace(</c>, <c>.Append(</c>, <c>.AppendLine(</c>, <c>Path.Combine(</c>); P3 a backtick span with a hole on a line holding <c>curia</c>; P4 a door call or
/// declaration; P5 a template word (<c>&lt;read&gt;</c> and its kind); P6 and P7 a <c>curia_&lt;tool&gt;</c> name followed by a hole. What it cannot see (stated in the entry): a command whose head is a constant
/// in another file, one assembled over separate statements, one printed without the word <c>curia</c>, a hole whose expression is a call (the call is read, not its result), and what a guard's outcome is.
/// </summary>
internal static class PrintedCommandScanner
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private const RegexOptions O = RegexOptions.CultureInvariant;

    private static Regex R(string pattern) => new(pattern, O, Limit);

    private static readonly Regex P1 = R(@"\bcuria(-operator|-testis|-mcp)? [a-z][a-z-]*\b");
    private static readonly Regex[] P2 =
    [
        R(@"(?<!\{)\{(?!\{)"), R(@"""\s\+"), R(@"\+\s"""), R(@"string\.Format\("), R(@"string\.Concat\("), R(@"string\.Join\("), R(@"\.Replace\("), R(@"\.Append\("), R(@"\.AppendLine\("), R(@"Path\.Combine\("),
    ];

    private static readonly Regex P3 = R(@"`[^`]*\{[^`]*`");
    private static readonly Regex P4 = R(@"Hints\.|PrintedCommand\.|NearWording\.(CliRead|Line)|ProfileEnrolment\.CommandText|RotateCommand|RetireCommand|UseKeyCommand|CommandText\(|StoreWording\.(AfterRefusal|ActLine)|\bcommand:");
    private static readonly Regex P5 = R(@"<read>|<command>|<cmd>|\{command\}|\{cmd\}");
    private static readonly Regex P6 = R(@"curia_[a-z_]+ with|`curia_[a-z_]*[^`]*\{");
    private static readonly Regex P7 = R(@"`?curia_[a-z_]+`?[^{}""]*(?<!\{)\{(?!\{)");

    private static readonly Regex Hole = R(@"(?<!\{)\{(?!\{)");
    private static readonly Regex Head = R(@"\bcuria(-operator|-testis|-mcp)? [a-z][a-z-]*\b");
    private static readonly Regex Tool = R(@"`?curia_[a-z_]+`?");
    private static readonly Regex Door = R(@"\b(Hints\.\w+|PrintedCommand\.(Span|AsAgent)|NearWording\.(CliRead|Line)|RevisedWords\.RevisesLine|ProfileEnrolment\.CommandText|NotInForceReport\.(RetireCommand|RotateCommand)|SigningKeyStanding\.\w+|StoreWording\.(AfterRefusal|ActLine))\(");
    private static readonly Regex Decl = R(@"^\s*(?:public|private|internal|protected)?\s*(?:static\s+|const\s+|readonly\s+)+[\w<>\[\],?. ]+\s+\w+\s*(\(|=|=>)");
    private static readonly Regex Unqualified = R(@"(?<![\w.])(RetireCommand|RotateCommand|UseKeyCommand|CommandText|AgentCommand)\(");
    private static readonly Regex NamedConstantRef = R(@"PrintedCommand\.(Withheld|NameSentence|\w+Sentence)|\bHints\.Withheld|\bWithheld\b");
    private static readonly Regex ShellOut = R(@"(?:ShellWord\.TryOf|ShellWord\.TryName|TryName|Supersession\.TryPostIdWord|TryPostIdWord)\([^;]*?out (?:var |string\??\s+|ShellWord\s+)(\w+)");
    private static readonly Regex ShellParam = R(@"ShellWord\s+(\w+)");
    private static readonly Regex ConstDecl = R(@"\bconst\s+string\s+(\w+)");
    private static readonly Regex TypeDecl = R(@"^\s*(?:(?:public|private|internal|protected|static|sealed|abstract|partial|readonly|file|unsafe)\s+)*(?:class|record(?:\s+struct|\s+class)?|struct|interface|enum)\s+(\w+)");
    private static readonly Regex MemberName = R(@"(\w+)\s*(?:<[^>]*>)?\s*(?:\(|=>|=\s|\{|;|$)");
    private static readonly Regex MemberLooks = R(@"\b[A-Za-z_]\w*\s*(\(|=>|=|\{|;|$)");

    internal static readonly string[] Groups = ["Curia.Client", "Curia.Client.Cli", "Curia.Mcp"];

    /// <summary>A line with its <c>//</c> comment (and so its <c>///</c>) removed, outside string literals.</summary>
    internal static string StripComment(string line)
    {
        var quoted = false;
        var escaped = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') return line[..i];
        }

        return line;
    }

    private static (string? Type, string? Member)[] Members(string[] lines)
    {
        var result = new (string?, string?)[lines.Length];
        var stack = new List<(int Indent, string Name)>();
        string? current = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            var s = l.Trim();
            if (s.Length == 0) { result[i] = (stack.Count > 0 ? stack[^1].Name : null, current); continue; }
            var indent = l.Length - l.TrimStart(' ').Length;
            var t = TypeDecl.Match(l);
            if (t.Success)
            {
                while (stack.Count > 0 && stack[^1].Indent >= indent) stack.RemoveAt(stack.Count - 1);
                stack.Add((indent, t.Groups[1].Value));
                current = null;
            }
            else if (stack.Count > 0 && indent == stack[^1].Indent + 4 && !StartsWithAny(s, "{", "}", "[", "///", "//", "#") && !StartsWithAny(s, ".", "?", ":", "&", "|", "+", ")") && MemberLooks.IsMatch(s))
            {
                var names = MemberName.Matches(s);
                current = names.Count > 0 ? names[0].Groups[1].Value : s[..Math.Min(20, s.Length)];
            }

            result[i] = (stack.Count > 0 ? stack[^1].Name : null, current);
        }

        return result;
    }

    private static bool StartsWithAny(string s, params string[] prefixes) => prefixes.Any(p => s.StartsWith(p, StringComparison.Ordinal));

    private static string StatementAt(string[] lines, int i)
    {
        var s = lines[i];
        var k = i;
        while (!lines[k].Contains(';', StringComparison.Ordinal) && k < Math.Min(i + 12, lines.Length - 1) && !lines[k].TrimEnd().EndsWith('{') && !lines[k].TrimEnd().EndsWith('}'))
        {
            k++;
            s += "\n" + lines[k];
        }

        return s;
    }

    private static (int Start, int End, bool Interpolated)? LiteralAround(string line, int pos)
    {
        var i = 0;
        var n = line.Length;
        while (i < n)
        {
            if (line[i] != '"') { i++; continue; }
            var interpolated = false;
            for (var j = i - 1; j >= 0 && (line[j] == '$' || line[j] == '@'); j--) if (line[j] == '$') interpolated = true;
            if (string.CompareOrdinal(line, i, "\"\"\"", 0, 3) == 0)
            {
                var close = line.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                var end = close < 0 ? n : close;
                if (i < pos && pos < end) return (i + 3, end, interpolated);
                i = end + 3;
                continue;
            }

            var k = i + 1;
            while (k < n)
            {
                if (line[k] == '\\') { k += 2; continue; }
                if (line[k] == '"') break;
                k++;
            }

            if (i < pos && pos < k) return (i + 1, k, interpolated);
            i = k + 1;
        }

        return null;
    }

    private static List<string> Holes(string content)
    {
        var found = new List<string>();
        var i = 0;
        while (i < content.Length)
        {
            if (content[i] == '{')
            {
                if (i + 1 < content.Length && content[i + 1] == '{') { i += 2; continue; }
                var depth = 1;
                var j = i + 1;
                while (j < content.Length && depth > 0)
                {
                    depth += (content[j] == '{' ? 1 : 0) - (content[j] == '}' ? 1 : 0);
                    j++;
                }

                found.Add(content[(i + 1)..(j - 1)]);
                i = j;
                continue;
            }

            i++;
        }

        return found;
    }

    private static bool HasHole(string text) => Hole.IsMatch(text);

    private static string? HoleKind(string expression, HashSet<string> shell, HashSet<string> constants)
    {
        var e = expression.Trim();
        if (shell.Contains(e)) return "shell";
        var m = Regex.Match(e, @"^new OwnText\((\w+(?:\.\w+)*)\)$", O, Limit);
        var name = (m.Success ? m.Groups[1].Value : e).Split('.')[^1];
        var bare = e.Replace("new OwnText(", string.Empty, StringComparison.Ordinal).TrimEnd(')');
        return Regex.IsMatch(bare, @"^\w+(?:\.\w+)*$", O, Limit) && constants.Contains(name) ? "const" : null;
    }

    private static (string Class, string Reason) Classify(string[] lines, string line, string statement, string patterns, int lineNumber, HashSet<string> constants)
    {
        var doors = Door.Matches(statement);
        var hasHead = Head.IsMatch(line);
        if (patterns.Contains("P4", StringComparison.Ordinal) && !hasHead && Decl.IsMatch(line)) return ("constant", "a declaration: no command text on the line");
        if (patterns.Contains("P4", StringComparison.Ordinal) && !hasHead && Unqualified.IsMatch(line)) return ("door", "a call of a door member of the same type");
        if (patterns.Contains("P4", StringComparison.Ordinal) && !hasHead && NamedConstantRef.IsMatch(line) && !HasHole(line.Replace("{{", string.Empty, StringComparison.Ordinal))) return ("constant", "a reference to a named constant");
        if (patterns.Contains("P4", StringComparison.Ordinal) && doors.Count > 0)
        {
            var ok = true;
            foreach (Match m in doors)
            {
                if (!m.Groups[1].Value.StartsWith("PrintedCommand.", StringComparison.Ordinal)) continue;
                var j = statement.IndexOf('(', m.Index) + 1;
                var rest = statement[j..];
                var literal = Regex.Match(rest, @"^\s*""((?:[^""\\]|\\.)*)""", O, Limit);
                ok = ok && literal.Success && !rest.TrimStart().StartsWith('$') && Regex.IsMatch(rest[literal.Length..], @"^\s*[,)]", O, Limit);
            }

            if (ok) return ("door", "callee " + doors[0].Groups[1].Value);
        }

        var tool = Tool.Match(line);
        if ((patterns.Contains("P6", StringComparison.Ordinal) || patterns.Contains("P7", StringComparison.Ordinal) || tool.Success) && !hasHead)
        {
            if (tool.Success && HasHole(line[tool.Index.. ][tool.Length..])) return ("unclassified", "a curia_ tool name followed by a hole");
            if (!patterns.Contains("P4", StringComparison.Ordinal)) return ("constant", "a tool name with no hole");
        }

        var heads = Head.Matches(line);
        if (heads.Count == 0) return patterns.Contains("P5", StringComparison.Ordinal) ? ("constant", "a template word, no command head") : ("unclassified", "no command head on the line");

        var from = Math.Max(0, lineNumber - 1 - 12);
        var to = Math.Min(lines.Length, lineNumber + 1);
        var window = string.Join('\n', lines[from..to]);
        var shell = new HashSet<string>(ShellOut.Matches(window).Select(m => m.Groups[1].Value).Concat(ShellParam.Matches(window).Select(m => m.Groups[1].Value)), StringComparer.Ordinal);
        var kinds = new List<string>();
        foreach (Match h in heads)
        {
            if (LiteralAround(line, h.Index) is not var (s, e, interpolated))
            {
                kinds.Add(HasHole(line) ? "unclassified" : "constant");
                continue;
            }

            var tail = line[(h.Index + h.Length)..e];
            var cut = tail.Length;
            foreach (var stop in new[] { "\\n", "`" })
            {
                var k = tail.IndexOf(stop, StringComparison.Ordinal);
                if (k >= 0) cut = Math.Min(cut, k);
            }

            var holes = interpolated ? Holes(tail[..cut]) : [];
            if (holes.Count > 0)
            {
                var ks = holes.Select(x => HoleKind(x, shell, constants)).ToList();
                kinds.Add(ks.All(x => x is not null) ? (ks.Contains("shell") ? "shell-word" : "constant") : "unclassified");
                continue;
            }

            var after = line[Math.Min(line.Length, e + 1)..].TrimStart();
            if (cut == tail.Length && after.StartsWith('+'))
            {
                var m = Regex.Match(after, @"^\+\s*(\w+(?:\.\w+)*)\s*(\+|,|\)|;|$)", O, Limit);
                if (m.Success && shell.Contains(m.Groups[1].Value)) { kinds.Add("shell-word"); continue; }
                if (m.Success && constants.Contains(m.Groups[1].Value.Split('.')[^1])) { kinds.Add("constant"); continue; }
                if (Regex.IsMatch(after, @"^\+\s*""", O, Limit)) { kinds.Add("constant"); continue; }
                kinds.Add("unclassified");
                continue;
            }

            kinds.Add("constant");
        }

        if (kinds.Contains("unclassified")) return ("unclassified", "a hole or a join in the command's span that is not a shell word or a named constant");
        return kinds.Contains("shell-word") ? ("shell-word", "every hole is a shell word the member declared") : ("constant", "the command's span holds no hole and no join");
    }

    /// <summary>Every hit of the three assemblies under <paramref name="repoRoot"/>, classed.</summary>
    internal static List<CensusHit> Scan(string repoRoot)
    {
        var files = new List<(string Group, string Path)>();
        var constants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in Groups)
        {
            var dir = Path.Combine(repoRoot, "src", group);
            foreach (var path in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var norm = path.Replace('\\', '/');
                if (norm.Contains("/bin", StringComparison.Ordinal) || norm.Contains("/obj", StringComparison.Ordinal)) continue;
                files.Add((group, path));
                foreach (Match c in ConstDecl.Matches(File.ReadAllText(path))) constants.Add(c.Groups[1].Value);
            }
        }

        var hits = new List<CensusHit>();
        foreach (var (group, path) in files)
        {
            var rel = Path.GetRelativePath(repoRoot, path).Replace('\\', '/');
            var lines = File.ReadAllText(path).Split('\n').Select(StripComment).ToArray();
            var members = Members(lines);
            for (var i = 0; i < lines.Length; i++)
            {
                var l = lines[i];
                var pats = new List<string>();
                if (P1.IsMatch(l))
                {
                    var ctx = l;
                    for (var k = i + 1; k < Math.Min(i + 4, lines.Length); k++)
                    {
                        if (lines[k - 1].Contains(';', StringComparison.Ordinal)) break;
                        ctx += " " + lines[k];
                    }

                    if (P2.Any(r => r.IsMatch(ctx))) pats.Add("P1+P2");
                }

                if (P3.IsMatch(l) && l.Contains("curia", StringComparison.Ordinal)) pats.Add("P3");
                if (P4.IsMatch(l)) pats.Add("P4");
                if (P5.IsMatch(l)) pats.Add("P5");
                if (P6.IsMatch(l)) pats.Add("P6");
                if (P7.IsMatch(l)) pats.Add("P7");
                if (pats.Count == 0) continue;

                var patterns = string.Join('|', pats);
                var statement = StatementAt(lines, i);
                var (cls, reason) = Classify(lines, l.Trim(), statement, patterns, i + 1, constants);
                hits.Add(new CensusHit(group, rel, i + 1, patterns, l.Trim(), statement, members[i].Type ?? "?", members[i].Member ?? "?", cls, reason));
            }
        }

        return hits;
    }
}

/// <summary>One row of <c>PrintedCommandExceptions.tsv</c>: a hit a human read, keyed by file, member and the hash of its statement.</summary>
internal sealed record CensusRow(string File, string Member, string Hash, int Count, string Class, string Guard, string Reason);

/// <summary>
/// R10.144 (errata G153), the printed-command census as a fact (SPEC 15.4): over the three client assemblies' source, every hit of the PR1 sweep's patterns is mechanically a <c>constant</c> (the command's
/// span holds no hole and no join), a <c>door</c> call (a member of the closed door list; for <c>PrintedCommand.Span</c> and <c>AsAgent</c> the first argument a literal with no hole), a <c>shell-word</c>
/// (every hole an identifier the member declares as the <c>out</c> of a shell-word call, or a named constant), or a row of <c>PrintedCommandExceptions.tsv</c>. A hit that is none of these and has no row
/// fails, naming <c>file::member</c> and the span; a row that matches no hit fails as stale; a row whose content hash no longer matches its hit fails (the text was edited: read it again).
///
/// <para><b>What it cannot see.</b> A guard's outcome: a row proves a human read the site and that it has not been edited since, not that the guard gates the print; the hostile-feed table
/// (<c>PrintedCommandFeedTests</c>) and the probes of errata G152 hold that. It is source text over three assemblies: a command whose head is a constant in another file, one assembled over separate statements
/// or printed without the word <c>curia</c>, and a hole that is a call are past it. The other assemblies' hits (Forum and operator start messages naming a constant verb) are out of scope and held by the recorded sweep.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class PrintedCommandCensusTests
{
    private const string ExceptionsFile = "tests/Curia.Architecture.Tests/PrintedCommandExceptions.tsv";
    private const string FeedFile = "tests/Curia.Client.Tests/PrintedCommandFeedTests.cs";
    private static readonly string[] RowClasses = ["tool-call", "outside-command", "guarded-by-outcome", "shell-word-not-id"];

    /// <summary>The closed door list (SPEC 15.4): each member that takes a string and returns text holding a command. PC3 asserts each has a feed row or a <c>not fed:</c> row.</summary>
    internal static readonly string[] DoorList =
    [
        "Hints.ReCheck", "Hints.Read", "Hints.Verify", "Hints.Comment", "Hints.Thread", "Hints.MoreBoard", "Hints.Retire", "Hints.Keys", "Hints.More",
        "RevisedWords.RevisesLine", "NearWording.CliRead", "SigningKeyStanding.UseKeyCommand", "SigningKeyStanding.OthersSentence", "NotInForceReport.RetireCommand", "NotInForceReport.RotateCommand",
        "ProfileEnrolment.CommandText", "Supersession.RevisionRefusal", "CitationLines.UnknownWords", "PrintedCommand.Span",
    ];

    private static string Root => OwnWords.RepoRoot();

    private static List<CensusRow> Rows(List<string> failures)
    {
        var rows = new List<CensusRow>();
        var n = 0;
        foreach (var raw in File.ReadAllLines(Path.Combine(Root, ExceptionsFile)))
        {
            n++;
            if (raw.Length == 0 || raw[0] == '#') continue;
            var f = raw.Split('\t');
            if (n == 1 || (f.Length > 0 && f[0] == "file")) continue;
            if (f.Length != 7) { failures.Add($"{ExceptionsFile}:{n}: {f.Length} fields, not 7"); continue; }
            if (!int.TryParse(f[3], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1) { failures.Add($"{ExceptionsFile}:{n}: count {f[3]} is not a positive integer"); continue; }
            if (!RowClasses.Contains(f[4], StringComparer.Ordinal)) failures.Add($"{ExceptionsFile}:{n}: class {f[4]} is none of {string.Join(", ", RowClasses)}");
            if (f[6].Trim().Length == 0 || f[5].Trim().Length == 0) failures.Add($"{ExceptionsFile}:{n}: the guard and the reason are required");
            rows.Add(new CensusRow(f[0], f[1], f[2], count, f[4], f[5], f[6]));
        }

        return rows;
    }

    private static string Span(CensusHit h) => h.Text.Length <= 140 ? h.Text : h.Text[..140] + "...";

    /// <summary>
    /// PC1. Every hit is mechanical or has a row; no row is stale; no row's hash is of an edited hit. A <c>shell-word-not-id</c> row must match a hit the scanner classes mechanically as <c>shell-word</c>; when a
    /// site is later guarded by <c>PostId.Parse</c> that row is stale and red until removed, so the closure of lead (b) of item 489 is visible and no row prejudges it.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public void PC1_EveryHitIsMechanicalOrHasARowAndNoRowIsStaleOrEdited()
    {
        var failures = new List<string>();
        var hits = PrintedCommandScanner.Scan(Root);
        var rows = Rows(failures);
        var byKey = rows.GroupBy(r => (r.File, r.Member, r.Hash)).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var (key, list) in byKey)
            if (list.Count > 1) failures.Add($"row {key.File}::{key.Member} {key.Hash}: duplicated");

        var hitKeys = hits.GroupBy(h => (h.File, h.Where, h.Hash)).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var h in hits.Where(h => h.Class == "unclassified"))
            if (!byKey.ContainsKey((h.File, h.Where, h.Hash)))
                failures.Add($"{h.File}::{h.Where} (line {h.Line}, hash {h.Hash}): a printed command the scanner cannot close ({h.Reason}) and no row names: {Span(h)}");

        foreach (var row in rows)
        {
            if (!hitKeys.TryGetValue((row.File, row.Member, row.Hash), out var matching))
            {
                failures.Add($"row {row.File}::{row.Member} {row.Hash} ({row.Class}): matches no hit: stale, or the hit's text was edited (read it again and re-key the row)");
                continue;
            }

            if (matching.Count != row.Count) failures.Add($"row {row.File}::{row.Member} {row.Hash}: count {row.Count}, hits {matching.Count}");
            var wanted = row.Class == "shell-word-not-id" ? "shell-word" : "unclassified";
            if (matching.Any(h => h.Class != wanted))
                failures.Add($"row {row.File}::{row.Member} {row.Hash}: class {row.Class} needs a hit the scanner classes {wanted}, and it classes {string.Join(",", matching.Select(h => h.Class).Distinct())}");
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>PC2. The hit counts per assembly equal the sweep script's (104, 76, 13), the floors hold and the table stays inside its bounds; the runner prints the class counts for the entry.</summary>
    [Fact(Timeout = 60_000)]
    public void PC2_TheCountsAreTheSweepsAndTheTableIsInsideItsBounds()
    {
        var failures = new List<string>();
        var hits = PrintedCommandScanner.Scan(Root);
        var rows = Rows(failures);
        var perGroup = hits.GroupBy(h => h.Group).ToDictionary(g => g.Key, g => g.Count());
        // Curia.Client 104 to 107 (errata G155): the two identifier-refused spans and the shape-refused span now name curia enrol in ProfileEnrolment; all three are class constant.
        // Curia.Client 107 to 108 and Curia.Client.Cli 76 to 77 (errata G162): the inbox's answering command is now a PrintedCommand.Span naming the profile, and the tier reminder's guard sentence names curia keys through the same door.
        // Curia.Client 108 to 110 (errata G163): the suspension's still-kept sentence names curia resend through PrintedCommand.Span, and its tool form names curia_resend with the digest.
        foreach (var (group, expected) in new[] { ("Curia.Client", 110), ("Curia.Client.Cli", 77), ("Curia.Mcp", 13) })
            if (perGroup.GetValueOrDefault(group) != expected) failures.Add($"{group}: {perGroup.GetValueOrDefault(group)} hits, the sweep script's is {expected} (a difference is a scanner defect or a source that moved: re-read the table)");
        if (hits.Count < 185) failures.Add($"hits in scope {hits.Count}, floor 185");
        var p12 = hits.Count(h => h.Patterns.StartsWith("P1+P2", StringComparison.Ordinal));
        if (p12 < 110) failures.Add($"P1+P2 hits {p12}, floor 110");
        if (rows.Count > 40) failures.Add($"{rows.Count} exception rows, stop above 40: the mechanical classes are failing to hold what they should (a scanner defect, not a table)");
        var shellRows = rows.Count(r => r.Class == "shell-word-not-id");
        if (shellRows > 7) failures.Add($"{shellRows} shell-word-not-id rows: the seven of item 489 lead (b) are the bound; read the new ones");
        TestContext.Current.SendDiagnosticMessage(
            $"PC2: {hits.Count} hits ({string.Join(", ", perGroup.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + " " + p.Value))}); classes {string.Join(", ", hits.GroupBy(h => h.Class).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + " " + g.Count()))}; "
            + $"P1+P2 {p12}; exception rows {rows.Count} ({string.Join(", ", rows.GroupBy(r => r.Class).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + " " + g.Count()))}); report above 28");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>PC3. Every member of the closed door list has a feed row or a <c>not fed:</c> row in <c>PrintedCommandFeedTests</c> (a marker comment <c>// FEED: Type.Member</c> or <c>// NOT FED: Type.Member: reason</c>).</summary>
    [Fact(Timeout = 60_000)]
    public void PC3_EveryDoorListMemberHasAFeedRowOrANotFedRow()
    {
        var text = File.ReadAllText(Path.Combine(Root, FeedFile));
        var failures = DoorList
            .Where(member => !text.Contains("// FEED: " + member, StringComparison.Ordinal) && !text.Contains("// NOT FED: " + member + ":", StringComparison.Ordinal))
            .Select(member => $"{member}: no `// FEED: {member}` row and no `// NOT FED: {member}: <reason>` row in {FeedFile}")
            .ToList();
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>Writes every hit of the scan, one tab-separated line each (group, file, line, patterns, class, member, hash, text), to the path in <c>CURIA_CENSUS_DUMP</c> when it is set: the census file's mechanical half.</summary>
    [Fact(Timeout = 60_000)]
    public void PC0_TheScanCanBeDumpedForTheRecord()
    {
        if (Environment.GetEnvironmentVariable("CURIA_CENSUS_DUMP") is not { Length: > 0 } path) return;
        File.WriteAllLines(path, PrintedCommandScanner.Scan(Root).Select(h => string.Join('\t', h.Group, h.File, h.Line, h.Patterns, h.Class, h.Type + "::" + h.Member, h.Hash, h.Reason, h.Text.Replace('\t', ' '))));
    }
}
