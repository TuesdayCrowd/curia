using System.Collections.Immutable;
using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>How the comparison of the key set with the profile came out.</summary>
public enum KeysVerdict
{
    /// <summary>A comparison was made and nothing disagreed: exit 0.</summary>
    Clean,

    /// <summary>A <c>MISSING</c>, <c>FOREIGN</c>, <c>SKIPPED</c>, <c>RECORDED</c> or <c>SIGNING KEY NOT LIVE</c> line was written: exit 6.</summary>
    Findings,

    /// <summary>No comparison could be made (the key set names no lifecycle, or no key names its binding): exit 8, with <see cref="KeysReading.CouldNotCompare"/>.</summary>
    CouldNotCompare,

    /// <summary>
    /// An act this profile sent and did not hear an answer to is inside the window and the key set shows neither it nor its absence (errata G74, R11.100: an <c>UNKNOWN</c> line): exit 8, with no line on standard error, because
    /// waiting and asking again is the remedy. A finding wins over it.
    /// </summary>
    Unknown,

    /// <summary>A key row had a lifecycle member this client could not read (errata G154, R6.84): exit 8, with no line on standard error, because the page's own lines say it. A finding wins over it.</summary>
    NotRead,
}

/// <summary>
/// What <c>curia keys</c> and <c>curia_keys</c> say (errata G68, R11.96): <paramref name="Text"/> is the report as the CLI writes it to standard output, <paramref name="Verdict"/> is what its exit
/// code and the tool's closing line are decided from, and <paramref name="CouldNotCompare"/> is the line that says why no comparison was made (the CLI writes it to standard error, the tool appends it).
/// </summary>
public sealed record KeysReading(string Text, KeysVerdict Verdict, string? CouldNotCompare)
{
    /// <summary>The whole of it, as the tool returns it: the report and, when no comparison was made, the line that says so.</summary>
    public string Render() => CouldNotCompare is null ? Text : Text + CouldNotCompare + "\n";
}

/// <summary>
/// The report <c>curia keys</c> prints (spec section 4.9) and <c>curia_keys</c> returns, from one definition (errata G68, R11.96): one line per key, the lifecycle's extent, a <c>MISSING</c> line for each
/// act this profile recorded that the Forum's lifecycle does not hold, a <c>SKIPPED</c> line for each row of the identity's stream the Forum does not act on, a <c>FOREIGN</c> line for each entry it
/// holds that this profile did not make, and the kinds the Forum enables. Every value the Forum served is written as a display literal unless it is one of a closed set this client knows (R10.63).
///
/// <para><b>Reads the profile alone, not its keys:</b> the verb that tells an owner a thief has acted must run when the owner's own key no longer works.</para>
/// </summary>
public static class KeysReport
{

    /// <summary>
    /// Reads the identity's key set and reports it against <paramref name="profile"/>, as of the time <paramref name="time"/> gives once (an act this profile sent and did not hear an answer to is judged against the window,
    /// R11.100). A refusal is the key-set read's. Writes nothing.
    /// </summary>
    public static async Task<ForumResult<KeysReading>> ReadAsync(ForumClient client, AgentProfile profile, TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(time);

        var read = await client.GetKeySetAsync(profile.AgentId, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var keySet, out var refusal)) return ForumResult<KeysReading>.Refused(refusal);

