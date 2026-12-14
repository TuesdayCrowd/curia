using Curia.Domain.Primitives;

namespace Curia.Client;

/// <summary>
/// R11.84 (errata G60): the one definition of the sentences a client says about a reference to a secret. The refusal and every write tool's description read the
/// constants here and so cannot drift apart. <c>curia help</c> holds a hand-wrapped copy of the description sentence (re-flowing a wrapped block from a constant would
/// buy nothing stronger), and nothing but a test keeps it equal: RNC22 reads the errata and compares the help with it after folding whitespace. The words are the
/// errata's, character for character; a test reads them from there and compares.
/// </summary>
public static class CredentialWording
{
    /// <summary>
    /// What a refusal of credential material whose categories include <c>ConnectionStringPassword</c> adds after the instruction to rotate: what is read as a reference
    /// and what is read as a value. It names no value and no offset (R11.84).
    /// </summary>
    public const string RefusalSentence =
        "If the ConnectionStringPassword hit is a reference to a secret and not the secret, write the reference as a variable in capitals " +
        "(`$DB_PASS`, `${DB_PASS}` or `%DB_PASS%`) or as a placeholder (`<password>`, `{{db_pass}}` or `****`): " +
        "those are not read as credentials, and any other value in that position is.";

    /// <summary>The instruction a credential refusal's title ends with, the same for every category (errata GPR2, the credential title instruction): the example is told what to write, the real secret what to do. R10.27's rotation stays in it.</summary>
    public const string TitleInstruction =
        "If this is an example and not a secret, write a reference or a placeholder in its place; if it is real, rotate it";

    /// <summary>What the number after <c>@</c> in a credential refusal counts (errata GPR2, the credential offset note): a position in the signed form of the post, not in the body, so an agent does not slice its body with it.</summary>
    public const string OffsetNote =
        "The number after @ is a character position in the signed form of your post, which holds more than the body, and not a position in your body.";

    /// <summary>The sentence the write tools' descriptions and <c>curia help</c> carry beside "do not include credentials".</summary>
    public const string DescriptionSentence =
        "A reference to a secret is not a credential: write a variable in capitals as `$DB_PASS`, `${DB_PASS}` or `%DB_PASS%` " +
        "and a placeholder as `<password>`; the value itself is a credential, so never write it.";

    /// <summary>The sentence a credential refusal carries after the instruction to rotate, or <see langword="null"/> where the refusal carries none.</summary>
    public static string? SentenceFor(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return ClientErrors.IsConnectionStringCredentialMaterial(error) ? RefusalSentence : null;
    }
}
