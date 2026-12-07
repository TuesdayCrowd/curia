using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Curia.Canon.Json;
using Curia.Domain.Acta;
using Curia.OperatorTool;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR6 (errata G91, R6.74, R6.66): the three key lists a route serves and the head's <c>signature_valid</c>, against two readings. The first is the whole-log fold's (today's handler, the oracle); the second is written here from
/// the rows and the text of R6.66 alone, in this file, and shares no function with <c>PublishedKeys</c> or with the route's own composition (vacuity question 4: an oracle and a port that derive from one helper agree
/// whatever the helper does). The log holds a repeated <c>kid</c>, a key an earlier operator key already is, an operator key an earlier log key already is, an operator key repeating a <c>kid</c>, a declaration key sharing a
/// <c>kid</c> with a log key and a jwk that is not R6.62's closed form, behind burnt identity values (a rank is not a <c>seq</c>).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesKeyListsTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>One entry the log published: its class, its <c>kid</c>, the public key it names (null for a jwk with no key in it), its rank, and whether it reads as a key by R6.62 (its jwk is in the closed form and carries the kid it lists).</summary>
    private sealed record Published(string Type, string Kid, string? PublicKey, long Rank, bool Reads);

    /// <summary>A public key as the members of its jwk that make it one: two entries name one key when these are equal, whatever their <c>kid</c>.</summary>
    private static string PublicKeyOf(JsonValue.Object jwk) =>
        string.Join('|', jwk.Members.Where(m => m.Key is "x" or "y" or "crv" or "kty").OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => ((JsonValue.String)m.Value).Value));

    /// <summary>
    /// R6.66's and R6.62's text, by hand: which entries of each class a Forum lists, from the entries alone and in the order they were published. An entry that reads as a key holds a position in its class unless an earlier entry
    /// of its class that reads lists its kid, an operator entry's key (by kid or public key) is one an earlier log or declaration key holding a position already is, or a log or declaration entry's key is one an earlier operator
    /// key holding a position is. The log's and declaration lists also carry every entry that is structurally a key and does not read as one, and every entry that repeats a kid; the operator list carries only what holds.
    /// </summary>
    private static (List<long> Keys, List<long> Declarations, List<long> Operators, HashSet<string> Outcomes) Expected(IReadOnlyList<Published> entries)
    {
        var operatorHeld = new List<Published>();
        var logHeld = new List<Published>();
        var kidsListed = new HashSet<string>(StringComparer.Ordinal);
        var keys = new List<long>();
        var declarations = new List<long>();
        var operators = new List<long>();
        var outcomes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            var isOperator = entry.Type == LogEntries.OperatorKeyType;
            var list = isOperator ? operators : entry.Type == LogEntries.KeyType ? keys : declarations;
            if (!entry.Reads)
            {
                outcomes.Add("does-not-read");
                if (!isOperator) list.Add(entry.Rank);
                continue;
            }

            if (!kidsListed.Add(entry.Type + "/" + entry.Kid))
            {
                outcomes.Add("repeats-a-kid");
                if (!isOperator) list.Add(entry.Rank);
                continue;
            }

            bool Same(Published held) => held.Kid == entry.Kid || held.PublicKey == entry.PublicKey;
            if (isOperator)
            {
                if (logHeld.Any(Same)) { outcomes.Add("first-published-elsewhere"); continue; }
                operatorHeld.Add(entry);
                operators.Add(entry.Rank);
                outcomes.Add("operator-holds");
                continue;
            }

            if (operatorHeld.Any(Same)) { outcomes.Add("operator-key-class"); continue; }
            logHeld.Add(entry);
            list.Add(entry.Rank);
            outcomes.Add("log-or-declaration-holds");
        }

        return (keys, declarations, operators, outcomes);
    }

    private static List<long> RanksOf(JsonElement document, string member) =>
        [.. document.GetProperty(member).EnumerateArray().Select(e => e.GetProperty("log_index").GetInt64())];

    [Fact]
    public async Task AR6_TheKeyListsAndTheHeadsSignatureEqualWhatR66SaysFromTheRowsAndWhatTodaysHandlerServes()
    {
        var log = new ActaLogBuilder(forum, Ct);
        using var probe = new ActaRouteProbe(forum);
        var entries = new List<Published>();

        async Task Publish(string type, LogSigningKey key, string? kid = null)
        {
            var rank = await log.CountAsync();
            await log.PublishKeyAsync(type, key, kid);
            entries.Add(new Published(type, kid ?? key.Kid, PublicKeyOf(key.PublicJwk()), rank, Reads: true));
        }

        var logKey = ActaLogBuilder.NewKey();
        var logKeyAgain = ActaLogBuilder.NewKey();
        var operatorKey = ActaLogBuilder.NewKey();
        var operatorSecond = ActaLogBuilder.NewKey();
        var operatorRepeat = ActaLogBuilder.NewKey();
        var declarationKey = ActaLogBuilder.NewKey();
        var declarationSharingKid = ActaLogBuilder.NewKey();

        await log.BurnAsync(3);
        await log.FillAsync(4);
        await Publish(LogEntries.KeyType, logKey);                                                   // a log key
        await log.SignHeadAsync(logKey);                                                             // a head under it: valid
        await Publish(LogEntries.KeyType, logKeyAgain, kid: logKey.Kid);                             // a second key of one kid: the last listing is the one a head is checked by
        await log.BurnAsync(100);
        await log.SignHeadAsync(logKey);                                                             // a head by the first key: not valid now, the last listing of its kid is the other key
        var afterRepeat = await probe.AskAsync("/v1/log/head", Ct);
        Assert.Equal(afterRepeat.OracleBody, afterRepeat.Body);
        await log.SignHeadAsync(logKeyAgain, kid: logKey.Kid);                                       // a head by the second key under the shared kid: valid
        await Publish(LogEntries.OperatorKeyType, operatorKey);                                      // the operator key
        await Publish(LogEntries.KeyType, operatorKey, kid: "alias-of-the-operator-key");            // a log key that is an operator key's key: the operator's class, in no list of the log's
        await Publish(LogEntries.OperatorKeyType, logKey, kid: "the-log-key-as-an-operator-key");    // an operator key an earlier log key already is: holds no position
        await Publish(LogEntries.OperatorKeyType, operatorRepeat, kid: operatorKey.Kid);             // an operator key repeating a kid: holds no position
        await Publish(LogEntries.DeclarationKeyType, declarationKey);                                // a declaration key
        await Publish(LogEntries.DeclarationKeyType, declarationSharingKid, kid: logKey.Kid);        // a declaration key sharing a kid with a log key: its own list, not the log's
        var looseRank = await log.CountAsync();
        await log.PublishLooseKeyAsync(LogEntries.KeyType, "loose", new JsonValue.Object([new("anything", new JsonValue.String("at all"))]));
        entries.Add(new Published(LogEntries.KeyType, "loose", null, looseRank, Reads: false));      // passes ReadKey, is not R6.62's closed form
        var mismatchedRank = await log.CountAsync();
        await log.PublishMismatchedKeyAsync(LogEntries.KeyType, operatorSecond, "a-kid-the-jwk-does-not-carry");
        entries.Add(new Published(LogEntries.KeyType, "a-kid-the-jwk-does-not-carry", PublicKeyOf(operatorSecond.PublicJwk()), mismatchedRank, Reads: false));   // a closed jwk of another kid: structurally a key, reads as none
        await Publish(LogEntries.OperatorKeyType, operatorSecond);                                   // a second operator key, listed after the first
        await log.FillAsync(2);

        // The rule's own reading of the rows.
        var (keys, declarations, operators, outcomes) = Expected(entries);
        foreach (var outcome in new[] { "does-not-read", "repeats-a-kid", "first-published-elsewhere", "operator-holds", "operator-key-class", "log-or-declaration-holds" })
            Assert.True(outcomes.Contains(outcome), $"no entry of the log was decided {outcome}: the generator lost a class");
        var manifest = await log.ManifestAsync();
        Assert.True(manifest.SeqGaps >= 103 && manifest.LogKeys == 5 && manifest.DeclarationKeys == 2 && manifest.OperatorKeys == 4 && manifest.Heads == 3, $"a class of the log was not written: {manifest}");

        var served = await probe.AskAsync("/v1/log/jwks", Ct);
        Assert.Equal(served.OracleBody, served.Body);
        Assert.Equal(0, served.Whole);
        using var document = JsonDocument.Parse(served.Body);
        Assert.Equal(keys, RanksOf(document.RootElement, "keys"));
        Assert.Equal(declarations, RanksOf(document.RootElement, "declaration_keys"));
        Assert.Equal(operators, RanksOf(document.RootElement, "operator_keys"));

        // The head's signature, by the last listing of its kid among the keys the log lists: the latest head was signed by the second key of the shared kid, which is the last listing.
        var latest = await probe.AskAsync("/v1/log/head", Ct);
        Assert.Equal(latest.OracleBody, latest.Body);
        using (var head = JsonDocument.Parse(latest.Body)) Assert.True(head.RootElement.GetProperty("signature_valid").GetBoolean());

        // The head signed by the first key of that kid, asked before the later head, was not valid once the second key was listed.
        using (var earlier = JsonDocument.Parse(afterRepeat.Body)) Assert.False(earlier.RootElement.GetProperty("signature_valid").GetBoolean());

        // A head by a kid no log key lists: not valid, on both readings.
        await log.SignHeadAsync(ActaLogBuilder.NewKey());
        var unlisted = await probe.AskAsync("/v1/log/head", Ct);
        Assert.Equal(unlisted.OracleBody, unlisted.Body);
        using (var head = JsonDocument.Parse(unlisted.Body)) Assert.False(head.RootElement.GetProperty("signature_valid").GetBoolean());
    }
}
