using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// What the probes of errata G111 (R11.138, R10.112) share: the two shapes a declaration makes (A, every key of the identity cascaded: both keys <c>compromised</c> from index 1; B, a declaration from an index after a
/// rotation, which names the older key only), the page <c>curia keys</c> prints for each, and the words read from the errata. The oracle for every number on a page is the key set the double serves, which the probe wrote.
/// </summary>
internal static class DeclaredKit
{
    internal const long Declaration = 5;

    internal static string Kid(string kid) => SigningKeyNotLiveKit.Kid(kid);

    /// <summary>Shape A (<paramref name="whole"/>) or B: k0 bound at 1, k2 bound at 3 by the recorded rotation, the profile signs with k2, the declaration at <see cref="Declaration"/>.</summary>
    internal static (HeldKey K0, HeldKey K2) Scene(KeyActRig rig, bool whole, long? fromA = 1, long? fromB = 4, long declaration = Declaration)
    {
        var (k0, k2) = (HeldKey.New("alice-k0"), HeldKey.New("alice-k2"));
        SigningKeyNotLiveKit.Seed(rig, k2, [(k0, true)], [("rotation", k2.Kid, 3, true)]);
        var first = k0.Served(1) with { Status = "compromised", CompromisedAt = declaration, DisputedFrom = whole ? fromA : fromB };
        var second = whole ? k2.Served(3) with { Status = "compromised", CompromisedAt = declaration, DisputedFrom = fromA } : k2.Served(3);
        rig.Double.KeySet = KeyActDouble.KeySetJson([first, second], [0, 1, 3, declaration], enabled: ["rotation", "retirement", "compromise"]);
        return (k0, k2);
    }

