using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// KPG1 to KPG6 (errata G102, R11.132): what a <c>SKIPPED</c> row's predicate covers, the closed table that says it, the count line and the exit sentence of <c>curia keys --help</c>. Every sentence is read from
/// the errata (<see cref="PublishedKeyPagesWords"/>) and the twelve predicates from R6.64's text and from <c>curia-testis</c>'s own list, never from the client's table. Driven in process through
/// <c>Program.ShowKeysAsync</c> as <see cref="KeysCommandSkippedTests"/> drive it. Red before: no gloss line is written, the count line says "published through" and "1 acts".
/// </summary>
[Collection("console")]
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class KeysSkippedGlossTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly int[] Counts = [0, 1, 2, 5];

    private static string Fill(string template, string predicate, string gloss) =>
        template.Replace("<predicate>", predicate, StringComparison.Ordinal).Replace("<gloss>", gloss, StringComparison.Ordinal);

    private static async Task<(int Exit, string Stdout)> KeysAsync(KeyActRig rig)
    {
        var (exit, stdout, _) = await KeyActRig.CaptureAsync(() => Program.ShowKeysAsync(rig.Client, rig.Profile(), Ct));
        return (exit, stdout);
    }

    private static string KeySet(params (long Index, string Type, string Predicate)[] rows) =>
        KeyActDouble.KeySetJson([new KeyActDouble.Key("a-0000abcd", 1)], [0, 1], skipped: rows);

    private static string Means(string stdout) =>
        string.Join(" | ", stdout.Split('\n').Where(l => l.Contains(" means: ", StringComparison.Ordinal)).Select(l => l.Trim()));

    /// <summary>
    /// KPG1, the foreign form: each of the six glossed predicates prints the errata's gloss line beneath its <c>SKIPPED</c> line, and no other predicate's gloss (the swap). Oracle: the errata. Red before: no gloss line.
    /// </summary>
    [Fact]
    public async Task R11_132_KPG1_EachGlossedPredicatePrintsItsOwnGlossBeneathItsLine()
    {
        var template = PublishedKeyPagesWords.GlossTemplate();
        var glosses = PublishedKeyPagesWords.Glosses();
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var (predicate, gloss) in glosses)
        {
            expected.Add($"{predicate}: exit 6; its gloss line; no other gloss");
            actual.Add(await OneAsync(template, glosses, predicate, gloss));
        }

        WholeText.Same(string.Join('\n', expected), string.Join('\n', actual));
    }

    private static async Task<string> OneAsync(string template, (string Predicate, string Gloss)[] glosses, string predicate, string gloss)
    {
        using var rig = KeyActRig.Create();
        rig.Double.KeySet = KeySet((5, "agent.key-retired", predicate));
        var (exit, stdout) = await KeysAsync(rig);
        var line = Fill(template, predicate, gloss);
        var others = glosses.Where(g => g.Predicate != predicate && stdout.Contains(g.Gloss, StringComparison.Ordinal)).Select(g => g.Predicate).ToArray();

        return $"{predicate}: exit {exit}; {(stdout.Split('\n').Any(l => l.Trim() == line) ? "its gloss line" : "no such line: " + Means(stdout))}; {(others.Length == 0 ? "no other gloss" : "also " + string.Join(",", others))}";
    }

    /// <summary>KPG1, the made form: a row at an index the profile recorded prints the gloss too, beneath the second form's line.</summary>
    [Fact]
    public async Task R11_132_KPG1_ARowTheProfileMadePrintsTheGlossToo()
    {
        using var rig = KeyActRig.Create();
        var (rotated, _, error) = await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, null, Ct));
        Assert.True(rotated == 0, error);
        var at = rig.Double.AcceptedAt;
        rig.Reload();
        rig.Double.KeySet = KeySet((at, "agent.key-bound", "broken-link"));

        var (_, stdout) = await KeysAsync(rig);
        var gloss = PublishedKeyPagesWords.Glosses().Single(g => g.Predicate == "broken-link").Gloss;
        var lines = stdout.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var skipped = Array.FindIndex(lines, l => l.StartsWith("SKIPPED: this profile's", StringComparison.Ordinal));

        WholeText.Same(
            "the made line, and the gloss line directly beneath it",
            skipped >= 0 && lines[skipped + 1].Trim() == Fill(PublishedKeyPagesWords.GlossTemplate(), "broken-link", gloss) ? "the made line, and the gloss line directly beneath it" : $"no such pair: {Means(stdout)}");
    }

    /// <summary>
    /// KPG2, the closed table: R6.64's twelve names (parsed from its text, and equal to <c>curia-testis</c>'s) are each glossed or in the bare group, from the errata, and the client's table covers exactly them; a
    /// thirteenth name a fixture adds is reported as uncovered. Oracle: R6.64 and <c>lifecycle.rs</c>. Red before: no table, so all twelve are uncovered.
    /// </summary>
    [Fact]
    public void R11_132_KPG2_EveryPredicateIsGlossedOrBareAndAMissingRowFails()
    {
        var named = PublishedKeyPagesWords.R664Predicates();
        var rust = PublishedKeyPagesWords.RustPredicates();
        var errata = PublishedKeyPagesWords.Glosses().Select(g => g.Predicate).Concat(PublishedKeyPagesWords.BareGroup()).Order(StringComparer.Ordinal).ToArray();
        var thirteenth = SkippedWording.Uncovered([.. named, "thirteenth-thing"]);

        WholeText.Same(
            "R6.64 = curia-testis = errata glossed+bare; client table = R6.64; client uncovered: none; with a thirteenth: thirteenth-thing",
            $"R6.64 {(named.SequenceEqual(rust) ? "=" : "<>")} curia-testis {(named.SequenceEqual(errata) ? "=" : "<>")} errata glossed+bare; client table {(SkippedWording.Known.Order(StringComparer.Ordinal).SequenceEqual(named) ? "=" : "<>")} R6.64; client uncovered: {Join(SkippedWording.Uncovered(named))}; with a thirteenth: {Join(thirteenth)}");

        static string Join(IEnumerable<string> names) => names.Any() ? string.Join(",", names) : "none";
    }

    /// <summary>
    /// KPG3, controls: a predicate outside R6.64 prints as a display literal with no gloss (R10.63), and a bare-group predicate prints no gloss line, exactly as before. Red before: green on the seam (a control).
    /// </summary>
    [Fact]
    public async Task R11_132_KPG3_AnUnknownOrBarePredicatePrintsNoGloss()
    {
        using var rig = KeyActRig.Create();
        var bare = PublishedKeyPagesWords.BareGroup()[0];
        rig.Double.KeySet = KeySet((5, "agent.key-retired", "no-such-predicate"), (6, "agent.key-retired", bare));

        var (_, stdout) = await KeysAsync(rig);

        WholeText.Same(
            $"the unknown one quoted: yes; the bare one bare: yes; gloss lines: none",
            $"the unknown one quoted: {(stdout.Contains("(\"no-such-predicate\")", StringComparison.Ordinal) ? "yes" : "no")}; the bare one bare: {(stdout.Contains($"({bare})", StringComparison.Ordinal) ? "yes" : "no")}; gloss lines: {(Means(stdout).Length == 0 ? "none" : Means(stdout))}");
    }

    /// <summary>
    /// KPG4, the count line: <c>1 act</c>, <c>0 acts</c> and <c>N acts</c> in the errata's sentence; the sentence says what the index means, with the addition only where the key set names a skipped row; a key set with no
    /// lifecycle says so and prints no index. Oracle: the errata. Red before: "lifecycle published through log index 1; 0 acts".
    /// </summary>
    [Fact]
    public async Task R11_132_KPG4_TheCountLineSaysWhatItsIndexMeans()
    {
        var line = PublishedKeyPagesWords.CountLine();
        var addition = PublishedKeyPagesWords.CountAddition();
        var expected = new List<string>();
        var actual = new List<string>();

        using (var rig = KeyActRig.Create())
        {
            var (_, none) = await KeysAsync(rig);
            expected.Add("0 acts: " + Fill2(line, "1", "0 acts"));
            actual.Add("0 acts: " + CountLineOf(none));

            var (rotated, _, error) = await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, null, Ct));
            Assert.True(rotated == 0, error);
            var at = rig.Double.AcceptedAt;
            rig.Reload();
            rig.Double.KeySet = KeyActDouble.KeySetJson([new KeyActDouble.Key("a-0000abcd", 1), new KeyActDouble.Key(rig.Profile().Kid, at)], [0, 1, at]);
            var (_, one) = await KeysAsync(rig);
            expected.Add("1 act: " + Fill2(line, at.ToString(CultureInfo.InvariantCulture), "1 act") + PublishedKeyPagesWords.CountIndices().Replace("<list>", at.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
            actual.Add("1 act: " + CountLineOf(one));
        }

        using (var rig = KeyActRig.Create())
        {
            rig.Double.KeySet = KeySet((5, "agent.key-retired", "broken-link"));
            var (_, skipped) = await KeysAsync(rig);
            expected.Add("a skipped row named: " + Fill2(line, "1", "0 acts") + PublishedKeyPagesWords.CountJoin() + addition);
            actual.Add("a skipped row named: " + CountLineOf(skipped));
        }

        using (var rig = KeyActRig.Create())
        {
            rig.Double.KeySet = KeyActDouble.KeySetJson([new KeyActDouble.Key("a-0000abcd", 1)], null);
            var (_, nothing) = await KeysAsync(rig);
            expected.Add("no lifecycle: " + PublishedKeyPagesWords.CountLineNoLifecycle().Replace("<acts>", "0 acts", StringComparison.Ordinal));
            actual.Add("no lifecycle: " + CountLineOf(nothing));
        }

        WholeText.Same(string.Join('\n', expected), string.Join('\n', actual));

        static string Fill2(string template, string last, string acts) => template.Replace("<last>", last, StringComparison.Ordinal).Replace("<acts>", acts, StringComparison.Ordinal);

        static string CountLineOf(string stdout) =>
            stdout.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.Contains("of this profile recorded", StringComparison.Ordinal)) ?? "no count line";
    }

    /// <summary>
    /// KPG4b: the whole printed count line, for 0, 1 and 5 acts, with and without a skipped row, is the errata's spans joined as the errata publishes them (the join is its own span), so two sentences are never run together.
    /// Red before the fix: "... recorded A row after that index ...".
    /// </summary>
    [Fact]
    public async Task R11_132_KPG4b_TheWholeCountLineIsTheSpansJoinedAsPublished()
    {
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var acts in ActCounts)
            foreach (var skipped in Both)
            {
                var label = acts == 1 ? "1 act" : $"{acts} acts";
                var indices = string.Join(", ", Enumerable.Range(0, acts).Select(i => (100 + i).ToString(CultureInfo.InvariantCulture)));
                var line = PublishedKeyPagesWords.CountLine().Replace("<last>", "1", StringComparison.Ordinal).Replace("<acts>", label, StringComparison.Ordinal)
                    + (acts > 0 ? PublishedKeyPagesWords.CountIndices().Replace("<list>", indices, StringComparison.Ordinal) : string.Empty)
                    + (skipped ? PublishedKeyPagesWords.CountJoin() + PublishedKeyPagesWords.CountAddition() : string.Empty);
                expected.Add($"{label}, skipped {skipped}: {line}");
                actual.Add($"{label}, skipped {skipped}: {await CountLineAsync(acts, skipped)}");
            }

        WholeText.Same(string.Join('\n', expected), string.Join('\n', actual));
    }

    private static readonly int[] ActCounts = [0, 1, 5];

    private static readonly bool[] Both = [false, true];

    private static async Task<string> CountLineAsync(int acts, bool skipped)
    {
        using var rig = KeyActRig.Create();
        rig.Double.KeySet = skipped ? KeySet((5, "agent.key-retired", "broken-link")) : KeyActDouble.KeySetJson([new KeyActDouble.Key("a-0000abcd", 1)], [0, 1]);
        var profile = rig.Profile() with { LifecycleActs = [.. Enumerable.Range(0, acts).Select(i => new LifecycleAct(LifecycleAct.Rotation, "k" + i.ToString(CultureInfo.InvariantCulture), 100 + i))] };
        var (_, stdout, _) = await KeyActRig.CaptureAsync(() => Program.ShowKeysAsync(rig.Client, profile, Ct));
        return stdout.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.Contains("of this profile recorded", StringComparison.Ordinal)) ?? "no count line";
    }

    /// <summary>
    /// KPG4, the plural at five: <c>N acts</c> is not special-cased to 0 and 1 (the sentence, an integer, in the errata's form). Control green on the seam apart from the sentence.
    /// </summary>
    [Fact]
    public void R11_132_KPG4_ThePluralIsRightAtOneAtZeroAndAtFive()
    {
        var acts = Counts.Select(SkippedWording.Acts).ToArray();

        WholeText.Same("0 acts, 1 act, 2 acts, 5 acts", string.Join(", ", acts));
    }

    /// <summary>
    /// KPG5, the exit stays 6 while any row is named, and the page says why in words that name the row (its log index) and not a key: the <c>SKIPPED</c> line, the count line's addition and the operator sentence.
    /// </summary>
    [Fact]
    public async Task R11_132_KPG5_TheExitStaysSixAndThePageNamesTheRowNotAKey()
    {
        using var rig = KeyActRig.Create();
        rig.Double.KeySet = KeySet((5, "agent.key-retired", "statement-mismatch"));

        var (exit, stdout) = await KeysAsync(rig);
        var skipped = stdout.Split('\n').FirstOrDefault(l => l.StartsWith("SKIPPED:", StringComparison.Ordinal)) ?? "no SKIPPED line";

        WholeText.Same(
            "exit 6; names log index 5; says to report it; names no key; the count line's addition",
            $"exit {exit}; {(skipped.Contains("at log index 5", StringComparison.Ordinal) ? "names log index 5" : "no index")}; {(skipped.Contains("report it to the Forum's operator", StringComparison.Ordinal) ? "says to report it" : "no report sentence")}; "
            + $"{(Regex.IsMatch(skipped, @"\bkey [a-z0-9\-]+-[0-9a-f]{4,}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)) ? "names a key" : "names no key")}; "
            + $"{(stdout.Contains(PublishedKeyPagesWords.CountAddition(), StringComparison.Ordinal) ? "the count line's addition" : "no addition")}");
    }

    /// <summary>
    /// KPG5b (Amendment 2): a page that exits 6 because of a <c>SKIPPED</c> line ends with the errata's exit-six sentence, once, as its last line; a clean page (exit 0) carries none. Red before: no such line.
    /// </summary>
    [Fact]
    public async Task R11_132_KPG5b_AnExitSixPageEndsWithTheExitSixSentenceAndACleanPageHasNone()
    {
        var sentence = PublishedKeyPagesWords.ExitSix();
        using var six = KeyActRig.Create();
        six.Double.KeySet = KeySet((5, "agent.key-retired", "statement-mismatch"));
        var (exitSix, pageSix) = await KeysAsync(six);
        using var clean = KeyActRig.Create();
        var (exitClean, pageClean) = await KeysAsync(clean);
        var lastSix = pageSix.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).LastOrDefault() ?? "no lines";

        WholeText.Same(
            "exit 6, the sentence last and once; exit 0, no sentence",
            $"exit {exitSix}, {(lastSix == sentence ? "the sentence last" : "last line: " + lastSix)} and {(CountOf(pageSix, sentence) == 1 ? "once" : CountOf(pageSix, sentence) + " times")}; exit {exitClean}, {(pageClean.Contains(sentence, StringComparison.Ordinal) ? "the sentence" : "no sentence")}");
    }

    private static int CountOf(string text, string needle) => text.Split(needle).Length - 1;

    /// <summary>
    /// KPG18 (Amendment 2): the own-act form of a SKIPPED line is followed by the errata's next-step sentence for its kind (the kids as display literals), beneath the gloss line, once; the foreign form carries none, and no
    /// next step tells the reader to redo the act or to run use-key. Red before: no next step.
    /// </summary>
    [Fact]
    public async Task R11_132_KPG18_AnOwnActRowSaysWhatToDoNext()
    {
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var (kind, type, template, kidHole) in Kinds())
        {
            expected.Add($"{kind}: the next step beneath the gloss; once; no redo, no use-key");
            actual.Add(await NextStepAsync(kind, type, template, kidHole));
        }

        using var foreign = KeyActRig.Create();
        foreign.Double.KeySet = KeySet((5, "agent.key-retired", "statement-mismatch"));
        var (_, pageForeign) = await KeysAsync(foreign);
        expected.Add("foreign form: no next step");
        actual.Add($"foreign form: {(pageForeign.Contains("Do not make this act again yet", StringComparison.Ordinal) ? "a next step" : "no next step")}");

        WholeText.Same(string.Join('\n', expected), string.Join('\n', actual));
    }

    private static async Task<string> NextStepAsync(string kind, string type, string template, string kidHole)
    {
        using var rig = KeyActRig.Create();
        var profile = rig.Profile() with { LifecycleActs = [new LifecycleAct(kind, "held-kid-1", 5, InForce: false)] };
        rig.Double.KeySet = KeySet((5, type, "statement-mismatch"));
        var (_, stdout, _) = await KeyActRig.CaptureAsync(() => Program.ShowKeysAsync(rig.Client, profile, Ct));
        var line = template.Replace(kidHole, Curia.Canon.Json.DisplayLiteral.Of("held-kid-1"), StringComparison.Ordinal).Replace("<signing kid>", Curia.Canon.Json.DisplayLiteral.Of(profile.Kid), StringComparison.Ordinal);
        var lines = stdout.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var at = Array.FindIndex(lines, l => l.StartsWith("SKIPPED: this profile's", StringComparison.Ordinal));
        return $"{kind}: {(at >= 0 && at + 2 < lines.Length && lines[at + 2].Trim() == line ? "the next step beneath the gloss" : "no such line: " + string.Join(" | ", lines.Where(l => l.Contains("Do not make", StringComparison.Ordinal))))}; "
            + $"{(CountOf(stdout, "Do not make this act again yet") == 1 ? "once" : "not once")}; {(stdout.Contains("use-key", StringComparison.Ordinal) || stdout.Contains("again, no sooner", StringComparison.Ordinal) ? "redo or use-key advised" : "no redo, no use-key")}";
    }

    private static (string Kind, string Type, string Template, string KidHole)[] Kinds() =>
    [
        (LifecycleAct.Retirement, "agent.key-retired", PublishedKeyPagesWords.NextStepRetirement(), "<kid>"),
        (LifecycleAct.Rotation, "agent.key-bound", PublishedKeyPagesWords.NextStepRotation(), "<new kid>"),
    ];

    /// <summary>KPG6, <c>curia keys --help</c> states the errata's exit sentence (whitespace folded: the help wraps) and still names the four lines of exit 6. Oracle: the errata.</summary>
    [Fact]
    public void R11_132_KPG6_TheKeysHelpSaysItNeverExitsNine()
    {
        var help = Regex.Replace(Help.For("keys") ?? string.Empty, @"\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        var sentence = Regex.Replace(PublishedKeyPagesWords.HelpExit(), @"\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

        WholeText.Same(
            "the exit sentence; the exit-six sentence; SIGNING KEY NOT LIVE named",
            $"{(help.Contains(sentence, StringComparison.Ordinal) ? "the exit sentence" : "no exit sentence")}; {(help.Contains(Regex.Replace(PublishedKeyPagesWords.ExitSix(), @"\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)), StringComparison.Ordinal) ? "the exit-six sentence" : "no exit-six sentence")}; {(help.Contains("SIGNING KEY NOT LIVE", StringComparison.Ordinal) ? "SIGNING KEY NOT LIVE named" : "SIGNING KEY NOT LIVE not named")}");
    }
}
