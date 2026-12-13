using System.Collections.Immutable;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Credentials;

/// <summary>
/// One key the log binds to an identity (R4.34, R4.50, errata G16, G125): its <c>kid</c>, the public JWK, when the
/// log recorded it, and the event that did. Only an <c>agent.key-bound</c> entry binds a key.
/// </summary>
/// <param name="Kid">The bound <c>kid</c>.</param>
/// <param name="Jwk">The key as <see cref="PublicJwk.Of"/> rendered it, from the <c>agent.key-bound</c> entry that binds it. Never null: a binding always carries its key.</param>
/// <param name="BoundAt">The instant the log recorded the binding. R4.31 dates a key re-registered after a lost row from here (R6.31).</param>
/// <param name="EventId">The entry that binds it: where a reader finds the binding in the log (R6.54).</param>
public sealed record KeyBinding(string Kid, JsonValue.Object Jwk, DateTimeOffset BoundAt, string EventId)
{
    /// <summary>
    /// Whether <paramref name="key"/> is the key this binding names: the same <c>kid</c> and the same public
    /// key, so material with no public JWK is not it.
    /// </summary>
    public bool Holds(PublicKeyMaterial key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!string.Equals(Kid, key.Kid, StringComparison.Ordinal)) return false;
        return PublicJwk.Of(key).TryGetValue(out var rendered, out _) && PublicJwk.SameKey(Jwk, rendered!);
    }
}

/// <summary>
/// What an identifier's enrollment bound, as the log records it (R4.31 rev., R4.34; errata G14, G16):
/// when the identity was enrolled, and every key the log binds to it.
///
/// <para><b>Only an <c>agent.key-bound</c> entry binds a key (R4.34, R4.50).</b> An enrollment appends
/// <c>agent.key-bound</c> beside <c>agent.enrolled</c>, in the same append, carrying the key's public
/// JWK; that entry binds the key itself. The <c>agent.enrolled</c> root names a <c>kid</c> and binds none,
/// as the lifecycle fold treats it (it can neither retire nor declare compromised a key it binds no
/// key to), so an identity whose log holds a root and no honoured binding holds no key.</para>
///
/// <para><b>Why the log and not the key store.</b> The store can lose rows, and a store written before
/// errata G14 can hold keys no enrollment bound. The log is append-only under R11.6's grant and
/// signed into heads, so it is the one record of which keys an identity holds that neither failure can
/// change.</para>
/// </summary>
/// <param name="EnrolledAt">The instant the log recorded the enrollment.</param>
/// <param name="Keys">
/// Every binding, in log order. An enrollment produces one; R4.18's rotation will append more, and
/// <see cref="For(Kid)"/> already answers for each, so a re-announcement of a rotated key is decided as a
/// re-announcement of the first (R4.31 rev.).
/// </param>
public sealed record EnrollmentBinding(DateTimeOffset EnrolledAt, ImmutableArray<KeyBinding> Keys)
{
    /// <summary>
    /// The binding the log holds for <paramref name="agentId"/>, or <see langword="null"/> when it holds
    /// no enrollment. Only entries in <paramref name="agentId"/>'s own stream count (R4.34), so
    /// <paramref name="history"/> may be the identity's stream or any wider read of the log.
    /// </summary>
    internal static EnrollmentBinding? Find(IReadOnlyList<AppendedEvent> history, AgentId agentId)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(agentId);

