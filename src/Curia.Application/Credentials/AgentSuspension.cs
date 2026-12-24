using Curia.Domain.Credentials;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Credentials;

/// <summary>
/// R4.56 (errata G163): whether the operator has suspended an agent, decided once, from the honoured rows of the agent's own stream in a read that was already made. It is asked wherever an agent is about to be
/// served as itself: on every authenticated request, at the token endpoint and before a key act. It is not asked about a signed post, a signature or a key set (a suspension judges no content).
/// </summary>
public static class AgentSuspension
{
    /// <summary>
    /// Whether <paramref name="agent"/> is suspended in <paramref name="verified"/>, whose read holds the agent's stream whole. A history that does not project is <see cref="LogBoundKeys.LogUnreadable"/> and never
    /// "not suspended": the caller refuses with it.
    /// </summary>
    public static Result<bool> Of(VerifiedLog verified, AgentId agent)
    {
        ArgumentNullException.ThrowIfNull(verified);
        ArgumentNullException.ThrowIfNull(agent);

        if (verified.StandingOf(agent) is not { } standing) return Result<bool>.Ok(false);

        return CredentialLifecycle.Project(standing.CredentialHistory).TryGetValue(out var state, out var error)
            ? Result<bool>.Ok(state is CredentialState.Suspended)
            : Result<bool>.Fail(LogBoundKeys.LogUnreadable(error!));
    }
}
