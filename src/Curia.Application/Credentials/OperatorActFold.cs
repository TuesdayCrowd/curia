using System.Buffers.Text;
using System.Collections.Immutable;
using System.Text;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Canon.Canonical;
using Curia.Canon.Envelope;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Credentials;
using Curia.Domain.Moderation;

namespace Curia.Application.Credentials;

/// <summary>The slugs of R6.67's skip predicates (errata G70): the Forum publishes the predicate of a skipped operator-act row by these names and no others.</summary>
public static class OperatorActPredicates
{
    public const string StatementMismatch = "act-statement-mismatch";
    public const string NotSigned = "act-unsigned";
    public const string UnknownKind = "act-unknown-kind";
    public const string BrokenLink = "act-broken-link";
    public const string TypMismatch = "act-typ-mismatch";
    public const string KeyUnpublished = "act-key-unpublished";
    public const string KeyNotFirst = "act-key-not-first";
    public const string SignatureInvalid = "act-signature-invalid";

    /// <summary>The closed set, in the order R6.67 names them.</summary>
    public static readonly ImmutableArray<string> All =
    [
        StatementMismatch, NotSigned, UnknownKind, BrokenLink, TypMismatch, KeyUnpublished, KeyNotFirst, SignatureInvalid,
    ];
}

/// <summary>One operator-act row decided (R6.67): where it sits in the log, its type, the stream it belongs to and the predicate that skipped it, null when it is honoured. No payload member.</summary>
internal sealed record ActDecision(long LogIndex, string Type, string Aggregate, string? Predicate);

/// <summary>
/// R6.67 (errata G70, G163): every operator-act row of a log (<c>agent.owner-attested</c>, <c>moderation.applied</c>, <c>agent.suspension-applied</c>) decided against its stream's honoured prefix and the operator key the log publishes, in log order,
/// <b>the first step that applies deciding it</b>, the signature last (it is the one step that costs, ruling 11). A skipped row moves nothing a later row is decided against. The decision is the rows only: it
/// computes no owner and no verified flag (R4.1's binding stays the raw projectors', fed <see cref="HonouredEvents"/>). It never throws and never returns a failure for a payload: any JSON value in the payload
/// position decides to a row with one of <see cref="OperatorActPredicates.All"/>, or to honoured.
/// </summary>
internal static class OperatorActFold
{
    /// <summary>The header <c>typ</c> of an operator act's signature (R6.66). Written here and in <c>PublishedKeys.Classes</c>; OAS9b ties both to the errata.</summary>
    internal const string HeaderTyp = "curia-operator-act+jws";

    private const string HeaderAlg = "ES256";
    private const string AttestationTyp = "curia.owner-attestation/1";
    private const string ModerationTyp = "curia.moderation/1";
    private const string SuspensionTyp = "curia.suspension/1";
    private const string Human = "human";

    private static readonly IReadOnlyDictionary<string, IContentSigner> NoSigners = new Dictionary<string, IContentSigner>(StringComparer.Ordinal);

    private enum Member
    {
        Text,
        Flag,
        Index,
        Texts,
    }

    /// <summary>
    /// One kind of act: its row type, its statement's current <c>typ</c>, its stream's root type, its subject member and the closed form of its statement (R6.67 step 3), with the closed values of the
    /// members a consumer reads, whether a human moderator must sign it, and whether it names the leaf of the row at <c>prev</c> beside its index (R4.55). Every test that differs by kind is one of these.
    /// </summary>
    private sealed record Kind(
        string RowType,
        string StatementTyp,
        string RootType,
        string SubjectMember,
        (string Name, Member Type)[] Form,
        Func<JsonValue.Object, bool> ValuesClosed,
        bool HumanModeratorOnly = false,
        bool NamesPrevLeaf = false);

    private static readonly Kind Attestation = new(
        AgentStandingProjector.OwnerAttestedType,
        AttestationTyp,
        AgentStandingProjector.EnrolledType,
        "agent_id",
        [
            ("actor_id", Member.Text), ("agent_id", Member.Text), ("method", Member.Text), ("owner_id", Member.Text), ("owner_verified", Member.Flag),
            ("prev", Member.Index), ("reason", Member.Text), ("typ", Member.Text),
        ],
        statement => OwnerVerificationMethods.Parse(Text(statement, "method") ?? string.Empty).IsOk);

