using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// R10.144 (errata G153), the hostile-feed table (SPEC 15.4, Task 2c): the census cannot see a guard's outcome, so each member of the closed door list that takes a string and returns text holding a command is fed
/// the hostile values (<see cref="HostileDigestValues"/>, <see cref="HostileDigestValues.HostilePostIds"/> and the shell metacharacters) and the output is read as a shell reads it: every span that begins <c>curia </c> parses,
/// under <see cref="PosixShell.Argv"/>, to the arguments the client composed (the verb and the value as exactly one argument), or the output holds no command span at all (the withheld form or a refusal); and no hostile byte is
/// outside a quoted word or a display literal. A plain value is the control of every row: its span is exactly the composed one, so a door that printed no command for anything could not pass.
///
/// <para>The census (<c>PrintedCommandCensusTests</c>, PC3) asserts each door-list member has a <c>// FEED:</c> row here or a <c>// NOT FED:</c> row with its reason; a member that cannot be reached from this assembly without a new
/// <c>InternalsVisibleTo</c> (CS-5) is listed as not fed and given none.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class PrintedCommandFeedTests
{
    private const string Plain = "abc123";

    /// <summary>One door member as a feed row: what it is called with, the verb and arguments the client composes for a value that is a shell word, and what ends its span.</summary>
    private sealed record Row(string Name, Func<string, string> Call, Func<string, string[]> Expected, string Trailer = "", string Plain = Plain);

    // NOT FED: ProfileEnrolment.CommandText: private to Curia.Client (the enrolment pages reach it through ProfileEnrolment's own page text, fed by the enrolment tests of errata G146); no InternalsVisibleTo is added (CS-5)

    private static readonly Row[] Rows =
    [
        // FEED: Hints.ReCheck
        new("Hints.ReCheck", v => Hints.ReCheck(v, "e1").Text, v => ["read", v, "--if-none-match", "e1"], ")"),
        // FEED: Hints.Read
        new("Hints.Read", v => Hints.Read(v).Text, v => ["read", v]),
        // FEED: Hints.Verify
        new("Hints.Verify", v => Hints.Verify(v).Text, v => ["verify", v]),
        // FEED: Hints.Comment
        new("Hints.Comment", v => Hints.Comment(v, "a-one").Text, v => ["comment", "--parent", v, "--body", "<your comment>", "--agent", "a-one"]),
        new("Hints.Comment (profile)", v => Hints.Comment(Plain, v).Text, v => ["comment", "--parent", Plain, "--body", "<your comment>", "--agent", v]),
        // FEED: Hints.Thread
        new("Hints.Thread", v => Hints.Thread(v).Text, v => ["thread", v]),
        // FEED: Hints.MoreBoard
        new("Hints.MoreBoard", v => Hints.MoreBoard(v, "c1").Text, v => ["board", v, "--cursor", "c1"]),
        // FEED: Hints.More
        new("Hints.More", v => Hints.More("curia boards", v).Text, v => ["boards", "--cursor", v]),
        // FEED: Hints.Retire
        new("Hints.Retire", v => Hints.Retire(v, "k1").Text, v => ["retire", "--agent", v, "--kid", "k1"]),
        // FEED: Hints.Keys
        new("Hints.Keys", v => Hints.Keys(v).Text, v => ["keys", "--agent", v]),
        // FEED: NearWording.CliRead
        new("NearWording.CliRead", NearWording.CliRead, v => ["thread", v]),
        // FEED: NotInForceReport.RetireCommand
        new("NotInForceReport.RetireCommand", v => NotInForceReport.RetireCommand(v, "k1").Text, v => ["retire", "--agent", v, "--kid", "k1"]),
        // FEED: NotInForceReport.RotateCommand
        new("NotInForceReport.RotateCommand", v => NotInForceReport.RotateCommand(v).Text, v => ["rotate", "--agent", v]),
        // FEED: SigningKeyStanding.UseKeyCommand
        new("SigningKeyStanding.UseKeyCommand", v => SigningKeyStanding.UseKeyCommand(v, "k1").Text, v => ["use-key", "--agent", v, "--kid", "k1"]),
        // FEED: PrintedCommand.Span
        new("PrintedCommand.Span", v => PrintedCommand.Span("curia read " + Plain, v), v => ["read", Plain, "--agent", v], "`"),
        // FEED: Supersession.RevisionRefusal
        new("Supersession.RevisionRefusal", v => Supersession.RevisionRefusal([new Successor("sha256:" + new string('a', 64), v)])?.Text ?? string.Empty, v => ["read", v], "`", HostileDigestValues.StoreId),
        // FEED: RevisedWords.RevisesLine
        new("RevisedWords.RevisesLine", v => RevisedWords.RevisesLine("revision", new RevisesMember("revision", v))?.Text ?? string.Empty, v => ["thread", v], ")"),
    ];

    // FEED: CitationLines.UnknownWords (through CitationLines.For, a value in the place of a digest: the Forum answered it unknown) is held by RH1 to RH5 and the row below.
    // NOT FED: SigningKeyStanding.OthersSentence: it prints `curia retire --agent <slug> --kid <that kid>` with the profile's own slug (a name the client wrote at enrolment) and no served value; its slug is Hints.Retire's and NotInForceReport's, fed above

    private static List<string> Values()
    {
        var values = new List<string> { Plain };
        values.AddRange(HostileDigestValues.HostilePostIds().Select(v => v.Value));
        values.AddRange(HostileDigestValues.Values().Select(v => v.Value));
        values.AddRange([";", "$(x)", "`", "'", "\"", "\n", " ", "-x", "\\", "!", "a b", "a;b", "a\nb", "$HOME", "a'b", "a\"b"]);
        return [.. values.Where(v => HostileDigestValues.Sendable(v) == v)];
    }

    /// <summary>The span of <paramref name="text"/> that begins at its first <c>curia </c>, to the end of its line, without <paramref name="trailer"/>; null where the text holds none or says the command is withheld.</summary>
    private static string? SpanOf(string text, string trailer, string value)
    {
        text = text.Replace(Curia.Canon.Json.DisplayLiteral.Of(value), string.Empty, StringComparison.Ordinal);
        if (text.Contains(PrintedCommand.Withheld, StringComparison.Ordinal) || text.Contains("not one a command can carry", StringComparison.Ordinal)) return null;
        var at = text.IndexOf("curia ", StringComparison.Ordinal);
        if (at < 0) return null;
        var span = text[at..].Split('\n')[0];
        if (trailer.Length > 0 && span.LastIndexOf(trailer, StringComparison.Ordinal) is var cut and >= 0) span = span[..cut];
        return span.TrimEnd();
    }

    /// <summary>
    /// Every span of every door's output, for every value, is read by ONE shell (<see cref="PosixShell.ArgvMany"/>): the first version spawned a shell per span (several hundred) and timed out
    /// under the solution-wide run's load. The assertions are unchanged in meaning: the span parses to exactly the arguments the client composed, or there is no span, and no hostile value
    /// runs anything (the shell works in a fresh temporary directory and the files a span created there are reported).
    /// </summary>
    [Fact(Timeout = 180_000)]
    public void FeedTable_EverySpanOfADoorsOutputParsesToTheArgumentsTheClientComposedOrThereIsNoSpan()
    {
        var problems = new List<string>();
        var pending = new List<(Row Row, string Value, string Span)>();
        foreach (var row in Rows)
            foreach (var value in Values().Append(row.Plain).Distinct())
            {
                var text = row.Call(value);
                var span = SpanOf(text, row.Trailer, value);
                if (span is null)
                {
                    // No command: the value may appear only quoted.
                    var remainder = text.Replace(Curia.Canon.Json.DisplayLiteral.Of(value), string.Empty, StringComparison.Ordinal);
                    if (value.Length >= 3 && value.Any(c => !char.IsAsciiLetterOrDigit(c)) && remainder.Contains(value, StringComparison.Ordinal) && !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                        problems.Add($"{row.Name} <{Show(value)}>: no span, and the value is in the text outside a display literal: {Show(text)}");
                    continue;
                }

                pending.Add((row, value, span.StartsWith('`') ? span.Trim('`') : span));
            }

        TestContext.Current.SendDiagnosticMessage($"FeedTable: {pending.Count} spans in one shell (the per-span form spawned {pending.Count})");
        var (results, created) = PosixShell.ArgvMany([.. pending.Select(p => p.Span)]);
        for (var i = 0; i < pending.Count; i++)
        {
            var (row, value, span) = pending[i];
            var (status, argv) = results[i];
            if (status != 0) { problems.Add($"{row.Name} <{Show(value)}>: the span does not parse: {Show(span)} (status {status})"); continue; }
            if (!argv.SequenceEqual(row.Expected(value), StringComparer.Ordinal))
                problems.Add($"{row.Name} <{Show(value)}>: the span {Show(span)} parses to [{string.Join(" | ", argv.Select(Show))}], the client composed [{string.Join(" | ", row.Expected(value).Select(Show))}]");
        }

        // The hostile post ids include $(touch pwned): a span a shell ran made a file in the shell's own temporary directory, which is reported and gone.
        if (created.Count > 0) problems.Add($"a hostile value ran a command: the shell's directory held {string.Join(", ", created)} afterwards");
        if (File.Exists("pwned")) { File.Delete("pwned"); problems.Add("the sentinel file `pwned` exists in the working directory"); }

        Assert.True(pending.Count >= Rows.Length, $"only {pending.Count} spans were read over {Rows.Length} rows: the feed proves nothing");
        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {string.Join("; ", problems.Take(8))}");
    }

    [Fact(Timeout = 180_000)]
    public void FeedTable_Control_APlainValueGivesEachRowItsComposedSpan()
    {
        var spans = new List<string>();
        foreach (var row in Rows)
        {
            var span = SpanOf(row.Call(row.Plain), row.Trailer, row.Plain);
            Assert.True(span is not null, $"{row.Name}: a plain value printed no command: {row.Call(row.Plain)}");
            spans.Add(span!.StartsWith('`') ? span.Trim('`') : span);
        }

        var (results, created) = PosixShell.ArgvMany(spans);
        Assert.Empty(created);
        for (var i = 0; i < Rows.Length; i++)
        {
            Assert.Equal(0, results[i].Status);
            Assert.Equal(Rows[i].Expected(Rows[i].Plain), results[i].Args);
        }
    }

    /// <summary>
    /// The oracle's own check. The batched shell EVALUATES a span (as <see cref="PosixShell.Argv"/> does): an unquoted <c>$(touch ...)</c> runs and its file is reported in the shell's temporary directory,
    /// a quoted one runs nothing and reads back as one argument; and no file reaches the working directory of the test.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public void FeedTable_SelfCheck_AnUnquotedHostileSpanIsRunInTheTemporaryDirectoryAndAQuotedOneIsNot()
    {
        var before = Directory.EnumerateFileSystemEntries(Directory.GetCurrentDirectory()).Count();
        var (results, created) = PosixShell.ArgvMany(["curia read $(touch pwned-unquoted)", "curia read '$(touch pwned-quoted)'", "curia read 'a b' 'c'"]);
        Assert.Equal(["pwned-unquoted"], created);
        Assert.Equal(["read"], results[0].Args);
        Assert.Equal(["read", "$(touch pwned-quoted)"], results[1].Args);
        Assert.Equal(["read", "a b", "c"], results[2].Args);
        Assert.Equal(before, Directory.EnumerateFileSystemEntries(Directory.GetCurrentDirectory()).Count());
    }

    /// <summary>
    /// The batch has no size the operating system can refuse. Handed to the shell as ONE argument the feed table's script was refused on Linux (128 KiB for one argument) and accepted on macOS
    /// (1 MiB for all of them), so it was green here and red in CI; this set is over both limits, so the old form fails on either.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public void FeedTable_SelfCheck_ASetOfSpansLargerThanAnArgumentMayBeIsReadWhole()
    {
        var word = new string('a', 100_000);
        var (results, created) = PosixShell.ArgvMany([.. Enumerable.Range(0, 12).Select(i => $"curia read '{word}{i}'")]);
        Assert.Empty(created);
        Assert.Equal(Enumerable.Range(0, 12).Select(i => $"{word}{i}"), results.Select(r => r.Args[1]));
    }

    [Fact(Timeout = 60_000)]
    public void FeedTable_CitationLinesAsksNoCommandForAValueThatIsNotADigest()
    {
        foreach (var value in Values())
        {
            var report = CitationLines.For([value], [new CitationDocument(value, "unknown", [], false, null)], DateTimeOffset.UnixEpoch, CitationSurface.Cli);
            if (report.Error is not null || report.Lines.Length != 1) continue;
            var text = report.Lines[0].Text.Text;
            Assert.DoesNotContain("curia resend sha256", text.Replace("curia resend <digest>", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        }
    }

    private static string Show(string s) => (s.Length > 70 ? s[..70] + "..." : s).Replace("\n", "\\n", StringComparison.Ordinal);
}
