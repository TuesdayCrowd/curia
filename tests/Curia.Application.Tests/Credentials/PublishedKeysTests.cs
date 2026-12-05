using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Xunit;
using static Curia.Application.Tests.Credentials.KeyActHarness;

namespace Curia.Application.Tests.Credentials;

/// <summary>
/// LRV33 (errata G68, ruling 34): <c>PublishedKeys</c> keeps its classes in lists of their own, each with its own header <c>typ</c>, so that N2's operator-acts key is an addition and not a
/// rewrite. A key of one class is never presented as the other, and an entry that does not read as a key is no key.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class PublishedKeysTests
{
    private static AppendedEvent Entry(KeyActHarness harness, long index, string type, string aggregate, string kid, InMemoryLifecycleStatementSigner key, bool wellFormed = true)
    {
        var payload = wellFormed
            ? new JsonValue.Object([new("kid", new JsonValue.String(kid)), new("jwk", key.PublicJwk()), new("valid_from", new JsonValue.String("2026-09-01T00:00:00Z"))])
            : new JsonValue.Object([new("kid", new JsonValue.String(kid))]);
        return LogEvents.At(index, aggregate, harness.Clock.GetUtcNow(), $"key-entry-{index}", type, "operator:ops", payload);
    }

    [Fact]
    public void LRV33_TheClassesAreSeparateListsEachWithItsOwnHeaderTyp()
    {
        Assert.Equal(
            [("log.key", "curia-head+jws"), ("log.declaration-key", "curia-key-compromise+jws"), ("log.operator-key", "curia-operator-act+jws")],
            PublishedKeys.Classes.ToArray());
    }

    [Fact]
    public void LRV33_AKeyOfOneClassIsNeverPresentedAsTheOther()
    {
        var harness = new KeyActHarness();
        using var logKey = new InMemoryLifecycleStatementSigner("log-1");
        using var declarationKey = new InMemoryLifecycleStatementSigner("declaration-1");
        var log = new[]
        {
            Entry(harness, 0, LogEntries.KeyType, LogEntries.KeysAggregate, "log-1", logKey),
            Entry(harness, 1, LogEntries.DeclarationKeyType, LogEntries.DeclarationKeysAggregate, "declaration-1", declarationKey),
            Entry(harness, 2, LogEntries.DeclarationKeyType, LogEntries.DeclarationKeysAggregate, "malformed-1", declarationKey, wellFormed: false),
        };

        var published = PublishedKeys.OfLog(log);

        WholeText.Same(
            "log keys [log-1]; declaration keys [declaration-1]",
            $"log keys [{string.Join(", ", published.LogKeys.Select(k => k.Kid))}]; declaration keys [{string.Join(", ", published.DeclarationKeys.Select(k => k.Kid))}]");
    }

    private static AppendedEvent KeyEntry(long index, string type, string kid, JsonValue.Object jwk)
    {
        var aggregate = type == LogEntries.KeyType ? LogEntries.KeysAggregate
            : type == LogEntries.DeclarationKeyType ? LogEntries.DeclarationKeysAggregate
            : LogEntries.OperatorKeysAggregate;
        var payload = new JsonValue.Object([new("kid", new JsonValue.String(kid)), new("jwk", jwk), new("valid_from", new JsonValue.String("2026-09-01T00:00:00Z"))]);
        return LogEvents.At(index, aggregate, KeyActHarness.Start, $"key-entry-{index}", type, "operator:ops", payload);
    }

    private static string Lists(PublishedKeys p) =>
        $"log [{string.Join(",", p.LogKeys.Select(k => $"{k.LogIndex}:{k.Kid}"))}]; declaration [{string.Join(",", p.DeclarationKeys.Select(k => $"{k.LogIndex}:{k.Kid}"))}]; operator [{string.Join(",", p.OperatorKeys.Select(k => $"{k.LogIndex}:{k.Kid}"))}]";

    /// <summary>KC1 (R6.75): a <c>log.key</c> that states a declaration key's public key under another kid holds no position.</summary>
    [Fact]
    public void KC1_ALogKeyRepeatingADeclarationKeysBytesHoldsNoPosition()
    {
        var d = FreshKey.Jwk("decl-1");
        var log = new[]
        {
            KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", d),
            KeyEntry(1, LogEntries.KeyType, "republished", FreshKey.Under(d, "republished")),
        };

        WholeText.Same("log []; declaration [0:decl-1]; operator []", Lists(PublishedKeys.OfLog(log)));
    }

    /// <summary>KC2 (R6.75): a <c>log.key</c> that carries a declaration key's kid, whatever bytes, holds no position.</summary>
    [Fact]
    public void KC2_ALogKeyRepeatingADeclarationKeysKidHoldsNoPosition()
    {
        var log = new[]
        {
            KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", FreshKey.Jwk("decl-1")),
            KeyEntry(1, LogEntries.KeyType, "decl-1", FreshKey.Jwk("decl-1")),
        };

        WholeText.Same("log []; declaration [0:decl-1]; operator []", Lists(PublishedKeys.OfLog(log)));
    }

    /// <summary>KC3 (R6.75): a log key that is neither the declaration key's kid nor its bytes holds a position; the rule touches the one key.</summary>
    [Fact]
    public void KC3_ADistinctLogKeyHoldsAPosition()
    {
        var log = new[]
        {
            KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", FreshKey.Jwk("decl-1")),
            KeyEntry(1, LogEntries.KeyType, "log-1", FreshKey.Jwk("log-1")),
        };

        WholeText.Same("log [1:log-1]; declaration [0:decl-1]; operator []", Lists(PublishedKeys.OfLog(log)));
    }

    /// <summary>KC4 (R6.75, non-property (c)): the other order is unchanged. A declaration key published after a log key stays listed beside it (vector 29's relation, which R6.62's check then refuses).</summary>
    [Fact]
    public void KC4_ADeclarationKeyPublishedAfterALogKeyIsStillListed()
    {
        var k = FreshKey.Jwk("shared");
        var log = new[]
        {
            KeyEntry(0, LogEntries.KeyType, "shared", k),
            KeyEntry(1, LogEntries.DeclarationKeyType, "decl-republished", FreshKey.Under(k, "decl-republished")),
        };

        WholeText.Same("log [0:shared]; declaration [1:decl-republished]; operator []", Lists(PublishedKeys.OfLog(log)));
    }

    /// <summary>KC5 (R6.75): a positionless log key publishes no key, so it blocks no later entry: an operator key under the positionless entry's kid, with other bytes, holds its position.</summary>
    [Fact]
    public void KC5_APositionlessLogKeyDoesNotBlockALaterOperatorKey()
    {
        var d = FreshKey.Jwk("decl-1");
        var log = new[]
        {
            KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", d),
            KeyEntry(1, LogEntries.KeyType, "republished", FreshKey.Under(d, "republished")),
            KeyEntry(2, LogEntries.OperatorKeyType, "republished", FreshKey.Jwk("republished")),
        };

        WholeText.Same("log []; declaration [0:decl-1]; operator [2:republished]", Lists(PublishedKeys.OfLog(log)));
    }

    /// <summary>KA (accessor): the entries that hold no position by a class standing are listed with the standing's name; a repeated kid is not one of them (Amendment 1, ruling 4).</summary>
    [Fact]
    public void KA0_TheAccessorNamesTheEntriesPositionlessByAClassStanding()
    {
        var d = FreshKey.Jwk("decl-1");
        var log = new[]
        {
            KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", d),
            KeyEntry(1, LogEntries.KeyType, "republished", FreshKey.Under(d, "republished")),
            KeyEntry(2, LogEntries.KeyType, "log-1", FreshKey.Jwk("log-1")),
            KeyEntry(3, LogEntries.KeyType, "log-1", FreshKey.Jwk("log-1")),
        };

        WholeText.Same(
            "1 log.key republished declaration-key-class",
            string.Join("; ", PublishedKeys.PositionlessByClass(log).Select(e => $"{e.LogIndex} {e.Type} {e.Kid} {e.Standing}")));
    }

    /// <summary>
    /// KC11 (falsification FKC11): the repeat check runs before the R6.75 standing. A log key republishing a declaration key under a kid it then lists again is one entry of the declaration class and one repeat;
    /// the repeat is not reported by the accessor, so the audit does not count one republished key twice.
    /// </summary>
    [Fact]
    public void KC11_ARepeatedRepublicationIsReportedOnce()
    {
        var d = FreshKey.Jwk("decl-1");
        var log = new[]
        {
            KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", d),
            KeyEntry(1, LogEntries.KeyType, "republished", FreshKey.Under(d, "republished")),
            KeyEntry(2, LogEntries.KeyType, "republished", FreshKey.Under(d, "republished")),
        };

        WholeText.Same(
            "1 log.key republished declaration-key-class",
            string.Join("; ", PublishedKeys.PositionlessByClass(log).Select(e => $"{e.LogIndex} {e.Type} {e.Kid} {e.Standing}")));
    }

    private static string Kids(IEnumerable<(long Index, string Kid)> keys) => string.Join(",", keys.OrderBy(k => k.Index).Select(k => $"{k.Index}:{k.Kid}"));

    /// <summary>
    /// KC10 (Amendment 2, R6.66, R6.75): the three readers of one log's keys agree. <c>PublishedKeys.OfLog</c> (the verifier's), <c>ActaLog.Fold</c> (the projector the verb and the Acta read) and
    /// <c>ActaRouteFacts.Read</c> (the route's) each compose the log keys and declaration keys by a path of their own from <c>Decide</c>; each is held to the other two over the logs of KC1 to KC5, the operator-class
    /// logs and a control, so a site that drops the filter fails here by its own leg.
    /// </summary>
    [Fact]
    public void KC10_TheVerifiersTheProjectorsAndTheRoutesKeyListsAgree()
    {
        var d = FreshKey.Jwk("decl-1");
        var op = FreshKey.Jwk("op-1");
        var logs = new Dictionary<string, AppendedEvent[]>
        {
            ["republished bytes"] = [KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", d), KeyEntry(1, LogEntries.KeyType, "republished", FreshKey.Under(d, "republished"))],
            ["republished kid"] = [KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", d), KeyEntry(1, LogEntries.KeyType, "decl-1", FreshKey.Jwk("decl-1"))],
            ["distinct log key"] = [KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", d), KeyEntry(1, LogEntries.KeyType, "log-1", FreshKey.Jwk("log-1"))],
            ["declaration after log key"] = [KeyEntry(0, LogEntries.KeyType, "shared", FreshKey.Under(d, "shared")), KeyEntry(1, LogEntries.DeclarationKeyType, "decl-republished", FreshKey.Under(d, "decl-republished"))],
            ["operator then declaration bytes"] = [KeyEntry(0, LogEntries.OperatorKeyType, "op-1", op), KeyEntry(1, LogEntries.DeclarationKeyType, "decl-2", FreshKey.Under(op, "decl-2"))],
            ["operator then log key kid"] = [KeyEntry(0, LogEntries.OperatorKeyType, "op-1", op), KeyEntry(1, LogEntries.KeyType, "op-1", FreshKey.Jwk("op-1"))],
            ["declaration then operator bytes (control)"] = [KeyEntry(0, LogEntries.DeclarationKeyType, "decl-1", d), KeyEntry(1, LogEntries.OperatorKeyType, "op-2", FreshKey.Under(d, "op-2"))],
        };

        var disagreements = new List<string>();
        foreach (var (name, log) in logs)
        {
            var published = PublishedKeys.OfLog(log);
            var acta = Curia.Application.Projections.ActaLog.Fold(log).Match(a => a, e => throw new InvalidOperationException($"{name}: {e.Type}"));
            var route = Curia.Application.Reads.ActaRouteFacts.Read([.. log.Select((e, i) => new Curia.Application.Reads.PositionedEvent(i, e))]).Match(f => f, e => throw new InvalidOperationException($"{name}: {e.Type}"));
            var verifier = (Kids(published.LogKeys.Select(k => (k.LogIndex, k.Kid))), Kids(published.DeclarationKeys.Select(k => (k.LogIndex, k.Kid))));
            var projector = (Kids(acta.Keys.Select(k => (k.LogIndex, k.Kid))), Kids(acta.DeclarationKeys.Select(k => (k.LogIndex, k.Kid))));
            var routed = (Kids(route.Keys.Select(k => (k.LogIndex, k.Kid))), Kids(route.DeclarationKeys.Select(k => (k.LogIndex, k.Kid))));
            if (verifier != projector || verifier != routed)
                disagreements.Add($"{name}: verifier {verifier}; projector {projector}; route {routed}");
        }

        WholeText.Same("none", disagreements.Count == 0 ? "none" : string.Join(" | ", disagreements));
    }
}
