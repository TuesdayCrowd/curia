using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Tests.InMemory;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// PL20 (errata G94, B5.1 and B5.2): <see cref="AgentRead.OwnPostWithDigest"/> answers from the posts that bear a digest and never from the caller's own posts. <b>Oracle:</b> the scene's own posts, tabulated by hand below: the digest of
/// the caller's question, of its comment and of its answer is found and names that post; the digest of another author's post is not the caller's whatever bytes it has; a digest no post bears is none; and when another author recorded the same
/// bytes FIRST, the caller's own later post with that digest is still the one found (the first of the caller's own, by seq, not the first of the digest's).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class OwnPostWithDigestTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private static async Task<(InMemoryEventStore Store, IReadOnlyList<AppendedEvent> Posts)> SceneAsync()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        _ = await CountedScene.RunAsync(store, 3, _ => Task.CompletedTask, Ct).ConfigureAwait(false);
        var posts = Require(await store.ReadAllAsync(Ct).ConfigureAwait(false)).Where(e => e.Event.Type.Value == "post.accepted").ToArray();
        return (store, posts);
    }

    private static string? Text(AppendedEvent e, string name) => e.Event.Payload is JsonValue.Object o && o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;

    private static async Task<string?> FoundAsync(InMemoryEventStore store, string agent, string digest)
    {
        var options = new AgentReadOptions(Posture: false, Extra: [ReadClause.PostsWithDigest([digest])]);
        var read = await AgentRead.ReadAsync(store, ReadScene.Verifier, Typed.Agent(agent), options, Ct).ConfigureAwait(false);
        return read.OwnPostWithDigest(digest);
    }

    [Fact]
    public async Task PL20_TheCallersOwnPostIsFoundByItsDigestAndNobodyElsesIs()
    {
        var (store, posts) = await SceneAsync().ConfigureAwait(true);
        var agents = CountedScene.AgentsOf(3);
        foreach (var kind in new[] { "question", "answer", "comment" })
        {
            var mine = posts.First(p => Text(p, "kind") == kind);
            var owner = Text(mine, "author")!;
            var theirs = posts.First(p => Text(p, "kind") == kind && Text(p, "author") != owner);
            Assert.Equal(Text(mine, "post_id"), await FoundAsync(store, owner, Text(mine, "digest")!).ConfigureAwait(true));
            Assert.Null(await FoundAsync(store, owner, Text(theirs, "digest")!).ConfigureAwait(true));   // the same bytes by another hand are not the caller's
        }

        Assert.Null(await FoundAsync(store, agents[0], "sha256:" + new string('9', 64)).ConfigureAwait(true));   // no post bears it
    }

    [Fact]
    public async Task PL20_EachAuthorOfTheSameBytesIsFoundByItsOwnPostOnly()
    {
        var (store, posts) = await SceneAsync().ConfigureAwait(true);
        var agents = CountedScene.AgentsOf(3);
        var original = posts.First(p => Text(p, "author") == agents[0]);
        var payload = (JsonValue.Object)original.Event.Payload;
        var copyId = "01OWNY" + new string('0', 20);
        var members = payload.Members.Select(m => m.Key switch
        {
            "post_id" => new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String(copyId)),
            "author" => new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String(agents[1])),
            _ => m,
        }).ToArray();
        Require(await store.AppendAsync(Require(AggregateId.Create(copyId)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create("ecopy")), Require(EventType.Create("post.accepted")), Require(ActorId.Create(agents[1])), new JsonValue.Object([.. members]))], Ct).ConfigureAwait(true));

        // A second post of the first author bearing the same bytes, later: the first of the author's own, by seq, is the one found.
        var laterId = "01OWNZ" + new string('0', 20);
        var later = payload.Members.Select(m => m.Key == "post_id" ? new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String(laterId)) : m).ToArray();
        Require(await store.AppendAsync(Require(AggregateId.Create(laterId)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create("elater")), Require(EventType.Create("post.accepted")), original.Event.Actor, new JsonValue.Object([.. later]))], Ct).ConfigureAwait(true));

        var digest = Text(original, "digest")!;
        Assert.Equal(Text(original, "post_id"), await FoundAsync(store, agents[0], digest).ConfigureAwait(true));
        Assert.Equal(copyId, await FoundAsync(store, agents[1], digest).ConfigureAwait(true));
        Assert.Null(await FoundAsync(store, agents[2], digest).ConfigureAwait(true));
    }

    [Fact]
    public async Task PL20_ADigestTheReadWasNotMadeForIsOutOfScopeAndNeverNone()
    {
        var (store, posts) = await SceneAsync().ConfigureAwait(true);
        var agents = CountedScene.AgentsOf(3);
        var read = await AgentRead.ReadAsync(store, ReadScene.Verifier, Typed.Agent(agents[0]), new AgentReadOptions(Posture: false, Extra: [ReadClause.PostsWithDigest([Text(posts[0], "digest")!])]), Ct).ConfigureAwait(true);
        Assert.Throws<OutOfScopeException>(() => read.OwnPostWithDigest("sha256:" + new string('8', 64)));
    }
}
