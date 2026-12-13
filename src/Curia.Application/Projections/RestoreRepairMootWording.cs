namespace Curia.Application.Projections;

/// <summary>
/// The sentences of the obligations a repair does not owe or cannot know to be owed (a lost subject, an act possibly in force, a key to publish first). They are kept apart from
/// <see cref="RestoreRepairWording"/> until the errata's <c>**R10.122 words (rev.).**</c> paragraph publishes them as spans (<c>*Moot:*</c>, <c>*Moot done:*</c>, <c>*Not in force:*</c>,
/// <c>*Key to publish:*</c>, <c>*Log key:*</c>, <c>*Subject present:*</c>), when RRW8's fence takes them in; until then no probe reads them from the errata.
/// </summary>
public static class RestoreRepairMootWording
{
    public const string Moot = "moot: the {0} it names is not in the repaired log, so nothing is owed for it; its decision is kept in obligations.json";

    public const string MootDone = "done: moot, the repaired log holds no such subject and nothing is owed";

    public const string SubjectPresent = "the subject is in the repaired log: re-issue it";

    public const string NotInForce = "may have been in force: a lost row could have held it; check the source's lifecycle-audit for this index";

    public const string KeyToPublish = "publish this key again before the acts that wait on it: a key published after an act does not put the act in force";

    public const string LogKey = "the repaired log does not publish the announced log key: sign-head publishes it, then signs a head";
}
