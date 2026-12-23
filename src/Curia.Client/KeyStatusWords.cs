using System.Collections.Immutable;

namespace Curia.Client;

/// <summary>
/// Errata G154 (R11.172): the four status words an honest Forum serves in <c>curia_status</c>, written once. The unreadable-member test
/// (<see cref="KeyLifecycleMembers"/>), <see cref="ServedValue.KeyStatus"/> and the key page read this list and no reader writes its own.
/// </summary>
public static class KeyStatusWords
{
    /// <summary><c>active</c>, <c>retired</c>, <c>compromised</c> and <c>unbound</c>, ordinally.</summary>
    public static ImmutableArray<string> Known { get; } = ["active", "retired", "compromised", "unbound"];

    /// <summary>Whether <paramref name="status"/> is one of the four.</summary>
    public static bool IsKnown(string? status) => status is not null && Known.Contains(status, StringComparer.Ordinal);
}
