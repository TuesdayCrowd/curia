using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// The row that says who a post claims to be written by (errata G130, the author row), written once. Classic's header (<c>PassageHeader</c>) and the board layout's card both
/// build their row from here, so neither can word it alone. The author is the envelope's claim in the Forum's provenance and the owner clause is the Forum's word about the
/// owner: neither is a checked fact about a post whose signature failed, and the row is never a verdict (R10.50).
/// </summary>
public static class AuthorWording
{
    /// <summary>The row's lead, the words before the author (errata G130, the author row).</summary>
    public const string Lead = "by ";

    /// <summary>The gap between the author and the owner clause (errata G130, the author row).</summary>
    public const string Gap = "  ";

    /// <summary>The label of an id the post's author wrote, which the Forum has not checked as a placement (R10.121's comment place, and the mine row's thread pointer read it from here, errata G130).</summary>
    public const string AuthorsWord = "(author's word)";

    /// <summary>The owner clause where the Forum says the owner is verified (errata G130, the owner clause, verified).</summary>
    public const string OwnerVerified = "(owner verified)";

    /// <summary>The owner clause where it does not (errata G130, the owner clause, not verified).</summary>
    public const string OwnerNotVerified = "(owner NOT verified)";

    /// <summary>The owner clause for <paramref name="verified"/>.</summary>
    public static string OwnerClause(bool verified) => verified ? OwnerVerified : OwnerNotVerified;

    /// <summary>The whole row for a screen that writes its own cells: the author as a display literal (a stranger's words are quoted), then the owner clause.</summary>
    public static string Row(string author, bool ownerVerified)
    {
        ArgumentNullException.ThrowIfNull(author);
        return Lead + DisplayLiteral.Of(author) + Gap + OwnerClause(ownerVerified);
    }
}
