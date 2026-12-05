using System.Diagnostics.CodeAnalysis;
using Curia.Domain.Primitives;

namespace Curia.Api;

/// <summary>
/// Errata G99, R11.130: a start the Forum refuses for the operator's mistake (its configuration, origin, hosting environment, enrolment setting, issuer key, retrieval numbers, connection string or a migration
/// not applied). The message is the refusing site's own composed words and nothing else: it carries no inner exception, so no library text rides along, and a site never passes a library exception's message
/// (a library composes its message from what it was given). <c>Main</c> catches exactly this type, writes <see cref="Prefix"/> and the words as one line on standard error and exits <see cref="ExitCode"/>.
/// A fault (a database that cannot be reached, a file that cannot be read) is not this type and keeps its exception. Derived from <see cref="InvalidOperationException"/> so nothing that caught the old type changes.
/// </summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "By design a refusal has one constructor, the site's words: no empty form and no inner exception, so no library text can ride along (R11.130).")]
public sealed class StartRefusedException(string words) : InvalidOperationException(words)
{
    /// <summary>What every refusal's one line of standard error begins with.</summary>
    public const string Prefix = "curia-forum: start refused:";

    /// <summary>The process's exit code for a refusal: 78, sysexits' <c>EX_CONFIG</c>, one byte, and not a signal's.</summary>
    public const int ExitCode = 78;

    /// <summary>
    /// Whether a start check's error is the operator's to fix, decided by its type and by no word of its title or detail: the search index's refusals (<c>curia/search-index/*</c>: not applied, tokenizer changed,
    /// digests differ, incomplete). A store that could not be asked (<c>curia/store/unavailable</c>) and every other type is a fault.
    /// </summary>
    public static bool IsRefusal(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Type.StartsWith("curia/search-index/", StringComparison.Ordinal);
    }

    /// <summary>The exception for an error a start check was handed: a refusal when <see cref="IsRefusal"/>, else the fault it was, both with the site's words.</summary>
    public static InvalidOperationException For(Error error, string words) =>
        IsRefusal(error) ? new StartRefusedException(words) : new InvalidOperationException(words);
}
