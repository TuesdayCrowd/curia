using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RP6 (errata G147, R10.140): <c>CellGrid.PutOwn</c> writes no escape, so it takes only this client's own text, constants and counts. The fence reads the
/// screens' source (the third argument of every call of <c>PutOwn</c> is a syntax fact; in the IL it is a data flow) and accepts an argument without a row
/// only when it is one string literal, a <c>BoardLayoutWording</c> member that takes no string, or a constant of its own file; every other argument is a reasoned row
/// naming where its value comes from. The fence reads arguments, not provenance: a listed name that comes to carry a served value is held by the sweep of rendered cells
/// in <c>BoardTopRowTests</c> (RP5), a different artifact.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
// Errata G153 (R10.144): OwnWordsFenceTests reads every OwnText made and every PutOwn and Box own-argument in IL, in every assembly, through locals, helpers and the call form; this fact reads the source of Screen/ alone.
public sealed partial class ScreenOwnTextFenceTests
{
    private const string ScreenDirectory = "src/Curia.Client.Cli/Screen";

    private const int MaximumRows = 45;

    /// <summary>
    /// An argument that is not a constant: the file, the argument as written with its whitespace collapsed outside literals, how many calls write it
    /// (so a new call with a listed name fails until it is counted), and where the value comes from.
    /// </summary>
    private static readonly (string File, string Expression, int Count, string Reason)[] Allowed =
    [
        ("BoardCards.cs", "row.Mark", 1, "StatusRow.Mark: a StatusRow is built once, in BoardRender.StatusFor, with the literal check or warning mark"),
        ("BoardCards.cs", "line", 1, "the rows of CardSpec.Failure wrapped: BoardLayoutWording.UnverifiedWords(standing) from BoardRender.SpecOf, or null from BoardDetail.Document"),
        ("BoardCards.cs", "gutter", 1, "BoardCards.Gutter: a line number composed from an integer and the card's digit count"),
        ("BoardDetail.cs", "words", 1, "BoardLayoutWording.UnverifiedWords(standing): a BoardLayoutWording sentence chosen by an enum"),
        ("BoardDetail.cs", "row.Mark", 1, "Row.Mark: the first argument of every new Row( in BoardDetail.Cards is a literal mark or string.Empty"),
        ("BoardDetail.cs", "row.Label", 1, "Row.Label: the second argument of every new Row( in BoardDetail.Cards is a literal label or string.Empty; the value is a Row.Value, drawn by PutUntrusted"),
        ("BoardRender.cs", "view", 1, "TopArea's view parameter: a literal at every call (BoardApp.CardsGrid passes thread or details, Help passes keys), never a served value"),
        ("BoardRender.cs", "right", 1, "TopArea's right label: BoardLayoutWording.ThreadOrder or null (BoardApp.CardsGrid)"),
        ("BoardRender.cs", "row", 3, "the rows of StandingRows and NotCheckedRows (wrapped BoardLayoutWording constants), and of TooSmallNotice's warning (the same constant)"),
        ("BoardRender.cs", "lines[i].Length > width ? lines[i][..width] : lines[i]", 1, "TooSmallNotice's lines: BoardLayoutWording constants and BoardLayoutWording.NeedsAtLeast(integers)"),
        ("BoardRender.cs", "count", 1, "the sidebar's post count: an integer formatted invariant, or an en dash"),
        ("BoardRender.cs", "summary", 1, "the sidebar's counts line: two integers formatted invariant in a string.Create template"),
        ("BoardRender.cs", "\" ▲ \" + hiddenAbove.ToString(CultureInfo.InvariantCulture) + \" \"", 1, "a count of hidden items: an integer"),
        ("BoardRender.cs", "\" ▼ \" + hiddenBelow.ToString(CultureInfo.InvariantCulture) + \" \"", 1, "a count of hidden items: an integer"),
        ("BoardRender.cs", "gutter", 1, "BoardCards.Gutter: a line number composed from an integer"),
        ("BoardRender.cs", "badge", 1, "BadgesOf: three literal badges chosen by the item's standing, revision and acceptance flags"),
        ("BoardRender.cs", "BoardLayoutWording.Answers(item.Answers) + \"  ·  \"", 1, "BoardLayoutWording.Answers(int?): a sentence made of a count (the member takes no string), then a separator literal"),
        ("BoardRender.cs", "item.OwnerVerified ? BoardLayoutWording.OwnerVerifiedMark : BoardLayoutWording.OwnerNotVerifiedMark", 1, "a bool chooses between two BoardLayoutWording constants"),
        ("BoardRender.cs", "\"  ·  \" + item.Age", 1, "BoardModel.Age(serverTs, now): this client's own relative age (now, 5m ago ...) or ?, never the served string"),
        ("BoardRender.cs", "key", 2, "Footer's hints and the help's key table: literal key names (BoardKeys, ThreadKeys, DetailKeys, HelpKeys)"),
        ("BoardRender.cs", "\" \" + label + \"  \"", 1, "Footer's hint labels: the literal tables named for key"),
        ("BoardRender.cs", "legend", 1, "Footer's legend: BoardLayoutWording.OwnerVerifiedLegend, or CardScreen's position text made of three integers (rows n-m of k)"),
        ("BoardRender.cs", "does.Length > width - 35 ? does[..(width - 35)] : does", 1, "HelpKeys' meaning column: literal sentences, cut to the width"),
        ("BoardRender.cs", "line", 1, "the help's prose: HelpProse, literals and BoardLayoutWording.ReplyingToLong, wrapped"),
        ("CellGrid.cs", "\"╭\" + new string('─', width - 2) + \"╮\"", 1, "a box's top edge: two literals and a run of one literal character"),
        ("CellGrid.cs", "\"╰\" + new string('─', width - 2) + \"╯\"", 1, "a box's bottom edge: two literals and a run of one literal character"),
        ("CellGrid.cs", "\" \" + ownTitle + \" \"", 1, "Box's ownTitle: every caller passes a literal (Boards, Keys) or CardSpec.Title (BoardLayoutWording constants) or Card.Title (literals); a served title goes through untrustedTitle"),
        ("CellGrid.cs", "\" \" + ownRight + \" \"", 1, "Box's ownRight: every caller passes BoardLayoutWording.Questions(int) and MoreHint, BoardLayoutWording.ContentNote, PassageHeader.Tag (literal tags), BoardLayoutWording.Note(standing) or a literal"),
    ];

