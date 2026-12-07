#pragma warning disable CA1305, CA1308, CA1707, CA1822, CA1031, CA2007, CA1861, CA1859, CA1062, CA1307, CA1310, CA1002, CA1819
using System.Text.Json.Nodes;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Canon.Json;
using Curia.OperatorTool;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G109 (R6.77, register item 429 (g)): <c>lifecycle-audit</c> prints a <c>cross-class</c> line for each entry that holds a position in its class while an earlier entry of another class names the same key,
/// and moves no exit and stops no head. The oracles are the errata's own text (the nine cells, the words), the served key lists and a recomputation from the rows read back, none the audit's own function.
/// </summary>
public sealed class CrossClassAuditTests
{
    private const string Log = "log.key";
    private const string Declaration = "log.declaration-key";
    private const string Operator = "log.operator-key";
    private static readonly string[] Classes = [Log, Declaration, Operator];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject NewKey(string? kid = null)
    {
        var k = DeclarationSigningKey.FromPem(DeclarationSigningKey.GeneratePem());
        var jwk = JsonNode.Parse(OperatorActsApi.ToJson(k.PublicJwk()))!.AsObject();
        if (kid is not null) jwk["kid"] = kid;
        return jwk;
    }

    private static string Payload(JsonObject jwk) =>
        new JsonObject { ["kid"] = jwk["kid"]!.GetValue<string>(), ["jwk"] = JsonNode.Parse(jwk.ToJsonString()), ["valid_from"] = "2026-12-06T00:00:00.000Z" }.ToJsonString();

    private static string Aggregate(string type) => type == Log ? "log:keys" : type == Declaration ? "log:declaration-keys" : "log:operator-keys";

    /// <summary>Plants <paramref name="first"/> then <paramref name="second"/> for one key, by kid (other bytes) or by bytes (other kid); returns the two indices and kids.</summary>
    private static async Task<(long I1, long I2, string K1, string K2)> PlantAsync(ForumFixture forum, OperatorActsApi api, string first, string second, string variant)
    {
        var k1 = NewKey();
        JsonObject k2;
        if (variant == "bytes") { k2 = JsonNode.Parse(k1.ToJsonString())!.AsObject(); k2["kid"] = "other-" + Guid.NewGuid().ToString("N")[..8]; }
        else k2 = NewKey(k1["kid"]!.GetValue<string>());
        var i1 = await api.EventCountAsync(Ct);
        await api.InsertRowAsync(first, Aggregate(first), Payload(k1), "operator:ops", forum.Now, Ct);
        var i2 = await api.EventCountAsync(Ct);
        await api.InsertRowAsync(second, Aggregate(second), Payload(k2), "operator:ops", forum.Now, Ct);
        return (i1, i2, k1["kid"]!.GetValue<string>(), k2["kid"]!.GetValue<string>());
    }

    private static string Span(string label)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        var lines = File.ReadAllLines(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
        // Errata G112's R6.77 words (rev.) replaces the note; the help's sentence stays in R6.77 words.
        var paragraph = label == "The audit's note"
            ? lines.Single(l => l.StartsWith("**R6.77 words (rev. 2).**", StringComparison.Ordinal))
            : lines.Single(l => l.StartsWith("**R6.77 words.**", StringComparison.Ordinal));
        var at = paragraph.IndexOf("*" + label, StringComparison.Ordinal);
        Assert.True(at >= 0, "label " + label);
        var open = paragraph.IndexOf('`', paragraph.IndexOf(":*", at, StringComparison.Ordinal));
        var close = paragraph.IndexOf('`', open + 1);
        return paragraph[(open + 1)..close];
    }

    private static string Squash(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    private static string[] Lines(string audit, string prefix) =>
        [.. audit.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith(prefix, StringComparison.Ordinal))];

    private static string CrossLine(long index, string type, string kid, string also, long alsoIndex) =>
        $"cross-class  log_index={index}  type={type}  kid={DisplayLiteral.Of(kid)}  also={also} at {alsoIndex}";

    /// <summary>CCA1 (the cell): a declaration key after a log key, by kid and by bytes, gives one line per such entry and the errata's note once after the last. Red before: no line.</summary>
    [Fact]
    public async Task CCA1_TheDeclarationKeyAfterALogKeyIsReportedWithTheNote()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        var a = await PlantAsync(forum, api, Log, Declaration, "kid");
        var b = await PlantAsync(forum, api, Log, Declaration, "bytes");

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");

