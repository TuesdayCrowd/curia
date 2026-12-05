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
        string.Join("|", audit.Split('\n').Where(l => l.StartsWith("positionless", StringComparison.Ordinal)).Select(l => l.TrimEnd()));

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