    private static readonly Kind Moderation = new(
        FlagProjector.ModerationAppliedType,
        ModerationTyp,
        PostProjector.PostAcceptedType,
        "post_id",
        [
            ("actor_id", Member.Text), ("adjudicates", Member.Texts), ("category", Member.Text), ("digest", Member.Text), ("effect", Member.Text),
            ("moderator", Member.Text), ("post_id", Member.Text), ("prev", Member.Index), ("rationale", Member.Text), ("typ", Member.Text),
        ],
        statement => ModerationEffects.Parse(Text(statement, "effect") ?? string.Empty).IsOk && FlagKinds.Parse(Text(statement, "category") ?? string.Empty).IsOk,
        HumanModeratorOnly: true);

    private static readonly Kind Suspension = new(
        AgentStandingProjector.SuspensionAppliedType,
        SuspensionTyp,
        Attestation.RootType,
        Attestation.SubjectMember,
        [
            ("actor_id", Member.Text), ("agent_id", Member.Text), ("effect", Member.Text), ("prev", Member.Index), ("prev_leaf", Member.Text), ("reason", Member.Text),
            ("typ", Member.Text),
        ],
        statement => SuspensionTerms.Allows(Text(statement, "effect") ?? string.Empty, Text(statement, "reason") ?? string.Empty),
        NamesPrevLeaf: true);

    private static readonly Kind[] Kinds = [Attestation, Moderation, Suspension];

    /// <summary>
    /// What the fold knows of one stream (the events of one aggregate) as it walks the log: where its first event is, which is its root if it is of the root's type, and where the last act row it honoured of each
    /// kind is (R6.67 step 4: each kind chains to its own). It keeps positions in the rows being decided and never a row: nothing of a request outlives it in a field (R7.4).
    /// </summary>
    private sealed class Stream(int first, string firstType)
    {
        private readonly Dictionary<Kind, int> _lastHonoured = new(ReferenceEqualityComparer.Instance);

        /// <summary>The position of the row a kind's next act names in <c>prev</c>: the last it honoured of that kind or, when there is none, the stream's root; null when the stream has no root of the kind's type.</summary>
        internal int? Previous(Kind kind) =>
            !string.Equals(firstType, kind.RootType, StringComparison.Ordinal) ? null
            : _lastHonoured.TryGetValue(kind, out var last) ? last
            : first;

        internal void Honour(Kind kind, int position) => _lastHonoured[kind] = position;
    }

    /// <summary>
    /// Decides every operator-act row of <paramref name="log"/>, which is the whole log from its start (R6.47: a log index is a position in it) or a prefix of it, in log order. <paramref name="published"/> is the
    /// keys the same log publishes; <paramref name="verifiers"/> the primitives, by algorithm.
    /// </summary>
    internal static ImmutableArray<ActDecision> Decide(IReadOnlyList<AppendedEvent> log, PublishedKeys published, IReadOnlyDictionary<string, IContentVerifier> verifiers) =>
        DecideFrom(new PositionedLog(log), 0, [], published, verifiers);

    /// <summary>
    /// <see cref="Decide(IReadOnlyList{AppendedEvent}, PublishedKeys, IReadOnlyDictionary{string, IContentVerifier})"/> over rows that carry their own log index (errata G87, R11.113): the rows of the
    /// streams the caller read whole, in log order. A row's decision reads its own stream's earlier rows (its first event and the last act it honoured of each kind) and the operator keys published
    /// before it, so a read that holds each stream it names whole and the key types whole decides every one of its act rows as the whole log does, and a decision's <c>prev</c> and key comparisons
    /// are over the row's index and not its position in the list.
    /// </summary>
    internal static ImmutableArray<ActDecision> Decide(IReadOnlyList<PositionedEvent> rows, PublishedKeys published, IReadOnlyDictionary<string, IContentVerifier> verifiers) =>
        DecideFrom(rows, 0, [], published, verifiers);

