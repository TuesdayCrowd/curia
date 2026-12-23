using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>A key this profile holds that the key set serves live with the held key's own public half: its kid and the log index the key set binds it at.</summary>
public sealed record HeldLiveKey(string Kid, long? LogIndex);

/// <summary>
/// Whether the key a profile signs with is one the Forum serves live, and what to say when it is not (errata G75, R11.101): decided from the profile's signing kid and the key set's <c>keys[]</c> alone, so the
/// line is printed whether or not any SKIPPED, MISSING, FOREIGN or NOW IN FORCE line is. <c>curia keys</c>, <c>curia_keys</c> and the footnote after a refused token read it here, from one definition. Every value the
/// Forum served or the profile holds is written as a display literal, and the command only where each value is a shell word (R10.65). A key set that could not be read has no standing: the caller does not call this.
/// </summary>
public static class SigningKeyStanding
{
    private const string Active = "active";

    /// <summary>R11.101 words, the description's added sentence: <c>curia_keys</c>'s description carries it, after R11.100's.</summary>
    public const string KeysDescriptionSentence = "A SIGNING KEY NOT LIVE line says the key this host signs with is not one the Forum serves live; curia use-key (never this tool) makes the host sign with a held key the Forum does serve, and this report writes nothing.";

    /// <summary>
    /// Null when the key set serves the profile's signing kid <c>active</c> (the key is live); otherwise what the key set says of it: null status inside the result means the key set does not list the kid, and
    /// otherwise the status it lists the kid with (the first entry for the kid in the key set's order).
    /// </summary>
    public static NotLive? Read(AgentProfile profile, KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);

        // Errata G154 (R6.84): a row of the signing key that could not be read says nothing either way, whatever its status reads.
        if (OwnRows(profile, keySet, profile.Kid).FirstOrDefault(KeyLifecycleMembers.IsFlagged) is { } unread)
            return new NotLive(null, unread);

