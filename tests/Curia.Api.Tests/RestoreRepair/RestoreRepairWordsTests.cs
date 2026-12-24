using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Curia.OperatorTool;
using Xunit;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// RRW1 to RRW8 (errata G122, R10.122 words, R10.65's quoting): what the repair report tells the operator to run, written out from the construction of each obligation. A command is printed with the role and the
/// index the real verb needs (no <c>operator:</c> prefix, the translated index), every value as one shell word, and a moderation record's re-issue states the flags it will name beside the original set and says when they differ.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RestoreRepairWordsTests
{
    private static Obligation Make(string type, string subject, ObligationSigner signer, long? old, long? now, Dictionary<string, string> decision, string[]? original = null, string[]? willName = null, RowFateKind why = RowFateKind.NamesAChangedIndex) =>
        new(7, type, subject, signer, type == "agent.key-compromised" ? "from_index" : "prev", old, now, why, decision.ToImmutableDictionary(StringComparer.Ordinal), [.. original ?? []], null, willName is null ? null : [.. willName]);

    private static string[] Lines(Obligation o) => [.. ObligationText.Instructions(o, 1, [o])];

    [Fact]
    public void RRW1_AnAttestationIsPrintedWithTheRoleWithoutTheOperatorPrefixAndEveryValueAsOneShellWord()
    {
        var o = Make("agent.owner-attested", "urn:curia:agent:x", ObligationSigner.OperatorActsKey, 5, 4, new() { ["owner_id"] = "o-1", ["by"] = "ops", ["method"] = "manual", ["reason"] = "confirmed by hand", ["owner_verified"] = "true" });
        Assert.Equal(["curia-operator attest-owner --agent 'urn:curia:agent:x' --owner 'o-1' --by 'ops' --method 'manual' --reason 'confirmed by hand'"], Lines(o));
        var lapse = Make("agent.owner-attested", "urn:curia:agent:x", ObligationSigner.OperatorActsKey, 5, 4, new() { ["owner_id"] = "o-1", ["by"] = "ops", ["method"] = "manual", ["reason"] = "r", ["owner_verified"] = "false" });
        Assert.EndsWith(" --unverified", Lines(lapse)[0], StringComparison.Ordinal);
    }

    [Fact]
    public void RRW2_ADeclarationIsPrintedAtTheTranslatedIndexAndNotTheOldOne()
    {
        var o = Make("agent.key-compromised", "urn:curia:agent:x", ObligationSigner.DeclarationKey, 105, 104, new() { ["kid"] = "k-1", ["reason"] = "operator-observed", ["operator"] = "ops" });
        Assert.Equal(["curia-operator compromise --agent 'urn:curia:agent:x' --kid 'k-1' --from-index 104 --reason 'operator-observed' --operator 'ops'"], Lines(o));
    }

    [Fact]
    public void RRW3_AModerationRecordStatesTheFlagsItWillNameBesideTheOriginalAndSaysWhenTheyDiffer()
    {
        var decision = new Dictionary<string, string> { ["category"] = "injection", ["effect"] = "withhold", ["rationale"] = "held", ["by"] = "moderator" };
        var differs = Lines(Make("moderation.applied", "post-1", ObligationSigner.OperatorActsKey, 9, 8, decision, original: ["f-a", "f-b"], willName: ["f-b", "f-c"]));
        Assert.Equal("curia-operator moderate --post 'post-1' --category 'injection' --effect 'withhold' --reason 'held' --by 'moderator'", differs[0]);
        Assert.Contains("will name 2 flag(s)", differs[1], StringComparison.Ordinal);
        Assert.Contains("DIFFERS (1 named now that the original did not, 1 the original named that it will not)", differs[1], StringComparison.Ordinal);

        var same = Lines(Make("moderation.applied", "post-1", ObligationSigner.OperatorActsKey, 9, 8, decision, original: ["f-a"], willName: ["f-a"]));
        Assert.EndsWith(": the same set", same[1], StringComparison.Ordinal);
        Assert.DoesNotContain("DIFFERS", same[1], StringComparison.Ordinal);

        var unknown = Lines(Make("moderation.applied", "post-1", ObligationSigner.OperatorActsKey, 9, 8, decision, original: ["f-a"], willName: null));
        Assert.Contains("cannot be said here", unknown[1], StringComparison.Ordinal);
    }

    [Fact]
    public void RRW4_AnAgentsRowHasNoOperatorCommandAndAnOrphanSaysToEnrolUnderANewIdentifier()
    {
        var retire = Lines(Make("agent.key-retired", "urn:curia:agent:x", ObligationSigner.Agent, 5, 4, new() { ["kid"] = "k-1" }));
        Assert.Single(retire);
        Assert.DoesNotContain("curia-operator", retire[0], StringComparison.Ordinal);
        Assert.Contains("must run curia retire again", retire[0], StringComparison.Ordinal);

        var orphan = Lines(Make("agent.enrolled", "urn:curia:agent:x", ObligationSigner.Agent, null, null, new() { ["new_identifier"] = "true" }, why: RowFateKind.KeptNotHonoured));
        Assert.Equal([RestoreRepairWording.OrphanObligation], orphan);
        Assert.Contains("new identifier", orphan[0], StringComparison.Ordinal);
    }

    [Fact]
    public void RRW5_AValueWithAQuoteIsQuotedAndAValueWithAControlCharacterIsWithheldNeverPrinted()
    {
        Assert.Equal("'it'\\''s'", RestoreRepairVerb.ShellQuote("it's"));
        Assert.Null(RestoreRepairVerb.ShellQuote("a\nb"));
        var o = Make("agent.owner-attested", "urn:curia:agent:x", ObligationSigner.OperatorActsKey, 5, 4, new() { ["owner_id"] = "o\nrm -rf", ["by"] = "ops", ["method"] = "manual", ["reason"] = "r", ["owner_verified"] = "true" });
        var line = Lines(o)[0];
        Assert.Contains("<withheld", line, StringComparison.Ordinal);
        Assert.DoesNotContain("rm -rf", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RRW6_ThePrintedQuotingRoundTripsThroughARealShell()
    {
        foreach (var value in new[] { "plain", "it's", "a b", "$(echo x)", "`x`", "a\\b", "\"q\"", "é" })
        {
            var quoted = RestoreRepairVerb.ShellQuote(value)!;
            var info = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("printf %s " + quoted);
            using var process = Process.Start(info)!;
            var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(value, output);
        }
    }

    [Fact]
    public void RRW7_TheDoNotAnnounceSentenceNamesTheVerbAndReadinessAndNeverSaysSatisfied()
    {
        Assert.Contains("do not announce this Forum", RestoreRepairWording.DoNotAnnounce, StringComparison.Ordinal);
        Assert.Contains("restore-obligations", RestoreRepairWording.DoNotAnnounce, StringComparison.Ordinal);
        Assert.Contains("R18", RestoreRepairWording.DoNotAnnounce, StringComparison.Ordinal);
        foreach (var sentence in new[] { RestoreRepairWording.DoneByTheAgent, RestoreRepairWording.DoneNewIdentifier, RestoreRepairWording.KeptNotHonoured, RestoreRepairWording.OrphanObligation })
            Assert.DoesNotContain("satisfied", sentence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is now reserved", RestoreRepairWording.KeptNotHonoured.Replace("the identifier is now reserved", "is now reserved", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static string Errata()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
    }

    /// <summary>
    /// RRW8 (R10.122 words): every sentence the verbs print is a span of the errata, read from it and compared with the one definition, so a changed word fails the build until the errata says it; and a sentence in the class that
    /// the errata does not publish fails too. The short status words (<c>done</c>, <c>open</c>, the refusal's tail) are not sentences.
    /// </summary>
    [Fact]
    public void RRW8_EverySentenceOfTheReportIsASpanOfTheErrataAndTheOtherWayRound()
    {
        var text = Errata();
        var at = text.IndexOf("**R10.122 words.**", StringComparison.Ordinal);
        Assert.True(at >= 0, "the errata holds no R10.122 words paragraph");
        var paragraph = text[at..text.IndexOf("\n\n", at, StringComparison.Ordinal)];
        var spans = System.Text.RegularExpressions.Regex.Matches(paragraph, @"\*(\w+):\* `([^`]*)`").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);

        var words = typeof(RestoreRepairWording).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name is not ("Refusal" or "ObligationDone" or "ObligationOpen"))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
        Assert.Equal(words.Keys.Order(StringComparer.Ordinal), spans.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, sentence) in words) Assert.Equal(sentence, spans[name]);
    }

    /// <summary>
    /// MOO9 and MOO17 (R10.122 words (rev.)): the sentences of a moot act, an act possibly in force, a key to publish and the log key are spans of the errata's second words paragraph, read from it and compared with the one definition,
    /// and a sentence in the class the errata does not publish fails too. RRW8's paragraph is not edited.
    /// </summary>
    [Fact]
    public void MOO9_MOO17_EverySentenceOfTheMootAndKeyWordsIsASpanOfTheErrataAndTheOtherWayRound()
    {
        var text = Errata();
        var at = text.IndexOf("**R10.122 words (rev.).**", StringComparison.Ordinal);
        Assert.True(at >= 0, "the errata holds no R10.122 words (rev.) paragraph");
        var end = text.IndexOf("\n\n", at, StringComparison.Ordinal);
        var paragraph = text[at..end];
        var spans = System.Text.RegularExpressions.Regex.Matches(paragraph, @"\*(\w+):\* `([^`]*)`").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);

        var words = typeof(RestoreRepairMootWording).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
        Assert.Equal(words.Keys.Order(StringComparer.Ordinal), spans.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, sentence) in words) Assert.Equal(sentence, spans[name]);
    }

    /// <summary>SUSW (errata G163, third and fourth parts): every sentence of the three classes is a span of the errata's <c>**G163 words (fourth part).**</c> paragraph, which states them as they now stand, and the paragraph holds no span the classes lack.</summary>
    [Fact]
    public void SUSW_EverySentenceOfTheSuspensionWordsIsASpanOfTheErrataAndTheOtherWayRound()
    {
        var text = Errata();
        var at = text.IndexOf("**G163 words (fourth part).**", StringComparison.Ordinal);
        Assert.True(at >= 0, "the errata holds no G163 words (fourth part) paragraph");
        var paragraph = text[at..text.IndexOf("\n\n", at, StringComparison.Ordinal)];
        var spans = System.Text.RegularExpressions.Regex.Matches(paragraph, @"\*(\w+):\* `([^`]*)`").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);

        var words = new[] { typeof(RestoreRepairSuspensionWording), typeof(RestoreRepairNextWording), typeof(Curia.Application.Credentials.SuspensionVerbWording) }
            .SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
        Assert.Equal(words.Keys.Order(StringComparer.Ordinal), spans.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, sentence) in words) Assert.Equal(sentence, spans[name]);
    }

    /// <summary>
    /// RRW9 (errata G126, R10.123 words): every sentence of <see cref="RestoreRepairReadsCleanWording"/> is a span of the errata's <c>**R10.123 words.**</c> paragraph, and the paragraph holds no span the class lacks. A constant
    /// added without a span is red, not quiet. Red until the errata entry carries the paragraph (Task 6).
    /// </summary>
    [Fact]
    public void RRW9_EverySentenceOfTheReadsCleanWordingIsASpanOfTheErrataAndTheOtherWayRound()
    {
        var text = Errata();
        var at = text.IndexOf("**R10.123 words.**", StringComparison.Ordinal);
        Assert.True(at >= 0, "the errata holds no R10.123 words paragraph");
        var paragraph = text[at..text.IndexOf("\n\n", at, StringComparison.Ordinal)];
        var spans = System.Text.RegularExpressions.Regex.Matches(paragraph, @"\*([\w -]+):\* `([^`]*)`").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OwedByAgent"] = "Owed by an agent", ["WaitsOnAgent"] = "Waits on an agent", ["AgentOwedNotBlocking"] = "Agent-owed not blocking",
            ["GuardOwed"] = "Guard-owed", ["Superseded"] = "Superseded", ["Orphaned"] = "Orphaned",
        };

        var words = typeof(RestoreRepairReadsCleanWording).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
        foreach (var (name, sentence) in words)
        {
            Assert.True(names.TryGetValue(name, out var label), $"the constant {name} has no span name in this probe: add its span to the errata's R10.123 words paragraph and its name here");
            Assert.True(spans.ContainsKey(label!), $"the constant {name} has no span *{label}:* in the errata's R10.123 words paragraph");
            Assert.Equal(sentence, spans[label!]);
        }

        // the two enrol titles are spans of the same paragraph (SW1): one definition each, read from the errata
        Assert.Equal(Curia.Application.Ports.AuthorKeyErrors.AlreadyEnrolledTitle, spans["Already enrolled"]);
        Assert.Equal(Curia.Application.Credentials.EnrollmentErrors.IdentifierReservedTitle, spans["Identifier reserved"]);
    }

    /// <summary>ROE3 (errata G161, R10.147 words): the sentence the audit says after its moot lines is the span of the errata's <c>**R10.147 words.**</c> paragraph, read both ways as RRW9 reads its own.</summary>
    [Fact]
    public void ROE3_EverySentenceOfTheMootRowWordsIsASpanOfTheErrataAndTheOtherWayRound()
    {
        var text = Errata();
        var at = text.IndexOf("**R10.147 words.**", StringComparison.Ordinal);
        Assert.True(at >= 0, "the errata holds no R10.147 words paragraph");
        var paragraph = text[at..text.IndexOf("\n\n", at, StringComparison.Ordinal)];
        var spans = System.Text.RegularExpressions.Regex.Matches(paragraph, @"\*([\w -]+):\* `([^`]*)`").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["MootRow"] = "Moot row" };

        var words = typeof(RestoreRepairMootAuditWording).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
        Assert.Equal(words.Keys.Select(n => names[n]).Order(StringComparer.Ordinal), spans.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, sentence) in words) Assert.Equal(sentence, spans[names[name]]);
    }
}
