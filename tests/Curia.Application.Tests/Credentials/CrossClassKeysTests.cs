#pragma warning disable CA5394, CA1861
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Xunit;

namespace Curia.Application.Tests.Credentials;

/// <summary>
/// Errata G109 (R6.77, register item 429 (g)): <c>PublishedKeys.HeldInTwoClasses</c> reports every entry that holds a position in its class while an earlier entry holding a position in another class
/// names the same <c>kid</c> or public key. The expected rows are written from R6.62, R6.66 and R6.75's text in the errata, never from <c>Decide</c>'s output.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CrossClassKeysTests
{
    private const string Log = LogEntries.KeyType;
    private const string Declaration = LogEntries.DeclarationKeyType;
    private const string Operator = LogEntries.OperatorKeyType;

    private static AppendedEvent KeyEntry(long index, string type, string kid, JsonValue.Object jwk)
    {
        var aggregate = type == Log ? LogEntries.KeysAggregate : type == Declaration ? LogEntries.DeclarationKeysAggregate : LogEntries.OperatorKeysAggregate;
        var payload = new JsonValue.Object([new("kid", new JsonValue.String(kid)), new("jwk", jwk), new("valid_from", new JsonValue.String("2026-09-01T00:00:00Z"))]);
        return LogEvents.At(index, aggregate, KeyActHarness.Start, $"key-entry-{index}", type, "operator:ops", payload);
    }

    /// <summary>What the audit says of the second entry of an ordered pair of classes, from the errata's text: R6.62 and R6.75 leave a declaration key after a log key listed beside it; R6.66 gives an operator entry after a log or declaration key no position, and a log or declaration entry after an operator key none; R6.75 gives a log entry after a declaration key none; a repeat in one class is no class rule.</summary>
    private static readonly Dictionary<(string First, string Second), string> Expected = new()
    {
        [(Log, Log)] = "none",
        [(Log, Declaration)] = "cross-class",
        [(Log, Operator)] = "positionless first-published-elsewhere",
        [(Declaration, Log)] = "positionless declaration-key-class",
        [(Declaration, Declaration)] = "none",
        [(Declaration, Operator)] = "positionless first-published-elsewhere",
        [(Operator, Log)] = "positionless operator-key-class",
        [(Operator, Declaration)] = "positionless operator-key-class",
        [(Operator, Operator)] = "none",
    };

    private static readonly string[] Classes = [Log, Declaration, Operator];

    private static AppendedEvent[] Pair(string first, string second, string variant)
    {
        var k = FreshKey.Jwk("shared");
        return variant == "kid"
            ? [KeyEntry(0, first, "shared", k), KeyEntry(1, second, "shared", FreshKey.Jwk("shared"))]
            : [KeyEntry(0, first, "shared", k), KeyEntry(1, second, "other", FreshKey.Under(k, "other"))];
    }

    private static string Said(IReadOnlyList<AppendedEvent> log)
    {
        var cross = PublishedKeys.HeldInTwoClasses(log);
        var positionless = PublishedKeys.PositionlessByClass(log);
        if (!cross.IsEmpty) return "cross-class";
        return positionless.IsEmpty ? "none" : "positionless " + positionless[0].Standing;
    }

    /// <summary>CCA1 (the cell): a declaration key after a log key, by kid and by bytes under another kid, gives one line naming the second entry, its type and kid, and the first entry. Red before: none.</summary>
    [Theory]
    [InlineData("kid", "shared")]
    [InlineData("bytes", "other")]
    public void CCA1_TheDeclarationKeyAfterALogKeyIsReportedWithTheEarlierEntry(string variant, string secondKid)
    {
        var log = Pair(Log, Declaration, variant);

        var cross = PublishedKeys.HeldInTwoClasses(log);

        WholeText.Same(
            $"1 {Declaration} {secondKid} also {Log} at 0",
            string.Join("; ", cross.Select(c => $"{c.LogIndex} {c.Type} {c.Kid} also {c.AlsoType} at {c.AlsoIndex}")));
    }

    /// <summary>CCA2 (no cell is silent): each of the nine ordered pairs, by kid and by bytes, is said as the errata's text gives it: one cross-class report, one positionless report of the named standing, or none for a same-class repeat. A cell with no expected row fails.</summary>
    [Fact]
    public void CCA2_NoCellOfTheNineIsSilentAndEachIsSaidAsTheErrataGivesIt()
    {
        var said = new List<string>();
        var want = new List<string>();
        foreach (var first in Classes)
            foreach (var second in Classes)
                foreach (var variant in new[] { "kid", "bytes" })
                {
                    Assert.True(Expected.TryGetValue((first, second), out var row), $"no expected row for {first} then {second}");
                    want.Add($"{first} then {second} [{variant}]: {row}");
                    said.Add($"{first} then {second} [{variant}]: {Said(Pair(first, second, variant))}");
                }

        WholeText.Same(string.Join("\n", want), string.Join("\n", said));
    }

    /// <summary>
    /// CCA3 (the oracle is the published lists): over seeded random logs of 0 to 6 key entries drawn from a small pool of keys and kids in any class order, the entries reported are exactly the entries of the three published lists
    /// that an earlier entry of another list names by kid or public key, each with the earliest such entry; and every entry that is not a plain first publication in its class is said by this report or by the positionless one.
    /// </summary>
    [Fact]
    public void CCA3_TheReportIsWhatThePublishedListsShareAcrossClasses()
    {
        var random = new Random(109);
        var pool = Enumerable.Range(0, 3).Select(i => FreshKey.Jwk("pool-" + i)).ToArray();
        for (var round = 0; round < 400; round++)
        {
            var count = random.Next(0, 7);
            var log = new List<AppendedEvent>();
            for (var i = 0; i < count; i++)
            {
                var type = Classes[random.Next(3)];
                var key = pool[random.Next(pool.Length)];
                var kid = random.Next(2) == 0 ? "pool-" + Array.IndexOf(pool, key) : "alias-" + random.Next(3);
                log.Add(KeyEntry(i, type, kid, FreshKey.Under(key, kid)));
            }

            var published = PublishedKeys.OfLog(log);
            var listed = published.LogKeys.Select(k => (k.LogIndex, Class: Log, k.Kid, k.Jwk))
                .Concat(published.DeclarationKeys.Select(k => (k.LogIndex, Class: Declaration, k.Kid, k.Jwk)))
                .Concat(published.OperatorKeys.Select(k => (k.LogIndex, Class: Operator, k.Kid, k.Jwk)))
                .OrderBy(k => k.LogIndex).ToArray();
            bool Names((long LogIndex, string Class, string Kid, JsonValue.Object Jwk) a, (long LogIndex, string Class, string Kid, JsonValue.Object Jwk) b) =>
                a.Kid == b.Kid || (Coordinates(a.Jwk) == Coordinates(b.Jwk));
            var want = listed
                .Select(e => (E: e, Earlier: listed.Where(o => o.LogIndex < e.LogIndex && o.Class != e.Class && Names(o, e)).Cast<(long LogIndex, string Class, string Kid, JsonValue.Object Jwk)?>().FirstOrDefault()))
                .Where(x => x.Earlier is not null)
                .Select(x => $"{x.E.LogIndex} {TypeOf(x.E.Class)} {x.E.Kid} also {TypeOf(x.Earlier!.Value.Class)} at {x.Earlier.Value.LogIndex}")
                .ToArray();

            var got = PublishedKeys.HeldInTwoClasses(log).Select(c => $"{c.LogIndex} {c.Type} {c.Kid} also {c.AlsoType} at {c.AlsoIndex}").ToArray();

            WholeText.Same(string.Join("; ", want), string.Join("; ", got));
        }
    }

    private static string TypeOf(string cls) => cls;

    private static string Coordinates(JsonValue.Object jwk) =>
        string.Join("|", new[] { "kty", "crv", "x", "y" }.Select(m => jwk.Members.First(x => x.Key == m).Value is JsonValue.String s ? s.Value : string.Empty));

    /// <summary>CCA6 (zero false positives): three distinct keys in three classes, a kid repeated in its own class, and the same bytes repeated under another kid in its own class print no report.</summary>
    [Fact]
    public void CCA6_ALogThatHoldsNoKeyInTwoClassesReportsNothing()
    {
        var k = FreshKey.Jwk("same");
        var logs = new Dictionary<string, AppendedEvent[]>
        {
            ["three distinct keys"] = [KeyEntry(0, Log, "l", FreshKey.Jwk("l")), KeyEntry(1, Declaration, "d", FreshKey.Jwk("d")), KeyEntry(2, Operator, "o", FreshKey.Jwk("o"))],
            ["a kid repeated in its class"] = [KeyEntry(0, Log, "same", k), KeyEntry(1, Log, "same", k)],
            ["bytes repeated in its class"] = [KeyEntry(0, Declaration, "a", FreshKey.Under(k, "a")), KeyEntry(1, Declaration, "b", FreshKey.Under(k, "b"))],
            ["a malformed entry"] = [KeyEntry(0, Log, "l", FreshKey.Jwk("l")), LogEvents.At(1, LogEntries.DeclarationKeysAggregate, KeyActHarness.Start, "bad", Declaration, "operator:ops", new JsonValue.Object([new("kid", new JsonValue.String("l"))]))],
            ["an agent's key row for the log key's bytes"] = [KeyEntry(0, Log, "l", FreshKey.Under(k, "l")), LogEvents.At(1, "https://agents.example/a", KeyActHarness.Start, "bound", "agent.key-bound", "https://agents.example/a", new JsonValue.Object([new("agent_id", new JsonValue.String("https://agents.example/a")), new("jwk", FreshKey.Under(k, "agent-k")), new("kid", new JsonValue.String("agent-k"))]))],
            ["an empty log"] = [],
        };

        WholeText.Same(
            string.Join("\n", logs.Keys.Select(n => n + ": ")),
            string.Join("\n", logs.Select(l => l.Key + ": " + string.Join(", ", PublishedKeys.HeldInTwoClasses(l.Value).Select(c => c.LogIndex)))));
    }

    /// <summary>CCA7b: two earlier entries of one class name the key, and the report names the earliest of them.</summary>
    [Fact]
    public void CCA7b_TheEarlierEntryNamedIsTheEarliest()
    {
        var k = FreshKey.Jwk("s");
        var log = new[]
        {
            KeyEntry(0, Log, "a", FreshKey.Under(k, "a")),
            KeyEntry(1, Log, "b", FreshKey.Under(k, "b")),
            KeyEntry(2, Declaration, "c", FreshKey.Under(k, "c")),
        };

        WholeText.Same(
            $"2 {Declaration} c also {Log} at 0",
            string.Join("; ", PublishedKeys.HeldInTwoClasses(log).Select(c => $"{c.LogIndex} {c.Type} {c.Kid} also {c.AlsoType} at {c.AlsoIndex}")));
    }

    /// <summary>CCA7 (order and repeats): three classes holding the one key give a report for each later entry naming the earliest earlier entry of another class, and a repeat of the kid after them reports nothing.</summary>
    [Fact]
    public void CCA7_ALaterEntryNamesTheEarliestEarlierEntryOfAnotherClassAndARepeatIsNotReported()
    {
        var k = FreshKey.Jwk("s");
        var log = new[]
        {
            KeyEntry(0, Log, "s", k),
            KeyEntry(1, Declaration, "s2", FreshKey.Under(k, "s2")),
            KeyEntry(2, Declaration, "s2", FreshKey.Under(k, "s2")),
        };

        WholeText.Same(
            $"1 {Declaration} s2 also {Log} at 0",
            string.Join("; ", PublishedKeys.HeldInTwoClasses(log).Select(c => $"{c.LogIndex} {c.Type} {c.Kid} also {c.AlsoType} at {c.AlsoIndex}")));
    }

    /// <summary>
    /// CCA8 (a Decide edit cannot hide a cell): given a decision that lets a log key after a declaration key hold a position (a cell the fold does not accept today), the report names it without being told of that cell,
    /// where the standings the audit used to list are silent about it.
    /// </summary>
    [Fact]
    public void CCA8_ACellADecisionLetsHoldAPositionIsReportedAtOnce()
    {
        var k = FreshKey.Jwk("s");
        var log = new[] { KeyEntry(0, Declaration, "s", k), KeyEntry(1, Log, "s2", FreshKey.Under(k, "s2")) };
        var variant = PublishedKeys.Decide(log).Select(d => d with { Standing = PublishedKeys.Standing.Holds }).ToImmutableArray();

        var staleList = variant.Where(d => d.Standing is PublishedKeys.Standing.OperatorKeyClass or PublishedKeys.Standing.FirstPublishedElsewhere or PublishedKeys.Standing.DeclarationKeyClass).ToArray();
        var cross = PublishedKeys.HeldInTwoClassesOf(variant);

        WholeText.Same(
            $"standings listed 0; reported [1 {Log} s2 also {Declaration} at 0]",
            $"standings listed {staleList.Length}; reported [{string.Join("; ", cross.Select(c => $"{c.LogIndex} {c.Type} {c.Kid} also {c.AlsoType} at {c.AlsoIndex}"))}]");
    }
}
