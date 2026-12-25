using Curia.Canon.Json;
using Curia.Canon.Unicode;
using Curia.Domain.Primitives;

namespace Curia.Client;

/// <summary>Errata G164 (R6.89): why this client cannot normalize a text, and so cannot say whether its signature is good.</summary>
public enum TextCause
{
    /// <summary>It can.</summary>
    None,

    /// <summary>The text holds a code point Unicode 16.0 does not assign.</summary>
    NewerThanClient,

    /// <summary>This host's normalizer is older than Unicode 16.0 and the text holds a character it may not act on.</summary>
    SystemTooOld,
}

/// <summary>
/// Errata G164, R6.89: whether this client can normalize a text. A client that cannot reports could not be checked, never failed, and does not sign. The check reads the parsed tree, before anything normalizes it.
/// </summary>
internal static class CheckableText
{
    private static readonly AsyncLocal<Func<string, string>?> StandIn = new();

    private static readonly Lazy<bool> HostComposes = new(() => HostNormalization.ComposesUnicode16());

    private static bool ComposesUnicode16 => StandIn.Value is { } nfc ? HostNormalization.ComposesUnicode16(nfc) : HostComposes.Value;

    /// <summary>Tests only: answer for this flow as a host whose normalizer is <paramref name="nfc"/> would.</summary>
    internal static IDisposable Pretend(Func<string, string> nfc)
    {
        StandIn.Value = nfc;
        return new Restore();
    }

    internal static TextCause Of(JsonValue tree) =>
        AssignedCodePoints.PathOfUnassigned(tree) is not null ? TextCause.NewerThanClient
        : !ComposesUnicode16 && AssignedCodePoints.PathOfActing(tree) is not null ? TextCause.SystemTooOld
        : TextCause.None;

    /// <summary>The refusal to sign <paramref name="statement"/>, or null. Neither refusal names the value.</summary>
    internal static Error? SigningRefusal(JsonValue statement) => AssignedCodePoints.Refusal(statement) ?? OldSystemRefusal(statement);

    /// <summary>The refusal a host older than the text's characters makes; an unassigned code point is ADMIT's refusal and not this one.</summary>
    internal static Error? OldSystemRefusal(JsonValue statement) =>
        Of(statement) is TextCause.SystemTooOld ? ClientErrors.SystemTooOldForText() : null;

    private sealed class Restore : IDisposable
    {
        public void Dispose() => StandIn.Value = null;
    }
}
