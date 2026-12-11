using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Projections;
using Curia.AuthN.Dpop;
using Curia.Canon.Canonical;
using Curia.Canon.Envelope;
using Curia.Canon.Jws;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Mvc;
using CanonJson = Curia.Canon.Json;

namespace Curia.Api;

/// <summary>R6.48: an audit path with everything a verifier needs to check it, and whether a signed head covers the size it is against.</summary>
public sealed record InclusionProofResponse(
    [property: JsonPropertyName("log_index")] long LogIndex,
    [property: JsonPropertyName("tree_size")] long TreeSize,
    [property: JsonPropertyName("leaf_hash")] string LeafHash,
    [property: JsonPropertyName("audit_path")] ImmutableArray<string> AuditPath,
    [property: JsonPropertyName("root_hash")] string RootHash,

    /// <summary>
    /// Whether a signed tree head exists for exactly <see cref="TreeSize"/>. A proof against an
    /// unsigned size is worth the consistency proof that later ties that size to a signed head,
    /// and a field that looks like a proof and is signed by nobody must say so.
    /// </summary>
    [property: JsonPropertyName("head_signed")] bool HeadSigned);

/// <summary>R6.23: a consistency proof between two sizes and the roots it connects.</summary>
public sealed record ConsistencyProofResponse(
    [property: JsonPropertyName("from_size")] long FromSize,
    [property: JsonPropertyName("to_size")] long ToSize,
    [property: JsonPropertyName("from_root")] string FromRoot,
    [property: JsonPropertyName("to_root")] string ToRoot,
    [property: JsonPropertyName("path")] ImmutableArray<string> Path);

/// <summary>
/// R6.49: the latest signed tree head. <see cref="Head"/> is the signed object exactly as the
/// log holds it; everything beside it is unsigned and outside it on purpose.
/// </summary>
public sealed record LogHeadResponse(
    [property: JsonPropertyName("head")] JsonNode Head,
    [property: JsonPropertyName("kid")] string Kid,
    [property: JsonPropertyName("signature")] string Signature,
    [property: JsonPropertyName("log_index")] long LogIndex,

    /// <summary>The Forum's own re-verification against the keys the log publishes -- a convenience, never the basis of trust (R6.20's spirit).</summary>
    [property: JsonPropertyName("signature_valid")] bool SignatureValid,

    /// <summary>How far the log has grown past the head, so a stale head is visible rather than absent.</summary>
    [property: JsonPropertyName("current_tree_size")] long CurrentTreeSize);

/// <summary>R6.46: one log entry, exactly the object a verifier canonicalizes and hashes.</summary>
public sealed record LogEntryResponse(
    [property: JsonPropertyName("log_index")] long LogIndex,
    [property: JsonPropertyName("leaf_hash")] string LeafHash,
    [property: JsonPropertyName("entry")] JsonNode Entry);

/// <summary>
/// The Acta's routes (Appendix E, R6.23, R6.24, R6.50).
///
/// <para><b>Anonymous, by the same argument as <c>/v1/jwks</c> and the Reader Contract.</b> R6.19's
/// verifier "can confirm authorship without executing Forum-supplied code and without trusting
/// Forum-supplied results"; a head or a proof that a reader must authenticate to fetch is a check
/// most readers will not make, and a monitor (R6.24) is by definition not an enrolled agent.
/// Nothing here is Table 10 content: the log carries only what has already been served.</para>
///
/// <para><b>What the Forum cannot do here.</b> It holds no log key (R11.7). Heads reach it as
/// <c>log.head</c> entries appended by <c>curia-operator sign-head</c>; it folds them, re-verifies
/// them against the <c>log.key</c> entries the same log carries, and serves the result. A Forum
/// that wanted to lie about its log could serve a wrong root, but it could not sign one.</para>
/// </summary>
public static class ActaEndpoints
{
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/v1/log/head", GetHeadAsync).Serves(ServedContent.None);
        app.MapGet("/v1/log/proof/{index:long}", GetProofAsync).Serves(ServedContent.None);
        app.MapGet("/v1/log/consistency", GetConsistencyAsync).Serves(ServedContent.None);

