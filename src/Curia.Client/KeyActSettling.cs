namespace Curia.Client;

/// <summary>What the Forum's key set says of a rotation or a retirement this profile sent and did not hear an answer to (errata G74, R11.99 (settling), R11.100).</summary>
public enum KeyActState
{
    /// <summary>The key set binds the kept kid with the kept key's public half (a rotation) or shows the kid retired (a retirement).</summary>
    Recorded,

    /// <summary>The key set does not show the act, and a row that could hold it has a member this client could not read (errata G154, R11.99 (settling) (add.)): nothing is removed or released.</summary>
    Unread,

    /// <summary>The key set shows neither, and the window since the act was sent has not passed.</summary>
    Unknown,

    /// <summary>The window has passed and the key set names no key's binding, or no lifecycle while it names the rows it skips (errata G154, R11.99 (settling) (add.)): an omitted row would not be seen, so nothing is removed or released.</summary>
    NotCompared,

    /// <summary>The window has passed and a row the Forum skips could be the act's: the act cannot be told from a stranger's.</summary>
    Held,

    /// <summary>The window has passed, the key set shows neither, and no skipped row could be the act's.</summary>
    NotRecorded,
}

/// <summary>A pending act and what the key set says of it; <paramref name="LogIndex"/> is the index the key set names, for a recorded act.</summary>
public readonly record struct KeyActReading(PendingKeyAct Act, KeyActState State, long? LogIndex);

/// <summary>
/// The decision R11.99 (settling) makes about an act made and not known, in one place: <c>curia rotate</c>, <c>curia retire</c> (which then act on it), <c>curia keys</c> and <c>curia_keys</c> (which only say it) and
/// <see cref="LifecycleWatch.Compare"/> all read it here. The kept key's public half is compared with the key set's own members, the kid alone never deciding (a kid could be a stranger's).
/// </summary>
public static class KeyActSettling
{
    /// <summary>R11.99 (settling): the time after which an act the key set does not show is not recorded. A margin over a measurement and not a bound (G74 non-property (d)); an act is inside it for strictly less than this.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private const string BoundType = "agent.key-bound";
    private const string RetiredType = "agent.key-retired";

    /// <summary>
    /// The log index at which the key set shows the act as recorded, or null when it does not: a rotation where the key set binds the kept kid with <c>kty</c>, <c>crv</c>, <c>x</c> and <c>y</c> equal to the kept key's own
    /// members (a pending rotation whose key could not be read is never recorded), a retirement where the key set shows the kid retired.
    /// </summary>
    public static long? RecordedAt(PendingKeyAct act, KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(act);
        ArgumentNullException.ThrowIfNull(keySet);

        // Errata G154 (R11.99 (settling) (add.)): an index is taken only from a member this client could read.
        var rows = keySet.Keys.Select(KeyLifecycleMembers.WithReadableIndices);

        if (act.Kind == LifecycleAct.Retirement)
            return rows.FirstOrDefault(k => string.Equals(k.Kid, act.Kid, StringComparison.Ordinal) && k.RetiredLogIndex is not null)?.RetiredLogIndex;

        return act.Kept is { } kept
            ? rows.FirstOrDefault(k => k.LogIndex is not null && string.Equals(k.Kid, act.Kid, StringComparison.Ordinal) && Holds(k, kept))?.LogIndex
            : null;
    }

    /// <summary>Whether the key set's <paramref name="key"/> has <c>kty</c>, <c>crv</c>, <c>x</c> and <c>y</c> equal to <paramref name="kept"/>'s: the public half compared, never the kid alone.</summary>
    internal static bool Holds(ForumJwk key, KeptKeyHalf kept) =>
        string.Equals(key.Kty, kept.Kty, StringComparison.Ordinal)
        && string.Equals(key.Crv, kept.Crv, StringComparison.Ordinal)
        && string.Equals(key.X, kept.X, StringComparison.Ordinal)
        && string.Equals(key.Y, kept.Y, StringComparison.Ordinal);

