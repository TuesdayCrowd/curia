using Curia.Canon.Json;
using static GenerateEnvelopeFixtures.JsonBuilders;

namespace GenerateEnvelopeFixtures;

/// <summary>
/// Errata G154: the log of the mark table, built with the conformance generator's own writers into a directory a test names. Leaves: the author enrolled at 7 and its key bound at 8, the post at 25,
/// the author's own later post at 26, two rotations at 27 and 28, another identity's binding at 29, the declaration key at 30 and the operator's declaration at 32 (from index 25); tree size 33.
/// The other leaves hold events nothing reads. The case supplies every leaf, so any of them can be fetched and proven.
/// </summary>
internal static partial class LifecycleCases
{
    /// <summary>Writes the scene under <paramref name="root"/> and returns the case directory.</summary>
    internal static string WriteMarkScene(string root)
    {
        var k1 = Ed("conformance-ed25519-minimal", Enumerable.Repeat((byte)0x0a, 32).ToArray());
        var k2 = Ed("conformance-ed25519-second", Enumerable.Repeat((byte)0x02, 32).ToArray());
        var k3 = Ed("conformance-ed25519-third", Enumerable.Repeat((byte)0x03, 32).ToArray());
        var other = Ed("conformance-ed25519-stranger", Enumerable.Repeat((byte)0x09, 32).ToArray());

        var log = new Log();
        void Filler() => log.Add("filler.event", OtherAgent, null, Obj(("n", Num(log.Entries.Count))));
        while (log.Entries.Count < 7) Filler();
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(Agent)), ("kid", Str(k1.Kid))));
        AddBinding(log, k1);
        while (log.Entries.Count < 25) Filler();
        var post = AddPost(log, k1, "41");
        AddPost(log, k1, "42");
        AddRotation(log, new Rot(k1, k2, Prev: 8));
        AddRotation(log, new Rot(k2, k3, Prev: 27));
        log.Add("agent.key-bound", OtherAgent, OtherAgent, Obj(("agent_id", Str(OtherAgent)), ("jwk", other.Jwk), ("kid", Str(other.Kid))));
        var logKeyIndex = PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        Filler();
        AddDeclaration(log, new Decl(ConformanceLogKeys.Declaration, [k1.Kid, k2.Kid, k3.Kid], FromIndex: 25, Prev: 28), root, "mark-scene");

        var seed = Enumerable.Repeat((byte)0x05, 32).ToArray();
        var c = new Case("mark-scene", "R6.84", "The mark table's log.", log, post, [.. Enumerable.Range(0, log.Entries.Count)], "disputed", "disputed")
        { DeclarationKeys = [new ExtraLogKey(ConformanceLogKeys.Declaration, LogKeyValidFrom, logKeyIndex)] };
        Write(root, c, seed, PublicOf(seed));
        return Path.Combine(root, c.Name);
    }

    /// <summary>A short log whose one key has the kid a test names: the author enrolled at 0 and bound at 1, the post at 2, a rotation at 3.</summary>
    internal static string WriteKidScene(string root, string kid)
    {
        var k1 = Ed(kid, Enumerable.Repeat((byte)0x0a, 32).ToArray());
        var k2 = Ed("conformance-ed25519-second", Enumerable.Repeat((byte)0x02, 32).ToArray());

        var log = EnrolledAndBound(k1);
        var post = AddPost(log, k1, "41");
        AddRotation(log, new Rot(k1, k2, Prev: 1));

        var seed = Enumerable.Repeat((byte)0x05, 32).ToArray();
        var c = new Case("kid-scene", "R6.84", "The hostile kid's log.", log, post, [.. Enumerable.Range(0, log.Entries.Count)], "verified", "verified");
        Write(root, c, seed, PublicOf(seed));
        return Path.Combine(root, c.Name);
    }

    /// <summary>
    /// The cap's log: the author enrolled at 0 and bound at 1, the post at 2, a rotation at 3, then events of a kind the fold does not know up to leaf 1027. Its lifecycle list is every leaf but the post,
    /// so a mark at 1026 puts 1,024 entries between the post and itself and a mark at 1027 puts 1,025.
    /// </summary>
    internal static string WriteCapScene(string root)
    {
        var k1 = Ed("conformance-ed25519-minimal", Enumerable.Repeat((byte)0x0a, 32).ToArray());
        var k2 = Ed("conformance-ed25519-second", Enumerable.Repeat((byte)0x02, 32).ToArray());

        var log = EnrolledAndBound(k1);
        var post = AddPost(log, k1, "41");
        AddRotation(log, new Rot(k1, k2, Prev: 1));
        while (log.Entries.Count < 1028) log.Add("agent.key-suspended", Agent, Agent, Obj(("agent_id", Str(Agent)), ("n", Num(log.Entries.Count))));

        var seed = Enumerable.Repeat((byte)0x05, 32).ToArray();
        var c = new Case("cap-scene", "R6.84", "The cap's log.", log, post, [.. Enumerable.Range(0, log.Entries.Count)], "verified", "verified");
        Write(root, c, seed, PublicOf(seed));
        return Path.Combine(root, c.Name);
    }
}