        var listed = Sorted(keySet).Where(k => string.Equals(k.Kid, profile.Kid, StringComparison.Ordinal)).ToList();
        return listed.Any(k => string.Equals(k.Status, Active, StringComparison.Ordinal))
            ? null
            : new NotLive(listed.Count == 0 ? null : listed[0].Status ?? "none");
    }

    /// <summary>The key set's keys in the order <c>curia keys</c> lists them: log index, then kid.</summary>
    public static IEnumerable<ForumJwk> Sorted(KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(keySet);
        return keySet.Keys.OrderBy(k => KeyLifecycleMembers.WithReadableIndices(k).LogIndex ?? long.MaxValue).ThenBy(k => k.Kid, StringComparer.Ordinal);
    }

    /// <summary>
    /// Every row of the key set, in its order, that is the key <paramref name="kid"/> names: it carries that kid, or the <c>kty</c>, <c>crv</c>, <c>x</c> and <c>y</c> of a row that does, or those of a held key of that kid.
    /// A row under another name with the same key is that key's own row.
    /// </summary>
    public static ImmutableArray<ForumJwk> OwnRows(AgentProfile profile, KeySetDocument keySet, string kid)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);
        ArgumentNullException.ThrowIfNull(kid);

        var named = keySet.Keys.Where(k => string.Equals(k.Kid, kid, StringComparison.Ordinal)).ToList();
        var halves = profile.Retained.Where(h => h.Half is not null && string.Equals(h.Kid, kid, StringComparison.Ordinal)).Select(h => h.Half!).ToList();

        return
        [
            .. keySet.Keys.Where(k => string.Equals(k.Kid, kid, StringComparison.Ordinal)
                || (k.X is not null && named.Any(n => string.Equals(n.Kty, k.Kty, StringComparison.Ordinal) && string.Equals(n.Crv, k.Crv, StringComparison.Ordinal)
                    && string.Equals(n.X, k.X, StringComparison.Ordinal) && string.Equals(n.Y, k.Y, StringComparison.Ordinal)))
                || halves.Any(half => KeyActSettling.Holds(k, half))),
        ];
    }

    /// <summary>The kids of the held keys, other than the signing key, that have a row of their own this client could not read, in the profile's order. A held key whose public half could not be read is matched by its kid.</summary>
    public static ImmutableArray<string> HeldUnread(AgentProfile profile, KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);

        return
        [
            .. profile.Retained
                .Where(h => !string.Equals(h.Kid, profile.Kid, StringComparison.Ordinal) && OwnRows(profile, keySet, h.Kid).Any(KeyLifecycleMembers.IsFlagged))
                .Select(h => h.Kid),
        ];
    }

    /// <summary>After <c>use-key</c>: the held keys whose rows could not be read, named, or null where there is none (errata G154).</summary>
    public static OwnText? HeldUnreadSentence(AgentProfile profile, KeySetDocument keySet)
    {
        var held = HeldUnread(profile, keySet);
        return held.IsEmpty
            ? null
            : new OwnText(WordFill.Fill(KeyLifecycleWords.HeldUnreadAdopted, ("list", string.Join(", ", held.Select(k => ServedValue.Kid(k).Text)))));
    }

    /// <summary>
    /// The keys this profile holds that the key set serves <c>active</c> with the held key's <c>kty</c>, <c>crv</c>, <c>x</c> and <c>y</c> (a kid alone could be a stranger's), in the key set's order. A held key
    /// whose public half could not be read (<see cref="RetainedKey.Half"/> is null) is not named.
    /// </summary>
    public static ImmutableArray<HeldLiveKey> HeldLive(AgentProfile profile, KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);

        return
        [
            .. Sorted(keySet)
                .Where(k => string.Equals(k.Status, Active, StringComparison.Ordinal)
                    && profile.Retained.Any(h => h.Half is { } half && string.Equals(h.Kid, k.Kid, StringComparison.Ordinal) && KeyActSettling.Holds(k, half))
                    && !OwnRows(profile, keySet, k.Kid).Any(KeyLifecycleMembers.IsFlagged))
                .Select(k => new HeldLiveKey(k.Kid, k.LogIndex)),
        ];
    }

    /// <summary>
    /// The command that makes the profile sign with <paramref name="kid"/> (errata G75, R11.101 words): the agent and the key each go in only as a shell word that does not begin with a quotation mark (R10.65,
    /// R10.66), and a value that is not one leaves the command unprinted, with the line saying where the values are instead.
    /// </summary>
    public static OwnText UseKeyCommand(string slug, string kid)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentNullException.ThrowIfNull(kid);

        return TryName(slug, out var agent) && TryName(kid, out var key)
            ? new OwnText(new FrameBuilder().Append($"curia use-key --agent {agent} --kid {key}").ToString())
            : new OwnText(new FrameBuilder().Append($"curia use-key and the agent and key named above ({new OwnText(PrintedCommand.Withheld)})").ToString());
    }

    /// <summary>
    /// The held key bound last (errata G75, R11.101): the greatest log index, a key the key set gives no index counting as older than any that has one, and a tie (a malformed key set) going to the greater kid by ordinal
    /// comparison so the choice is total. Not the last of <see cref="Sorted"/>, which places a key with no index last, and not the first of the list.
    /// </summary>
    public static HeldLiveKey Newest(ImmutableArray<HeldLiveKey> held)
    {
        if (held.IsDefaultOrEmpty) throw new ArgumentException("no held key to choose from", nameof(held));

        var newest = held[0];
        foreach (var key in held.Skip(1))
        {
            var order = Nullable.Compare(key.LogIndex, newest.LogIndex);
            if (order > 0 || (order == 0 && string.CompareOrdinal(key.Kid, newest.Kid) > 0)) newest = key;
        }

        return newest;
    }

    /// <summary>
    /// The held keys other than <paramref name="adoptedKid"/>, in the key set's order, and the sentence <c>use-key</c> prints after its result when there are any (errata G75, R11.101 words): each kid a display literal,
    /// the agent a shell word, and <c>&lt;that kid&gt;</c> left for the owner to fill. Null when no other held key is live.
    /// </summary>
    public static OwnText? OthersSentence(AgentProfile profile, KeySetDocument keySet, string adoptedKid)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);
        ArgumentNullException.ThrowIfNull(adoptedKid);

        var others = HeldLive(profile, keySet).Where(k => !string.Equals(k.Kid, adoptedKid, StringComparison.Ordinal)).ToList();
        if (others.Count == 0) return null;

        var list = new OwnText(string.Join(", ", others.Select(k => ServedValue.Kid(k.Kid).Text)));
        var command = TryName(profile.Slug, out var agent)
            ? new OwnText(new FrameBuilder().Append($"curia retire --agent {agent} --kid <that kid>").ToString())
            : new OwnText(new FrameBuilder().Append($"curia retire and the agent named above ({new OwnText(PrintedCommand.Withheld)})").ToString());
        return new OwnText(new FrameBuilder().Append($"This profile also holds {list}, which the Forum still serves live; each can sign as this agent until it is ended. To end one you do not want, once a token works: {command}.").ToString());
    }

    /// <summary>
    /// The sentence <c>use-key</c> prints after its result when the key set lists a row of this agent's stream the Forum does not act on (errata G77, R11.105 words): why <c>curia keys</c> still exits 6. Null when the key
    /// set lists none, and when it does not say (a key set with no skipped list is silence, not "none"). It holds no served value.
    /// </summary>
    public static OwnText? SkippedSentence(KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(keySet);
        return keySet.Skipped is { IsDefaultOrEmpty: false } ? new OwnText(KeyActWords.UseKeySkippedSentence) : null;
    }

    /// <summary>
    /// The line R11.101 says, in its held form or its no-held form, written once into <paramref name="frame"/>; for a signing key whose row could not be read (errata G154), the line that says so,
    /// in its form after a refused token where <paramref name="afterRefusal"/>.
    /// </summary>
    public static void AppendLine(FrameBuilder frame, AgentProfile profile, KeySetDocument keySet, NotLive notLive, bool afterRefusal = false)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);
        ArgumentNullException.ThrowIfNull(notLive);

        if (notLive.Unread is { } unreadRow)
        {
            frame.Line($"{KeyLifecycleWords.Fill(afterRefusal ? KeyLifecycleWords.RefusedTokenNotRead : KeyLifecycleWords.SigningKeyNotRead, unreadRow.Kid, unreadRow)}");
            return;
        }

        var standing = new OwnText(notLive.Status is null ? "does not list" : "lists as " + DisplayLiteral.Of(notLive.Status));
        var heldKeys = HeldLive(profile, keySet);
        var heldUnread = HeldUnread(profile, keySet);
        if (heldKeys.IsEmpty && !heldUnread.IsEmpty)
        {
            var unread = string.Join(", ", heldUnread.Select(k => ServedValue.Kid(k).Text));
            frame.Line($"{new OwnText(WordFill.Fill(KeyLifecycleWords.HeldUnread, ("kid", ServedValue.Kid(profile.Kid).Text), ("standing", standing.Text), ("n", heldUnread.Length.ToString(CultureInfo.InvariantCulture)), ("list", unread), ("agent id", DisplayLiteral.Of(profile.AgentId))))}");
            return;
        }

        if (heldKeys.IsEmpty)
        {
            frame.Line($"SIGNING KEY NOT LIVE: this profile signs with key {ServedValue.Kid(profile.Kid)}, which the Forum's key set {standing}, and the Forum serves no key this profile holds. There is nothing in this profile to sign with: do not enrol again and do not retry. Report to the Forum's operator that agent {profile.AgentId} cannot get a token.");
            return;
        }

        var list = new OwnText(string.Join(", ", heldKeys.Select(k => string.Create(CultureInfo.InvariantCulture, $"{ServedValue.Kid(k.Kid).Text} (bound at log index {k.LogIndex})"))));
        var command = UseKeyCommand(profile.Slug, Newest(heldKeys).Kid);
        frame.Line($"SIGNING KEY NOT LIVE: this profile signs with key {ServedValue.Kid(profile.Kid)}, which the Forum's key set {standing}. The Forum refuses a token for a key it does not serve live, so every command that needs one fails with invalid_client until this profile signs with a key it does serve. The Forum does serve {heldKeys.Length} key(s) this profile also holds, with the same public key: {list}. This check signed and sent nothing. To sign with the newest of them, the one bound last (the highest log index): {command}. That command reads the key set, signs and sends nothing, makes no new key and no new act, changes only this profile's own files, and leaves every other key live; its own result says how to end one you do not want.");
    }

    /// <summary>The rotation <c>NOW IN FORCE</c> line while the signing key is not live (errata G75, R11.96 (add.) (rev.)): no remedy that needs a token, and no key said to be the one the profile signs with.</summary>
    public static void AppendRotationNowInForce(FrameBuilder frame, long index, string newKid)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(newKid);

        frame.Line($"NOW IN FORCE: this profile's rotation at log index {index}, which the Forum answered it did not act on, is one it now acts on: key {ServedValue.Kid(newKid)} is live and this profile holds it. A live key this profile does not sign with is one more key that can sign as this agent, and curia keys exits 6 until it is ended. This profile's signing key is not live, so no command that needs a token can run, and this key cannot be ended until one can; see SIGNING KEY NOT LIVE below, and a profile that signs with this key has nothing to end.");
    }

    private static bool TryName(string value, [NotNullWhen(true)] out ShellWord? word)
    {
        word = null;
        return !value.StartsWith('"') && ShellWord.TryOf(value, out word);
    }
}

/// <summary>
/// What the key set says of a signing kid it does not serve <c>active</c>: <paramref name="Status"/> is null when it lists no such kid, and otherwise the status it lists (a display literal when written).
/// <paramref name="Unread"/> is a row of the signing key this client could not read (errata G154): then nothing is claimed about the key, live or not.
/// </summary>
public sealed record NotLive(string? Status, ForumJwk? Unread = null);
