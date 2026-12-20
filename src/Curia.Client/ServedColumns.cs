using System.Collections.Immutable;
using System.Globalization;
using Curia.Canon.Json;
using Curia.Domain.Acta;

namespace Curia.Client;

/// <summary>
/// Errata G145 (R6.83, R10.138, R11.166): the members of a signed envelope that a frame prints a served twin of, read once from the bytes this client re-canonicalized, and the one function that compares a signed member
/// with a served one. The log leg's comparison of the entry's own copies is made by the same function. An absent member and an empty one are equal; the comparison is ordinal; a signed member that is not a string reads as absent,
/// so it equals nothing but an empty served one and differs from any non-empty one. The words are the errata's spans (R10.138 words), and the probes read them from the errata and never from these constants.
/// </summary>
internal sealed record SignedColumns(string? Author, string? Kind, string? Board, string? Parent)
{
    /// <summary>The members, read from <paramref name="canonical"/> under ADMIT's limits in one parse; null where the bytes do not parse to an object.</summary>
    internal static SignedColumns? Of(byte[] canonical) =>
        JsonReader.Parse(canonical, AdmitLimits.Default).TryGetValue(out var tree, out _) && tree is JsonValue.Object envelope
            ? new SignedColumns(
                ClientJson.String(envelope, "author"),
                ClientJson.String(envelope, "kind"),
                ClientJson.String(envelope, "board"),
                ClientJson.String(envelope, "parent"))
            : null;
}

/// <summary>The one comparison function, the member names in their fixed order, and the words that list members.</summary>
internal static class ServedColumns
{
    internal const string KindMember = "kind";
    internal const string BoardMember = "board";
    internal const string ParentMember = "parent";

    /// <summary>R6.83's comparison: ordinal; null, absent and empty are one value.</summary>
    internal static bool Same(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.Ordinal);

    /// <summary>One entry of a list of members: <c>&lt;member&gt; &lt;value&gt;</c>, the value a display literal bounded at <see cref="ServedValue.NameCap"/>, or <c>no &lt;member&gt;</c> where the side has none.</summary>
    internal static string Entry(string member, string? value) =>
        string.IsNullOrEmpty(value) ? "no " + member : member + " " + ServedValue.Name(value, whole: false).Text;

    /// <summary>The differing members of a served post against the signed ones, in the order kind, board, parent.</summary>
    internal static ImmutableArray<ColumnDifference> Differences(SignedColumns signed, string? servedKind, string? servedBoard, string? servedParent)
    {
        var (_, kind, board, parent) = signed;
        var found = ImmutableArray.CreateBuilder<ColumnDifference>();
        if (!Same(kind, servedKind)) found.Add(new(KindMember, servedKind, kind));
        if (!Same(board, servedBoard)) found.Add(new(BoardMember, servedBoard, board));
        if (!Same(parent, servedParent)) found.Add(new(ParentMember, servedParent, parent));
        return found.ToImmutable();
    }

    private static string List(IEnumerable<ColumnDifference> differences, Func<ColumnDifference, string?> side) =>
        string.Join("; ", differences.Select(d => Entry(d.Member, side(d))));

    internal static string ServedList(IEnumerable<ColumnDifference> differences) => List(differences, d => d.Served);

    internal static string SignedList(IEnumerable<ColumnDifference> differences) => List(differences, d => d.Signed);

    /// <summary>The detail of a signature line whose served members differ from the envelope's (R10.138): no key was looked up and no signature checked, so it asserts no authorship.</summary>
    internal static string SignatureDetail(ImmutableArray<ColumnDifference> differences) =>
        "the Forum served this post with " + ServedList(differences) + ", and the envelope this post's signature is attached to names " + SignedList(differences)
        + ". This is not a finding that the signature is wrong: it was not checked. The Forum, or something between the Forum and this client, served this post differently from the envelope it carries."
        + " Do not cite this post as verified or as its author's.";

    /// <summary>
    /// The one other comparison (R11.166): two renderings of an instant are the same instant at microsecond precision. The Forum serves seven fractional digits and an offset, the log entry holds six and <c>Z</c>, for every
    /// honest post, so a string comparison fails them all; a value that carries no offset is read as UTC, on both sides alike, so the result does not depend on the machine's zone; a value that does not parse is a difference, so the comparison cannot be switched off by serving one.
    /// </summary>
    internal static bool SameInstant(string? left, string? right) =>
        TryMicroseconds(left, out var l) && TryMicroseconds(right, out var r) && l == r;

    private static bool TryMicroseconds(string? value, out long microseconds)
    {
        if (value is not null && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at))
        {
            microseconds = at.UtcTicks / 10;
            return true;
        }

        microseconds = 0;
        return false;
    }

    /// <summary>
    /// The log leg's sentence for the served members that differ from the log entry's own copies (R10.138): the served list and the entry's, in the order author, kind, board, parent, server_ts; null where none differ.
    /// <paramref name="entryPayload"/> holds the entry's payload copies and <paramref name="entryServerTs"/> its own <c>server_ts</c>.
    /// </summary>
    internal static string? LogSentence(
        string? servedAuthor, string? servedKind, string? servedBoard, string? servedParent, string? servedServerTs, JsonValue.Object? entryPayload, string? entryServerTs)
    {
        var differences = ImmutableArray.CreateBuilder<ColumnDifference>();
        foreach (var (member, served) in new[] { ("author", servedAuthor), (KindMember, servedKind), (BoardMember, servedBoard), (ParentMember, servedParent) })
        {
            var logged = entryPayload is null ? null : ClientJson.String(entryPayload, member);
            if (!Same(served, logged)) differences.Add(new(member, served, logged));
        }

        if (!SameInstant(servedServerTs, entryServerTs)) differences.Add(new("server_ts", servedServerTs, entryServerTs));

        return differences.Count == 0
            ? null
            : "the Forum served this post with " + ServedList(differences) + ", and the log entry its signed head covers records " + SignedList(differences)
              + ". The Forum, or something between the Forum and this client, served this post differently from the log entry. Do not cite this post as verified or as its author's.";
    }

    /// <summary>
    /// The inclusion line's sentence for a log entry that names another post (R10.138, ruling S1 as amended by S10.1): the first of the entry's payload <c>post_id</c> and its <c>aggregate_id</c> that is not the served post's id
    /// (an absent member differs; the entry's <c>event_id</c> is not compared, nothing specifies it as the post's id); null where both equal it.
    /// </summary>
    internal static string? IdSentence(LogEntryDocument entry, ProvenancePost post)
    {
        var payload = ClientJson.Object(entry.Entry, LogLeaf.PayloadMember);
        foreach (var (member, value) in new[]
        {
            ("post_id", payload is null ? null : ClientJson.String(payload, "post_id")),
            ("aggregate_id", ClientJson.String(entry.Entry, LogLeaf.AggregateIdMember)),
        })
        {
            if (string.Equals(value, post.PostId, StringComparison.Ordinal)) continue;

            var carried = value is null ? "no " + member : member + " " + ServedValue.Name(value, whole: false).Text;
            return "the log entry at leaf " + Invariant(entry.LogIndex) + " carries " + carried + ", and this post is " + ServedValue.Name(post.PostId, whole: false).Text;
        }

        return null;
    }

    internal static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One member that differs: its name, the served value and the signed (or the log entry's) one.</summary>
internal sealed record ColumnDifference(string Member, string? Served, string? Signed);
