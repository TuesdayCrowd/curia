using Curia.Domain.Acta;
using Curia.Domain.Primitives;

namespace Curia.Application.Credentials;

/// <summary>
/// R6.66 and R6.76 (errata G104): the nine cells of the class rule, in one place. A key is published in the class it was first published in and in no other, by <c>kid</c> and by public key, so a publisher
/// of class <c>ours</c> is refused when the log first published the key in another class, with the refusal of that cell, and has nothing to say when the key is unpublished or its first class is its own (the
/// aggregate's own version decides a second key of one class). The sequential check of each publisher and the guard its append carries (<see cref="KeyClassGuard"/>) both call this, so they cannot disagree
/// on which refusal a cell gives.
/// </summary>
public static class KeyClassRule
{
    /// <summary>The refusal for a publisher of <paramref name="ourClass"/> (a key-entry type of <see cref="LogEntries"/>) when the key was first published in <paramref name="firstPublishedClass"/>, or null when there is none.</summary>
    public static Error? Refusal(string ourClass, string? firstPublishedClass)
    {
        ArgumentNullException.ThrowIfNull(ourClass);

        if (firstPublishedClass is null || string.Equals(firstPublishedClass, ourClass, StringComparison.Ordinal))
            return null;

        return (ourClass, firstPublishedClass) switch
        {
            (LogEntries.KeyType, LogEntries.DeclarationKeyType) => KeyActErrors.LogKeyIsDeclarationKey(),
            (LogEntries.KeyType, LogEntries.OperatorKeyType) => KeyActErrors.LogKeyIsOperatorKey(),
            (LogEntries.DeclarationKeyType, LogEntries.KeyType) => KeyActErrors.DeclarationKeyIsLogKey(),
            (LogEntries.DeclarationKeyType, LogEntries.OperatorKeyType) => KeyActErrors.DeclarationKeyIsOperatorKey(),
            (LogEntries.OperatorKeyType, LogEntries.KeyType) => KeyActErrors.OperatorKeyIsLogKey(),
            (LogEntries.OperatorKeyType, LogEntries.DeclarationKeyType) => KeyActErrors.OperatorKeyIsDeclarationKey(),
            _ => throw new ArgumentException($"not a pair of key classes: {ourClass}, {firstPublishedClass}", nameof(ourClass)),
        };
    }
}
