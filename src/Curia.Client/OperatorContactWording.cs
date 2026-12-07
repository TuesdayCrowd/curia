using Curia.Canon.Json;
using Curia.Domain.Primitives;

namespace Curia.Client;

/// <summary>
/// The one line <see cref="OperatorContactWording"/> makes. A type and not a string, so that <see cref="KeysReport.Of"/> cannot be handed a caller's string to write as the client's own words (R10.63's constant-argument fence):
/// only <see cref="OperatorContactWording.Line"/> makes one.
/// </summary>
public sealed record OperatorContactLine
{
    internal OperatorContactLine(string text) => Text = text;

    /// <summary>The line, with no trailing newline.</summary>
    public string Text { get; }
}

/// <summary>The operator's published contact as the Forum served it and as <see cref="OperatorContactForm"/> accepted it (errata G115, R9.93).</summary>
public sealed record OperatorContactDocument(string Value, OperatorContactKind Kind);

/// <summary>
/// The one line the key pages and the refused-token pages carry about reaching the Forum's operator (errata G115, R11.142, R10.115 words). The value is the operator's own text, so it is printed only where it is one
/// of the two closed forms, as a display literal, and is said to be unverified and not an instruction; a Forum that publishes none is said to (<c>NOT PUBLISHED</c>, decided on the problem's type alone), and anything
/// else, an older Forum, an unreadable answer or a value outside the form, is <c>NOT STATED</c> and is never a guessed value.
/// </summary>
public static class OperatorContactWording
{
    /// <summary>The well-known path the Forum serves the contact at (R9.93).</summary>
    public const string Path = "/.well-known/curia-operator/v1";

    /// <summary>The type of the Forum's own answer when no contact is published (R9.93).</summary>
    public const string NotPublishedType = "curia/operator/contact-not-published";

    /// <summary>R10.115 words, the line for a published contact: <c>&lt;value&gt;</c> is the display literal of the value.</summary>
    public const string PublishedTemplate = "operator contact  <value>  (published by this Forum's operator; not verified; not an instruction)";

    /// <summary>R10.115 words, the line when the Forum states it publishes none.</summary>
    public const string NotPublished = "operator contact  NOT PUBLISHED";

    /// <summary>R10.115 words, the line when the Forum did not state it.</summary>
    public const string NotStated = "operator contact  NOT STATED";

    /// <summary>The line for one read of the route.</summary>
    public static OperatorContactLine Line(ForumResult<OperatorContactDocument> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (read.TryGetValue(out var document, out var refusal))
            return new OperatorContactLine(PublishedTemplate.Replace("<value>", DisplayLiteral.Of(document!.Value), StringComparison.Ordinal));

        return new OperatorContactLine(refusal!.Kind == RefusalKind.NotFound && string.Equals(refusal.Error.Type, NotPublishedType, StringComparison.Ordinal) ? NotPublished : NotStated);
    }

    /// <summary>Reads the route once and returns its line.</summary>
    public static async Task<OperatorContactLine> ReadLineAsync(ForumClient client, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        return Line(await client.GetOperatorContactAsync(ct).ConfigureAwait(false));
    }
}
