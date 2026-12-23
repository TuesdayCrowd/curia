using Curia.Canon.Json;
using static GenerateEnvelopeFixtures.JsonBuilders;

namespace GenerateEnvelopeFixtures;

/// <summary>
/// Errata G160: the logs of the row-declaration probes, built with the conformance generator's own writers into a directory a test names. Every leaf of a scene is supplied, so any of them can be fetched
/// and proven. Also compiled into <c>Curia.Mcp.Tests</c>.
/// </summary>
internal static partial class LifecycleCases
{
    private static (Key K1, Key K2, Key K3) RowKeys() =>
    (
        Ed("conformance-ed25519-minimal", Enumerable.Repeat((byte)0x0a, 32).ToArray()),
        Ed("conformance-ed25519-second", Enumerable.Repeat((byte)0x02, 32).ToArray()),
        Ed("conformance-ed25519-third", Enumerable.Repeat((byte)0x03, 32).ToArray())
    );

    private static string WriteRowScene(string root, string name, Log log, int post, int declarationKeyIndex)
    {
        var seed = Enumerable.Repeat((byte)0x05, 32).ToArray();
        var c = new Case(name, "R6.86", "A row-declaration scene.", log, post, [.. Enumerable.Range(0, log.Entries.Count)], "verified", "verified")
        { DeclarationKeys = [new ExtraLogKey(ConformanceLogKeys.Declaration, LogKeyValidFrom, declarationKeyIndex)] };
        Write(root, c, seed, PublicOf(seed));
        return Path.Combine(root, c.Name);
    }

    /// <summary>0 enrolled, 1 binding k1, 2 the rotation k1 to k2, 3 the declaration key, 4 the declaration of k2 from 2, 5 the post under k2, 6 a filler; size 7.</summary>
    internal static string WriteDeclaredBeforeScene(string root)
    {
        var (k1, k2, _) = RowKeys();
        var log = EnrolledAndBound(k1);
        AddRotation(log, new Rot(k1, k2, Prev: 1));
        var logKeyIndex = PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        AddDeclaration(log, new Decl(ConformanceLogKeys.Declaration, [k2.Kid], FromIndex: 2, Prev: 2), root, "row-before");
        var post = AddPost(log, k2, "61");
        log.Add("filler.event", OtherAgent, null, Obj(("n", Num(log.Entries.Count))));
        return WriteRowScene(root, "row-before", log, post, logKeyIndex);
    }

    /// <summary>0 enrolled, 1 binding k1, 2 the rotation k1 to k2, 3 the post under k1, 4 the declaration key, 5 the declaration of k2 alone; size 6.</summary>
    internal static string WriteOtherKeyScene(string root)
    {
        var (k1, k2, _) = RowKeys();
        var log = EnrolledAndBound(k1);
        AddRotation(log, new Rot(k1, k2, Prev: 1));
        var post = AddPost(log, k1, "62");
        var logKeyIndex = PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        AddDeclaration(log, new Decl(ConformanceLogKeys.Declaration, [k2.Kid], FromIndex: 2, Prev: 2), root, "row-other-key");
        return WriteRowScene(root, "row-other-key", log, post, logKeyIndex);
    }

    /// <summary>0 enrolled, 1 binding k1, 2 the post, 3 the rotation k1 to k2, 4 the declaration key, 5 a filler, 6 the declaration of [k1, k2] from <paramref name="fromIndex"/>; size 7.</summary>
    internal static string WriteDeclaredLaterScene(string root, long fromIndex)
    {
        var (k1, k2, _) = RowKeys();
        var name = "row-later-" + fromIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var log = EnrolledAndBound(k1);
        var post = AddPost(log, k1, "63");
        AddRotation(log, new Rot(k1, k2, Prev: 1));
        var logKeyIndex = PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        log.Add("filler.event", OtherAgent, null, Obj(("n", Num(log.Entries.Count))));
        AddDeclaration(log, new Decl(ConformanceLogKeys.Declaration, [k1.Kid, k2.Kid], FromIndex: fromIndex, Prev: 3), root, name);
        return WriteRowScene(root, name, log, post, logKeyIndex);
    }

    /// <summary>0 enrolled, 1 binding k1, 2 the rotation k1 to k3, 3 the rotation k1 to k2 (both name 1 as the entry before), 4 another identity's binding, 5 the post under k2; size 6.</summary>
    internal static string WriteForkScene(string root)
    {
        var (k1, k2, k3) = RowKeys();
        var other = Ed("conformance-ed25519-stranger", Enumerable.Repeat((byte)0x09, 32).ToArray());
        var log = EnrolledAndBound(k1);
        AddRotation(log, new Rot(k1, k3, Prev: 1));
        AddRotation(log, new Rot(k1, k2, Prev: 1));
        log.Add("agent.key-bound", OtherAgent, OtherAgent, Obj(("agent_id", Str(OtherAgent)), ("jwk", other.Jwk), ("kid", Str(other.Kid))));
        var post = AddPost(log, k2, "64");
        return WriteRowScene(root, "row-fork", log, post, 0);
    }
}
