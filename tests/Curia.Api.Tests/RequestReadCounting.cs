using Curia.Application.Ports;
using Curia.Domain;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Curia.Api.Tests;

/// <summary>The log reads a request made, counted by the tests that hold a route to a number of reads.</summary>
internal sealed class Counter
{
    /// <summary>Every read a request made, a plan or a whole-log page.</summary>
    internal int Count { get; set; }

    /// <summary>Of <see cref="Count"/>, the reads that were read plans (errata G87): the bounded reads a request decides from.</summary>
    internal int Plans { get; set; }

    /// <summary>Of <see cref="Count"/>, the pages of a whole-log read (errata G87, fifth part): what a serving route no longer makes.</summary>
    internal int Whole { get; set; }

    /// <summary>The stream of every row a request read, in the order read (a stream appears once for each row).</summary>
    internal List<string> Streams { get; } = [];

    /// <summary>What the reader did to answer the Acta of each plan a request read (errata G89): the statements it made and whether it fell back. Only plans that asked for the Acta.</summary>
    internal List<Curia.Application.Reads.ActaReadReport> Reports { get; } = [];
}

/// <summary>
/// Counts a read only inside a request. <c>EmbeddingCatchUpService</c> takes the same <see cref="IEventReader"/> from the container and reads on its own tick, so a counter that
/// took every read could count one the request did not make; <c>ResendAtASpentBudgetTests</c> ASA37 failed that way once in a whole run.
/// </summary>
internal sealed class CountingReader(IEventReader inner, Counter counter, IHttpContextAccessor requests) : IEventReader
{
    public async Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default)
    {
        Count();
        var read = await inner.ReadByAggregateAsync(aggregateId, cancellationToken).ConfigureAwait(false);
        Note(read.TryGetValue(out var rows, out _) ? rows : null);
        return read;
    }

    public async Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default)
    {
        Count();
        if (requests.HttpContext is not null)
            counter.Whole++;

        var read = await inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken).ConfigureAwait(false);
        Note(read.TryGetValue(out var rows, out _) ? rows : null);
        return read;
    }

    public async Task<Curia.Application.Reads.LogSlice> ReadAsync(Curia.Application.Reads.ReadPlan plan, CancellationToken cancellationToken = default)
    {
        Count();
        if (requests.HttpContext is not null)
            counter.Plans++;

        var slice = await inner.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        Note(slice.Rows.Select(r => r.Event).ToArray());
        if (!ReferenceEquals(slice.Report, Curia.Application.Reads.ActaReadReport.None) && requests.HttpContext is not null)
            lock (counter.Reports) counter.Reports.Add(slice.Report);
        return slice;
    }

    private void Count()
    {
        if (requests.HttpContext is not null)
            counter.Count++;
    }

    /// <summary>The streams of the rows a request read (errata G87, RB15): what a flood of forged rows costs the reader of a stream and nobody else.</summary>
    private void Note(IReadOnlyList<AppendedEvent>? rows)
    {
        if (rows is null || requests.HttpContext is null) return;
        lock (counter.Streams)
            foreach (var row in rows)
                counter.Streams.Add(row.AggregateId.Value);
    }
}

internal static class RequestReadCounting
{
    /// <summary>Replaces the host's reader with one that counts the reads requests make.</summary>
    internal static IServiceCollection CountRequestReads(this IServiceCollection services, Counter counter)
    {
        services.AddHttpContextAccessor();
        return services.AddSingleton<IEventReader>(sp => new CountingReader(sp.GetRequiredService<IEventStore>(), counter, sp.GetRequiredService<IHttpContextAccessor>()));
    }
}
