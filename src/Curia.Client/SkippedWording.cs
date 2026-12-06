using System.Collections.Immutable;
using System.Globalization;

namespace Curia.Client;

/// <summary>
/// What <c>curia keys</c> and <c>curia_keys</c> say a <c>SKIPPED</c> row's predicate covers, and what their count line means (errata G102, R11.132 words), written once. The sentences are the errata's spans
/// byte for byte and are read from the errata by the probes; no other file of the clients writes one (<c>KeyPagesGlossFenceTests</c>). A gloss states what the Forum checked and never which cause fired:
/// the key set carries the predicate and not the cause (R6.64).
///
/// <para>The list is closed. R6.64 names twelve predicates; each is glossed here or is in <see cref="Bare"/>, and <see cref="Uncovered"/> names a predicate that is in neither, which a probe reads
/// against R6.64's own text, so a predicate a build forgets fails and never prints bare as if it had been considered.</para>
/// </summary>
public static class SkippedWording
{
    /// <summary>The six predicates R11.132 words glosses, each with its sentence.</summary>
    private static readonly ImmutableDictionary<string, string> Glosses = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["statement-mismatch"] = "the row is not in the form R6.64 requires of its kind, or names another agent than its stream's, or is a rotation naming a key this identity already bound; the Forum's key set does not say which of these it was",
        ["unknown-lifecycle-kind"] = "the row's statement names a type or a version the Forum does not know",
        ["unknown-reason"] = "the declaration's reason is not one of the reasons the Forum knows",
        ["broken-link"] = "the row does not link to the last row the Forum acts on in this identity's stream (its prev names another entry); a row made after one the Forum skips does not link either",
        ["lifecycle-typ-mismatch"] = "a signature on the row does not declare the type its kind requires",
        ["rotation-unauthorized"] = "the key that signed the row may not make this act (it is not the key the row names, is not bound to this identity or is already ended) or its signature does not verify",
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>The bare group: a declaration is the operator's act, and none of these predicates changes what an owner does (R11.132 words, "The bare group's reason"). Printed with no gloss.</summary>
    public static readonly ImmutableArray<string> Bare =
    [
        "declaration-key-unpublished", "declaration-key-is-log-key", "declaration-key-not-first", "declaration-signature-invalid", "kid-not-bound-to-agent", "declaration-mismatch",
    ];

    /// <summary>The line after the last <c>SKIPPED</c> line's own sentence of a key set that names a skipped row (R11.132 words).</summary>
    public const string CountAddition = "A row after that index which the Forum does not act on is named by a SKIPPED line.";

    /// <summary>What stands between the count line and its addition (R11.132 words): a full stop and a space, so two sentences are never run together.</summary>
    public const string CountJoin = ". ";

    /// <summary><c>curia keys --help</c>'s exit sentence (R11.132 words).</summary>
    public const string HelpExit =
        "curia keys never exits 9: it exits 6 for any finding it prints, SIGNING KEY NOT LIVE included, and exit 9 is the exit of the readers of a post (read, thread, verify, recheck, browse) for a post whose key was declared compromised.";

    /// <summary>The predicates R6.64 names, which a skipped row's predicate is written bare for; any other is a display literal (R10.63).</summary>
    public static ImmutableHashSet<string> Known { get; } = Glosses.Keys.Concat(Bare).ToImmutableHashSet(StringComparer.Ordinal);

    /// <summary>The gloss of a predicate, or null where it has none (a bare-group predicate, or one R6.64 does not name).</summary>
    public static string? Gloss(string predicate) => Glosses.TryGetValue(predicate, out var gloss) ? gloss : null;

    /// <summary>The gloss line written beneath a <c>SKIPPED</c> line: <c>&lt;predicate&gt; means: &lt;gloss&gt;</c>, indented two spaces; null for a predicate with no gloss.</summary>
    public static string? Line(string predicate) => Gloss(predicate) is { } gloss ? $"  {predicate} means: {gloss}" : null;

    /// <summary>The predicates in <paramref name="named"/> that are neither glossed nor in the bare group: empty when the table covers them all.</summary>
    public static ImmutableArray<string> Uncovered(IEnumerable<string> named)
    {
        ArgumentNullException.ThrowIfNull(named);
        return [.. named.Where(p => !Known.Contains(p))];
    }