    /// <summary>
    /// The continuation of <see cref="Decide"/> (register item 286, errata G71): <paramref name="prior"/> is what <see cref="Decide"/> returned over the first <paramref name="start"/> rows of
    /// <paramref name="log"/>, and the rows from <paramref name="start"/> on are decided now, by the same body. The fold is forward: a row's decision reads the rows before it only, through its stream's
    /// state (the first event of its aggregate and the last act row honoured of each kind), so the state is rebuilt from the prefix without a signature check and the prior decisions are kept as they stand.
    /// <paramref name="published"/> is the keys <paramref name="log"/> publishes: a key published at or after <paramref name="start"/> is at a log index above every prior row, and step 6 excludes it for them.
    /// </summary>
    internal static ImmutableArray<ActDecision> Extend(ImmutableArray<ActDecision> prior, long start, IReadOnlyList<AppendedEvent> log, PublishedKeys published, IReadOnlyDictionary<string, IContentVerifier> verifiers) =>
        DecideFrom(new PositionedLog(log), start, prior, published, verifiers);

    private static ImmutableArray<ActDecision> DecideFrom(IReadOnlyList<PositionedEvent> log, long start, ImmutableArray<ActDecision> prior, PublishedKeys published, IReadOnlyDictionary<string, IContentVerifier> verifiers)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(published);
        ArgumentNullException.ThrowIfNull(verifiers);

        var decisions = ImmutableArray.CreateBuilder<ActDecision>();
        decisions.AddRange(prior);
        var streams = new Dictionary<string, Stream>(StringComparer.Ordinal);
        var carried = 0;

        for (var n = 0; n < log.Count; n++)
        {
            long i = log[n].LogIndex;
            var appended = log[n].Event;
            var type = appended.Event.Type.Value;
            var aggregate = appended.AggregateId.Value;
            if (!streams.TryGetValue(aggregate, out var stream)) streams[aggregate] = stream = new Stream(n, type);

            var kind = KindOf(type);
            if (kind is null) continue;

            if (i < start)
            {
                // A row of the prefix: its decision is the prior's, and it moves its stream's state as it did (an honoured row is the stream's last of its kind).
                var decided = prior[carried++];
                if (decided.Predicate is null) stream.Honour(kind, n);
                continue;
            }

            var predicate = Decide(log, n, kind, stream, published, verifiers);
            if (predicate is null) stream.Honour(kind, n);
            decisions.Add(new ActDecision(i, type, aggregate, predicate));
        }

