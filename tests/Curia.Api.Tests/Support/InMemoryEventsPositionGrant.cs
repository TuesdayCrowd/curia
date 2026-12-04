using Curia.Application.Ports;
using Curia.Domain.Primitives;

namespace Curia.Api.Tests;

/// <summary>The R11.4 in-memory adapter for <see cref="IEventsPositionGrant"/> (errata G69): answers what it was built with, so a fact can make the check's port fail without a database.</summary>
internal sealed class InMemoryEventsPositionGrant(Result<bool> answer, IReadOnlyList<string>? missing = null, Result<ActaNodesGrant>? nodes = null, Result<PostureStanding>? posture = null) : IEventsPositionGrant
{
    public Task<Result<bool>> RoleCanNameSeqAsync(CancellationToken cancellationToken = default) => Task.FromResult(answer);

    /// <summary>R6.69: the leaf column is there and writable (the Api fixtures apply db/0007), unless a test says the store cannot be asked.</summary>
    public Task<Result<bool>> RoleCanWriteLeafAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(answer.IsOk ? Result<bool>.Ok(true) : answer);

    /// <summary>R11.117: the read indexes the test says the database lacks (none by default), or the failure when the store cannot be asked.</summary>
    public Task<Result<IReadOnlyList<string>>> MissingReadIndexesAsync(IReadOnlyList<string> indexes, CancellationToken cancellationToken = default) =>
        Task.FromResult(answer.IsOk
            ? Result<IReadOnlyList<string>>.Ok(missing ?? [])
            : answer.Match(_ => Result<IReadOnlyList<string>>.Ok([]), error => Result<IReadOnlyList<string>>.Fail(error)));

    /// <summary>Errata G89: how the role stands to <c>acta_nodes</c>: healthy unless a test says otherwise, or the failure when the store cannot be asked.</summary>
    public Task<Result<ActaNodesGrant>> ActaNodesGrantAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(nodes ?? (answer.IsOk
            ? Result<ActaNodesGrant>.Ok(new ActaNodesGrant(Exists: true, CanSelectAndInsert: true, ExtraPrivileges: []))
            : answer.Match(_ => Result<ActaNodesGrant>.Ok(new ActaNodesGrant(true, true, [])), error => Result<ActaNodesGrant>.Fail(error))));

    /// <summary>Errata G94: how the role stands to the counted standing: healthy unless a test says otherwise, or the failure when the store cannot be asked.</summary>
    public Task<Result<PostureStanding>> PostureStandingAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(posture ?? (answer.IsOk
            ? Result<PostureStanding>.Ok(new PostureStanding(true, true, [], 0, 0))
            : answer.Match(_ => Result<PostureStanding>.Ok(new PostureStanding(true, true, [], 0, 0)), error => Result<PostureStanding>.Fail(error))));
}
