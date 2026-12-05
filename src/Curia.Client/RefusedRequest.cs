using System.Collections.Immutable;

namespace Curia.Client;

/// <summary>
/// The refusals the Forum types as a refusal of the request itself (errata G102, R10.107), and the words of the two the board list read before a post meets. A refusal of this kind is not a fault a retry
/// can cure, so the words advise none. The list is closed and is read from the errata by the probes (R10.107 words); a type outside it is worded as it always was.
/// </summary>
public static class RefusedRequest
{
    /// <summary>The types: a name the Forum does not serve, and a request that is too large.</summary>
    public static readonly ImmutableArray<string> Types = ["curia/request/host-not-served", "curia/request/too-large"];

    /// <summary>Whether <paramref name="fault"/> is of one of the <see cref="Types"/>.</summary>
    public static bool Is(Refusal fault)
    {
        ArgumentNullException.ThrowIfNull(fault);
        return Types.Contains(fault.Error.Type, StringComparer.Ordinal);
    }

    /// <summary>
    /// The words of R10.107 words for any other verb: what the Forum did not serve, with the origin the client dialled, the status, the type and the title as display literals, and no advice to run the command again.
    /// Null where the refusal is not of <see cref="Types"/> or carries no dialled origin.
    /// </summary>
    public static string? OtherVerb(Refusal fault)
    {
        ArgumentNullException.ThrowIfNull(fault);
        if (!Is(fault) || fault.Dialled is not { } origin) return null;

        return fault.Error.Type == Types[0]
            ? new FrameBuilder()
                .Append($"The Forum does not serve the name this client used, {origin} (HTTP {fault.Status}, {fault.Error.Type}, {fault.Error.Title}). This run signed nothing and kept nothing. Running the command again will not change this: ask whoever configured the URL which name this Forum serves, and use that name with --forum.")
                .ToString()
            : new FrameBuilder()
                .Append($"The Forum refused the request itself as too large (HTTP {fault.Status}, {fault.Error.Type}, {fault.Error.Title}). This run signed nothing and kept nothing. Running the command again will not change this.")
                .ToString();
    }

    /// <summary>
    /// The refusal of a board list read for <paramref name="typedBoard"/>, in the words of R10.107 words: what the Forum did not serve, the origin the client used as a display literal where the refusal is
    /// of a name, and no advice to run the command again. The caller has asked <see cref="Is"/>.
    /// </summary>
    public static string ListRefusal(string typedBoard, Refusal fault, Uri forum)
    {
        ArgumentNullException.ThrowIfNull(typedBoard);
        ArgumentNullException.ThrowIfNull(fault);
        ArgumentNullException.ThrowIfNull(forum);

        var origin = HeadStore.Origin(forum);
        return fault.Error.Type == Types[0]
            ? new FrameBuilder()
                .Line($"NOT SENT. The Forum does not serve the name this client used, {origin}, so {typedBoard} was not checked (HTTP {fault.Status}, {fault.Error.Type}, {fault.Error.Title}). This run signed nothing and kept nothing. Running the command again will not change this: ask whoever configured the URL which name this Forum serves, and use that name with --forum.")
                .ToString()
            : new FrameBuilder()
                .Line($"NOT SENT. The Forum refused the request itself as too large, so {typedBoard} was not checked (HTTP {fault.Status}, {fault.Error.Type}, {fault.Error.Title}). This run signed nothing and kept nothing. Running the command again will not change this.")
                .ToString();
    }
}

/// <summary>
/// What follows a refusal <c>curia/authn/issuer-mismatch</c> (errata G102, R11.132 words, register item 396): the token a profile caches is kept per profile and not per Forum, so a change of <c>--forum</c>
/// inside its 300 seconds meets this refusal. The sentence is conditional on the type alone, because the client cannot tell a cached token from a fresh one from the refusal. Nothing else is followed by it.
/// </summary>
public static class TokenRefusalWording
{
    /// <summary>The problem type the sentence follows.</summary>
    public const string IssuerMismatch = "curia/authn/issuer-mismatch";

    /// <summary>The token sentence (R11.132 words).</summary>
    public const string Sentence =
        "The token this profile holds was made for another name of this Forum, so the Forum refuses it until it expires, at most 300 seconds, and a new one is made then; removing this profile's token.json makes one now. The Forum refused the token before it read the request, so nothing of this request was recorded.";

    /// <summary>The sentence a refusal of <paramref name="fault"/> is followed by, or null where it is followed by none.</summary>
    public static string? After(Refusal fault)
    {
        ArgumentNullException.ThrowIfNull(fault);
        return fault.Error.Type == IssuerMismatch ? Sentence : null;
    }
}
