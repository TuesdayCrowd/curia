using Curia.Application.Ports;
using Curia.Application.Reads;

namespace Curia.Api.Adapters;

/// <summary>
/// Errata G87, fifth part, R11.117: at every start, says (EventId 7020, Error, one line for each) which index a read clause names that the database does not hold, and starts either way. A read whose index
/// is absent is still correct; it is unbounded, and an operator who is never told reads the quiet as the bound. A store that cannot be asked is a Warning (EventId 7021) and also starts. The messages carry
/// no connection string and no role name.
/// </summary>
public sealed partial class ReadIndexStartCheck(IEventsPositionGrant grant, ILogger<ReadIndexStartCheck> log) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var answer = await grant.MissingReadIndexesAsync(ReadClause.ReadIndexes, cancellationToken).ConfigureAwait(false);
        if (!answer.TryGetValue(out var missing, out var error))
        {
            Unchecked(log, error!.Type);
            return;
        }

        foreach (var index in missing!)
            Missing(log, index);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        EventId = 7020,
        EventName = "ReadIndexMissing",
        Level = LogLevel.Error,
        Message = "The index {Index} is not in this database: db/0007 or db/0009 is not applied. A read that names it is correct and not bounded by the rows it serves (errata G87, R11.117). The database's owner applies the migration; see the runbook.")]
    private static partial void Missing(ILogger logger, string index);

    [LoggerMessage(
        EventId = 7021,
        EventName = "ReadIndexUnchecked",
        Level = LogLevel.Warning,
        Message = "Whether the indexes the read clauses name are in this database could not be checked ({Type}). The Forum starts anyway.")]
    private static partial void Unchecked(ILogger logger, string type);
}
