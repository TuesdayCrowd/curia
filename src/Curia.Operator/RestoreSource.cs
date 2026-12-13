using Curia.Application.Ports;
using Curia.Infrastructure;
using Curia.Infrastructure.Lifecycle;

namespace Curia.OperatorTool;

/// <summary>
/// Errata G120, R12.23: one restored copy, opened so that it cannot be written. The connection string carries <see cref="ReadOnlySession.Option"/> (the server refuses a write whatever role it is given), the
/// adapters are built with the lifecycle guard on, and only their read halves are exposed. The class holds no member that names the connection string, a host, a role or a password: a report names a source by
/// its position.
/// </summary>
public sealed class RestoreSource : IAsyncDisposable
{
    private readonly PostgresAdapters _adapters;
    private readonly string _readOnlyConnection;

    private RestoreSource(PostgresAdapters adapters, string readOnlyConnection, int number)
    {
        _adapters = adapters;
        _readOnlyConnection = readOnlyConnection;
        Number = number;
    }

    /// <summary>The source's position, from 1: the only name a report gives it.</summary>
    public int Number { get; }

    public IEventReader Rows => _adapters.EventReader;

    public IActaNodeStore Nodes => _adapters.ActaNodeStore;

    public IPostureAuditStore Posture => _adapters.PostureAuditStore;

    /// <summary>The private flag details the copy holds (read-only): the repair joins them with the log's flag rows to say which flags a re-issued moderation record will name.</summary>
    public Task<Curia.Domain.Primitives.Result<IReadOnlyList<FlagDetail>>> ReadFlagDetailsAsync(CancellationToken cancellationToken) => _adapters.FlagDetails.ReadAllAsync(cancellationToken);

    /// <summary>Opens the source, or throws <see cref="ArgumentException"/> (a value that is not a connection string; the message quotes none of it).</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The adapters are handed to the source, which disposes them.")]
    public static RestoreSource Open(string connectionString, int number, TimeProvider clock)
    {
        var readOnly = ReadOnlySession.Of(connectionString);
        var gate = EmbeddedLifecycleAppendGate.FromEmbedded(null).Match(g => g, e => throw new InvalidOperationException(e.Type));
        return new RestoreSource(new PostgresAdapters(readOnly, clock, gate), readOnly, number);
    }

    /// <summary>Whether this source's own session reports itself read-only (RST10c): the option reached the server.</summary>
    public Task<bool> SessionIsReadOnlyAsync(CancellationToken cancellationToken) => ReadOnlySession.IsReadOnlyAsync(_readOnlyConnection, cancellationToken);

    public ValueTask DisposeAsync() => _adapters.DisposeAsync();
}
