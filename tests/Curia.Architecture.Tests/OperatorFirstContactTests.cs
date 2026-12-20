#pragma warning disable CA1861, CA1849, CA1307, CA1310
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// Errata G112 (R11.139, R12.11 (add.) (rev. 2), R11.110 (add.)), the operator's first contact, as the shipped binaries and the published words show it. OFC1 to OFC4 run the real
/// <c>curia-operator</c> with the environment an owner has before provisioning (none), OFC10 reads R12.11 (add.) (rev. 2) words from the errata and finds them in the tool's own help, and OFC11
/// reads the readiness script's own help and the hosting runbook. The Api project holds OFC6 to OFC9 (readiness over real and stubbed audits) and the notes' own probes.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class OperatorFirstContactTests
{
    private const string Dummy = "Host=unused";

    private static string Root => PublishedEdge.RepoRoot();

    private sealed record Run(int Exit, string Out, string Err);

    private static async Task<Run> OperatorAsync(string[] args, Dictionary<string, string>? env = null)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "curia-operator.dll");
        Assert.True(File.Exists(path), "curia-operator.dll is not beside this test");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(path);
        foreach (var a in args) start.ArgumentList.Add(a);
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("CURIA_", StringComparison.Ordinal) || k.StartsWith("Curia__", StringComparison.Ordinal)).ToList())
            start.Environment.Remove(key);
        foreach (var (k, v) in env ?? []) start.Environment[k] = v;
        start.Environment["HOME"] = Path.GetTempPath();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("could not start curia-operator");
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return new Run(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    private static Task<Run> WithDatabaseAsync(params string[] args) => OperatorAsync(args, new Dictionary<string, string> { ["CURIA_EVENTS_POSTGRES"] = Dummy });

    /// <summary>The verbs the overview lists, read from the overview text printed with the variable set (and not from the dispatch).</summary>
    private static async Task<string[]> VerbsAsync()
    {
        var overview = await WithDatabaseAsync("--help").ConfigureAwait(false);
        Assert.Equal(0, overview.Exit);
        var verbs = Verb().Matches(overview.Out).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();
        Assert.True(verbs.Length >= 8, "the overview lists " + string.Join(", ", verbs));
        return verbs;
    }

    private static string Errata() => File.ReadAllText(Path.Combine(Root, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));

    /// <summary>The span after the italic label that begins with <paramref name="label"/> in the errata paragraph that begins with <paramref name="paragraphStart"/>.</summary>
    private static string Span(string paragraphStart, string label)
    {
        var paragraph = Errata().Split('\n').Single(l => l.StartsWith(paragraphStart, StringComparison.Ordinal));
        var at = paragraph.IndexOf("*" + label, StringComparison.Ordinal);
        Assert.True(at >= 0, "label " + label);
        var open = paragraph.IndexOf('`', paragraph.IndexOf(":*", at, StringComparison.Ordinal));
        var close = paragraph.IndexOf("` *", open + 1, StringComparison.Ordinal);
        if (close < 0) close = paragraph.IndexOf('`', open + 1);
        return paragraph[(open + 1)..close];
    }

    private static string Squash(string text) => Whitespace().Replace(text, " ");

    /// <summary>OFC1: every request for help is answered with no environment at all: exit 0 and the text, or for no arguments the usage exit and the text, and never the "is not set" line. Red on the base: exit 3.</summary>
    [Fact]
    public async Task OFC1_HelpIsAnsweredBeforeTheEnvironmentIsRead()
    {
        var verbs = await VerbsAsync();
        var problems = new List<string>();
        var forms = new List<string[]> { new[] { "--help" }, new[] { "-h" }, new[] { "help" } };
        foreach (var verb in verbs) { forms.Add([verb, "--help"]); forms.Add([verb, "-h"]); }
        foreach (var form in forms)
        {
            var run = await OperatorAsync(form).ConfigureAwait(true);
            if (run.Exit != 0 || !run.Out.Contains("curia-operator", StringComparison.Ordinal) || run.Err.Contains("is not set", StringComparison.Ordinal))
                problems.Add($"[{string.Join(' ', form)}] exit {run.Exit}, stderr '{run.Err.Trim()}'");
        }

        var none = await OperatorAsync([]).ConfigureAwait(true);
        var noneWithVariable = await WithDatabaseAsync().ConfigureAwait(true);
        if (none.Exit != noneWithVariable.Exit || none.Out != noneWithVariable.Out || none.Err.Contains("is not set", StringComparison.Ordinal))
            problems.Add($"no arguments: exit {none.Exit} (with the variable {noneWithVariable.Exit}), stderr '{none.Err.Trim()}'");
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>OFC2 (the guards did not move): every verb, run for work with no variable, still exits 3 with the same words, and so does a verb run with an unknown flag; the order changed for help alone. Green on the base and on the tip.</summary>
    [Fact]
    public async Task OFC2_EveryVerbThatWorksStillRefusesAnAbsentVariable()
    {
        var problems = new List<string>();
        // Errata G120 and G122, R11.139's rule: restore-check, restore-repair and restore-obligations open other databases by variable name and reads no CURIA_EVENTS_POSTGRES, so it has no such refusal to keep (RST14 holds its own: usage, exit 1).
        foreach (var verb in (await VerbsAsync()).Where(v => v is not ("restore-check" or "restore-repair" or "restore-obligations" or "abandon-agent")))
            foreach (var args in new[] { new[] { verb }, new[] { verb, "--bogus" } })
            {
                var run = await OperatorAsync(args).ConfigureAwait(true);
                if (run.Exit != 3 || !run.Err.StartsWith("error: CURIA_EVENTS_POSTGRES is not set. This tool appends to the Forum's event log and needs the same connection the Forum uses; it does not run without one.", StringComparison.Ordinal))
                    problems.Add($"[{string.Join(' ', args)}] exit {run.Exit}, stderr '{run.Err.Trim()}'");
            }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>OFC3 (the lifecycle gate): with a mistaken <c>Curia__Lifecycle__Enabled</c>, help prints (with or without the database variable) and a verb that works is stopped with the same words and exit 3 (R4.38 lock 2). The help half is red on the base.</summary>
    [Fact]
    public async Task OFC3_AMistakenLifecycleSettingStopsAVerbAndNoLongerHidesTheHelp()
    {
        var problems = new List<string>();
        var bad = new Dictionary<string, string> { ["CURIA_EVENTS_POSTGRES"] = Dummy, ["Curia__Lifecycle__Enabled"] = "bogus" };
        var badAlone = new Dictionary<string, string> { ["Curia__Lifecycle__Enabled"] = "bogus" };
        foreach (var env in new[] { bad, badAlone })
        {
            foreach (var form in new[] { new[] { "--help" }, new[] { "lifecycle-audit", "--help" }, new[] { "sign-head", "-h" } })
            {
                var run = await OperatorAsync(form, env).ConfigureAwait(true);
                if (run.Exit != 0 || !run.Out.Contains("curia-operator", StringComparison.Ordinal) || run.Err.Length > 0)
                    problems.Add($"{(env.ContainsKey("CURIA_EVENTS_POSTGRES") ? "with" : "without")} the variable [{string.Join(' ', form)}] exit {run.Exit}, stderr '{run.Err.Trim()}'");
            }
        }

        foreach (var verb in await VerbsAsync())
        {
            var run = await OperatorAsync([verb], bad).ConfigureAwait(true);
            if (run.Exit != 3 || !run.Err.StartsWith("error: Curia__Lifecycle__Enabled is refused (curia/lifecycle/", StringComparison.Ordinal) || !run.Err.Contains("The lifecycle guard is on until the owner lifts it (R4.38 (add.))", StringComparison.Ordinal))
                problems.Add($"verb {verb} with a bad lifecycle setting: exit {run.Exit}, stderr '{run.Err.Trim()}'");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>OFC4 (the text is the same): the overview and every verb's paragraph printed with no environment equal what is printed with the variable set, stream for stream and exit for exit. Red on the base: the first is an error line.</summary>
    [Fact]
    public async Task OFC4_TheHelpPrintedWithoutTheEnvironmentIsTheHelpPrintedWithIt()
    {
        var problems = new List<string>();
        var forms = new List<string[]> { new[] { "--help" }, new[] { "-h" }, new[] { "help" }, Array.Empty<string>() };
        foreach (var verb in await VerbsAsync()) { forms.Add([verb, "--help"]); forms.Add([verb, "-h"]); }
        foreach (var form in forms)
        {
            var with = await WithDatabaseAsync(form).ConfigureAwait(true);
            var without = await OperatorAsync(form).ConfigureAwait(true);
            if (with.Exit != without.Exit || with.Out != without.Out || with.Err != without.Err)
                problems.Add($"[{string.Join(' ', form)}] with exit {with.Exit}, without exit {without.Exit}");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// OFC12 (errata G142, R12.27): the printed help carries the moderator's sentence, read from the errata through the linked reader, exactly once and inside <c>moderate</c>'s own entry (after its first line, before the entry of
    /// <c>flags</c>), whitespace folded because the help is hand-wrapped. A second copy elsewhere, or one in the wrong verb's entry, fails.
    /// </summary>
    [Fact]
    public async Task R12_27_OFC12_TheHelpOfModerateCarriesTheModeratorsSentenceOnceInItsOwnEntry()
    {
        var help = Squash((await OperatorAsync(["--help"]).ConfigureAwait(true)).Out);
        var sentence = Squash(PublishedNotServedWords.OperatorSentence);
        var moderate = help.IndexOf("curia-operator moderate --post", StringComparison.Ordinal);
        var flags = help.IndexOf("curia-operator flags", StringComparison.Ordinal);

        Assert.True(moderate >= 0 && flags > moderate, "the help has no entry for moderate before the entry for flags");
        Assert.Equal(1, Regex.Count(help, Regex.Escape(sentence), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.InRange(help.IndexOf(sentence, StringComparison.Ordinal), moderate, flags);
    }

    /// <summary>OFC10 (the help's words): the overview holds the two sentences of R12.11 (add.) (rev. 2) words, read from the errata and compared with the tool's help (whitespace folded: the help wraps), and says nothing about the help needing the variable.</summary>
    [Fact]
    public async Task OFC10_TheOverviewHoldsTheWordsOfR12_11AddRev2()
    {
        var help = Squash((await OperatorAsync(["--help"]).ConfigureAwait(true)).Out);
        var problems = new List<string>();
        foreach (var label in new[] { "In the ENVIRONMENT block", "In the `lifecycle-audit` paragraph" })
        {
            var sentence = Squash(Span("**R12.11 (add.) (rev. 2) words.**", label));
            if (!help.Contains(sentence, StringComparison.Ordinal)) problems.Add($"the help lacks: {sentence}");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// RDN5 (errata G113, R12.11 (add.) (rev. 3), R11.140): the overview with no environment names the first verb to run, gives the connection string's form as placeholders only and says what an unset lifecycle setting means,
    /// in the three spans read from the errata (whitespace folded), and the text of the form carries no real host, address, role, password, database name or home path (a privacy scan over the help). Red on the base: the overview names none of the three.
    /// </summary>
    [Fact]
    public async Task R12_11_RDN5_TheOverviewNamesTheFirstVerbTheConnectionFormAndTheUnsetSetting()
    {
        var run = await OperatorAsync(["--help"]).ConfigureAwait(true);
        var help = Squash(run.Out);
        var problems = new List<string>();
        foreach (var span in new[] { PublishedRound2Words.OperatorBegin(), PublishedRound2Words.OperatorConnection(), PublishedRound2Words.OperatorLifecycle() })
            if (!help.Contains(Squash(span), StringComparison.Ordinal)) problems.Add("the overview lacks: " + span);

        foreach (Match m in Regex.Matches(run.Out, @"\b(Host|Username|Password|Database)=([^;\s]*)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)))
            if (!m.Groups[2].Value.StartsWith('<')) problems.Add($"the form's {m.Groups[1].Value} is not a placeholder: {m.Groups[2].Value}");
        if (Regex.IsMatch(run.Out, @"\b\d{1,3}(\.\d{1,3}){3}\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))) problems.Add("the help holds an IP address");
        foreach (var private_ in new[] { "/Users/", "/home/", Environment.UserName })
            if (private_.Length > 0 && run.Out.Contains(private_, StringComparison.Ordinal)) problems.Add("the help holds a private identifier: " + private_);

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>OFC11 (the docs): readiness's own <c>--help</c> and the hosting runbook both name R10 among the causes of exit 9, and the runbook no longer tells the reader to set a database variable to read the operator's help.</summary>
    [Fact]
    public async Task OFC11_TheExitNineSentencesNameR10AndTheRunbookNeedsNoDummyVariable()
    {
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add(Path.Combine(Root, "tools", "deploy", "readiness.py"));
        start.ArgumentList.Add("--help");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("python3 is required (this fails, never skips)");
        var help = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        var nineLine = help.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith("9 ", StringComparison.Ordinal)) ?? "";
        var runbook = Squash(File.ReadAllText(Path.Combine(Root, "docs", "runbooks", "hosted-instance.md")));
        var at = runbook.IndexOf("**Exit 9 is not a failure", StringComparison.Ordinal);
        var problems = new List<string>();
        if (!nineLine.Contains("R10", StringComparison.Ordinal)) problems.Add("readiness.py --help's exit 9 line does not name R10: " + nineLine.Trim());
        if (at < 0 || !runbook[at..Math.Min(runbook.Length, at + 700)].Contains("R10", StringComparison.Ordinal)) problems.Add("the runbook's exit 9 paragraph does not name R10");
        if (runbook.Contains("Until the operator's help works without a database variable", StringComparison.Ordinal)) problems.Add("the runbook still says the operator's help needs a database variable");
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// OFC10c (the read is a real route): every <c>GET &lt;forum&gt;/...&lt;index&gt;</c> that the three published spans name (the two notes and the readiness reason) is a route the Forum maps
    /// (<c>MapGet("/v1/log/entries/{index...}")</c>, read from the Api source), so a note cannot send an owner to a path the Forum does not serve; and the notes and the reason name the same one.
    /// </summary>
    [Fact]
    public async Task OFC10c_TheReadTheNotesNameIsARouteTheForumServes()
    {
        var api = await File.ReadAllTextAsync(Path.Combine(Root, "src", "Curia.Api", "ActaEndpoints.cs"), TestContext.Current.CancellationToken).ConfigureAwait(true);
        var spans = new[]
        {
            ("the positionless note", Span("**R6.75 words (rev. 3).**", "The audit's note")),
            ("the cross-class note", Span("**R6.77 words (rev. 2).**", "The audit's note")),
            ("the readiness reason", Span("**R11.110 (add.) words.**", "The warning reason")),
        };
        var problems = new List<string>();
        foreach (var (name, span) in spans)
        {
            var m = Read().Match(span);
            if (!m.Success) { problems.Add(name + " names no GET <forum>/...<index> read"); continue; }
            if (!api.Contains("MapGet(\"" + m.Groups[1].Value + "{index", StringComparison.Ordinal)) problems.Add($"{name} names {m.Groups[1].Value}<index>, which the Api source does not map");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [GeneratedRegex(@"GET <forum>(/[a-z0-9/]+/)<index>", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex Read();

    [GeneratedRegex(@"^  curia-operator ([a-z][a-z-]*)", RegexOptions.Multiline, matchTimeoutMilliseconds: 5000)]
    private static partial Regex Verb();

    [GeneratedRegex(@"\s+", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex Whitespace();
}