    /// <summary>The declaration line from the errata's span, for the keys, the start and the index it states.</summary>
    internal static string Line(string[] kids, string from, long index)
    {
        var keys = kids.Length == 1
            ? PublishedKeyPagesWords.DeclaredOneKey().Replace("<kid>", Kid(kids[0]), StringComparison.Ordinal)
            : PublishedKeyPagesWords.DeclaredSeveralKeys().Replace("<kid>, <kid>", string.Join(", ", kids.Select(Kid)), StringComparison.Ordinal);
        return PublishedKeyPagesWords.DeclaredLine().Replace("<keys>", keys, StringComparison.Ordinal).Replace("<from>", from, StringComparison.Ordinal).Replace("<index>", index.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    internal static string Consequence(string from) => PublishedKeyPagesWords.DeclaredConsequence().Replace("<from>", from, StringComparison.Ordinal);

    internal static int Count(string text, string line) => text.Split('\n').Count(l => l.TrimEnd('\r') == line);

    internal static async Task<(int Exit, string Stdout, string Stderr)> KeysAsync(KeyActRig rig) =>
        await SigningKeyNotLiveKit.CliAsync(rig, "keys", "--agent", SigningKeyNotLiveKit.Slug);
}

/// <summary>
/// CMP1 to CMP6 (errata G111, R11.138, R10.112): the compromised agent's own page names the operator's declaration as the operator's act. Written against the unmodified tree: each is red by its own assertion there (the page
/// calls the declaration <c>FOREIGN</c>), and CMP2, CMP4's exit rows and CMP8 are guards that hold on the base by nature and are kept by the falsification rows.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each rig is a using declaration; the analyzer loses the ownership across the awaits.")]
public sealed class CompromiseDeclaredPageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>CMP1: in both shapes the page has no FOREIGN line, one declaration line carrying the key set's own start and index, and the errata's consequence once; it exits 6.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R11_138_CMP1_ADeclarationIsTheOperatorsActAndNotForeign(bool whole)
    {
        using var rig = KeyActRig.Create();
        var (k0, k2) = DeclaredKit.Scene(rig, whole);
        string[] named = whole ? [k0.Kid, k2.Kid] : [k0.Kid];
        var from = whole ? "1" : "4";
        var line = DeclaredKit.Line(named, from, DeclaredKit.Declaration);

        var (exit, stdout, stderr) = await DeclaredKit.KeysAsync(rig);

        SigningKeyNotLiveKit.Red(
            "exit 6; FOREIGN lines 0; the declaration line 1; the consequence 1",
            $"exit {exit}; FOREIGN lines {Regex.Count(stdout, "FOREIGN:", RegexOptions.CultureInvariant)}; the declaration line {DeclaredKit.Count(stdout, line)}; the consequence {DeclaredKit.Count(stdout, DeclaredKit.Consequence(from))}",
            stdout + "\n--- the line, from the errata ---\n" + line + "\n" + stderr);
    }

    /// <summary>CMP1 (numbers): every figure on the line is the key set's, and the start is never taken from the declaration's own index; the key set here states 37 and 41.</summary>
    [Fact]
    public async Task R11_138_CMP1_TheNumbersAreTheKeySetsAndNotDerived()
    {
        using var rig = KeyActRig.Create();
        var (k0, k2) = DeclaredKit.Scene(rig, whole: true, fromA: 37, declaration: 41);
        var line = DeclaredKit.Line([k0.Kid, k2.Kid], "37", 41);

        var (_, stdout, _) = await DeclaredKit.KeysAsync(rig);

        SigningKeyNotLiveKit.Red(
            "the declaration line 1 (start 37, index 41); the consequence 1 (start 37)",
            $"the declaration line {DeclaredKit.Count(stdout, line)} (start 37, index 41); the consequence {DeclaredKit.Count(stdout, DeclaredKit.Consequence("37"))} (start 37)",
            stdout + "\n--- the line, from the errata ---\n" + line);
    }

    /// <summary>CMP1 (an older Forum): a key set that states no start prints NOT STATED and the errata's other consequence, and never prints 0.</summary>
    [Fact]
    public async Task R11_138_CMP1_AnUnstatedStartIsSaidAndNeverZero()
    {
        using var rig = KeyActRig.Create();
        var (k0, k2) = DeclaredKit.Scene(rig, whole: false);
        rig.Double.KeySet = KeyActDouble.KeySetJson([k0.Served(1) with { Status = "compromised", CompromisedAt = DeclaredKit.Declaration }, k2.Served(3)], [0, 1, 3, DeclaredKit.Declaration], enabled: ["rotation", "retirement", "compromise"]);
        var line = DeclaredKit.Line([k0.Kid], PublishedKeyPagesWords.DeclaredNotStated(), DeclaredKit.Declaration);

        var (exit, stdout, _) = await DeclaredKit.KeysAsync(rig);

        SigningKeyNotLiveKit.Red(
            "exit 6; the line says NOT STATED 1; the consequence for an unstated start 1; no FOREIGN",
            $"exit {exit}; the line says NOT STATED {DeclaredKit.Count(stdout, line)}; the consequence for an unstated start {DeclaredKit.Count(stdout, PublishedKeyPagesWords.DeclaredConsequenceNotStated())}; {(stdout.Contains("FOREIGN:", StringComparison.Ordinal) ? "FOREIGN present" : "no FOREIGN")}",
            stdout + "\n--- the line, from the errata ---\n" + line);
    }

    /// <summary>CMP1 (disagreement): a declaration has one start, so keys that state two are not read as stating one: the line says NOT STATED (non-property (i)).</summary>
    [Fact]
    public async Task R11_138_CMP1_KeysThatStateDifferentStartsAreNotReadAsStatingOne()
    {
        using var rig = KeyActRig.Create();
        var (k0, k2) = DeclaredKit.Scene(rig, whole: true);
        rig.Double.KeySet = KeyActDouble.KeySetJson(
            [k0.Served(1) with { Status = "compromised", CompromisedAt = DeclaredKit.Declaration, DisputedFrom = 1 }, k2.Served(3) with { Status = "compromised", CompromisedAt = DeclaredKit.Declaration, DisputedFrom = 2 }],
            [0, 1, 3, DeclaredKit.Declaration],
            enabled: ["rotation", "retirement", "compromise"]);
        var line = DeclaredKit.Line([k0.Kid, k2.Kid], PublishedKeyPagesWords.DeclaredNotStated(), DeclaredKit.Declaration);

        var (_, stdout, _) = await DeclaredKit.KeysAsync(rig);

        SigningKeyNotLiveKit.Red(
            "the line says NOT STATED 1; the consequence for an unstated start 1",
            $"the line says NOT STATED {DeclaredKit.Count(stdout, line)}; the consequence for an unstated start {DeclaredKit.Count(stdout, PublishedKeyPagesWords.DeclaredConsequenceNotStated())}",
            stdout + "\n--- the line, from the errata ---\n" + line);
    }

    /// <summary>
    /// CMP2: FOREIGN stays where it belongs. A rotation or a retirement the profile did not make and an entry the key set cannot account for are FOREIGN beside a declaration that is not; a declaration row the Forum skips
    /// is a SKIPPED line and never a declaration (the ceiling: the Forum acted on none of it).
    /// </summary>
    [Theory]
    [InlineData("rotation")]
    [InlineData("retirement")]
    [InlineData("unaccounted")]
    [InlineData("skipped-declaration")]
    public async Task R11_138_CMP2_ForeignStaysForwhatIsNotTheDeclaration(string row)
    {
        using var rig = KeyActRig.Create();
        var (k0, k2) = (HeldKey.New("alice-k0"), HeldKey.New("alice-k2"));
        SigningKeyNotLiveKit.Seed(rig, k2, [(k0, true)], [("rotation", k2.Kid, 3, true)]);
        var declared = k0.Served(1) with { Status = "compromised", CompromisedAt = 6, DisputedFrom = 4 };
        switch (row)
        {
            case "rotation":
                rig.Double.KeySet = KeyActDouble.KeySetJson([declared, k2.Served(3), new KeyActDouble.Key("thief-1", 5)], [0, 1, 3, 5, 6]);
                break;
            case "retirement":
                rig.Double.KeySet = KeyActDouble.KeySetJson([declared, k2.Served(3), new KeyActDouble.Key("alice-k9", 2, "retired", RetiredAt: 5)], [0, 1, 2, 3, 5, 6]);
                break;
            case "unaccounted":
                rig.Double.KeySet = KeyActDouble.KeySetJson([declared, k2.Served(3)], [0, 1, 3, 5, 6]);
                break;
            default:
                rig.Double.KeySet = KeyActDouble.KeySetJson([k0.Served(1), k2.Served(3)], [0, 1, 3], skipped: [(5, "agent.key-compromised", "declaration-signature-invalid")]);
                break;
        }

        var (exit, stdout, _) = await DeclaredKit.KeysAsync(rig);

        var foreignAt5 = stdout.Split('\n').Count(l => Regex.IsMatch(l, @"^FOREIGN: an? .+ at log index 5 that this profile did not make$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        var foreignAt6 = stdout.Split('\n').Count(l => l.StartsWith("FOREIGN:", StringComparison.Ordinal) && l.Contains("at log index 6 ", StringComparison.Ordinal));
        var declarationLines = Regex.Count(stdout, "COMPROMISE DECLARED:", RegexOptions.CultureInvariant);
        var skippedAt5 = stdout.Contains("SKIPPED: the Forum does not act on a row of type agent.key-compromised at log index 5", StringComparison.Ordinal);
        var expected = row == "skipped-declaration"
            ? "exit 6; FOREIGN at 5: 0; declaration lines 0; the SKIPPED line at 5: yes"
            : row == "unaccounted"
                ? "exit 6; FOREIGN at 5: 1; FOREIGN at 6: 0; declaration lines 1; the SKIPPED line at 5: no"
                : "exit 6; FOREIGN at 5: 1; FOREIGN at 6: 0; declaration lines 1; the SKIPPED line at 5: no";
        var actual = row == "skipped-declaration"
            ? $"exit {exit}; FOREIGN at 5: {foreignAt5}; declaration lines {declarationLines}; the SKIPPED line at 5: {(skippedAt5 ? "yes" : "no")}"
            : $"exit {exit}; FOREIGN at 5: {foreignAt5}; FOREIGN at 6: {foreignAt6}; declaration lines {declarationLines}; the SKIPPED line at 5: {(skippedAt5 ? "yes" : "no")}";

        SigningKeyNotLiveKit.Red(expected, actual, stdout);
    }

    /// <summary>CMP3: the whole shape ends with SIGNING KEY NOT LIVE after the declaration and no live key; the partial shape lists the live key, says the profile can still sign and has no SIGNING KEY NOT LIVE. Both exit 6.</summary>
    [Fact]
    public async Task R11_138_CMP3_AWholeDeclarationLeavesNothingToSignWithAndAPartialOneDoes()
    {
        using var whole = KeyActRig.Create();
        var (_, wholeK2) = DeclaredKit.Scene(whole, whole: true);
        var (wholeExit, wholeOut, _) = await DeclaredKit.KeysAsync(whole);
        using var partial = KeyActRig.Create();
        var (_, partialK2) = DeclaredKit.Scene(partial, whole: false);
        var (partialExit, partialOut, _) = await DeclaredKit.KeysAsync(partial);

        var canSignWhole = PublishedKeyPagesWords.DeclaredCanSign().Replace("<kid>", DeclaredKit.Kid(wholeK2.Kid), StringComparison.Ordinal);
        var canSignPartial = PublishedKeyPagesWords.DeclaredCanSign().Replace("<kid>", DeclaredKit.Kid(partialK2.Kid), StringComparison.Ordinal);
        var livePartial = PublishedKeyPagesWords.DeclaredLiveKeys().Replace("<kids>", DeclaredKit.Kid(partialK2.Kid), StringComparison.Ordinal);
        var wholeLine = wholeOut.IndexOf("COMPROMISE DECLARED:", StringComparison.Ordinal);
        var wholeNotLive = wholeOut.IndexOf("SIGNING KEY NOT LIVE:", StringComparison.Ordinal);

        SigningKeyNotLiveKit.Red(
            "whole: exit 6; no live key said 1; can still sign 0; SIGNING KEY NOT LIVE after the declaration; partial: exit 6; the live key listed 1; can still sign 1; SIGNING KEY NOT LIVE 0",
            $"whole: exit {wholeExit}; no live key said {DeclaredKit.Count(wholeOut, PublishedKeyPagesWords.DeclaredNoLiveKey())}; can still sign {DeclaredKit.Count(wholeOut, canSignWhole)}; "
            + $"SIGNING KEY NOT LIVE {(wholeLine >= 0 && wholeNotLive > wholeLine ? "after the declaration" : "not after the declaration")}; "
            + $"partial: exit {partialExit}; the live key listed {DeclaredKit.Count(partialOut, livePartial)}; can still sign {DeclaredKit.Count(partialOut, canSignPartial)}; SIGNING KEY NOT LIVE {SigningKeyNotLiveKit.Mentions(partialOut)}",
            "--- whole ---\n" + wholeOut + "\n--- partial ---\n" + partialOut);
    }

    /// <summary>CMP4: the exit never goes down. Every verb that stopped on the declaration as FOREIGN still stops, exits 6, signs and sends nothing, and says the declaration and no FOREIGN line.</summary>
    [Fact]
    public async Task R11_138_CMP4_ARotationAndARetirementStillStopOnADeclarationAndExitSix()
    {
        using var rig = KeyActRig.Create();
        var (k0, _) = DeclaredKit.Scene(rig, whole: false);
        using var signer = TestSigner.Create("held-1");
        rig.Reload();
        var before = rig.Fingerprint();

        var rotated = await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, signer.Command, Ct));
        var retired = await KeyActRig.CaptureAsync(() => Program.RetireKeyAsync(rig.Client, rig.Session, rig.Store, rig.Profile(), k0.Kid, Ct));
        var line = DeclaredKit.Line([k0.Kid], "4", DeclaredKit.Declaration);

        string Row(string name, (int Exit, string Stdout, string Stderr) r) => $"{name}: exit {r.Exit}; the declaration line {DeclaredKit.Count(r.Stderr, line)}; FOREIGN {Regex.Count(r.Stderr, "FOREIGN:", RegexOptions.CultureInvariant)}";
        var actual = $"{Row("rotate", rotated)}; {Row("retire", retired)}; lifecycle posts {rig.Double.LifecyclePosts}; signatures {signer.Signatures}; profile {(rig.Fingerprint() == before ? "unchanged" : "changed")}";

        SigningKeyNotLiveKit.Red(
            "rotate: exit 6; the declaration line 1; FOREIGN 0; retire: exit 6; the declaration line 1; FOREIGN 0; lifecycle posts 0; signatures 0; profile unchanged",
            actual,
            rotated.Stderr + "\n---\n" + retired.Stderr);
    }

    /// <summary>
    /// CMP4b: a verb that settles a kept act the Forum did not answer stops on a declaration as it stopped on a FOREIGN entry: exit 6, the declaration said and no FOREIGN line, nothing signed or sent, the profile as it was.
    /// </summary>
    [Fact]
    public async Task R11_138_CMP4b_ASettlingVerbStopsOnADeclarationAndExitsSix()
    {
        using var scene = UnheardScene.PendingRotation(UnheardScene.Sent + TimeSpan.FromMinutes(1));
        scene.Rig.Double.KeySet = KeyActDouble.KeySetJson(
            [new KeyActDouble.Key(NotHonouredKit.OwnKid, 1, "compromised", CompromisedAt: 9, DisputedFrom: 1)], [0, 1, 9], enabled: ["rotation", "retirement", "compromise"]);
        var before = scene.Snapshot();
        var line = DeclaredKit.Line([NotHonouredKit.OwnKid], "1", 9);

        var rotate = await scene.RotateAsync(TestContext.Current.CancellationToken);

        SigningKeyNotLiveKit.Red(
            "exit 6; the declaration line 1; FOREIGN 0; 0 lifecycle POSTs; the profile is as it was",
            $"exit {rotate.Exit}; the declaration line {DeclaredKit.Count(rotate.Stdout + rotate.Stderr, line)}; FOREIGN {Regex.Count(rotate.Stdout + rotate.Stderr, "FOREIGN:", RegexOptions.CultureInvariant)}; {scene.Rig.Double.LifecyclePosts} lifecycle POSTs; the profile {(scene.Snapshot() == before ? "is as it was" : "CHANGED")}",
            rotate.Stdout + rotate.Stderr);
    }

    /// <summary>CMP5: after a refused token as a declared agent the footnote says the declaration, after the refusal and before SIGNING KEY NOT LIVE; after a refusal for a key that was only retired it does not (the control).</summary>
    [Fact]
    public async Task R11_138_CMP5_TheFootnoteSaysTheDeclarationAndOnlyForADeclaredKey()
    {
        using var declared = KeyActRig.Create();
        var (k0, k2) = DeclaredKit.Scene(declared, whole: true);
        declared.Double.Token = SigningKeyNotLiveKit.InvalidClient;
        var line = DeclaredKit.Line([k0.Kid, k2.Kid], "1", DeclaredKit.Declaration);
        var (exit, stdout, stderr) = await SigningKeyNotLiveKit.CliAsync(declared, "budget", "--agent", SigningKeyNotLiveKit.Slug);
        var all = PublishedClientWords.Fold(stdout + "\n" + stderr);
        var refusalAt = all.IndexOf("problem type", StringComparison.Ordinal);
        var lineAt = all.IndexOf(PublishedClientWords.Fold(line), StringComparison.Ordinal);
        var notLiveAt = all.IndexOf("SIGNING KEY NOT LIVE:", StringComparison.Ordinal);

        using var retired = KeyActRig.Create();
        retired.Double.KeySet = KeyActDouble.KeySetJson([new KeyActDouble.Key("a-0000abcd", 1, "retired", RetiredAt: 2)], [0, 1, 2]);
        retired.Double.Token = SigningKeyNotLiveKit.InvalidClient;
        var control = await SigningKeyNotLiveKit.CliAsync(retired, "budget", "--agent", SigningKeyNotLiveKit.Slug);

        SigningKeyNotLiveKit.Red(
            "declared: exit 6; the line after the refusal and before SIGNING KEY NOT LIVE; FOREIGN 0; retired key: exit 6; no declaration line",
            $"declared: exit {exit}; the line {(refusalAt >= 0 && lineAt > refusalAt && notLiveAt > lineAt ? "after the refusal and before SIGNING KEY NOT LIVE" : "not placed so")}; FOREIGN {Regex.Count(stdout + stderr, "FOREIGN:", RegexOptions.CultureInvariant)}; "
            + $"retired key: exit {control.Exit}; {((control.Stdout + control.Stderr).Contains("COMPROMISE DECLARED", StringComparison.Ordinal) ? "a declaration line" : "no declaration line")}",
            stdout + "\n" + stderr + "\n--- control ---\n" + control.Stdout + control.Stderr);
    }

    /// <summary>
    /// CMP6: the words. The declaration block holds none of the words the errata forbids (it does not diagnose a cause, advise a retry, or name the operator) (the numbers are held by CMP1).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R11_138_CMP6_TheBlockDiagnosesNoCauseAndNamesNoOperator(bool whole)
    {
        using var rig = KeyActRig.Create();
        DeclaredKit.Scene(rig, whole);

        var (_, stdout, _) = await DeclaredKit.KeysAsync(rig);

        var start = stdout.IndexOf("COMPROMISE DECLARED:", StringComparison.Ordinal);
        var end = stdout.IndexOf("SIGNING KEY NOT LIVE:", start, StringComparison.Ordinal);
        var block = start < 0 ? string.Empty : stdout[start..(end < 0 ? stdout.IndexOf("lifecycle kinds", start, StringComparison.Ordinal) : end)];
        string[] forbidden = ["attack", "stolen", "theft", "thief", "retry", "enrol again", "operator:", "your fault"];
        var found = forbidden.Where(w => block.Contains(w, StringComparison.OrdinalIgnoreCase)).ToArray();
        SigningKeyNotLiveKit.Red(
            "the block exists; forbidden words none",
            $"the block {(block.Length > 0 ? "exists" : "is missing")}; forbidden words {(found.Length == 0 ? "none" : string.Join(",", found))}",
            block);
    }

    /// <summary>CMP8: no false positive. A clean identity, a rotated identity and a retired identity print no declaration line and exit as before (0, 0, 6 because the retirement's key is not live).</summary>
    [Fact]
    public async Task R11_138_CMP8_NoDeclarationLineForAnIdentityNobodyDeclared()
    {
        using var clean = KeyActRig.Create();
        var cleanRun = await DeclaredKit.KeysAsync(clean);

        using var rotated = KeyActRig.Create();
        var (k0, k2) = (HeldKey.New("alice-k0"), HeldKey.New("alice-k2"));
        SigningKeyNotLiveKit.Seed(rotated, k2, [(k0, true)], [("rotation", k2.Kid, 3, true)]);
        rotated.Double.KeySet = KeyActDouble.KeySetJson([k0.Served(1), k2.Served(3)], [0, 1, 3]);
        var rotatedRun = await DeclaredKit.KeysAsync(rotated);

        using var retiredRig = KeyActRig.Create();
        var (r0, r2) = (HeldKey.New("alice-r0"), HeldKey.New("alice-r2"));
        SigningKeyNotLiveKit.Seed(retiredRig, r2, [(r0, true)], [("rotation", r2.Kid, 3, true), ("retirement", r0.Kid, 4, true)]);
        retiredRig.Double.KeySet = KeyActDouble.KeySetJson([r0.Served(1, "retired", 4), r2.Served(3)], [0, 1, 3, 4]);
        var retiredRun = await DeclaredKit.KeysAsync(retiredRig);

        string Row((int Exit, string Stdout, string Stderr) r) => $"exit {r.Exit}; {(r.Stdout.Contains("COMPROMISE DECLARED", StringComparison.Ordinal) ? "a declaration line" : "no declaration line")}";
        SigningKeyNotLiveKit.Red(
            "clean: exit 0; no declaration line; rotated: exit 0; no declaration line; retired: exit 0; no declaration line",
            $"clean: {Row(cleanRun)}; rotated: {Row(rotatedRun)}; retired: {Row(retiredRun)}",
            cleanRun.Stdout + "\n---\n" + rotatedRun.Stdout + "\n---\n" + retiredRun.Stdout);
    }

    /// <summary>CMP9: the help and the exit-six sentence name the declaration: <c>curia keys --help</c> holds the errata's help sentence and the revised exit-six sentence.</summary>
    [Fact]
    public void R11_138_CMP9_TheKeysHelpNamesTheDeclarationAndTheExitSixSentenceDoes()
    {
        var help = PublishedClientWords.Fold(Help.For("keys") ?? string.Empty);
        var sentence = PublishedClientWords.Fold(PublishedKeyPagesWords.DeclaredHelpSentence());
        var exitSix = PublishedClientWords.Fold(PublishedKeyPagesWords.ExitSix());

        SigningKeyNotLiveKit.Red(
            "the help holds the declaration sentence; the help holds the exit-six sentence; the exit-six sentence names COMPROMISE DECLARED",
            $"the help {(help.Contains(sentence, StringComparison.Ordinal) ? "holds" : "does not hold")} the declaration sentence; the help {(help.Contains(exitSix, StringComparison.Ordinal) ? "holds" : "does not hold")} the exit-six sentence; "
            + $"the exit-six sentence {(exitSix.Contains("COMPROMISE DECLARED", StringComparison.Ordinal) ? "names" : "does not name")} COMPROMISE DECLARED",
            help);
    }
}
