using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Curia.Canon.Json;
using Curia.Domain.Primitives;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// RH1 to RH5 and AG1 (errata G152, R10.95 (rev.); defect D156): the <c>unknown</c> line of <c>curia recheck</c> prints <c>curia resend &lt;value&gt;</c> only for a value of the published digest form, and for any
/// other value prints the one constant sentence of R10.95 words (rev.) and no command. An honest Forum answers <c>malformed</c> for such a value (R9.18), so every probe that reaches the line serves it through a
/// stub that answers <c>unknown</c> for it, or builds the item itself: no honest Forum reproduces this. The words are read from the errata (<see cref="PublishedRecheckFormWords"/>), never typed here; the instant the
/// probes pass in is the oracle of the instant.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed partial class RecheckHostileDigestTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 22, 8, 9, 10, TimeSpan.Zero);

    private static readonly (CitationSurface Surface, string? Agent)[] Combinations =
    [
        (CitationSurface.Cli, null), (CitationSurface.Cli, "alice"),
        (CitationSurface.McpAgent, null), (CitationSurface.McpAgent, "alice"),
        (CitationSurface.McpReadOnly, null), (CitationSurface.McpReadOnly, "alice"),
    ];

    private readonly StubLog _log = new();

    public void Dispose()
    {
        _log.Dispose();
        GC.SuppressFinalize(this);
    }

    private static string InstantOf(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static CitationReport Report(string asked, CitationSurface surface, string? agent) =>
        CitationLines.For([asked], [new CitationDocument(asked, "unknown", [], false, null)], At, surface, agent);

    /// <summary>True where the text holds a control, format, line or paragraph separator character, or a surrogate without its pair.</summary>
    private static bool HoldsHostileCharacter(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c)) return true;
            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse) return true;
        }

        return false;
    }

    private static string Shorten(string text) => text.Length <= 200 ? text : text[..200] + "...";

    /// <summary>
    /// RH1. For each value that is not a digest (the SPEC's, the fourteen scalars of the escape probes and one near a mebibyte) and each of the three surfaces with no agent and with one, over an item the Forum
    /// answered <c>unknown</c>: the line holds no <c>curia resend</c>, no raw control, format or separator character, and ends with the instant sentence and the sentence after it, read from R10.95 words (rev.).
    /// </summary>
    [Fact]
    public void R10_95_RH1_TheUnknownLineOfAValueThatIsNotADigestPrintsNoCommand()
    {
        var expected = PublishedRecheckFormWords.LineAfterTheValue(InstantOf(At));
        var problems = new List<string>();
        var values = HostileDigestValues.Values();
        values.Add(HostileDigestValues.NearOneMebibyte());

        foreach (var (name, value) in values)
        {
            foreach (var (surface, agent) in Combinations)
            {
                var report = Report(value, surface, agent);
                var label = $"{name} on {surface} (agent {agent ?? "none"})";
                if (report.Error is not null || report.Lines.Length != 1) { problems.Add($"{label}: no single line"); continue; }

                var text = report.Lines[0].Text.Text;
                if (text.Contains("curia resend", StringComparison.Ordinal)) problems.Add($"{label}: prints a resend command");
                if (!text.EndsWith(expected, StringComparison.Ordinal)) problems.Add($"{label}: does not end with the published words");
                if (HoldsHostileCharacter(text)) problems.Add($"{label}: holds a raw hostile character");
                if (report.Lines[0].State != "unknown" || !report.Lines[0].Gone) problems.Add($"{label}: the state or the group moved");
            }
        }

        Assert.True(problems.Count == 0, $"{problems.Count} problem(s) over {values.Count} values x {Combinations.Length}: {Shorten(string.Join("; ", problems.Take(6)))}");
    }

    /// <summary>
    /// RH2, a control (green before and after the fix). A well-formed digest the Forum answered <c>unknown</c> prints, on each surface, the words R10.95 published for it: the command with the digest, and what the
    /// surface adds.
    /// </summary>
    [Fact]
    public void R10_95_RH2_AWellFormedDigestPrintsTheCommandItPrintedBefore()
    {
        var digest = HostileDigestValues.WellFormed;
        var instant = InstantOf(At);
        var problems = new List<string>();

        string Line(CitationSurface surface, string? agent) => PublishedClientWords.Fold(Report(digest, surface, agent).Lines[0].Text.Text);

        var published = PublishedClientWords.UnknownLineAt(instant).Replace("<digest>", digest, StringComparison.Ordinal);
        var agentLine = Line(CitationSurface.McpAgent, PublishedResendWords.KitAgent);
        if (!agentLine.Contains(PublishedClientWords.Fold(published), StringComparison.Ordinal)) problems.Add("agent surface: the published line is not printed");
        if (!agentLine.Contains("curia resend " + digest, StringComparison.Ordinal)) problems.Add("agent surface: no command");

        var cliLine = Line(CitationSurface.Cli, null);
        var cliPublished = PublishedResendWords.As(published, null);
        if (!cliLine.Contains(PublishedClientWords.Fold(cliPublished), StringComparison.Ordinal)) problems.Add("command line: the published line is not printed");
        if (!cliLine.Contains(PublishedClientWords.Fold(PublishedAgentWords.PlaceholderSentence), StringComparison.Ordinal)) problems.Add("command line: the placeholder's sentence is not printed");

        var readOnlyLine = Line(CitationSurface.McpReadOnly, null);
        var readOnly = PublishedClientWords.Fold(PublishedAgentWords.ReadOnlyUnknownWords.Replace("<digest>", digest, StringComparison.Ordinal));
        if (!readOnlyLine.Contains(readOnly, StringComparison.Ordinal)) problems.Add("read-only surface: the published words are not printed");

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    private static readonly Regex ResendWithAValue = ResendWithAValueRegex();

    [GeneratedRegex(@"curia resend (?!<digest>)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex ResendWithAValueRegex();

    private static readonly Regex CodeSpan = CodeSpanRegex();

    [GeneratedRegex(@"`([^`\r\n]*)`", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex CodeSpanRegex();

    private async Task<(int Exit, string Stdout, string Stderr)> RecheckAsync(string[] sent, params string[] items)
    {
        _log.BatchAnswer = _ => items;
        var result = await _log.Client().BatchAsync(sent, MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(result.TryGetValue(out var served, out var refusal), refusal?.Summary);
        return await ConsoleCapture.CaptureAsync(() => Task.FromResult(Program.ReportRecheck(sent, served)));
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    /// <summary>
    /// RH3. <c>curia recheck &lt;value&gt;</c> over a stub that answers <c>unknown</c> for a value that is not a digest: exit 5, the sentence after the instant is printed, no <c>curia resend</c> is followed by
    /// anything but the closing line's placeholder <c>&lt;digest&gt;</c>, no code span holds the value, no raw hostile character is written, and a plain printable value is written once, in the quoted first column.
    /// (The closing line still prints the placeholder <c>curia resend &lt;digest&gt;</c>, so this does not assert that no <c>curia resend</c> is written at all.)
    /// </summary>
    [Fact]
    public async Task R10_95_RH3_RecheckOfAValueThatIsNotADigestWritesNoCommandHoldingIt()
    {
        var problems = new List<string>();
        var checkedValues = 0;
        foreach (var (name, original) in HostileDigestValues.Values())
        {
            if (HostileDigestValues.Sendable(original) is not { } value) continue;
            checkedValues++;
            var (exit, stdout, stderr) = await RecheckAsync([value], StubLog.BatchItem(value, "unknown"));
            var all = stdout + "\n" + stderr;
            if (exit != 5) problems.Add($"{name}: exit {exit}, not 5");
            if (!stdout.Contains(PublishedRecheckFormWords.SentenceAfterTheInstant, StringComparison.Ordinal)) problems.Add($"{name}: the published sentence is not printed");
            if (ResendWithAValue.IsMatch(all)) problems.Add($"{name}: a command with a value follows curia resend");
            if (CodeSpan.Matches(all).Any(m => value.Length >= 2 && m.Groups[1].Value.Contains(value, StringComparison.Ordinal))) problems.Add($"{name}: a code span holds the value");
            if (HoldsHostileCharacter(stdout.Replace("\n", string.Empty, StringComparison.Ordinal))) problems.Add($"{name}: a raw hostile character is written");
            var plain = DisplayLiteral.Of(value) == "\"" + value + "\"" && !value.Contains('`', StringComparison.Ordinal) && value.Length >= 2;
            var withoutTheSentence = all.Replace(PublishedRecheckFormWords.SentenceAfterTheInstant, string.Empty, StringComparison.Ordinal);
            if (plain && Occurrences(withoutTheSentence, value) != 1) problems.Add($"{name}: the value is written {Occurrences(withoutTheSentence, value)} times, not once");
        }

        Assert.True(checkedValues >= 25, $"only {checkedValues} values were sent");
        Assert.True(problems.Count == 0, $"{problems.Count} problem(s) over {checkedValues} values: {Shorten(string.Join("; ", problems.Take(6)))}");
    }

    /// <summary>
    /// RH5, a control (green before and after). The honest shape: a Forum that answers <c>malformed</c> for a value that is not a digest prints the <c>malformed</c> line, which names the position and never the value,
    /// and no command with a value; exit 3.
    /// </summary>
    [Fact]
    public async Task R10_95_RH5_AnHonestForumAnswersMalformedAndNoCommandIsPrinted()
    {
        var problems = new List<string>();
        foreach (var (name, original) in HostileDigestValues.Values())
        {
            if (HostileDigestValues.Sendable(original) is not { } value) continue;
            var (exit, stdout, stderr) = await RecheckAsync([value], StubLog.BatchItem(null, "malformed"));
            var all = stdout + "\n" + stderr;
            if (exit != 3) problems.Add($"{name}: exit {exit}, not 3");
            if (!stdout.Contains("digests[0]", StringComparison.Ordinal)) problems.Add($"{name}: the position is not printed");
            if (ResendWithAValue.IsMatch(all)) problems.Add($"{name}: a command with a value follows curia resend");
            if (value.Length >= 3 && all.Replace("sha256:<64 lowercase hex>", string.Empty, StringComparison.Ordinal).Contains(value, StringComparison.Ordinal)) problems.Add($"{name}: the value is echoed");
        }

        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {Shorten(string.Join("; ", problems.Take(6)))}");
    }

    private static readonly string[] BoundaryCharacters =
    [
        "0", "9", "a", "f", "A", "F", "g", "G", "/", "@", ":", "`", "\uFF10", "\uFF41", "\u0660", " ", "\u00e9",
    ];

    private static readonly Func<string, bool>[] Predicates = FourPredicates();

    private static Func<string, bool>[] FourPredicates()
    {
        MethodInfo Find(Type type, string name) =>
            type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(string)])
            ?? throw new InvalidOperationException($"{type.FullName}.{name}(string) was not found");

        var shape = Find(typeof(CitationLines), "IsDigestShape");
        var prefixed = Find(typeof(EnvelopeDigest), "IsPrefixedForm");
        var published = Find(typeof(KeptActs), "IsPublishedForm");
        var passage = Find(typeof(PassageHeader), "IsDigest");
        return [.. new[] { shape, prefixed, published, passage }.Select(m => (Func<string, bool>)(v => (bool)m.Invoke(null, [v])!))];
    }

    /// <summary>
    /// AG1, a control (green before and after; the four are not unified here, errata G152 non-property (b)). The four predicates over a digest's form (<c>CitationLines.IsDigestShape</c>,
    /// <c>EnvelopeDigest.IsPrefixedForm</c>, <c>KeptActs.IsPublishedForm</c>, <c>PassageHeader.IsDigest</c>) agree on RH1's values, the well-formed digest, and a boundary character at the first and at the last place
    /// of the hex; the well-formed digest is accepted by all four and none of the values that are not a digest is.
    /// </summary>
    [Fact]
    public void R10_95_AG1_TheFourDigestPredicatesAgree()
    {
        var values = HostileDigestValues.Values().Select(v => (v.Name, v.Value)).ToList();
        values.Add(HostileDigestValues.NearOneMebibyte());
        values.Add(("well-formed", HostileDigestValues.WellFormed));
        foreach (var c in BoundaryCharacters)
        {
            values.Add(($"{c} last", "sha256:" + HostileDigestValues.Hex[..63] + c));
            values.Add(($"{c} first", "sha256:" + c + HostileDigestValues.Hex[1..]));
        }

        var problems = new List<string>();
        foreach (var (name, value) in values)
        {
            var answers = Predicates.Select(p => p(value)).ToArray();
            if (answers.Distinct().Count() != 1) problems.Add($"{name}: {string.Join(",", answers)}");
        }

        Assert.True(Predicates.All(p => p(HostileDigestValues.WellFormed)), "a predicate refuses the well-formed digest");
        Assert.True(HostileDigestValues.Values().All(v => Predicates.All(p => !p(v.Value))), "a predicate accepts a value that is not a digest");
        Assert.True(values.Count >= 50, $"only {values.Count} values");
        Assert.True(problems.Count == 0, $"{problems.Count} disagreement(s) of the four predicates (shape, prefixed form, published form, passage header): {Shorten(string.Join("; ", problems.Take(8)))}");
    }
}