    /// <summary>
    /// The <c>ownTitle:</c> and <c>ownRight:</c> arguments of <c>Box(</c> calls that are not constants: <c>Box</c> hands them to <c>PutOwn</c> with no escape, so they are
    /// held by the same discipline (a served title goes through <c>untrustedTitle:</c>).
    /// </summary>
    private static readonly (string File, string Expression, int Count, string Reason)[] BoxAllowed =
    [
        ("BoardCards.cs", "ownTitle: spec.Title", 1, "CardSpec.Title: BoardRender.SpecOf chooses one of BoardLayoutWording's question, answer, accepted-answer, comment and revision titles by the card's kind; BoardDetail.Document passes BoardLayoutWording.ContentTitle"),
        ("BoardCards.cs", "ownRight: spec.Note.Length == 0 ? null : spec.Note", 1, "CardSpec.Note: string.Empty (BoardRender.SpecOf) or BoardLayoutWording.ContentNote (BoardDetail.Document)"),
        ("BoardDetail.cs", "ownTitle: card.Title", 1, "Card.Title: the literals Post, Author, Integrity and The Forum says in BoardDetail.Cards"),
        ("BoardDetail.cs", "ownRight: card.Right.Length == 0 ? null : card.Right", 1, "Card.Right: PassageHeader.Tag (literal tags or null), the literals the Forum's word and the Forum's word, not this client's, or BoardLayoutWording.Note(standing)"),
        ("BoardRender.cs", "ownRight: summary", 1, "MainPanel's summary: BoardLayoutWording.Questions(int) and BoardLayoutWording.MoreHint, a count and a constant"),
    ];

    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("no Curia.sln above the test assembly");
        }
    }

    // ---- the tokenizer ------------------------------------------------------------------------------------------------------------

    /// <summary>The index just past the string or character literal that starts at <paramref name="i"/>, or <paramref name="i"/> when none starts there.</summary>
    private static int SkipLiteral(string s, int i)
    {
        var verbatim = false;
        var interpolated = false;
        var start = i;
        while (start < s.Length && (s[start] == '$' || s[start] == '@'))
        {
            if (s[start] == '@') verbatim = true;
            else interpolated = true;
            start++;
        }

        if (start >= s.Length) return i;
        if (s[start] == '\'' && start == i)
        {
            var j = start + 1;
            while (j < s.Length && s[j] != '\'')
                j += s[j] == '\\' ? 2 : 1;
            return j + 1;
        }

        if (s[start] != '"') return i;
        var k = start + 1;
        while (k < s.Length)
        {
            if (s[k] == '"')
            {
                if (verbatim && k + 1 < s.Length && s[k + 1] == '"') { k += 2; continue; }
                return k + 1;
            }

            if (!verbatim && s[k] == '\\') { k += 2; continue; }
            if (interpolated && s[k] == '{')
            {
                if (k + 1 < s.Length && s[k + 1] == '{') { k += 2; continue; }
                var depth = 1;
                k++;
                while (k < s.Length && depth > 0)
                {
                    var after = SkipLiteral(s, k);
                    if (after != k) { k = after; continue; }
                    if (s[k] == '{') depth++;
                    else if (s[k] == '}') depth--;
                    k++;
                }

                continue;
            }

            k++;
        }

        return s.Length;
    }

    /// <summary>The index just past a comment that starts at <paramref name="i"/>, or <paramref name="i"/> when none does.</summary>
    private static int SkipComment(string s, int i)
    {
        if (i + 1 >= s.Length || s[i] != '/') return i;
        if (s[i + 1] == '/')
        {
            var end = s.IndexOf('\n', i);
            return end < 0 ? s.Length : end;
        }

        if (s[i + 1] != '*') return i;
        var close = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
        return close < 0 ? s.Length : close + 2;
    }

    /// <summary>The whitespace of <paramref name="text"/> collapsed to one space outside string and character literals, and trimmed.</summary>
    private static string Collapse(string text)
    {
        var result = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var after = SkipLiteral(text, i);
            if (after != i) { result.Append(text, i, after - i); i = after; continue; }
            if (char.IsWhiteSpace(text[i]))
            {
                if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
                i++;
                continue;
            }

            result.Append(text[i++]);
        }

        return result.ToString().Trim();
    }

    /// <summary>The arguments of every call of <paramref name="call"/> (for example <c>PutOwn(</c>) in <paramref name="source"/>, outside comments and literals, each with its whitespace collapsed, and the line the call is on.</summary>
    private static List<(int Line, List<string> Arguments)> Calls(string source, string call)
    {
        var found = new List<(int, List<string>)>();
        var i = 0;
        while (i < source.Length)
        {
            var comment = SkipComment(source, i);
            if (comment != i) { i = comment; continue; }
            var literal = SkipLiteral(source, i);
            if (literal != i) { i = literal; continue; }

            if (string.CompareOrdinal(source, i, call, 0, call.Length) == 0 && (i == 0 || !(char.IsLetterOrDigit(source[i - 1]) || source[i - 1] == '_')))
            {
                var arguments = new List<string>();
                var current = new StringBuilder();
                var depth = 0;
                var j = i + call.Length;
                while (j < source.Length)
                {
                    var inner = SkipLiteral(source, j);
                    if (inner != j) { current.Append(source, j, inner - j); j = inner; continue; }
                    var c = source[j];
                    if (c is '(' or '[' or '{') depth++;
                    if (c is ')' or ']' or '}')
                    {
                        if (depth == 0) break;
                        depth--;
                    }

                    if (c == ',' && depth == 0) { arguments.Add(Collapse(current.ToString())); current.Clear(); j++; continue; }
                    current.Append(c);
                    j++;
                }

                arguments.Add(Collapse(current.ToString()));
                found.Add((source.Take(i).Count(ch => ch == '\n') + 1, arguments));
                i = j;
                continue;
            }

            i++;
        }

        return found;
    }

    /// <summary>The third argument of every call of <c>PutOwn(</c>; the declaration <c>int PutOwn(int x, int y, string text, ...)</c> is not a call.</summary>
    private static List<(int Line, string Argument)> ThirdArguments(string source) =>
        [.. Calls(source, "PutOwn(").Where(c => c.Arguments.Count >= 3 && !DeclaredParameter().IsMatch(c.Arguments[2])).Select(c => (c.Line, c.Arguments[2]))];

    /// <summary>The <c>ownTitle:</c> and <c>ownRight:</c> arguments of every call of <c>Box(</c>, as <c>name: expression</c>: the two named arguments <c>Box</c> hands to <c>PutOwn</c> (the declaration has <c>name = default</c>, not <c>name:</c>).</summary>
    private static List<(int Line, string Argument)> BoxOwnArguments(string source) =>
        [.. Calls(source, "Box(").SelectMany(c => c.Arguments.Where(a => a.StartsWith("ownTitle: ", StringComparison.Ordinal) || a.StartsWith("ownRight: ", StringComparison.Ordinal)).Select(a => (c.Line, a)))];

    [GeneratedRegex(@"^string\??\s+\w+$")]
    private static partial Regex DeclaredParameter();

    [GeneratedRegex("^\"(?:[^\"\\\\]|\\\\.)*\"$")]
    private static partial Regex OneLiteral();

    [GeneratedRegex(@"^BoardLayoutWording\.(?<name>\w+)$")]
    private static partial Regex WordingMember();

    [GeneratedRegex(@"^BoardLayoutWording\.(?<name>\w+)\(.*\)$")]
    private static partial Regex WordingMethod();

    [GeneratedRegex(@"^[A-Za-z_]\w*$")]
    private static partial Regex Identifier();

    /// <summary>Whether <paramref name="argument"/> is one of the three forms accepted without a row.</summary>
    private static bool IsConstantForm(string argument, string fileSource, string wordingSource)
    {
        if (OneLiteral().IsMatch(argument)) return true;
        if (WordingMember().IsMatch(argument)) return true;

        if (WordingMethod().Match(argument) is { Success: true } method)
        {
            var name = method.Groups["name"].Value;
            var declarations = Regex.Matches(wordingSource, @"\b" + Regex.Escape(name) + @"\(([^)]*)\)\s*(=>|\{)");
            // every parameter is a count, a flag or the standing enum: nothing a served string could ride in on
            return declarations.Count > 0 && declarations.All(d => d.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .All(p => Regex.IsMatch(p, @"^(int|long|bool)\??\s+\w+$|^(BoardModel\.)?Standing\s+\w+$")));
        }

        if (Identifier().IsMatch(argument))
            return Regex.IsMatch(fileSource, @"\b(const|static\s+readonly)\s+string\s+" + Regex.Escape(argument) + "\\s*=\\s*\"(?:[^\"\\\\]|\\\\.)*\"\\s*;");

        return false;
    }

    // ---- the fence ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void RP6_EveryOwnTextArgumentIsAConstantOrAReasonedRow()
    {
        var files = Directory.GetFiles(Path.Combine(Root, ScreenDirectory), "*.cs");
        Assert.True(files.Length >= 10, "only " + files.Length + " files were read under " + ScreenDirectory);
        var wording = File.ReadAllText(Path.Combine(Root, ScreenDirectory, "BoardLayoutWording.cs"));

        Assert.True(files.Count(f => new FileInfo(f).Length > 1000) >= 8, "the screens' source was not read (fewer than eight files over 1,000 characters)");

        var unlisted = new List<string>();
        var seen = new Dictionary<(string File, string Expression), int>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var source = File.ReadAllText(file);
            Assert.NotEmpty(source);
            foreach (var (line, argument) in ThirdArguments(source))
            {
                if (IsConstantForm(argument, source, wording)) continue;
                if (!Allowed.Any(a => a.File == name && a.Expression == argument)) unlisted.Add($"{name}:{line}: PutOwn(.., .., {argument}, ..)");
                seen[(name, argument)] = seen.GetValueOrDefault((name, argument)) + 1;
            }
        }

        Assert.True(unlisted.Count == 0, "an argument that is not a constant reaches PutOwn, which writes no escape (write a served value through PutUntrusted, or add a reasoned row naming where it comes from): " + string.Join(" | ", unlisted));

        var stale = Allowed.Where(a => seen.GetValueOrDefault((a.File, a.Expression)) == 0).Select(a => $"{a.File}: {a.Expression}");
        Assert.True(!stale.Any(), "rows that match no call (remove them): " + string.Join(" | ", stale));

        var miscounted = Allowed.Where(a => seen.GetValueOrDefault((a.File, a.Expression)) != a.Count)
            .Select(a => $"{a.File}: {a.Expression} (row says {a.Count}, source has {seen.GetValueOrDefault((a.File, a.Expression))})");
        Assert.True(!miscounted.Any(), "a listed argument is written a different number of times than its row says; check where each value comes from: " + string.Join(" | ", miscounted));
    }

    [Fact]
    public void RP6_EveryBoxOwnTitleAndOwnRightIsAConstantOrAReasonedRow()
    {
        var files = Directory.GetFiles(Path.Combine(Root, ScreenDirectory), "*.cs");
        var wording = File.ReadAllText(Path.Combine(Root, ScreenDirectory, "BoardLayoutWording.cs"));

        var unlisted = new List<string>();
        var seen = new Dictionary<(string File, string Expression), int>();
        var calls = 0;
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var source = File.ReadAllText(file);
            foreach (var (line, argument) in BoxOwnArguments(source))
            {
                calls++;
                var value = argument[(argument.IndexOf(": ", StringComparison.Ordinal) + 2)..];
                if (IsConstantForm(value, source, wording)) continue;
                if (!BoxAllowed.Any(a => a.File == name && a.Expression == argument)) unlisted.Add($"{name}:{line}: Box(.., {argument}, ..)");
                seen[(name, argument)] = seen.GetValueOrDefault((name, argument)) + 1;
            }
        }

        Assert.True(calls >= 7, "the fence read only " + calls + " own title and right arguments of Box calls");
        Assert.True(unlisted.Count == 0, "an argument that is not a constant reaches Box's own title or right, which writes no escape (pass a served title as untrustedTitle:, or add a reasoned row): " + string.Join(" | ", unlisted));
        Assert.All(BoxAllowed, row => Assert.False(string.IsNullOrWhiteSpace(row.Reason), row.Expression));
        var wrong = BoxAllowed.Where(a => seen.GetValueOrDefault((a.File, a.Expression)) != a.Count).Select(a => $"{a.File}: {a.Expression} (row says {a.Count}, source has {seen.GetValueOrDefault((a.File, a.Expression))})");
        Assert.False(wrong.Any(), "rows that match no call, or a different number of calls: " + string.Join(" | ", wrong));
    }

    [Fact]
    public void RP6_TheBoxFenceFlagsANonConstantOwnTitleOrRight()
    {
        const string wording = "internal const string Note = \"x\";";
        const string file = "";

        bool Flagged(string call) => BoxOwnArguments(call).Any(a => !IsConstantForm(a.Argument[(a.Argument.IndexOf(": ", StringComparison.Ordinal) + 2)..], file, wording));

        Assert.True(Flagged("grid.Box(0, 1, 2, 3, Tone.Border, ownTitle: item.Title);"));
        Assert.True(Flagged("grid.Box(0, 1, 2, 3, Tone.Border, untrustedTitle: name, ownRight: board + \" x\");"));
        Assert.False(Flagged("grid.Box(0, 1, 2, 3, Tone.Border, ownTitle: \"Keys\");"));
        Assert.False(Flagged("grid.Box(0, 1, 2, 3, Tone.Border, ownTitle: BoardLayoutWording.Note);"));
        Assert.False(Flagged("grid.Box(0, 1, 2, 3, Tone.Border, untrustedTitle: item.Title);"));
        Assert.Empty(BoxOwnArguments("internal void Box(int x, string? ownTitle = null, string? ownRight = null) { }"));

        // fix 9: a wording method that takes a Passage, or any string, is not a constant form
        const string methods = "internal static string Named(Passage p) => \"\"; internal static string Count(int n, bool b) => \"\"; internal static string Stand(BoardModel.Standing standing) => \"\";";
        Assert.False(IsConstantForm("BoardLayoutWording.Named(item.Passage)", file, methods));
        Assert.True(IsConstantForm("BoardLayoutWording.Count(1, true)", file, methods));
        Assert.True(IsConstantForm("BoardLayoutWording.Stand(item.Standing)", file, methods));
    }

    [Fact]
    public void RP6_TheTableIsReasonedAndShort()
    {
        Assert.All(Allowed, row => Assert.False(string.IsNullOrWhiteSpace(row.Reason), row.File + ": " + row.Expression));
        Assert.All(Allowed, row => Assert.Equal(row.Expression, Collapse(row.Expression)));
        Assert.True(Allowed.Length <= MaximumRows, "a table of " + Allowed.Length + " rows means the rule is wrong, not that the table is long");
        Assert.Equal(Allowed.Length, Allowed.Select(a => (a.File, a.Expression)).Distinct().Count());
    }

    [Fact]
    public void RP6_TheFenceFlagsWhatItShouldAndPassesWhatItShould()
    {
        const string wording = "internal const string Note = \"x\"; internal static string Answers(int? served) => \"n\"; internal static string Named(string who) => who;";
        const string file = "private const string Ellipsis = \"…\"; private static string Other = \"a b\";";

        bool Flagged(string call) => ThirdArguments(call).Any(a => !IsConstantForm(a.Argument, file, wording));

        Assert.True(Flagged("grid.PutOwn(1, 2, item.Title, style);"));
        Assert.True(Flagged("grid.PutOwn(1, 2, \" · \" + board, style);"));
        Assert.True(Flagged("grid.PutOwn(1, 2, BoardLayoutWording.Named(item.Title), style);"));
        Assert.True(Flagged("grid.PutOwn(1, 2, Other, style);"));
        Assert.True(Flagged("grid.PutOwn(1, 2, \"a\" + \"b\", style);"));
        Assert.False(Flagged("grid.PutOwn(1, 2, \"a sentence of words\", style);"));
        Assert.False(Flagged("grid.PutOwn(1, 2, BoardLayoutWording.Note, style);"));
        Assert.False(Flagged("grid.PutOwn(1, 2, BoardLayoutWording.Answers(item.Answers), style);"));
        Assert.False(Flagged("grid.PutOwn(1, 2, Ellipsis, style);"));

        // what the tokenizer reads and skips
        Assert.Empty(ThirdArguments("// grid.PutOwn(1, 2, item.Title, style);\n/* PutOwn(1, 2, item.Title, s) */ var s = \"PutOwn(1, 2, item.Title, s)\";"));
        Assert.Empty(ThirdArguments("internal int PutOwn(int x, int y, string text, CellStyle style) => x;"));
        Assert.Equal("F(\"a, b\"[0], 'x')", Assert.Single(ThirdArguments("grid.PutOwn(1, 2, F(\"a, b\"[0], 'x'), style);")).Argument);
        Assert.Equal("$\"{x, 3}\"", Assert.Single(ThirdArguments("grid.PutOwn(1, 2, $\"{x, 3}\", style);")).Argument);
    }
}