        return FindIn(history, agentId.Value);
    }

    private static EnrollmentBinding? FindIn(IReadOnlyList<AppendedEvent> history, string agentId)
    {
        DateTimeOffset? enrolledAt = null;
        string? enrolmentKid = null;
        var bound = ImmutableArray.CreateBuilder<KeyBinding>();

        // R4.38: how many lifecycle entries of this identity's own aggregate precede the one being read.
        // A statement-less key-bound binds by the same rule the fold applies to it (KeyLifecycle), and
        // one that does not satisfy it binds nothing here, where the fold refuses the stream.
        var lifecycleEntries = 0;

        foreach (var appended in history)
        {
            if (!string.Equals(appended.AggregateId.Value, agentId, StringComparison.Ordinal)) continue;

            // This reader makes no never-skipped claim, so EnrollIdentity and EnrollAgent must not rely on
            // it for one; but an entry of the aggregate that binds or ends a key and cannot be attributed
            // is not something to bind around. The log then binds nothing (R4.35 rev., fail closed).
            var type = appended.Event.Type.Value;
            if (KeyLifecycle.IsLifecycleKind(type)
                && (appended.Event.Payload is not JsonValue.Object attributed
                    || !string.Equals(Text(attributed, AgentStandingProjector.AgentIdField), agentId, StringComparison.Ordinal)))
                return null;

            if (appended.Event.Payload is not JsonValue.Object payload) continue;
            if (!string.Equals(Text(payload, AgentStandingProjector.AgentIdField), agentId, StringComparison.Ordinal)) continue;

            if (string.Equals(type, AgentStandingProjector.EnrolledType, StringComparison.Ordinal) && enrolledAt is null)
            {
                lifecycleEntries++;
                enrolledAt = appended.ServerTimestamp.Value;
                enrolmentKid = Text(payload, AgentStandingProjector.KeyIdField);
            }
            else if (string.Equals(type, AgentStandingProjector.KeyBoundType, StringComparison.Ordinal))
            {
                var enrolmentOnly = lifecycleEntries == 1 && enrolledAt is not null;
                lifecycleEntries++;

                // An entry binds the key its jwk carries (R4.34): one with no object for a jwk binds nothing, and
                // the fold honours none (an honoured binding's jwk is always an object). A statement-less one
                // binds only as the enrolment's own (R4.38).
                if (Text(payload, AgentStandingProjector.KeyIdField) is not { } kid) continue;
                if (Member(payload, "statement") is null && !KeyLifecycle.IsEnrolmentBinding(payload, enrolmentOnly, enrolmentKid)) continue;
                if (Member(payload, AgentStandingProjector.JwkField) is not JsonValue.Object jwk) continue;

                bound.Add(new KeyBinding(kid, jwk, appended.ServerTimestamp.Value, appended.Event.Id.Value));
            }
            else if (KeyLifecycle.IsLifecycleKind(type))
            {
                lifecycleEntries++;
            }
        }

        if (enrolledAt is not { } at) return null;

        return new EnrollmentBinding(at, bound.ToImmutable());
    }

    /// <summary>
    /// The binding for <paramref name="kid"/>, or <see langword="null"/> when the log binds no key under
    /// it to this identity. Where two entries bind one <c>kid</c>, the first in log order answers.
    /// </summary>
    public KeyBinding? For(Kid kid)
    {
        ArgumentNullException.ThrowIfNull(kid);

        return ForKid(kid.Value);
    }

    /// <summary>
    /// The binding for <paramref name="key"/>'s own <c>kid</c>, as <see cref="For(Kid)"/> answers. The
    /// <c>kid</c> travels inside the material, which a host built from a <c>kid</c> it admitted or a
    /// store read back; read-back is never parsed (R11.34, errata G18).
    /// </summary>
    public KeyBinding? For(PublicKeyMaterial key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return ForKid(key.Kid);
    }

    private KeyBinding? ForKid(string kid) =>
        Keys.FirstOrDefault(k => string.Equals(k.Kid, kid, StringComparison.Ordinal));

    private static string? Text(JsonValue.Object payload, string name) =>
        Member(payload, name) is JsonValue.String text ? text.Value : null;

    private static JsonValue? Member(JsonValue.Object payload, string name)
    {
        foreach (var member in payload.Members)
            if (string.Equals(member.Key, name, StringComparison.Ordinal))
                return member.Value;
        return null;
    }
}