        return decisions.ToImmutable();
    }

    /// <summary>Whether <paramref name="type"/> is an operator act's row type (R6.67): the one place outside the projectors that names them, so a view that must know whether a row is an act asks here.</summary>
    internal static bool IsActType(string type) => KindOf(type) is not null;

    private static Kind? KindOf(string type) => Array.Find(Kinds, kind => string.Equals(type, kind.RowType, StringComparison.Ordinal));

    /// <summary>R6.67's seven steps, in order: the slug of the first predicate that applies, or null when the row is honoured.</summary>
    private static string? Decide(IReadOnlyList<PositionedEvent> log, int position, Kind kind, Stream stream, PublishedKeys published, IReadOnlyDictionary<string, IContentVerifier> verifiers)
    {
        long index = log[position].LogIndex;
        var appended = log[position].Event;

        if (Form(appended, kind, out var row, out var statementText, out var statement) is { } malformed) return malformed;

        // 4. prev is not the log index of the previous honoured act row of the stream of the row's own type or, when there is none, of the stream's root (its first event, if of the row's root type); or the aggregate's first event is not that root.
        // A kind that names prev_leaf also names that row's leaf hash, computed here from the row and never read from a stored one (R4.55): an index is used again after a truncation, a leaf is not.
        if (stream.Previous(kind) is not { } previous || Find(statement!, "prev") is not JsonValue.Number prev || prev.Value != log[previous].LogIndex) return OperatorActPredicates.BrokenLink;
        if (kind.NamesPrevLeaf && !IsLeafOf(Text(statement!, "prev_leaf"), log[previous].Event)) return OperatorActPredicates.BrokenLink;

        return Signature(row!, statementText!, published.OperatorKeys, index, verifiers);
    }

    /// <summary>
    /// Errata G163 (third part), D168: whether the row is an act the operator's first published key signed, whatever its place in a chain: R6.67's steps 1 to 3, 5 and 7, and of step 6 only that the header
    /// names that key. Step 4 is not asked and neither is the key's position, because a repair reads rows that no longer link. It honours nothing.
    /// </summary>
    internal static bool SignatureHolds(AppendedEvent appended, PublishedKeys published, IReadOnlyDictionary<string, IContentVerifier> verifiers) =>
        KindOf(appended.Event.Type.Value) is { } kind
        && Form(appended, kind, out var row, out var statementText, out _) is null
        && Signature(row!, statementText!, published.OperatorKeys, long.MaxValue, verifiers) is null;

    /// <summary>R6.67's steps 1 to 3.</summary>
    private static string? Form(AppendedEvent appended, Kind kind, out JsonValue.Object? row, out string? statementText, out JsonValue.Object? statement)
    {
        row = null;
        statementText = null;
        statement = null;

        // 1. The payload is not an object; or it has no statement member that is a string.
        if (appended.Event.Payload is not JsonValue.Object payload) return OperatorActPredicates.StatementMismatch;
        if (Find(payload, "statement") is not JsonValue.String text) return OperatorActPredicates.NotSigned;
        row = payload;
        statementText = text.Value;

        // 2. The statement is a JSON object with a string typ that is not this type's current one.
        statement = ParseObject(text.Value);
        if (statement is not null && Find(statement, "typ") is JsonValue.String typ && !string.Equals(typ.Value, kind.StatementTyp, StringComparison.Ordinal))
        {
            // This kind's typ is excluded above, so a match is another kind's.
            return Kinds.Any(k => string.Equals(typ.Value, k.StatementTyp, StringComparison.Ordinal)) ? OperatorActPredicates.StatementMismatch : OperatorActPredicates.UnknownKind;
        }

        // 3. The statement is not its own canonical form, or not the closed form of its kind, or the row disagrees with it, or its subject or actor is not the stream's, or the moderator is not human.
        if (statement is null
            || !IsOwnCanonicalForm(statement, text.Value)
            || !IsClosedForm(statement, kind)
            || !RowAgrees(payload, statement)
            || !string.Equals(Text(statement, kind.SubjectMember), appended.AggregateId.Value, StringComparison.Ordinal)
            || !string.Equals(Text(statement, "actor_id"), appended.Event.Actor?.Value, StringComparison.Ordinal)
            || (kind.HumanModeratorOnly && !string.Equals(Text(statement, "moderator"), Human, StringComparison.Ordinal)))
            return OperatorActPredicates.StatementMismatch;

        return null;
    }

    /// <summary>R6.67's steps 5 to 7, for a row at <paramref name="index"/>.</summary>
    private static string? Signature(JsonValue.Object row, string statementText, ImmutableArray<OperatorKey> keys, long index, IReadOnlyDictionary<string, IContentVerifier> verifiers)
    {
        // 5. No authorization that is a detached JWS (a compact JWS whose payload part is empty, R6.67 step 5) whose protected header is a JSON object the ADMIT profile accepts (a repeated member refuses it), whose typ is the act's and whose alg is ES256.
        if (Find(row, "authorization") is not JsonValue.String authorization
            || authorization.Value.Split('.') is not [var headerSegment, "", _]
            || !IsAdmittedObject(headerSegment)
            || !DetachedJws.ReadProtectedHeader(new JwsSignature(authorization.Value)).TryGetValue(out var header, out _)
            || !string.Equals(header!.Typ, HeaderTyp, StringComparison.Ordinal)
            || !string.Equals(header.Alg, HeaderAlg, StringComparison.Ordinal))
            return OperatorActPredicates.TypMismatch;

        // 6. The header kid names no operator key published at an earlier log index than the row; or names one that is not the first. "The" key is the first the log holds (R6.66).
        var named = keys.FirstOrDefault(k => string.Equals(k.Kid, header.Kid, StringComparison.Ordinal) && k.LogIndex < index);
        if (named is null) return OperatorActPredicates.KeyUnpublished;
        if (named.LogIndex != keys[0].LogIndex) return OperatorActPredicates.KeyNotFirst;

        // 7. The authorization does not verify over the statement's canonical form under that key. The one step that calls the primitive, so the last.
        if (ClosedJwk.Read(named.Jwk, named.Kid)?.Material(named.Kid) is not { } material
            || !KeyActs.CanonicalOf(statementText).TryGetValue(out var canonical, out _)
            || !new DetachedJws(NoSigners, verifiers, HeaderTyp).Verify(canonical, new JwsSignature(authorization.Value), material).IsOk)
            return OperatorActPredicates.SignatureInvalid;

        return null;
    }

    private static bool IsLeafOf(string? stated, AppendedEvent row) =>
        LogLeaf.Hash(row).TryGetValue(out var leaf, out _) && string.Equals(stated, LogEntries.Prefixed(leaf), StringComparison.Ordinal);

    /// <summary>The protected header's base64url segment decodes to text the ADMIT profile accepts as a JSON object: a repeated member name, at any depth, is no object (R6.67 step 5).</summary>
    private static bool IsAdmittedObject(string headerSegment) =>
        Base64Url.IsValid(headerSegment)
        && JsonReader.Parse(Base64Url.DecodeFromChars(headerSegment), AdmitLimits.Default).TryGetValue(out var root, out _)
        && root is JsonValue.Object;

    /// <summary>The statement as a JSON object, or null when it is not text that parses to one.</summary>
    private static JsonValue.Object? ParseObject(string text) =>
        JsonReader.Parse(Encoding.UTF8.GetBytes(text), AdmitLimits.Default).TryGetValue(out var root, out _) && root is JsonValue.Object o ? o : null;

    private static bool IsOwnCanonicalForm(JsonValue statement, string text) =>
        CanonicalJson.CanonicalizeWithNfc(statement).TryGetValue(out var canonical, out _)
        && string.Equals(Encoding.UTF8.GetString(canonical.Span), text, StringComparison.Ordinal);

    /// <summary>The statement holds exactly the members of its kind's closed form, each of the form's type, and its <c>typ</c> is the kind's.</summary>
    private static bool IsClosedForm(JsonValue.Object statement, Kind kind)
    {
        if (statement.Members.Length != kind.Form.Length) return false;

        foreach (var (name, type) in kind.Form)
        {
            var ok = Find(statement, name) switch
            {
                JsonValue.String => type is Member.Text,
                JsonValue.Bool => type is Member.Flag,
                JsonValue.Number n => type is Member.Index && n.Value >= 0 && n.Value == Math.Floor(n.Value),
                JsonValue.Array a => type is Member.Texts && a.Items.All(item => item is JsonValue.String),
                _ => false,
            };
            if (!ok) return false;
        }

        // The closed form closes the values of the members a consumer reads (R6.67 step 3): R4.24's four proofs, the four effects, R10.35's seven flag types, a suspension's effect and that effect's reasons (R4.55).
        return kind.ValuesClosed(statement) && string.Equals(Text(statement, "typ"), kind.StatementTyp, StringComparison.Ordinal);
    }

    /// <summary>Every member the row states beside <c>statement</c> and <c>authorization</c> is the statement's member of the same name and equals it; a row member that is neither is a disagreement.</summary>
    private static bool RowAgrees(JsonValue.Object row, JsonValue.Object statement)
    {
        foreach (var (name, value) in row.Members)
        {
            if (string.Equals(name, "statement", StringComparison.Ordinal) || string.Equals(name, "authorization", StringComparison.Ordinal)) continue;
            if (Find(statement, name) is not { } stated || !SameValue(value, stated)) return false;
        }

        return true;
    }

    /// <summary>The same JSON value (R6.67 step 3): equal under RFC 8785, no normalization, so a string is compared code point for code point.</summary>
    private static bool SameValue(JsonValue a, JsonValue b) =>
        CanonicalJson.Canonicalize(a).TryGetValue(out var left, out _)
        && CanonicalJson.Canonicalize(b).TryGetValue(out var right, out _)
        && left.Span.SequenceEqual(right.Span);

    private static string? Text(JsonValue.Object o, string name) => Find(o, name) is JsonValue.String s ? s.Value : null;

    private static JsonValue? Find(JsonValue.Object o, string name)
    {
        foreach (var m in o.Members)
            if (string.Equals(m.Key, name, StringComparison.Ordinal))
                return m.Value;
        return null;
    }
}