        var all = audit.Out.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var lastCross = Array.FindLastIndex(all, l => l.StartsWith("cross-class  ", StringComparison.Ordinal));
        WholeText.Same(
            CrossLine(a.I2, Declaration, a.K2, Log, a.I1) + "|" + CrossLine(b.I2, Declaration, b.K2, Log, b.I1) + "|" + Span("The audit's note") + "|note at " + (lastCross + 1),
            string.Join("|", Lines(audit.Out, "cross-class  ")) + "|" + string.Join("|", Lines(audit.Out, "cross-class-note")) + "|note at " + Array.FindIndex(all, l => l.StartsWith("cross-class-note", StringComparison.Ordinal)));
    }

    /// <summary>The audit's own line for each cell of the nine, from the errata's text (R6.62, R6.66, R6.75): the standing of the second entry, or nothing for a repeat in one class.</summary>
    private static string ExpectedFor(string first, string second, long i1, long i2, string k2) => (first, second) switch
    {
        (Log, Declaration) => CrossLine(i2, Declaration, k2, Log, i1),
        (Log, Operator) or (Declaration, Operator) => $"positionless  log_index={i2}  type={Operator}  kid={DisplayLiteral.Of(k2)}  standing=first-published-elsewhere",
        (Declaration, Log) => $"positionless  log_index={i2}  type={Log}  kid={DisplayLiteral.Of(k2)}  standing=declaration-key-class",
        (Operator, Log) => $"positionless  log_index={i2}  type={Log}  kid={DisplayLiteral.Of(k2)}  standing=operator-key-class",
        (Operator, Declaration) => $"positionless  log_index={i2}  type={Declaration}  kid={DisplayLiteral.Of(k2)}  standing=operator-key-class",
        (Log, Log) or (Declaration, Declaration) or (Operator, Operator) => "",
        _ => throw new InvalidOperationException("a cell with no expected row"),
    };

    /// <summary>CCA2 (no cell is silent): the nine ordered pairs by kid and by bytes on one log, each said as the errata's text gives it, and nothing else printed as a class line.</summary>
    [Fact]
    public async Task CCA2_EveryOrderedPairIsSaidAsTheErrataGivesIt()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        var want = new List<string>();
        foreach (var first in Classes)
            foreach (var second in Classes)
                foreach (var variant in new[] { "kid", "bytes" })
                {
                    var p = await PlantAsync(forum, api, first, second, variant);
                    var e = ExpectedFor(first, second, p.I1, p.I2, p.K2);
                    if (e.Length > 0) want.Add(e);
                }

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");

        var said = audit.Out.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("cross-class  ", StringComparison.Ordinal) || l.StartsWith("positionless  ", StringComparison.Ordinal)).ToArray();
        // The audit prints the positionless lines, then the cross-class lines (R6.77 words: the note follows the last of them).
        WholeText.Same(
            string.Join("\n", want.Where(w => w.StartsWith("positionless", StringComparison.Ordinal)).Concat(want.Where(w => w.StartsWith("cross-class", StringComparison.Ordinal)))),
            string.Join("\n", said));
    }

    /// <summary>CCA3 (the oracle is the served lists): the cross-class lines equal the pairs the served <c>keys</c>, <c>declaration_keys</c> and <c>operator_keys</c> share by kid or bytes, each member read as a reader reads it (a kid is its earliest listing's).</summary>
    [Fact]
    public async Task CCA3_TheLinesAreWhatTheServedListsShareAcrossClasses()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        foreach (var first in Classes)
            foreach (var second in Classes)
                foreach (var variant in new[] { "kid", "bytes" })
                    await PlantAsync(forum, api, first, second, variant);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var doc = JsonNode.Parse((await api.GetBodyAsync("/v1/log/jwks", Ct))[4..])!.AsObject();
        var listed = new List<(long Index, string Class, string Kid, string Bytes)>();
        foreach (var (member, cls) in new[] { ("keys", Log), ("declaration_keys", Declaration), ("operator_keys", Operator) })
        {
            var kids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in (doc[member] as JsonArray) ?? [])
            {
                var kid = e!["kid"]!.GetValue<string>();
                if (!kids.Add(kid)) continue;
                listed.Add((e["log_index"]!.GetValue<long>(), cls, kid, $"{e["kty"]}|{e["crv"]}|{e["x"]}|{e["y"]}"));
            }
        }

        listed = [.. listed.OrderBy(e => e.Index)];
        var want = listed
            .Select(e => (E: e, Earlier: listed.FirstOrDefault(o => o.Index < e.Index && o.Class != e.Class && (o.Kid == e.Kid || o.Bytes == e.Bytes))))
            .Where(x => x.Earlier.Kid is not null)
            .Select(x => CrossLine(x.E.Index, x.E.Class, x.E.Kid, x.Earlier.Class, x.Earlier.Index));

        WholeText.Same(string.Join("\n", want), string.Join("\n", Lines(audit.Out, "cross-class  ")));
    }

    /// <summary>CCA4 (the exit is unchanged): with the cell and nothing else wrong the audit exits 0 and <c>sign-head --if-grown</c> signs; with a lifecycle row the Forum skips also present the audit exits 7 (the control: the report did not weaken an existing stop).</summary>
    [Fact]
    public async Task CCA4_TheReportMovesNoExitAndStopsNoHead()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        await PlantAsync(forum, api, Log, Declaration, "kid");

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var signed = await api.OperatorWithKeysAsync(["sign-head", "--by", "ops", "--if-grown"], Ct, logKey: () => LogSigningKey.GeneratePem());
        await VerifiedStopSupport.InsertRowAsync(forum, "agent.key-retired", "https://agents.example/ghost", "\"x\"", Ct);
        var skipped = await api.OperatorAsync(Ct, "lifecycle-audit");

        WholeText.Same(
            "audit exit 0, a cross-class line; --if-grown signed; with a skipped row: exit 7, a cross-class line",
            $"audit exit {audit.Exit}, {(Lines(audit.Out, "cross-class  ").Length > 0 ? "a cross-class line" : "no cross-class line")}; --if-grown {(signed.Out.Contains("signed head", StringComparison.Ordinal) ? "signed" : "exit " + signed.Exit + " " + signed.Err.Trim())}; with a skipped row: exit {skipped.Exit}, {(Lines(skipped.Out, "cross-class  ").Length > 0 ? "a cross-class line" : "no cross-class line")}");
    }

    /// <summary>CCA5 (the words, from the errata): the note is the errata's span byte for byte and printed once, names no key material beyond the kid and none of the forbidden words, and the help holds the errata's sentence.</summary>
    [Fact]
    public async Task CCA5_TheNoteAndTheHelpAreTheErratasWords()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        var p = await PlantAsync(forum, api, Log, Declaration, "bytes");

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var help = await api.OperatorAsync(Ct, "lifecycle-audit", "--help");
        var note = Span("The audit's note");
        var sentence = Span("The `lifecycle-audit` help's sentence");
        var x = JsonNode.Parse((await api.GetBodyAsync("/v1/log/jwks", Ct))[4..])!["keys"]![0]!["x"]!.GetValue<string>();
        var noteLines = Lines(audit.Out, "cross-class-note");

        WholeText.Same(
            "one note equal to the errata's; no coordinate; none of attack, compromise, two verbs; help has the sentence",
            $"{(noteLines.Length == 1 && noteLines[0] == note ? "one note equal to the errata's" : "notes: " + string.Join("|", noteLines))}; "
            + $"{(audit.Out.Contains(x, StringComparison.Ordinal) || note.Contains(x, StringComparison.Ordinal) ? "a coordinate is printed" : "no coordinate")}; "
            + $"{(new[] { "attack", "compromise", "two verbs" }.Any(w => note.Contains(w, StringComparison.OrdinalIgnoreCase)) ? "a forbidden word" : "none of attack, compromise, two verbs")}; "
            + $"help {(Squash(help.Out + help.Err).Contains(Squash(sentence), StringComparison.Ordinal) ? "has the sentence" : "lacks the sentence")}");
        _ = p;
    }

    /// <summary>OFC10b (errata G112, R6.77 words (rev.)): the printed <c>cross-class-note</c> is the errata's span byte for byte and names the public read of each entry (<c>GET &lt;forum&gt;/v1/log/entries/&lt;index&gt;</c>). Red on the base: it names no read.</summary>
    [Fact]
    public async Task OFC10b_TheCrossClassNoteNamesTheRead()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        await PlantAsync(forum, api, Log, Declaration, "kid");

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var printed = Lines(audit.Out, "cross-class-note");
        var note = Span("The audit's note");
        Assert.True(printed.Length == 1 && printed[0] == note && note.Contains("GET <forum>/v1/log/entries/<index>", StringComparison.Ordinal), "printed: " + string.Join("|", printed));
    }

    /// <summary>
    /// RDN4 (errata G113, R6.77 words (rev. 2), R10.113): the printed <c>cross-class-note</c> is the errata's span byte for byte, opens with the class glossary the <c>lifecycle-audit</c> help also holds, says "two classes" and that the log does not say which,
    /// names the read as public, and claims no difference by timestamp, actor or id. Red on the base: the note defines none of its terms.
    /// </summary>
    [Fact]
    public async Task R6_77_RDN4_TheCrossClassNoteDefinesItsTermsAndSaysTheLogDoesNotSayWhich()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        await PlantAsync(forum, api, Log, Declaration, "kid");

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var help = Squash((await api.OperatorAsync(Ct, "lifecycle-audit", "--help")).Out);
        var note = Curia.Tests.Shared.PublishedRound2Words.CrossClassNote();
        var glossary = Curia.Tests.Shared.PublishedRound2Words.ClassGlossary();
        var printed = Lines(audit.Out, "cross-class-note");

        var problems = new List<string>();
        if (printed.Length != 1 || printed[0] != note) problems.Add("the printed note is not the errata's span: " + string.Join("|", printed));
        if (!note.StartsWith("cross-class-note  " + glossary, StringComparison.Ordinal)) problems.Add("the note does not open with the class glossary");
        if (!help.Contains(Squash(glossary), StringComparison.Ordinal)) problems.Add("the lifecycle-audit help lacks the class glossary");
        foreach (var needed in new[] { "one key in two classes", "the log does not say which", "a public read that needs no credential", "until you know who wrote these rows" })
            if (!note.Contains(needed, StringComparison.Ordinal)) problems.Add("the note lacks '" + needed + "'");
        foreach (var claimed in new[] { "server_ts", "timestamp", "actor_id", "event_id", "ULID" })
            if (note.Contains(claimed, StringComparison.OrdinalIgnoreCase)) problems.Add("the note claims a difference by '" + claimed + "'");
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>CCA6 (zero false positives): the runbook's honest setup (the three publish verbs and a head), and a declaration republished as a log key (a positionless row), print no cross-class line and exit 0.</summary>
    [Fact]
    public async Task CCA6_AnHonestSetupPrintsNoCrossClassLine()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        var d = await api.OperatorWithKeysAsync(["publish-declaration-key", "--by", "ops"], Ct, declarationKey: () => DeclarationSigningKey.GeneratePem());
        var o = await api.OperatorWithKeysAsync(["publish-operator-key", "--by", "ops"], Ct, operatorActsKey: () => OperatorActsSigningKey.GeneratePem());
        var s = await api.OperatorWithKeysAsync(["sign-head", "--by", "ops"], Ct, logKey: () => LogSigningKey.GeneratePem());

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");

        WholeText.Same(
            "verbs 0 0 0; audit exit 0; no cross-class line; no note",
            $"verbs {d.Exit} {o.Exit} {s.Exit}; audit exit {audit.Exit}; {(Lines(audit.Out, "cross-class").Length == 0 ? "no cross-class line" : "a cross-class line")}; {(Lines(audit.Out, "cross-class-note").Length == 0 ? "no note" : "a note")}");
    }

    /// <summary>CCA7 (a recomputation from the rows read back): the audit's lines over the 18 pairs equal the lines recomputed from the rows the event reader returns, with a different comparison written here (no call to <c>Decide</c>).</summary>
    [Fact]
    public async Task CCA7_TheAuditEqualsARecomputationFromTheRowsReadBack()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        await using var _f = forum;
        var api = new OperatorActsApi(forum);
        foreach (var first in Classes)
            foreach (var second in Classes)
                foreach (var variant in new[] { "kid", "bytes" })
                    await PlantAsync(forum, api, first, second, variant);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var log = (await forum.Services.GetRequiredService<IEventReader>().ReadAllAsync(Ct)).Match(r => r, e => throw new InvalidOperationException(e.Type));
        // Each row's class standing recomputed from R6.62, R6.66 and R6.75 text: a row holds unless its kid repeats in its class, or its class rule refuses it.
        var holders = new List<(long Index, string Type, string Kid, string Bytes)>();
        var seen = new HashSet<(string, string)>();
        var want = new List<string>();
        for (var i = 0; i < log.Count; i++)
        {
            var type = log[i].Event.Type.Value;
            if (!Classes.Contains(type)) continue;
            var payload = JsonNode.Parse(Canonical(log[i].Event.Payload))!.AsObject();
            var kid = payload["kid"]!.GetValue<string>();
            var jwk = payload["jwk"]!.AsObject();
            var bytes = $"{jwk["kty"]}|{jwk["crv"]}|{jwk["x"]}|{jwk["y"]}";
            if (!seen.Add((type, kid))) continue;
            bool Names((long Index, string Type, string Kid, string Bytes) o) => o.Kid == kid || o.Bytes == bytes;
            var refused = type == Operator ? holders.Any(o => o.Type != Operator && Names(o))
                : holders.Any(o => o.Type == Operator && Names(o)) || (type == Log && holders.Any(o => o.Type == Declaration && Names(o)));
            if (refused) continue;
            var earlier = holders.FirstOrDefault(o => o.Type != type && Names(o));
            if (earlier.Kid is not null) want.Add(CrossLine(i, type, kid, earlier.Type, earlier.Index));
            holders.Add((i, type, kid, bytes));
        }

        WholeText.Same(string.Join("\n", want), string.Join("\n", Lines(audit.Out, "cross-class  ")));
    }

    private static string Canonical(Curia.Canon.Json.JsonValue payload) =>
        OperatorActsApi.ToJson((Curia.Canon.Json.JsonValue.Object)payload);
}
