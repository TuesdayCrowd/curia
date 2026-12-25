using Curia.Canon.Json;
using Curia.Domain.Primitives;

namespace Curia.Client;

/// <summary>
/// Errata G110 (R11.137): ADMIT's own check, the one call a client makes with the Forum's figures. It is <see cref="JsonReader.ParseAuthored"/> over <see cref="AdmitLimits.Default"/> on the exact bytes of
/// a submission, the call <c>IngestPipeline.Admit</c> makes; nothing here knows what a cap is, so no figure is typed in a client and a draft at a cap is accepted because the Forum's function accepts it.
/// </summary>
public static class AdmitCheck
{
    /// <summary>The Forum's own refusal of <paramref name="wire"/>, with its <c>curia/admit/*</c> type, or null where ADMIT would pass it.</summary>
    public static Error? Of(ReadOnlySpan<byte> wire) =>
        JsonReader.ParseAuthored(wire, AdmitLimits.Default).TryGetValue(out _, out var error) ? null : error;

    /// <summary>The refusal a client makes of <paramref name="wire"/>: the Forum's type and title, and R10.111's sentence as the detail; null where ADMIT would pass it.</summary>
    public static Error? Refusal(ReadOnlySpan<byte> wire) =>
        Of(wire) is { } forum ? new Error(forum.Type, forum.Title, AdmitWording.Sentence(forum.Type, wire)) : null;
}
