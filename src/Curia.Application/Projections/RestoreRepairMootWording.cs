namespace Curia.Application.Projections;

/// <summary>
/// The sentences of the obligations a repair does not owe or cannot know to be owed (a lost subject, an act possibly in force, a key to publish first). They are kept apart from
/// <see cref="RestoreRepairWording"/>, whose spans RRW8 reads from the errata's <c>**R10.122 words.**</c> paragraph; these are the spans of <c>**R10.122 words (rev.).**</c> (errata G123), read by MOO9_MOO17,
/// each named by its field.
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