        // Errata G115 (R10.115): the page's one line on reaching the operator, read once and written after the page's own lines and before the exit-six sentence, which R11.132 keeps last.
        var contact = await OperatorContactWording.ReadLineAsync(client, ct).ConfigureAwait(false);
        return ForumResult<KeysReading>.Ok(Of(profile, keySet, time.GetUtcNow(), contact));
    }

    /// <summary>The report for a key set already read, as of <paramref name="now"/>: a pure function of its values, <paramref name="operatorContact"/> (errata G115, the line <see cref="OperatorContactWording"/> makes) among them; none is written where it is null.</summary>
    public static KeysReading Of(AgentProfile profile, KeySetDocument keySet, DateTimeOffset now, OperatorContactLine? operatorContact = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);

        var frame = new FrameBuilder();
        frame.Line(KeyActWords.KeysFirstLine);
        foreach (var key in SigningKeyStanding.Sorted(keySet))
        {
            // Errata G154 (R6.84): a row with a member this client could not read says that, and nothing of the key's standing. The status is the Forum's word: its own four are written as they are, and an absent one as the empty literal.
            if (KeyLifecycleMembers.IsFlagged(key))
            {
                frame.Line($"{KeyLifecycleWords.Fill(KeyLifecycleWords.KeysLine, key.Kid, key)}");
                continue;
            }

            if (KeyStatusWords.IsKnown(key.Status))
                frame.Line($"key {ServedValue.Kid(key.Kid)} {new OwnText(key.Status!)}, bound at log index {key.LogIndex}{RetiredAt(key)}");
            else
                frame.Line($"key {ServedValue.Kid(key.Kid)} {key.Status}, bound at log index {key.LogIndex}{RetiredAt(key)}");
        }

        long? last = keySet.Lifecycle is { IsEmpty: false } lifecycle ? lifecycle.Max() : null;
        // R11.132 words: the Forum acts on no row of this identity's stream after the last honoured index (measured: it does not lag the log), and a skipped row above it is named by its own line.
        frame.Line($"{new OwnText(SkippedWording.CountLine(last, [.. profile.Acts.Select(a => a.LogIndex)], (keySet.Skipped is { IsEmpty: false }) || (keySet.SkippedTotal ?? 0) > 0))}");

        if (SkippedWording.ActKindsLine(profile.Acts) is { } kinds) frame.Line($"{new OwnText(kinds)}");

        // A row the Forum skips is in no published lifecycle, so an act this profile recorded at its index would read MISSING; the SKIPPED line replaces it (R11.96).
        var skippedAt = (keySet.Skipped ?? []).Select(r => r.LogIndex).ToHashSet();
        var findings = LifecycleWatch.Compare(profile, keySet);
        // Errata G154: an entry that could not be compared is neither a missing act nor a finding.
        var missingActs = findings.Where(f => !f.Foreign && !f.Declared && !f.Unmatched && !skippedAt.Contains(f.LogIndex)).ToList();
        foreach (var missing in missingActs)
            frame.Line($"MISSING: this profile's {new OwnText(missing.Kind)} at log index {missing.LogIndex} is not in the lifecycle the Forum publishes");

        // An act this profile recorded as not in force that the Forum now acts on (R11.96 (add.)): said, and never changed by this read (R11.98).
        var nowInForce = LifecycleWatch.NowInForce(profile, keySet);
        var notLive = SigningKeyStanding.Read(profile, keySet);
        foreach (var act in nowInForce)
        {
            if (act.Kind == LifecycleAct.Rotation && notLive is { Unread: null })
                SigningKeyStanding.AppendRotationNowInForce(frame, act.LogIndex, act.Kid);
            else if (act.Kind == LifecycleAct.Rotation)
                frame.Line($"NOW IN FORCE: this profile's rotation at log index {act.LogIndex}, which the Forum answered it did not act on, is one it now acts on: key {act.Kid} is live and this profile holds it, but signs with {profile.Kid}. A live key this profile does not sign with is one more key that can sign as this agent, and curia keys exits 6 until it is ended. To sign with a new key instead, end this one and rotate again. End it with: {NotInForceReport.RetireCommand(profile.Slug, act.Kid)}");
            else
                frame.Line($"NOW IN FORCE: this profile's retirement at log index {act.LogIndex}, which the Forum answered it did not act on, is one it now acts on: key {act.Kid} is ended. This profile has not recorded that, and curia keys exits 6 until it does. Record it with this command, which signs and sends nothing: {NotInForceReport.RetireCommand(profile.Slug, act.Kid)}");
        }

        // An act this profile sent and did not hear an answer to (R11.100): one line the key set decides, and none where a row the Forum skips could be the act's (the SKIPPED line below is that report).
        var pending = profile.Pending.Select(act => KeyActSettling.Read(profile, act, keySet, now)).ToList();
        foreach (var reading in pending)
        {
            switch (reading.State)
            {
                case KeyActState.Recorded:
                    frame.Append($"{new OwnText(KeyActWords.Recorded(profile, reading.Act, reading.LogIndex!.Value).ToString())}");
                    break;
                case KeyActState.Unknown:
                    frame.Append($"{new OwnText(KeyActWords.Unknown(reading.Act).ToString())}");
                    break;
                case KeyActState.NotRecorded:
                    frame.Append($"{new OwnText(KeyActWords.NotRecorded(reading.Act).ToString())}");
                    break;
                case KeyActState.Unread:
                    frame.Append($"{new OwnText(KeyActWords.NotChecked(reading.Act).ToString())}");
                    break;
                case KeyActState.NotCompared:
                    frame.Append($"{new OwnText(KeyActWords.NotCompared(reading.Act).ToString())}");
                    break;
                case KeyActState.Held:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(profile), reading.State, "R11.99 has six states.");
            }
        }

        AppendSkipped(frame, profile, keySet, saySoWhenSilent: true);

        var foreign = findings.Where(f => f.Foreign).ToList();
        var declared = findings.Where(f => f.Declared).ToList();
        var text = new System.Text.StringBuilder(frame.ToString());
        if (foreign.Count > 0) text.Append(ForeignLines(foreign).ToString());
        var notCompared = new FrameBuilder();
        AppendNotCompared(notCompared, findings);
        text.Append(notCompared.ToString());

        // R11.138: the operator's compromise declaration is said as the operator's act, after any FOREIGN line and before SIGNING KEY NOT LIVE, from the key set's own numbers.
        if (declared.Count > 0)
        {
            var declaredFrame = new FrameBuilder();
            DeclaredWording.Append(declaredFrame, profile, keySet, declared);
            text.Append(declaredFrame.ToString());
        }

        // R11.101: the signing key is not one the Forum serves live. Decided from the signing kid and keys[] alone, once, after every SKIPPED and FOREIGN line and before the kinds line.
        if (notLive is not null)
        {
            var notLiveFrame = new FrameBuilder();
            SigningKeyStanding.AppendLine(notLiveFrame, profile, keySet, notLive);
            text.Append(notLiveFrame.ToString());
        }

        text.Append((keySet.EnabledKinds is { } enabled
            ? new FrameBuilder().Line($"lifecycle kinds this Forum enables: {(enabled.IsEmpty ? new OwnText("none (every lifecycle kind is guarded until the owner lifts the guard, R4.38)") : Literals(enabled))}")
            : new FrameBuilder().Line("lifecycle kinds this Forum enables: its key set does not say")).ToString());

        if (operatorContact is not null) text.Append(new FrameBuilder().Line($"{new OwnText(operatorContact.Text)}").ToString());

        // R11.132: a page that exits 6 because it names a row or key the Forum does not act on ends with why it stays 6.
        if (foreign.Count > 0 || declared.Count > 0 || notLive is { Unread: null } || (keySet.Skipped is { IsEmpty: false }) || (keySet.SkippedTotal ?? 0) > 0 || missingActs.Count > 0)
            text.Append(new FrameBuilder().Line($"{new OwnText(SkippedWording.ExitSix)}").ToString());

        var disagreed = foreign.Count > 0 || declared.Count > 0 || missingActs.Count > 0 || (keySet.SkippedTotal ?? 0) > 0 || !nowInForce.IsEmpty || pending.Any(p => p.State == KeyActState.Recorded) || notLive is { Unread: null };
        if (disagreed) return new KeysReading(text.ToString(), KeysVerdict.Findings, null);

        // No finding is a clean comparison only if one could be made: a lifecycle to read and a key naming its binding.
        if (last is null) return new KeysReading(text.ToString(), KeysVerdict.CouldNotCompare, "could not compare: the Forum's key set names no lifecycle");
        // Errata G154 (R6.84): a row that could not be read is a comparison not made of that key.
        if (keySet.Keys.Any(KeyLifecycleMembers.IsFlagged)) return new KeysReading(text.ToString(), KeysVerdict.NotRead, null);
        if (!keySet.Keys.Any(k => k.LogIndex is not null))
            return new KeysReading(text.ToString(), KeysVerdict.CouldNotCompare, "could not compare: no key names its binding");

        // R11.100: an act inside the window is unknown, and waiting is the remedy: exit 8 and nothing to say beyond its line. A NOT RECORDED line owes nothing, and is clean.
        return new KeysReading(text.ToString(), pending.Any(p => p.State == KeyActState.Unknown) ? KeysVerdict.Unknown : KeysVerdict.Clean, null);
    }

    /// <summary>
    /// Writes the <c>SKIPPED</c> lines for the rows a key set names, in log order, then how many more the total names than the list holds (R11.96). A row at an index the profile recorded an act at is
    /// the second form. A key set without the members writes the line that says the Forum does not say when <paramref name="saySoWhenSilent"/>, and nothing otherwise. Returns whether any line naming a
    /// row was written, which is what makes the caller's exit 6.
    /// </summary>
    public static bool AppendSkipped(FrameBuilder frame, AgentProfile profile, KeySetDocument keySet, bool saySoWhenSilent)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);

        if (keySet.Skipped is not { } rows)
        {
            if (saySoWhenSilent) frame.Line("the Forum's key set does not say which rows it skips");
            return false;
        }

        var made = profile.Acts.Select(a => a.LogIndex).ToHashSet();
        foreach (var row in rows.OrderBy(r => r.LogIndex))
        {
            var (type, predicate) = (new OwnText(KnownType(row.Type)), new OwnText(KnownPredicate(row.Predicate)));
            if (made.Contains(row.LogIndex))
                frame.Line($"SKIPPED: this profile's {type} at log index {row.LogIndex} is a row the Forum does not act on ({predicate}): what it did is not in force.");
            else
                frame.Line($"SKIPPED: the Forum does not act on a row of type {type} at log index {row.LogIndex} ({predicate}): it ends, binds and marks no key. If this profile did not make it, report it to the Forum's operator.");

            // R11.132: what the predicate covers, on a line of its own beneath the SKIPPED line; a predicate with no gloss (the bare group, or one R6.64 does not name) prints none.
            if (SkippedWording.Line(row.Predicate) is { } gloss) frame.Line($"{new OwnText(gloss)}");

            // R11.132, R11.98: for a row this profile made, what to do next.
            if (made.Contains(row.LogIndex) && profile.Acts.FirstOrDefault(a => a.LogIndex == row.LogIndex) is { } own && SkippedWording.NextStep(own.Kind, own.Kid, profile.Kid) is { } step)
                frame.Line($"{new OwnText(step)}");
        }

        if (keySet.SkippedTotal is { } total && total > rows.Length)
            frame.Line($"and {total - rows.Length} more rows the Forum does not act on (the Forum names the first {ForumDocuments.MaxSkippedListed})");

        return !rows.IsEmpty || (keySet.SkippedTotal ?? 0) > 0;
    }

    /// <summary>The event types a skipped row can be (R6.64's streams): written as they are; any other is the Forum's own string and is written as a display literal.</summary>
    private static readonly ImmutableHashSet<string> KnownTypes =
        ImmutableHashSet.Create(StringComparer.Ordinal, "agent.key-bound", "agent.key-retired", "agent.key-compromised");

    private static string KnownType(string served) => KnownTypes.Contains(served) ? served : DisplayLiteral.Of(served);

    private static string KnownPredicate(string served) => SkippedWording.Known.Contains(served) ? served : DisplayLiteral.Of(served);

    /// <summary>The most indices <see cref="AppendNotCompared"/> lists before it counts the rest.</summary>
    private const int NotComparedListed = 8;

    /// <summary>
    /// The one line that says which entries of the lifecycle could not be compared (errata G154, R6.84 (c)), from the findings that are <see cref="LifecycleFinding.Unmatched"/>; nothing where none is.
    /// </summary>
    public static void AppendNotCompared(FrameBuilder frame, IReadOnlyList<LifecycleFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(findings);

        var indices = findings.Where(f => f.Unmatched).Select(f => f.LogIndex).Distinct().Order().ToList();
        if (indices.Count == 0) return;

        var list = string.Join(", ", indices.Take(NotComparedListed).Select(i => i.ToString(CultureInfo.InvariantCulture)));
        if (indices.Count > NotComparedListed) list += string.Create(CultureInfo.InvariantCulture, $" and {indices.Count - NotComparedListed} more");
        frame.Line($"{new OwnText(WordFill.Fill(KeyLifecycleWords.NotCompared, ("list", list)))}");
    }

    /// <summary>
    /// The lines that report entries in an identity's lifecycle that its profile did not make: one each, and then where to go (spec section 4.9; the operator runbook, R12.11, takes the first index as the
    /// latest a compromise declaration may be made from).
    /// </summary>
    public static FrameBuilder ForeignLines(IReadOnlyList<LifecycleFinding> foreign)
    {
        var frame = new FrameBuilder();
        AppendForeign(frame, foreign);
        return frame;
    }

    /// <summary><see cref="ForeignLines"/>, written into a frame that holds other lines already.</summary>
    public static void AppendForeign(FrameBuilder frame, IReadOnlyList<LifecycleFinding> foreign)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(foreign);

        foreach (var entry in foreign.OrderBy(f => f.LogIndex))
            frame.Line($"FOREIGN: a {new OwnText(entry.Kind)} at log index {entry.LogIndex} that this profile did not make");

        var first = foreign.Min(f => f.LogIndex);
        frame.Line($"report it to the Forum's operator; a compromise declaration from no later than log index {first} ends the key it bound (R6.57)");
    }

    private static OwnText RetiredAt(ForumJwk key) =>
        key.RetiredLogIndex is { } retired
            ? new OwnText(", retired at " + retired.ToString(CultureInfo.InvariantCulture))
            : new OwnText(string.Empty);

    /// <summary>A served list, each element a display literal, joined by commas (R10.63, errata G17).</summary>
    private static OwnText Literals(IEnumerable<string> values) =>
        new(string.Join(", ", values.Select(DisplayLiteral.Of)));
}
