using System.Collections.Immutable;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// Errata G154 (R6.84, R11.172): the one test of whether a key row's five lifecycle members can be read, over the object the key set reader holds, where presence is known. A member that is
/// present and cannot be read (a JSON <c>null</c> is present) makes the key not evaluable. What it returns is one <c>&lt;member&gt; (&lt;form&gt;)</c> entry per unreadable member, made of the
/// five member names, the closed form words and, for an unknown status, its length: never of anything the Forum served.
/// </summary>
public static class KeyLifecycleMembers
{
    /// <summary>The largest index a member may carry, 2^53 - 1 (R6.33 (rev.)).</summary>
    private const double Largest = 9007199254740991d;

    private const string Status = "curia_status";

    private static readonly string[] Indices = ["curia_log_index", "curia_retired_log_index", "curia_compromised_log_index", "curia_disputed_from"];

    /// <summary>For a reader with no lifecycle vocabulary (the Acta's own key set, a jwk committed in a log entry): nothing is unreadable by construction.</summary>
    internal static ImmutableArray<string> NotRead { get; } = [];

    /// <summary>Whether a member of this row could not be read.</summary>
    internal static bool IsFlagged(ForumJwk key) => !key.LifecycleUnreadable.IsDefaultOrEmpty;

    /// <summary>
    /// Whether one of the three index members of this row that name a lifecycle entry (its binding, its retirement, its declaration) could not be read, so that the row may account for an entry no other row does.
    /// <c>curia_disputed_from</c> names where a dispute starts and never an entry, so it is not asked.
    /// </summary>
    internal static bool HasUnreadableIndex(ForumJwk key) => Indices.Any(member => member != "curia_disputed_from" && Names(key, member));

    /// <summary>Whether this row's <c>curia_log_index</c> could not be read, so that the least binding the key set states is not known to be the enrolment's.</summary>
    internal static bool HasUnreadableBinding(ForumJwk key) => Names(key, "curia_log_index");

    /// <summary>
    /// The row with every index member this client could not read left absent. The reader keeps what was served on the record (a <c>-1</c> reads as <c>-1</c>), so every comparison, ordering and
    /// printed index is taken from this and not from the row. <b>The status is not touched</b>: whoever reads a status asks <see cref="IsFlagged"/> first.
    /// </summary>
    public static ForumJwk WithReadableIndices(ForumJwk key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!IsFlagged(key)) return key;

        return key with
        {
            LogIndex = Names(key, "curia_log_index") ? null : key.LogIndex,
            RetiredLogIndex = Names(key, "curia_retired_log_index") ? null : key.RetiredLogIndex,
            CompromisedLogIndex = Names(key, "curia_compromised_log_index") ? null : key.CompromisedLogIndex,
            DisputedFrom = Names(key, "curia_disputed_from") ? null : key.DisputedFrom,
        };
    }

    private static bool Names(ForumJwk key, string member) =>
        IsFlagged(key) && key.LifecycleUnreadable.Any(entry => entry.StartsWith(member + " (", StringComparison.Ordinal));

    /// <summary>The unreadable members of one key row, in the order <c>curia_status</c>, <c>curia_log_index</c>, <c>curia_retired_log_index</c>, <c>curia_compromised_log_index</c>, <c>curia_disputed_from</c>.</summary>
    internal static ImmutableArray<string> Unreadable(JsonValue.Object key)
    {
        ArgumentNullException.ThrowIfNull(key);

        var unreadable = ImmutableArray.CreateBuilder<string>();
        if (ClientJson.Member(key, Status) is { } status && StatusForm(status) is { } statusForm)
            unreadable.Add($"{Status} ({statusForm})");

        foreach (var member in Indices)
            if (ClientJson.Member(key, member) is { } value && IndexForm(value) is { } form)
                unreadable.Add($"{member} ({form})");

        return unreadable.ToImmutable();
    }

    private static string? StatusForm(JsonValue value) => value switch
    {
        JsonValue.String s when KeyStatusWords.IsKnown(s.Value) => null,
        JsonValue.String s => KeyLifecycleWords.UnknownStatus(s.Value.Length),
        _ => KeyLifecycleWords.NotAString,
    };

    private static string? IndexForm(JsonValue value) => value switch
    {
        JsonValue.Number n when !double.IsInteger(n.Value) => KeyLifecycleWords.NotWhole,
        JsonValue.Number n when n.Value < 0 => KeyLifecycleWords.Negative,
        JsonValue.Number n when n.Value > Largest => KeyLifecycleWords.Beyond,
        JsonValue.Number => null,
        _ => KeyLifecycleWords.NotWhole,
    };
}