    /// <summary><c>1 act</c> for one and <c>N acts</c> otherwise, <c>0 acts</c> included.</summary>
    public static string Acts(int count) =>
        count == 1 ? "1 act" : $"{count.ToString(CultureInfo.InvariantCulture)} acts";

    /// <summary>The exit-six sentence, the last line of a page that exits 6 because of a <c>SKIPPED</c>, <c>FOREIGN</c> or <c>MISSING</c> line or <c>SIGNING KEY NOT LIVE</c> (R11.132 words).</summary>
    public const string ExitSix = "Exit 6: this page names a row or key the Forum does not act on (SKIPPED, FOREIGN, MISSING or SIGNING KEY NOT LIVE), or a compromise declaration the Forum acts on (COMPROMISE DECLARED); it stays 6 for as long as one is named.";

    private const string NextStepCommon = "The row stays in the log and cannot be taken back. Do not make this act again yet: report it to the Forum's operator first, because an act made now links from the Forum's present lifecycle, which acting on this row would change.";

    private const string NextStepTail = "Read this page again: a NOW IN FORCE line says the Forum has since acted on this row and prints what to run.";

    /// <summary>
    /// What to do about a row this profile made and the Forum does not act on, in R11.98's words (R11.132 words): for a retirement, that <paramref name="kid"/> is still live; for a rotation, that the profile
    /// signs with <paramref name="signingKid"/> and keeps the file of <paramref name="kid"/>. Both kids are display literals. Null for an act of another kind.
    /// </summary>
    public static string? NextStep(string kind, string kid, string signingKid) => kind switch
    {
        LifecycleAct.Retirement => $"  {NextStepCommon} Key {Canon.Json.DisplayLiteral.Of(kid)} is still live. {NextStepTail}",
        LifecycleAct.Rotation => $"  {NextStepCommon} This profile still signs with {Canon.Json.DisplayLiteral.Of(signingKid)} and keeps the file of key {Canon.Json.DisplayLiteral.Of(kid)}. {NextStepTail}",
        _ => null,
    };

    /// <summary>
    /// The count line (R11.132 words): where the key set names a lifecycle, that the Forum acts on no row of the identity's stream after its last index, and, where it names a skipped row, that such a row
    /// is named by a <c>SKIPPED</c> line; where it names none, that it names no lifecycle. Both say how many acts the profile recorded and, where it holds any, at which log indices.
    /// </summary>
    public static string CountLine(long? lastLogIndex, IReadOnlyList<long> actIndices, bool skippedNamed)
    {
        ArgumentNullException.ThrowIfNull(actIndices);
        var acts = Acts(actIndices.Count) + " of this profile recorded"
            + (actIndices.Count > 0 ? ", at log index " + string.Join(", ", actIndices.Select(i => i.ToString(CultureInfo.InvariantCulture))) : string.Empty);
        return lastLogIndex is { } last
            ? $"the Forum acts on no row of this identity's stream after log index {last.ToString(CultureInfo.InvariantCulture)}; {acts}{(skippedNamed ? CountJoin + CountAddition : string.Empty)}"
            : $"the Forum's key set names no lifecycle for this identity; {acts}";
    }

    /// <summary>
    /// The act kinds line (R10.109 words, item 425 (b)): which kind each act this profile recorded is, so a reader matches a log index to a row by kind and not by position. The kind is the act's own record and never its place in
    /// the list; a kind this client does not know is a display literal. Null where the profile holds no act, so a profile with none prints nothing new.
    /// </summary>
    public static string? ActKindsLine(IReadOnlyList<LifecycleAct> acts)
    {
        ArgumentNullException.ThrowIfNull(acts);
        if (acts.Count == 0) return null;

        var kinds = acts.Select(a => $"{a.LogIndex.ToString(CultureInfo.InvariantCulture)} is a {KindWord(a.Kind)}");
        return "this profile's acts, by log index: " + string.Join("; ", kinds);
    }

    private static string KindWord(string kind) => kind is LifecycleAct.Rotation or LifecycleAct.Retirement ? kind : Canon.Json.DisplayLiteral.Of(kind);
}
