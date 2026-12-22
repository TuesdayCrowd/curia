using System.Collections.Immutable;
using System.Reflection;
using Curia.Client;
using Curia.Domain.Serving;

namespace Curia.Client.Tests;

/// <summary>
/// Every string member of a passage (its post, the post's provenance and the signature verdict: a <c>string</c> or an <c>ImmutableArray&lt;string&gt;</c> with a setter), found by reflection, each with a setter that returns the passage with that one member set
/// (errata G149, IND3b): so a member added later is a column of the stub probes without anyone remembering to add it, or a reasoned exemption that a probe names.
/// </summary>
internal static class PassageMembers
{
    internal sealed record Member(string Path, Func<Passage, string, Passage> Set);

    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static T Copy<T>(T value) where T : class => (T)Clone.Invoke(value, null)!;

    private static IEnumerable<PropertyInfo> StringMembers(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is not null && (p.PropertyType == typeof(string) || p.PropertyType == typeof(ImmutableArray<string>)));

    private static void Put(PropertyInfo member, object target, string value) =>
        member.SetValue(target, member.PropertyType == typeof(string) ? value : ImmutableArray.Create(value));

    internal static IReadOnlyList<Member> All()
    {
        var members = new List<Member>();
        foreach (var m in StringMembers(typeof(ProvenancePost)))
            members.Add(new Member("Post." + m.Name, (p, v) => { var post = Copy(p.Post); Put(m, post, v); return p with { Post = post }; }));
        foreach (var m in StringMembers(typeof(Provenance)))
            members.Add(new Member("Post.Provenance." + m.Name, (p, v) =>
            {
                var provenance = Copy(p.Post.Provenance);
                Put(m, provenance, v);
                return p with { Post = p.Post with { Provenance = provenance } };
            }));
        foreach (var m in StringMembers(typeof(SignatureVerdict)))
            members.Add(new Member("Verdict." + m.Name, (p, v) => { var verdict = Copy(p.Verdict); Put(m, verdict, v); return p with { Verdict = verdict }; }));
        return members;
    }
}
