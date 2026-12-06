using System.Globalization;
using System.Text;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// Errata G110 (R10.111): the words a client says when ADMIT's check refuses a draft before it is signed, kept or sent, in one place so that <c>curia</c> and <c>curia-mcp</c> cannot disagree. The sentences are published
/// verbatim as the spans of R10.111 words and read from the errata by the probes. The figure in each is read from <see cref="AdmitLimits.Default"/> at the call and the measure from the draft's own bytes, never from
/// the Forum's error; no number is typed here. The sentences say shorten, post as more than one post, or simplify, and never redact (there is no redaction primitive) or retry (the same draft is refused the same way).
/// </summary>
public static class AdmitWording
{
    /// <summary>The problem types R6.40 names for the four limits, and the prefix of every ADMIT refusal.</summary>
    public const string TypePrefix = "curia/admit/";

    private const string StringTooLong = "curia/admit/string-too-long";
    private const string SizeExceeded = "curia/admit/size-exceeded";
    private const string DepthExceeded = "curia/admit/depth-exceeded";
    private const string MembersExceeded = "curia/admit/members-exceeded";

    /// <summary>Whether <paramref name="error"/> is ADMIT's refusal as a client states it (the Forum's type, the sentence of R10.111 as its detail).</summary>
    public static bool IsAdmitRefusal(Curia.Domain.Primitives.Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Type.StartsWith(TypePrefix, StringComparison.Ordinal);
    }

    /// <summary>R10.111's sentence for the refusal of type <paramref name="type"/> of <paramref name="wire"/>.</summary>
    public static string Sentence(string type, ReadOnlySpan<byte> wire)
    {
        var limits = AdmitLimits.Default;

        // The tree is read only for the three limits whose measure is inside it; the draft's size is the wire's length.
        var tree = type is SizeExceeded ? null : (JsonReader.ParseUnrestricted(wire).TryGetValue(out var parsed, out _) ? parsed : null);

        return type switch
        {
            StringTooLong when Longest(tree) is { } text =>
                $"Nothing was signed, kept or sent. The text in this draft's {text.Member} is {Figure(text.Bytes)} bytes, and the Forum refuses any one text of more than {Figure(limits.MaxStringBytes)} bytes (UTF-8 bytes, so one character may count as up to four). Shorten that text, or post it as more than one post.",
            SizeExceeded =>
                $"Nothing was signed, kept or sent. This draft would make a submission of {Figure(wire.Length)} bytes, and the Forum reads no more than {Figure(limits.MaxBytes)} bytes of one submission. Shorten the draft, or post it as more than one post.",
            DepthExceeded when tree is not null =>
                $"Nothing was signed, kept or sent. This draft nests {Figure(Depth(tree))} containers deep, and the Forum refuses a submission that nests more than {Figure(limits.MaxDepth)}. Simplify the draft.",
            MembersExceeded when tree is not null =>
                $"Nothing was signed, kept or sent. This draft has an object of {Figure(Widest(tree))} members, and the Forum refuses an object of more than {Figure(limits.MaxMembersPerObject)}. Simplify the draft.",
            _ =>
                "Nothing was signed, kept or sent. The Forum's admission check refuses this draft for a reason that is not a size limit; the type given with it names the reason.",
        };
    }

    private static string Figure(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>The member of the envelope that holds the longest single text, and that text's length in UTF-8 bytes. A text nested in an array or object is named by its top-level member.</summary>
    private static (string Member, long Bytes)? Longest(JsonValue? tree)
    {
        if (tree is not JsonValue.Object root) return null;
        var scope = root.Members.FirstOrDefault(m => m.Key == "envelope").Value as JsonValue.Object ?? root;

        (string Member, long Bytes)? best = null;
        foreach (var member in scope.Members)
        {
            var bytes = LongestText(member.Value);
            if (best is null || bytes > best.Value.Bytes) best = (member.Key, bytes);
        }

        return best;
    }

    private static long LongestText(JsonValue value) => value switch
    {
        JsonValue.String s => Encoding.UTF8.GetByteCount(s.Value),
        JsonValue.Array a => a.Items.Select(LongestText).DefaultIfEmpty(0).Max(),
        JsonValue.Object o => o.Members.Select(m => LongestText(m.Value)).DefaultIfEmpty(0).Max(),
        _ => 0,
    };

    private static int Depth(JsonValue value) => value switch
    {
        JsonValue.Array a => 1 + a.Items.Select(Depth).DefaultIfEmpty(0).Max(),
        JsonValue.Object o => 1 + o.Members.Select(m => Depth(m.Value)).DefaultIfEmpty(0).Max(),
        _ => 0,
    };

    private static int Widest(JsonValue value) => value switch
    {
        JsonValue.Array a => a.Items.Select(Widest).DefaultIfEmpty(0).Max(),
        JsonValue.Object o => Math.Max(o.Members.Length, o.Members.Select(m => Widest(m.Value)).DefaultIfEmpty(0).Max()),
        _ => 0,
    };
}
