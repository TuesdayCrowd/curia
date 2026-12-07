#pragma warning disable CA1305, CA1308, CA1707, CA1822, CA1031, CA2007, CA1861, CA1859, CA1062, CA1307, CA1310, CA1002, CA1819
using Curia.Canon.Json;
using Curia.OperatorTool;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G97 (R6.75, register item 296), the operator's side: <c>sign-head</c> refuses a log key the log first published as a declaration key, before it appends or signs anything (KC9), and
/// <c>lifecycle-audit</c> reports a key entry that holds no position by a class standing without moving its exit or stopping a head (KA1 to KA3).
/// </summary>
public sealed class KeyClassOperatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ErrorTypeOf(string stderr)
    {
        var m = System.Text.RegularExpressions.Regex.Match(stderr, @"\((curia/[^)]+)\)");
        return m.Success ? m.Groups[1].Value : stderr.Trim();
    }

    /// <summary>A forum whose log holds a published declaration key, and that key's PEM.</summary>
    private static async Task<(ForumFixture Forum, OperatorActsApi Api, string Pem)> WithDeclarationKeyAsync()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var pem = DeclarationSigningKey.GeneratePem();
        var published = await api.OperatorWithKeysAsync(["publish-declaration-key", "--by", "ops"], Ct, declarationKey: () => pem);
        Assert.Equal(0, published.Exit);
        return (forum, api, pem);
    }

    /// <summary>The credential holder's one <c>INSERT</c>: a <c>log.key</c> row carrying the declaration-key row's own payload (its kid and public key).</summary>
    private static async Task RepublishAsync(ForumFixture forum, OperatorActsApi api)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT payload::text FROM events WHERE event_type = 'log.declaration-key' ORDER BY seq LIMIT 1;", connection);
        var payload = (string)(await command.ExecuteScalarAsync(Ct))!;
        await api.InsertRowAsync("log.key", "log:keys", payload, "operator:ops", forum.Now, Ct);
    }

    /// <summary>A <c>log.key</c> row stating the declaration key's public key under kid <c>republished-<paramref name="n"/></c>: one more entry that holds no position.</summary>
    private static async Task RepublishNthAsync(ForumFixture forum, OperatorActsApi api, int n)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT payload::text FROM events WHERE event_type = 'log.declaration-key' ORDER BY seq LIMIT 1;", connection);
        var node = System.Text.Json.Nodes.JsonNode.Parse((string)(await command.ExecuteScalarAsync(Ct))!)!.AsObject();
        var kid = "republished-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        node["kid"] = kid;
        node["jwk"]!.AsObject()["kid"] = kid;
        await api.InsertRowAsync("log.key", "log:keys", node.ToJsonString(), "operator:ops", forum.Now, Ct);
    }

    /// <summary>The span of errata G112's <c>R6.75 words (rev. 2)</c> (which replaced G102's <c>R6.75 words (rev.)</c> and G97's <c>R6.75 words</c>: the note and the help's sentence) after the italic label that begins with <paramref name="label"/>, read at test time (the words are typed in no probe).</summary>
    private static string ErrataSpan(string label)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        var paragraph = File.ReadAllLines(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md")).Single(l => l.StartsWith("**R6.75 words (rev. 3).**", StringComparison.Ordinal));
        var at = paragraph.IndexOf("*" + label, StringComparison.Ordinal);
        Assert.True(at >= 0, "label " + label);
        var open = paragraph.IndexOf('`', paragraph.IndexOf(":*", at, StringComparison.Ordinal));
        var close = paragraph.IndexOf("` *", open + 1, StringComparison.Ordinal);
        if (close < 0) close = paragraph.LastIndexOf('`');
        return paragraph[(open + 1)..close];
    }

    private static string Squash(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    /// <summary>
    /// KA4 (Amendment 3, R6.75 words): the note the audit prints is the errata's span byte for byte, and the operator's help holds the errata's sentence (whitespace folded: the help wraps). Red before: no note, and the help says "no finding".
    /// </summary>
    [Fact]
    public async Task KA4_TheAuditsNoteAndTheHelpsSentenceAreTheErratas()
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;
        await RepublishAsync(forum, api);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var help = await api.OperatorAsync(Ct, "--help");
        var note = ErrataSpan("The audit's note");
        var sentence = ErrataSpan("The `lifecycle-audit` help's sentence");

        WholeText.Same(
            "note printed: yes; help has the sentence: yes",
            $"note printed: {(audit.Out.Split('\n').Any(l => string.Equals(l.TrimEnd('\r'), note, StringComparison.Ordinal)) ? "yes" : "no")}; help has the sentence: {(Squash(help.Out + help.Err).Contains(Squash(sentence), StringComparison.Ordinal) ? "yes" : "no")}");
    }

    /// <summary>
    /// KPG16 (errata G102, as errata G112's R6.75 words (rev. 2) amends it): the note and the help's sentence say the entry was written directly or, on a log an earlier build wrote (before errata G104's guard), by two verbs run at the same time with the same key, and no longer say the Forum's tools never write one
    /// (false for <c>sign-head</c> and <c>publish-declaration-key</c> run at once with one key: 8 of 8 trials). The clause is read from the errata and asserted present in the audit's output and in the help, and the old clause absent from both.
    /// </summary>
    [Fact]
    public async Task R6_75_KPG16_TheNoteAndTheHelpNameTheTwoVerbsRunAtOnce()
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;
        await RepublishAsync(forum, api);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var help = await api.OperatorAsync(Ct, "lifecycle-audit", "--help");
        var clause = "on a log an earlier build wrote (before errata G104's guard), by two verbs run at the same time with the same key";
        var note = ErrataSpan("The audit's note");
        var helpText = Squash(help.Out + help.Err);

        WholeText.Same(
            "errata: note and help carry the clause; audit: the note byte for byte, the clause, not the old words, no claim that no verb writes one; help: the clause, not the old words",
            $"errata: {(note.Contains(clause, StringComparison.Ordinal) && Squash(ErrataSpan("The `lifecycle-audit` help's sentence")).Contains(clause, StringComparison.Ordinal) ? "note and help carry the clause" : "the clause is missing")}; "
            + $"audit: {(audit.Out.Split('\n').Any(l => string.Equals(l.TrimEnd('\r'), note, StringComparison.Ordinal)) ? "the note byte for byte" : "not the note")}, {(audit.Out.Contains(clause, StringComparison.Ordinal) ? "the clause" : "no clause")}, {(audit.Out.Contains("the Forum's tools did not publish", StringComparison.Ordinal) ? "the old words" : "not the old words")}, {(audit.Out.Contains("none of", StringComparison.Ordinal) ? "a claim that no verb writes one" : "no claim that no verb writes one")}; "
            + $"help: {(helpText.Contains(clause, StringComparison.Ordinal) ? "the clause" : "no clause")}, {(helpText.Contains("the tools never write such an entry", StringComparison.Ordinal) ? "the old words" : "not the old words")}");
    }

    /// <summary>
    /// OFC10a (errata G112, R6.75 words (rev. 2)): the <c>positionless-note</c> names the earlier-build cause with "before errata G104", says to hold key announcements, names the public read of the entry at each
    /// index, is the errata's span byte for byte, and says neither "attack" nor "compromise"; the help's sentence says it names how to read the rows. Red on the base: the note has none of these.
    /// </summary>
    [Fact]
    public async Task OFC10a_ThePositionlessNoteNamesTheBuildTheHoldAndTheRead()
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;
        await RepublishAsync(forum, api);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var help = Squash((await api.OperatorAsync(Ct, "lifecycle-audit", "--help")).Out);
        var note = ErrataSpan("The audit's note");
        var printed = audit.Out.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("positionless-note", StringComparison.Ordinal)).ToArray();
        var problems = new List<string>();
        if (printed.Length != 1 || printed[0] != note) problems.Add("the printed note is not the errata's span: " + string.Join("|", printed));
        foreach (var needed in new[] { "before errata G104's guard", "do not publish or announce another key until you know", "GET <forum>/v1/log/entries/<index>" })
            if (!note.Contains(needed, StringComparison.Ordinal)) problems.Add("the note lacks '" + needed + "'");
        foreach (var forbidden in new[] { "attack", "compromise" })
            if (note.Contains(forbidden, StringComparison.OrdinalIgnoreCase)) problems.Add("the note says '" + forbidden + "'");
        if (!help.Contains("and names how to read the rows", StringComparison.Ordinal)) problems.Add("the help's sentence does not say the note names the read");
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// RDN4 (errata G113, R6.75 words (rev. 3), R10.113): the printed <c>positionless-note</c> is the errata's span byte for byte and opens with the class glossary; the <c>lifecycle-audit</c> help holds the glossary and the help's sentence; and the cause
    /// sentence states only what is measured on this log. <b>Derived from the log's own rows:</b> a verb-written key row and the credential holder's bare <c>INSERT</c> carry the same actor and the same payload members (so the note says the rows carry the same
    /// fields and the log does not say which), and the one difference, the stored leaf, is read from the rows and from the audit's own <c>stored-leaves</c> line, so the note's parenthetical is true of this log and no sentence of the note claims a difference of the timestamp,
    /// the actor or the id.
    /// </summary>
    [Fact]
    public async Task R6_75_RDN4_ThePositionlessNoteDefinesItsTermsAndStatesOnlyTheMeasuredDifference()
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;
        await RepublishAsync(forum, api);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var help = Squash((await api.OperatorAsync(Ct, "lifecycle-audit", "--help")).Out);
        var note = Curia.Tests.Shared.PublishedRound2Words.PositionlessNote();
        var glossary = Curia.Tests.Shared.PublishedRound2Words.ClassGlossary();
        var printed = audit.Out.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("positionless-note", StringComparison.Ordinal)).ToArray();

        var problems = new List<string>();
        if (printed.Length != 1 || printed[0] != note) problems.Add("the printed note is not the errata's span: " + string.Join("|", printed));
        if (!note.StartsWith("positionless-note  " + glossary, StringComparison.Ordinal)) problems.Add("the note does not open with the class glossary");
        if (!help.Contains(Squash(glossary), StringComparison.Ordinal)) problems.Add("the lifecycle-audit help lacks the class glossary");
        if (!help.Contains(Squash(Curia.Tests.Shared.PublishedRound2Words.PositionlessHelp()), StringComparison.Ordinal)) problems.Add("the lifecycle-audit help lacks the help's sentence");
        foreach (var needed in new[] { "the log does not say which", "a public read that needs no credential", "database's own connection log", "until you know who wrote these rows" })
            if (!note.Contains(needed, StringComparison.Ordinal)) problems.Add("the note lacks '" + needed + "'");
        foreach (var claimed in new[] { "server_ts", "timestamp", "actor_id", "event_id", "ULID" })
            if (note.Contains(claimed, StringComparison.OrdinalIgnoreCase)) problems.Add("the note claims a difference by '" + claimed + "'");

        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var rows = new NpgsqlCommand(
            "SELECT event_type, actor_id, (SELECT string_agg(k, ',' ORDER BY k) FROM jsonb_object_keys(payload) k), leaf_hash IS NOT NULL FROM events WHERE event_type IN ('log.declaration-key', 'log.key') ORDER BY seq;", connection);
        var seen = new List<(string Type, string Actor, string Members, bool Leaf)>();
        await using (var reader = await rows.ExecuteReaderAsync(Ct))
            while (await reader.ReadAsync(Ct)) seen.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
        var verb = seen.Single(r => r.Type == "log.declaration-key");
        var direct = seen.Single(r => r.Type == "log.key");
        if (verb.Actor != direct.Actor || verb.Members != direct.Members) problems.Add($"the rows differ in actor or payload members: {verb.Actor}/{verb.Members} against {direct.Actor}/{direct.Members}");
        if (!verb.Leaf || direct.Leaf) problems.Add($"the stored leaf: verb row {verb.Leaf}, bare INSERT {direct.Leaf} (the note's parenthetical says the verb's row has one and the bare INSERT none)");
        if (!audit.Out.Contains("stored-leaves  mismatched 0  missing 1", StringComparison.Ordinal)) problems.Add("the audit does not count the bare INSERT's leaf as missing");

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>KA5 (Amendment 3): the note is printed once after the last <c>positionless</c> line for one, two and three such rows, and not at all when there are none.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task KA5_TheNoteIsPrintedOnceAfterTheLastPositionlessLineAndNeverWithoutOne(int rows)
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;
        for (var i = 1; i <= rows; i++) await RepublishNthAsync(forum, api, i);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var lines = audit.Out.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var last = Array.FindLastIndex(lines, l => l.StartsWith("positionless  ", StringComparison.Ordinal));
        var notes = lines.Select((l, i) => (l, i)).Where(x => x.l.StartsWith("positionless-note", StringComparison.Ordinal)).Select(x => x.i).ToArray();

        WholeText.Same(
            $"{rows} positionless lines; notes at [{(rows == 0 ? "" : (last + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))}]",
            $"{lines.Count(l => l.StartsWith("positionless  ", StringComparison.Ordinal))} positionless lines; notes at [{string.Join(",", notes)}]");
    }

    /// <summary>
    /// KC9 (Amendment 1 ruling 3): <c>sign-head</c> with a log key that is the published declaration key refuses (exit 2, <c>curia/keys/log-key-is-declaration-key</c>), appends nothing and signs nothing, and
    /// again on a second run: the event count is the same after both. Red before R6.75: the first run appends a <c>log.key</c> row and a head.
    /// </summary>
    [Fact]
    public async Task KC9_TheHeadSignerRefusesALogKeyThatIsADeclarationKeyAndAppendsNothingTwice()
    {
        var (forum, api, pem) = await WithDeclarationKeyAsync();
        await using var _ = forum;
        var before = await api.EventCountAsync(Ct);

        var first = await api.OperatorWithKeysAsync(["sign-head", "--by", "ops"], Ct, logKey: () => pem);
        var afterFirst = await api.EventCountAsync(Ct);
        var second = await api.OperatorWithKeysAsync(["sign-head", "--by", "ops"], Ct, logKey: () => pem);
        var afterSecond = await api.EventCountAsync(Ct);

        WholeText.Same(
            "run 1: exit 2 (curia/keys/log-key-is-declaration-key), 0 rows; run 2: exit 2 (curia/keys/log-key-is-declaration-key), 0 rows",
            $"run 1: exit {first.Exit} ({ErrorTypeOf(first.Err)}), {afterFirst - before} rows; run 2: exit {second.Exit} ({ErrorTypeOf(second.Err)}), {afterSecond - afterFirst} rows");
    }

    /// <summary>KC9 control: a log key that was never a declaration key still runs (exit 0, its key and one head appended).</summary>
    [Fact]
    public async Task KC9_Control_ADifferentLogKeyStillSignsAHead()
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;
        var before = await api.EventCountAsync(Ct);

        var run = await api.OperatorWithKeysAsync(["sign-head", "--by", "ops"], Ct, logKey: () => LogSigningKey.GeneratePem());

        WholeText.Same("exit 0, 2 rows", $"exit {run.Exit}, {await api.EventCountAsync(Ct) - before} rows");
    }

    private static string PositionlessLines(string audit) =>
        string.Join("|", audit.Split('\n').Where(l => l.StartsWith("positionless  ", StringComparison.Ordinal)).Select(l => l.TrimEnd()));

    /// <summary>KA1 (Amendment 1 ruling 4): after the republication the audit prints one line naming the entry's index, type, kid and the standing, and no key material. Red before: no such line.</summary>
    [Fact]
    public async Task KA1_TheAuditReportsTheRepublicationRow()
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;
        var index = await api.EventCountAsync(Ct);
        await RepublishAsync(forum, api);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");

        var kid = await DeclarationKidAsync(forum);
        WholeText.Same(
            $"positionless  log_index={index}  type=log.key  kid={DisplayLiteral.Of(kid)}  standing=declaration-key-class",
            PositionlessLines(audit.Out));
    }

    /// <summary>KA2: a log with no such row prints no such line.</summary>
    [Fact]
    public async Task KA2_TheAuditPrintsNothingOnALogWithNoSuchRow()
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");

        WholeText.Same("exit 0; ", $"exit {audit.Exit}; {PositionlessLines(audit.Out)}");
    }

    /// <summary>KA3: the republication moves no exit: the audit exits 0 and <c>sign-head --if-grown</c> still signs a head (the unattended signer is not stalled by one INSERT).</summary>
    [Fact]
    public async Task KA3_TheReportMovesNoExitAndStopsNoHead()
    {
        var (forum, api, _) = await WithDeclarationKeyAsync();
        await using var _f = forum;
        await RepublishAsync(forum, api);

        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        var signed = await api.OperatorWithKeysAsync(["sign-head", "--by", "ops", "--if-grown"], Ct, logKey: () => LogSigningKey.GeneratePem());

        WholeText.Same(
            "audit exit 0; sign-head --if-grown exit 0, signed head",
            $"audit exit {audit.Exit}; sign-head --if-grown exit {signed.Exit}, {(signed.Out.Contains("signed head", StringComparison.Ordinal) ? "signed head" : "no head: " + signed.Err.Trim())}");
    }

    private static async Task<string> DeclarationKidAsync(ForumFixture forum)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT payload->>'kid' FROM events WHERE event_type = 'log.declaration-key' ORDER BY seq LIMIT 1;", connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
