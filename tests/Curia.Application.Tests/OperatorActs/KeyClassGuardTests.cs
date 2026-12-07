#pragma warning disable CA2007 // test code: there is no SynchronizationContext to resume on
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Xunit;
using static Curia.Application.Tests.Credentials.KeyActHarness;

namespace Curia.Application.Tests.OperatorActs;

/// <summary>
/// Errata G104 (R6.76, register item 426, D128): the guard the three key publishers pass to their append. KCR3 holds the rule as a differential over every short delta (what the guard says about a delta equals what
/// R6.66's first-published-class rule says about the log with the delta on it, with each refusal's type read from the errata's <c>R6.76 cells</c> span, a different artifact from <c>KeyActErrors</c>), and KCR4 holds
/// that the in-memory store, with a rival row put between a use case's read and its append, refuses as the real store does.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class KeyClassGuardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Classes = [LogEntries.KeyType, LogEntries.DeclarationKeyType, LogEntries.OperatorKeyType];

    private static string AggregateOf(string type) => type switch
    {
        LogEntries.KeyType => LogEntries.KeysAggregate,
        LogEntries.DeclarationKeyType => LogEntries.DeclarationKeysAggregate,
        _ => LogEntries.OperatorKeysAggregate,
    };

    private static string CellType(string ours, string first)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        var paragraph = File.ReadAllLines(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md")).Single(l => l.StartsWith("**R6.76 cells.**", StringComparison.Ordinal));
        var needle = $"{ours}|{first}=";
        var at = paragraph.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(at >= 0, $"R6.76 cells has no cell {needle}");
        var start = at + needle.Length;
        var end = start;
        while (end < paragraph.Length && (char.IsAsciiLetterLower(paragraph[end]) || paragraph[end] is '/' or '-')) end++;
        return paragraph[start..end];
    }

    /// <summary>What the first judgement says for a key first published in <paramref name="first"/>, read from the errata (null: the key is ours or unpublished, so the rule has nothing to say).</summary>
    private static string? ExpectedType(string ours, string? first) => first is null || string.Equals(first, ours, StringComparison.Ordinal) ? null : CellType(ours, first);

    private static AppendedEvent Row(long index, string type, string aggregate, JsonValue payload) =>
        LogEvents.At(index, aggregate, Start, $"01K4CQ1V9P3R5T7W9Y1A3C5E{index:D2}", type, "operator:ops", payload);

    private static AppendedEvent KeyRow(long index, string type, string kid, JsonValue.Object jwk) =>
        Row(index, type, AggregateOf(type), new JsonValue.Object([new("kid", new JsonValue.String(kid)), new("jwk", jwk), new("valid_from", new JsonValue.String("2026-09-01T00:00:00Z"))]));

    private static AppendedEvent Unrelated(long index) => Row(index, "x.unrelated", "x:unrelated", new JsonValue.Object([]));

    private static string Verdict(AppendGuard guard, IReadOnlyList<AppendedEvent> delta) =>
        guard.Evaluate(delta).Match(proceed: () => "proceed", refuse: e => e.Type, redecide: () => "redecide");

    /// <summary>
    /// KCR3: for every delta of up to three rows over thirteen symbols (a row of each of the three classes naming the key under the same kid and bytes, the same kid with other bytes, another kid with the same
    /// bytes, or an unrelated key; and one row that is no key), for each class the publisher is, the guard's verdict equals the refusal the errata's cell table gives for the class the log first published the key
    /// in (the read held no row naming the key, so that class is the delta's). <c>KeyClassRule.Refusal</c> is held to the same table. Never <c>redecide</c>.
    /// </summary>
    [Fact]
    public void R6_76_KCR3_TheGuardsVerdictOnADeltaIsTheRulesRefusalForTheClassThatPublishedTheKey()
    {
        using var signer = new InMemoryOperatorActSigner("k1");
        using var otherBytes = new InMemoryOperatorActSigner("k1");
        using var otherKid = signer.WithKid("k2");
        using var unrelatedKey = new InMemoryOperatorActSigner("z");
        const string kid = "k1";
        var jwk = signer.PublicJwk();

        var symbols = new List<(string Name, Func<long, AppendedEvent> Make)>();
        foreach (var type in Classes)
        {
            var label = type["log.".Length..];
            symbols.Add(($"{label}/same", i => KeyRow(i, type, "k1", signer.PublicJwk())));
            symbols.Add(($"{label}/kid-only", i => KeyRow(i, type, "k1", otherBytes.PublicJwk())));
            symbols.Add(($"{label}/bytes-only", i => KeyRow(i, type, "k2", otherKid.PublicJwk())));
            symbols.Add(($"{label}/other", i => KeyRow(i, type, "z", unrelatedKey.PublicJwk())));
        }

        symbols.Add(("unrelated-row", Unrelated));

        IReadOnlyList<AppendedEvent> read = [Unrelated(0), Unrelated(1)];
        var checkedDeltas = 0;
        var mismatches = new List<string>();
        var sequences = new List<int[]> { Array.Empty<int>() };
        for (var length = 1; length <= 3; length++)
        {
            var next = new List<int[]>();
            foreach (var prefix in sequences.Where(s => s.Length == length - 1))
                for (var s = 0; s < symbols.Count; s++) next.Add([.. prefix, s]);
            sequences.AddRange(next);
        }

        foreach (var sequence in sequences)
        {
            var delta = sequence.Select((symbol, position) => symbols[symbol].Make(read.Count + position)).ToList();
            var first = PublishedKeys.OfLog([.. read, .. delta]).FirstPublishedClass(kid, jwk);
            foreach (var ours in Classes)
            {
                var expected = ExpectedType(ours, first) ?? "proceed";
                var said = Verdict(KeyClassGuard.For(read, kid, jwk, ours), delta);
                var ruled = KeyClassRule.Refusal(ours, first)?.Type ?? "proceed";
                checkedDeltas++;
                if (!string.Equals(said, expected, StringComparison.Ordinal) || !string.Equals(ruled, expected, StringComparison.Ordinal))
                    mismatches.Add($"{ours} over [{string.Join(", ", sequence.Select(s => symbols[s].Name))}]: guard {said}, rule {ruled}, errata {expected}");
            }
        }

        Assert.True(mismatches.Count == 0, $"{mismatches.Count} of {checkedDeltas} disagree; first: {string.Join("; ", mismatches.Take(5))}");
        Assert.Equal(3 * (1 + 13 + 169 + 2197), checkedDeltas);
    }

    /// <summary>KCR3b: the guard's position is the last sequence of the read it was built from, and zero for an empty read.</summary>
    [Fact]
    public void R6_76_KCR3b_TheGuardsPositionIsTheEndOfTheRead()
    {
        using var signer = new InMemoryOperatorActSigner("k1");
        IReadOnlyList<AppendedEvent> read = [Unrelated(0), Unrelated(1), Unrelated(2)];
        Assert.Equal(
            "3 / 0",
            $"{KeyClassGuard.For(read, "k1", signer.PublicJwk(), LogEntries.OperatorKeyType).After.Value} / {KeyClassGuard.For([], "k1", signer.PublicJwk(), LogEntries.OperatorKeyType).After.Value}");
    }

    /// <summary>A store that, before the first append that reaches it by any overload, gives a rival a turn on the real store (the rival appends the other class's row between the use case's read and its append).</summary>
    private sealed class RivalStore(IEventStore inner, Func<CancellationToken, Task> rival) : IEventStore
    {
        private bool _fired;

        private async Task GiveTheRivalItsTurnAsync(CancellationToken ct)
        {
            if (_fired) return;
            _fired = true;
            await rival(ct).ConfigureAwait(false);
        }

        public async Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(AggregateId aggregateId, AggregateVersion expectedVersion, IReadOnlyList<DomainEvent> events, CancellationToken cancellationToken = default)
        {
            await GiveTheRivalItsTurnAsync(cancellationToken).ConfigureAwait(false);
            return await inner.AppendAsync(aggregateId, expectedVersion, events, cancellationToken).ConfigureAwait(false);
        }

        public async Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(AggregateId aggregateId, AggregateVersion expectedVersion, IReadOnlyList<DomainEvent> events, StreamCondition condition, CancellationToken cancellationToken = default)
        {
            await GiveTheRivalItsTurnAsync(cancellationToken).ConfigureAwait(false);
            return await inner.AppendAsync(aggregateId, expectedVersion, events, condition, cancellationToken).ConfigureAwait(false);
        }

        public async Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(AggregateId aggregateId, AggregateVersion expectedVersion, IReadOnlyList<DomainEvent> events, StreamCondition? condition, AppendGuard guard, CancellationToken cancellationToken = default)
        {
            await GiveTheRivalItsTurnAsync(cancellationToken).ConfigureAwait(false);
            return await inner.AppendAsync(aggregateId, expectedVersion, events, condition, guard, cancellationToken).ConfigureAwait(false);
        }

        public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) => inner.ReadByAggregateAsync(aggregateId, cancellationToken);

        public Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default) => inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken);
    }

    private static async Task AppendRivalAsync(InMemoryEventStore store, string type, string kid, JsonValue.Object jwk, CancellationToken ct)
    {
        var count = (await store.ReadAllAsync(ct).ConfigureAwait(false)).Match(l => l.Count, e => throw new InvalidOperationException(e.Type));
        var version = (await store.ReadAllAsync(ct).ConfigureAwait(false)).Match(l => l.Count(e => string.Equals(e.AggregateId.Value, AggregateOf(type), StringComparison.Ordinal)), e => throw new InvalidOperationException(e.Type));
        Require(await store.AppendAsync(
            Require(AggregateId.Create(AggregateOf(type))),
            Require(AggregateVersion.From(version)),
            [new DomainEvent(
                Require(EventId.Create($"01K4CQ1V9P3R5T7W9Y1A3C5E{count + 50:D2}")),
                Require(EventType.Create(type)),
                Require(ActorId.Create("operator:ops")),
                new JsonValue.Object([new("kid", new JsonValue.String(kid)), new("jwk", jwk), new("valid_from", new JsonValue.String("2026-09-01T00:00:00Z"))]))],
            ct).ConfigureAwait(false));
    }

    private static string Describe(Result<long> result, IReadOnlyList<AppendedEvent> log) =>
        result.Match(_ => "ok", e => e.Type) + $" / rows [{string.Join(", ", log.Select(e => e.Event.Type.Value))}]";

    /// <summary>
    /// KCR4: a rival row of another class for the same key appended between the publisher's read and its append is refused by the append itself with the cell's refusal, and nothing of the publisher's is appended; the
    /// four cells of the two publishers over the in-memory store (the real store's half is KCR1, which runs the verbs). The control, no rival, publishes. Red on a store that ignores the guard.
    /// </summary>
    [Fact]
    public async Task R6_76_KCR4_APublisherIsRefusedByItsAppendWhenARivalPublishedTheKeyInAnotherClass()
    {
        var results = new List<string>();
        var expected = new List<string>();
        foreach (var (ours, theirs) in new[]
        {
            (LogEntries.DeclarationKeyType, LogEntries.KeyType), (LogEntries.DeclarationKeyType, LogEntries.OperatorKeyType),
            (LogEntries.OperatorKeyType, LogEntries.KeyType), (LogEntries.OperatorKeyType, LogEntries.DeclarationKeyType),
        })
        {
            var harness = new KeyActHarness();
            using var declaration = new InMemoryLifecycleStatementSigner("k1");
            using var operatorKey = new InMemoryOperatorActSigner("k1");
            var jwk = ours == LogEntries.DeclarationKeyType ? declaration.PublicJwk() : operatorKey.PublicJwk();
            var store = new RivalStore(harness.Events, ct => AppendRivalAsync(harness.Events, theirs, "k1", jwk, ct));
            var operatorName = Require(ActorId.Create("operator:ops"));
            var result = ours == LogEntries.DeclarationKeyType
                ? await new PublishDeclarationKey(store, harness.Clock).PublishAsync(declaration, operatorName, Ct)
                : await new PublishOperatorKey(store, harness.Clock).PublishAsync(operatorKey, operatorName, Ct);
            results.Add($"{ours} after {theirs}: " + Describe(result, Require(await harness.Events.ReadAllAsync(Ct))));
            expected.Add($"{ours} after {theirs}: {CellType(ours, theirs)} / rows [{theirs}]");
        }

        using var controlKey = new InMemoryLifecycleStatementSigner("k1");
        var control = new KeyActHarness();
        var published = await new PublishDeclarationKey(control.Events, control.Clock).PublishAsync(controlKey, Require(ActorId.Create("operator:ops")), Ct);
        results.Add("control: " + Describe(published, Require(await control.Events.ReadAllAsync(Ct))));
        expected.Add("control: ok / rows [log.declaration-key]");

        Assert.Equal(string.Join("\n", expected), string.Join("\n", results));
    }
}