        // The one exemption in the system. R6.51: this serves R6.46's leaf input exactly -- no
        // envelope, no delimiting, no marking, no moderation filter -- because every transformation
        // P22 asks for would change the bytes whose hash the read exists to let someone recompute,
        // and filtering the log would hand the Forum the power to hide an event from the monitors
        // R6.24 relies on. A client SHALL NOT surface an entry as content; it is proof material.
        app.MapGet("/v1/log/entries/{index:long}", GetEntryAsync)
            .Serves(ServedContent.ExemptFromP22, exemptedBy: "R6.51");

        app.MapGet("/v1/log/jwks", GetLogJwksAsync).Serves(ServedContent.None);
    }

    // Errata G91, R6.73, R6.74: each route reads one plan (the heads, the three published-key types and what it asks of the stored nodes) in one snapshot and serves what it assembled and checked. Where the reader abandoned the nodes
    // (a missing node, a table that does not cover the snapshot, a failed check: the reader counted it) the route runs the whole-log handler below, unchanged, which is also the oracle; nothing built from the abandoned read is served.

    private static async Task<IResult> GetHeadAsync(
        IPositionedEventReader positioned, IEventReader events, IReadOnlyDictionary<string, IContentVerifier> verifiers, CancellationToken cancellationToken)
    {
        var slice = await positioned.ReadAsync(ActaRoutePlans.Head(), cancellationToken).ConfigureAwait(false);
        return ServeHead(slice, verifiers) ?? await GetHeadWholeAsync(events, verifiers, cancellationToken).ConfigureAwait(false);
    }

    private static IResult? ServeHead(LogSlice slice, IReadOnlyDictionary<string, IContentVerifier> verifiers)
    {
        if (slice.Route is not { } route) return null;
        if (!ActaRouteFacts.Read(slice.Rows).TryGetValue(out var facts, out var failure)) return new ServerFault(StatusCodes.Status500InternalServerError, failure!);

        if (facts!.LatestHead is not { } head)
        {
            var e = ActaErrors.NoHead(route.TreeSize);
            return Results.NotFound(new Problem(e.Type, e.Title, e.Detail));
        }

        return Results.Ok(new LogHeadResponse(ToObject(head.Document), head.Kid, head.Signature, head.LogIndex, SignatureValid(facts.Keys, head, verifiers), route.TreeSize));
    }

    private static async Task<IResult> GetProofAsync(
        long index, [FromQuery(Name = "tree_size")] long? treeSize, IPositionedEventReader positioned, IEventReader events, CancellationToken cancellationToken)
    {
        var slice = await positioned.ReadAsync(ActaRoutePlans.Proof(index, treeSize), cancellationToken).ConfigureAwait(false);
        return ServeProof(slice, index, treeSize) ?? await GetProofWholeAsync(index, treeSize, events, cancellationToken).ConfigureAwait(false);
    }

    private static IResult? ServeProof(LogSlice slice, long index, long? treeSize)
    {
        if (slice.Route is not { } route) return null;
        if (!ActaRouteFacts.Read(slice.Rows).TryGetValue(out var facts, out var failure)) return new ServerFault(StatusCodes.Status500InternalServerError, failure!);

        var size = facts!.ProofSize(index, treeSize, route.TreeSize);
        if (!ActaRouteFacts.ValidProof(index, size, route.TreeSize))
        {
            var e = ActaErrors.NotALeaf(index, treeSize ?? route.TreeSize);
            return Results.NotFound(new Problem(e.Type, e.Title, e.Detail));
        }

        return route.Proofs.TryGetValue((index, size), out var proof) ? Results.Ok(ProofResponse(proof, facts.Heads)) : null;
    }

    private static async Task<IResult> GetConsistencyAsync(
        [FromQuery] long from, [FromQuery] long? to, IPositionedEventReader positioned, IEventReader events, CancellationToken cancellationToken)
    {
        var slice = await positioned.ReadAsync(ActaRoutePlans.Consistency(from, to), cancellationToken).ConfigureAwait(false);
        return ServeConsistency(slice, from, to) ?? await GetConsistencyWholeAsync(from, to, events, cancellationToken).ConfigureAwait(false);
    }

    private static IResult? ServeConsistency(LogSlice slice, long from, long? to)
    {
        if (slice.Route is not { } route) return null;
        if (!ActaRouteFacts.Read(slice.Rows).TryGetValue(out _, out var failure)) return new ServerFault(StatusCodes.Status500InternalServerError, failure!);

        var toSize = to ?? route.TreeSize;
        if (!ActaRouteFacts.ValidConsistency(from, toSize, route.TreeSize))
        {
            var e = ActaErrors.BadSizes(from, toSize, route.TreeSize);
            return Results.BadRequest(new Problem(e.Type, e.Title, e.Detail));
        }

        return route.Consistencies.TryGetValue((from, toSize), out var proof) ? Results.Ok(ConsistencyResponse(proof)) : null;
    }

    private static async Task<IResult> GetEntryAsync(long index, IPositionedEventReader positioned, IEventReader events, CancellationToken cancellationToken)
    {
        var slice = await positioned.ReadAsync(ActaRoutePlans.Entry(index), cancellationToken).ConfigureAwait(false);
        return ServeEntry(slice, index) ?? await GetEntryWholeAsync(index, events, cancellationToken).ConfigureAwait(false);
    }

    private static IResult? ServeEntry(LogSlice slice, long index)
    {
        if (slice.Route is not { } route) return null;
        if (!ActaRouteFacts.Read(slice.Rows).TryGetValue(out _, out var failure)) return new ServerFault(StatusCodes.Status500InternalServerError, failure!);

        if (index < 0 || index >= route.TreeSize)
        {
            var e = ActaErrors.NotALeaf(index, route.TreeSize);
            return Results.NotFound(new Problem(e.Type, e.Title, e.Detail));
        }

        var row = slice.Rows.Where(r => r.LogIndex == index).Select(r => (PositionedEvent?)r).FirstOrDefault();
        return row is not null && route.Leaves.TryGetValue(index, out var leaf)
            ? Results.Ok(new LogEntryResponse(index, LogEntries.Prefixed(leaf), ToObject(LogLeaf.Entry(row.Value.Event))))
            : null;
    }

    /// <summary>R6.50 / R12.16 (see <see cref="GetLogJwksWholeAsync"/>), from the heads' and keys' rows of one snapshot (errata G91): no node and no leaf.</summary>
    private static async Task<IResult> GetLogJwksAsync(IPositionedEventReader positioned, IEventReader events, CancellationToken cancellationToken)
    {
        var slice = await positioned.ReadAsync(ActaRoutePlans.Jwks(), cancellationToken).ConfigureAwait(false);
        return ServeJwks(slice) ?? await GetLogJwksWholeAsync(events, cancellationToken).ConfigureAwait(false);
    }

    private static IResult? ServeJwks(LogSlice slice)
    {
        if (slice.Route is null) return null;
        if (!ActaRouteFacts.Read(slice.Rows).TryGetValue(out var facts, out var failure)) return new ServerFault(StatusCodes.Status500InternalServerError, failure!);

        return Results.Ok(KeySet(facts!.Keys, facts.DeclarationKeys, facts.OperatorKeys));
    }

    private static InclusionProofResponse ProofResponse(InclusionProof proof, ImmutableArray<SignedHead> heads) => new(
        proof.LogIndex,
        proof.TreeSize,
        LogEntries.Prefixed(proof.LeafHash),
        [.. proof.AuditPath.Select(LogEntries.Prefixed)],
        LogEntries.Prefixed(proof.Root),
        heads.Any(h => h.TreeSize == proof.TreeSize));

    private static ConsistencyProofResponse ConsistencyResponse(ConsistencyProof proof) => new(
        proof.FromSize,
        proof.ToSize,
        LogEntries.Prefixed(proof.FromRoot),
        LogEntries.Prefixed(proof.ToRoot),
        [.. proof.Path.Select(LogEntries.Prefixed)]);

    private static JsonObject KeySet(IEnumerable<LogKey> logKeys, IEnumerable<DeclarationKey> declarationKeys, IEnumerable<OperatorKey> operatorKeys)
    {
        static JsonObject Entry(CanonJson.JsonValue.Object jwk, string validFrom, long logIndex)
        {
            var node = ToObject(jwk);
            node["valid_from"] = validFrom;
            node["log_index"] = logIndex;
            return node;
        }

        var keys = new JsonArray();
        foreach (var key in logKeys) keys.Add(Entry(key.Jwk, key.ValidFrom, key.LogIndex));

        // Errata G67, R6.62: the declaration keys are a member of their own, always present on a Forum of this build (empty when none is published), and never
        // in "keys": no key that signs a head can sign a declaration, and no key that signs a declaration can sign a head.
        var declarations = new JsonArray();
        foreach (var key in declarationKeys) declarations.Add(Entry(key.Jwk, key.ValidFrom, key.LogIndex));

        // Errata G70, R6.66: the operator keys, a member of their own after the two others, always present (an empty array when none is published), and never in "keys" or "declaration_keys".
        var operators = new JsonArray();
        foreach (var key in operatorKeys) operators.Add(Entry(key.Jwk, key.ValidFrom, key.LogIndex));

        return new JsonObject { ["keys"] = keys, ["declaration_keys"] = declarations, ["operator_keys"] = operators };
    }

    // The whole-log handlers below are today's, kept verbatim: the counted fall-back of the five routes above and the oracle the probes hold them to (errata G91).
    private static async Task<IResult> GetHeadWholeAsync(
        IEventReader events, IReadOnlyDictionary<string, IContentVerifier> verifiers, CancellationToken cancellationToken)
    {
        var (acta, failure) = await FoldAsync(events, cancellationToken).ConfigureAwait(false);
        if (failure is not null) return failure;

        if (acta!.LatestHead is not { } head)
        {
            var e = ActaErrors.NoHead(acta.TreeSize);
            return Results.NotFound(new Problem(e.Type, e.Title, e.Detail));
        }

        return Results.Ok(new LogHeadResponse(
            ToObject(head.Document),
            head.Kid,
            head.Signature,
            head.LogIndex,
            SignatureValid(acta, head, verifiers),
            acta.TreeSize));
    }

    private static async Task<IResult> GetProofWholeAsync(
        long index, long? treeSize, IEventReader events, CancellationToken cancellationToken)
    {
        var (acta, failure) = await FoldAsync(events, cancellationToken).ConfigureAwait(false);
        if (failure is not null) return failure;

        var proof = ProofFor(acta!, index, treeSize);
        if (proof is null)
        {
            var e = ActaErrors.NotALeaf(index, treeSize ?? acta!.TreeSize);
            return Results.NotFound(new Problem(e.Type, e.Title, e.Detail));
        }

        return Results.Ok(proof);
    }

    private static async Task<IResult> GetConsistencyWholeAsync(
        long from, long? to, IEventReader events, CancellationToken cancellationToken)
    {
        var (acta, failure) = await FoldAsync(events, cancellationToken).ConfigureAwait(false);
        if (failure is not null) return failure;

        var toSize = to ?? acta!.TreeSize;
        var proof = acta!.Consistency(from, toSize);
        if (proof is null)
        {
            var e = ActaErrors.BadSizes(from, toSize, acta.TreeSize);
            return Results.BadRequest(new Problem(e.Type, e.Title, e.Detail));
        }

        return Results.Ok(ConsistencyResponse(proof));
    }

    private static async Task<IResult> GetEntryWholeAsync(long index, IEventReader events, CancellationToken cancellationToken)
    {
        var (acta, failure) = await FoldAsync(events, cancellationToken).ConfigureAwait(false);
        if (failure is not null) return failure;

        if (index < 0 || index >= acta!.TreeSize)
        {
            var e = ActaErrors.NotALeaf(index, acta!.TreeSize);
            return Results.NotFound(new Problem(e.Type, e.Title, e.Detail));
        }

        var i = checked((int)index);
        return Results.Ok(new LogEntryResponse(
            index,
            LogEntries.Prefixed(acta.Leaves[i]),
            ToObject(LogLeaf.Entry(acta.Events[i]))));
    }

    /// <summary>
    /// R6.50 / R12.16: every log key ever published, with when it became valid. Never only the
    /// current one -- a retained head is verifiable forever or the monitors R6.24 relies on have
    /// nothing to hold. Separate from the issuer's and the agents' JWKS on purpose: one document
    /// holding both invites one rotation procedure (R11.7).
    /// </summary>
    private static async Task<IResult> GetLogJwksWholeAsync(IEventReader events, CancellationToken cancellationToken)
    {
        var (acta, failure) = await FoldAsync(events, cancellationToken).ConfigureAwait(false);
        if (failure is not null) return failure;

        return Results.Ok(KeySet(acta!.Keys, acta.DeclarationKeys, acta.OperatorKeys));
    }

    /// <summary>
    /// R6.18's per-item proof: against the latest signed head when it covers the leaf, otherwise
    /// against the whole log as it stands -- and the response says which (R6.48). A caller may
    /// name a size instead, to reproduce a proof against a head it retained.
    /// </summary>
    public static InclusionProofResponse? ProofFor(IActaView acta, long index, long? requestedTreeSize)
    {
        ArgumentNullException.ThrowIfNull(acta);

        var size = requestedTreeSize ?? (acta.LatestHead is { } head && index < head.TreeSize ? head.TreeSize : acta.TreeSize);
        var proof = acta.Inclusion(index, size);
        if (proof is null) return null;

        return ProofResponse(proof, acta.Heads);
    }

    /// <summary>
    /// Reads and folds the log, or says why not. Unlike the post read paths, an unreadable store
    /// is not an empty log here: an empty tree has a root, and serving it would be serving a
    /// wrong answer with a 200.
    /// </summary>
    internal static async Task<(ActaLog? Acta, IResult? Failure)> FoldAsync(IEventReader events, CancellationToken cancellationToken)
    {
        var read = await events.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        // Both are the server's fault, so each is served without its detail and the detail is logged
        // (R11.33, errata G17): the reader's refusal names its store, and a fold's names the entry it
        // could not place.
        if (!read.TryGetValue(out var log, out var readError))
        {
            return (null, StoreFaults.LogUnreadable(readError!.Type));
        }

        if (!ActaLog.Fold(log!).TryGetValue(out var acta, out var foldError))
            return (null, new ServerFault(StatusCodes.Status500InternalServerError, foldError!));

        return (acta, null);
    }

    private static bool SignatureValid(ActaLog acta, SignedHead head, IReadOnlyDictionary<string, IContentVerifier> verifiers) => SignatureValid(acta.Keys, head, verifiers);

    internal static bool SignatureValid(ImmutableArray<LogKey> keys, SignedHead head, IReadOnlyDictionary<string, IContentVerifier> verifiers)
    {
        var key = keys.LastOrDefault(k => string.Equals(k.Kid, head.Kid, StringComparison.Ordinal));
        if (key is null) return false;

        if (!LogEntries.HeadCanonical(head.Document).TryGetValue(out var canonical, out _)) return false;
        if (!PublicKeyOf(key).TryGetValue(out var material, out _)) return false;

        var jws = new DetachedJws(new Dictionary<string, IContentSigner>(StringComparer.Ordinal), verifiers, DetachedJws.HeadTyp);
        return jws.Verify(canonical, new JwsSignature(head.Signature), material!).Match(_ => true, _ => false);
    }

    private static Result<PublicKeyMaterial> PublicKeyOf(LogKey key) =>
        CanonicalJson.Canonicalize(key.Jwk).Bind(bytes =>
        {
            using var document = JsonDocument.Parse(bytes.ToArray());
            return JwkParser.Parse(document.RootElement).Bind(jwk => jwk.ToPublicKeyMaterial(key.Kid));
        });

    /// <summary>Canon's JSON tree as a System.Text.Json node, member order preserved; the verifier canonicalizes what it receives.</summary>
    private static JsonNode? ToNode(CanonJson.JsonValue value) => value switch
    {
        CanonJson.JsonValue.Object o => ToObject(o),
        CanonJson.JsonValue.Array a => ToArray(a),
        CanonJson.JsonValue.String s => System.Text.Json.Nodes.JsonValue.Create(s.Value),
        CanonJson.JsonValue.Number n => System.Text.Json.Nodes.JsonValue.Create(n.Value),
        CanonJson.JsonValue.Bool b => System.Text.Json.Nodes.JsonValue.Create(b.Value),
        _ => null,
    };

    /// <summary>Canon's JSON object as a System.Text.Json node, member order preserved. Also renders the agents' key set (<see cref="Jwks"/>).</summary>
    internal static JsonObject ToObject(CanonJson.JsonValue.Object o)
    {
        var node = new JsonObject();
        foreach (var m in o.Members)
            node.Add(m.Key, ToNode(m.Value));
        return node;
    }

    private static JsonArray ToArray(CanonJson.JsonValue.Array a)
    {
        var node = new JsonArray();
        foreach (var item in a.Items)
            node.Add(ToNode(item));
        return node;
    }
}