    /// <summary>
    /// The row whose unreadable member leaves <paramref name="act"/> undecided, or null (errata G154, R6.84 (c)). A rotation: a row of the kept key's own, else any row of the key set, since the act's own row may be
    /// absent or served under another name. A retirement: a row of the retiring key's own; else, where an entry of the lifecycle could not be compared, the first row with an unreadable index.
    /// </summary>
    public static ForumJwk? UnreadRow(AgentProfile profile, PendingKeyAct act, KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(act);
        ArgumentNullException.ThrowIfNull(keySet);

        var own = SigningKeyStanding.OwnRows(profile, keySet, act.Kid).FirstOrDefault(KeyLifecycleMembers.IsFlagged);
        if (act.Kind == LifecycleAct.Rotation) return own ?? keySet.Keys.FirstOrDefault(KeyLifecycleMembers.IsFlagged);

        return own ?? (LifecycleWatch.Compare(profile, keySet).Any(f => f.Unmatched) ? keySet.Keys.FirstOrDefault(KeyLifecycleMembers.HasUnreadableIndex) : null);
    }

    /// <summary>
    /// What the key set says of <paramref name="act"/> at <paramref name="now"/>, decided in this order: recorded; unread; inside the window (<c>now - sent_at</c> strictly less than <see cref="Window"/>); not compared; held; not recorded.
    /// </summary>
    public static KeyActReading Read(AgentProfile profile, PendingKeyAct act, KeySetDocument keySet, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(act);
        ArgumentNullException.ThrowIfNull(keySet);

        if (RecordedAt(act, keySet) is { } index) return new KeyActReading(act, KeyActState.Recorded, index);
        if (UnreadRow(profile, act, keySet) is not null) return new KeyActReading(act, KeyActState.Unread, null);
        if (now - act.SentAt < Window) return new KeyActReading(act, KeyActState.Unknown, null);
        if (ComparesNothing(keySet)) return new KeyActReading(act, KeyActState.NotCompared, null);
        return new KeyActReading(act, CouldBeSkipped(profile, act, keySet) ? KeyActState.Held : KeyActState.NotRecorded, null);
    }

    /// <summary>
    /// Whether <see cref="LifecycleWatch.Compare"/> has nothing to compare over this key set, so that its silence does not show that the act's row was not left out: no row states a log index this client can read, or
    /// the key set names the rows it skips and no lifecycle. A key set with neither list is an older Forum's, and is held (<see cref="CouldBeSkipped"/>).
    /// </summary>
    private static bool ComparesNothing(KeySetDocument keySet) =>
        !keySet.Keys.Any(k => KeyLifecycleMembers.WithReadableIndices(k).LogIndex is not null)
        || (keySet.Skipped is not null && keySet.Lifecycle is not { IsEmpty: false });

    /// <summary>
    /// Whether a row the key set says the Forum skips could be this act's: a skipped row of the act's kind (<c>agent.key-bound</c> for a rotation, <c>agent.key-retired</c> for a retirement) at an index the profile
    /// recorded no act at; or a total larger than the rows listed when none listed is of the kind (the list is capped, so the rows past it are unseen); or a key set that does not say which rows it skips (the Forum's log would not fold). A key set with no skipped list is held whatever else it says: an absent list is not a list of none, and R4.41 has a deciding Forum publish
    /// it, empty when nothing is skipped.
    /// </summary>
    private static bool CouldBeSkipped(AgentProfile profile, PendingKeyAct act, KeySetDocument keySet)
    {
        if (keySet.Skipped is not { } rows) return true;

        var type = act.Kind == LifecycleAct.Rotation ? BoundType : RetiredType;
        var made = profile.Acts.Select(a => a.LogIndex).ToHashSet();
        if (rows.Any(r => string.Equals(r.Type, type, StringComparison.Ordinal) && !made.Contains(r.LogIndex))) return true;

        return keySet.SkippedTotal is { } total && total > rows.Length && !rows.Any(r => string.Equals(r.Type, type, StringComparison.Ordinal));
    }
}
