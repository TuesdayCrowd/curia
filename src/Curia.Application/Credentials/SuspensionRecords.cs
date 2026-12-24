using System.Collections.Immutable;
using Curia.Domain.Primitives.Boundary;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Credentials;

namespace Curia.Application.Credentials;

/// <summary>One suspension in force: the honoured row that began it, and what its signed statement says.</summary>
public sealed record SuspensionInForce(string Agent, long LogIndex, DateTimeOffset Since, string Reason, string By);

/// <summary>One post or signal the log records of an identity: a vote and a verification are posts too, and are withheld as posts are.</summary>
public sealed record RecordedPost(long LogIndex, DateTimeOffset At, string Kind, string PostId);

/// <summary>
/// Errata G163 (fourth part), R12.29: what the operator's verbs read of suspensions. Who is suspended is what the standing fold says, from honoured rows alone; the row, reason and role are read from the signed
/// statement of the row that began the suspension, never from the row's own members.
/// </summary>
public static class SuspensionRecords
{
    /// <summary>Every suspension in force in <paramref name="verified"/>, a whole log, ordered by agent. A second <c>suspend</c> changes nothing, so the row named is the first after the last lift.</summary>
    public static ImmutableArray<SuspensionInForce> InForce(VerifiedLog verified)
    {
        ArgumentNullException.ThrowIfNull(verified);

        var began = new Dictionary<string, SuspensionInForce>(StringComparer.Ordinal);
        foreach (var row in verified.HonouredEvents.Events)
        {
            if (row.Event.Type.Value != AgentStandingProjector.SuspensionAppliedType) continue;
            if (!GapClosure.StatementOf(row.Event.Payload).TryGetValue(out var statement, out _)) continue;

            var agent = row.AggregateId.Value;
            if (Text(statement!, "effect") != SuspensionTerms.Suspend)
                began.Remove(agent);
            else if (!began.ContainsKey(agent) && verified.PositionOf(row.Event.Id.Value) is { } index)
                began[agent] = new SuspensionInForce(agent, index, row.ServerTimestamp.Value, Text(statement!, "reason") ?? string.Empty, Text(statement!, "actor_id") ?? string.Empty);
        }

        var suspended = verified.Standings().Values
            .Where(s => CredentialLifecycle.Project(s.CredentialHistory).TryGetValue(out var state, out _) && state == CredentialState.Suspended)
            .Select(s => s.AgentId)
            .ToHashSet(StringComparer.Ordinal);
        return [.. began.Values.Where(s => suspended.Contains(s.Agent)).OrderBy(s => s.Agent, StringComparer.Ordinal)];
    }

    /// <summary>The posts, votes and verifications <paramref name="log"/> records as <paramref name="agent"/>'s, in log order.</summary>
    /// <summary>How many suspension rows the Forum does not honour, of one agent or, where none is named, of all.</summary>
    public static int Unhonoured(VerifiedLog verified, AgentId? agent)
    {
        ArgumentNullException.ThrowIfNull(verified);
        return verified.ActSkipped().Count(r => r.Type == AgentStandingProjector.SuspensionAppliedType
            && (agent is not { } one || string.Equals(r.Aggregate, one.Value, StringComparison.Ordinal)));
    }

    public static ImmutableArray<RecordedPost> PostsOf(IReadOnlyList<AppendedEvent> log, AgentId agent)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(agent);

        var posts = ImmutableArray.CreateBuilder<RecordedPost>();
        for (var i = 0; i < log.Count; i++)
        {
            if (log[i].Event.Type.Value != PostProjector.PostAcceptedType || log[i].Event.Payload is not JsonValue.Object payload) continue;
            if (!string.Equals(Text(payload, "author"), agent.Value, StringComparison.Ordinal)) continue;
            posts.Add(new RecordedPost(i, log[i].ServerTimestamp.Value, Text(payload, "kind") ?? string.Empty, Text(payload, "post_id") ?? string.Empty));
        }

        return posts.ToImmutable();
    }

    private static string? Text(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;
}
