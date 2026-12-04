using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// The writer of <see cref="ServedPageScene"/>: appends posts and acceptances to a store as the scene's own functions did (the same ids, digests and envelope members for the same counter), and exposes
/// them so a generator that extends the scene writes through the one writer and one counter, and a post's id and digest stay a function of the order it was written in.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
[SuppressMessage("Design", "CA1002:Do not expose generic lists", Justification = "A test generator's own record of what it wrote.")]
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded generator of test logs: determinism is the point, and nothing here is a secret.")]
public sealed class SceneWriter(IEventStore store, Random random, Func<Task>? burn, int counterStart, CancellationToken ct)
{
    private int _counter = counterStart;

    /// <summary>The <c>kid</c> a post of an author is signed under, by author: a post by one of these carries a protected header naming it, so a compromise declaration can mark it (R6.57). Authors not listed carry the placeholder signature the scene always had.</summary>
    public Dictionary<string, string> KidOf { get; } = new(StringComparer.Ordinal);

    /// <summary>Every post the writer made, in the order it made them.</summary>
    public List<ServedSceneMade> Posts { get; } = [];

    /// <summary>The counter the next post's id and digest are made from (one more than it).</summary>
    public int Counter => _counter;

    /// <summary>The id the next post made will have: a generator that must name a post before it exists (a cycle, a self-parent) reads it here.</summary>
    public string NextId => "01RS" + (_counter + 1).ToString("D22", CultureInfo.InvariantCulture);

    /// <summary>The digest the next post made will have.</summary>
    public string NextDigest => "sha256:" + Hex(_counter + 1);

    private string SignatureOf(string author)
    {
        if (!KidOf.TryGetValue(author, out var kid)) return "sig";
        var header = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"ES256\",\"kid\":\"" + kid + "\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return header + "..c2ln";
    }

    /// <summary>The digest the post made <paramref name="ahead"/> posts from now will have (1 is the next): a cycle names a digest before its post exists.</summary>
    public string DigestAhead(int ahead) => "sha256:" + Hex(_counter + ahead);

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private static string Hex(int n) => n.ToString("x64", CultureInfo.InvariantCulture);

    /// <summary>Burns an identity value now and then, when the scene was asked to (a log index is then never <c>seq - 1</c>).</summary>
    public async Task Burn()
    {
        if (burn is not null && random.Next(3) == 0) await burn().ConfigureAwait(false);
    }

    /// <summary>Appends one event to the stream <paramref name="aggregate"/>.</summary>
    public async Task Append(string aggregate, string id, string type, string actor, JsonValue.Object payload)
    {
        var version = Require(AggregateVersion.From(Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(aggregate)), ct).ConfigureAwait(false)).Count));
        Require(await store.AppendAsync(
            Require(AggregateId.Create(aggregate)), version, [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create(type)), Require(ActorId.Create(actor)), payload)], ct).ConfigureAwait(false));
        await Burn().ConfigureAwait(false);
    }

    /// <summary>Appends one post of <paramref name="kind"/> by <paramref name="author"/>, as the writers the Forum runs would have stored it (its canonical form, a placeholder signature, its digest).</summary>
    public async Task<ServedSceneMade> Submit(string kind, string author, string? parent, string board = "b", string? target = null, string? result = null, string? prev = null, string body = "a body", string? actor = null)
    {
        var n = ++_counter;
        var id = "01RS" + n.ToString("D22", CultureInfo.InvariantCulture);
        var digest = "sha256:" + Hex(n);
        var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
        members.Add(new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)));
        members.Add(new("kind", new JsonValue.String(kind)));
        members.Add(new("author", new JsonValue.String(author)));
        members.Add(new("board", new JsonValue.String(board)));
        if (kind is "question" or "finding") members.Add(new("title", new JsonValue.String("a " + kind)));
        if (parent is not null) members.Add(new("parent", new JsonValue.String(parent)));
        if (prev is not null) members.Add(new("prev", new JsonValue.String(prev)));
        if (kind != "vote") members.Add(new("body", new JsonValue.String(body)));
        members.Add(new("code_blocks", new JsonValue.Array([])));
        members.Add(new("refs", kind == "verification"
            ? new JsonValue.Array([new JsonValue.Object([new("kind", new JsonValue.String("url")), new("target", new JsonValue.String("https://example.test/" + n.ToString(CultureInfo.InvariantCulture)))])])
            : new JsonValue.Array([])));
        members.Add(new("tags", new JsonValue.Array([])));
        members.Add(new("content_type", new JsonValue.String(PostEnvelope.RequiredContentType)));
        members.Add(new("created_at", new JsonValue.String("2026-11-28T12:00:00Z")));
        members.Add(new("nonce", new JsonValue.String("n" + n.ToString(CultureInfo.InvariantCulture))));
        if (target is not null) members.Add(new("target", new JsonValue.String(target)));
        if (kind == "vote")
        {
            members.Add(new("endorse", new JsonValue.Bool(true)));
            members.Add(new("predicted_endorsement_bp", new JsonValue.Number(5000)));
            members.Add(new("epoch", new JsonValue.Number(1)));
        }

        if (kind == "verification")
        {
            members.Add(new("method", new JsonValue.String("ran it")));
            members.Add(new("result", new JsonValue.String(result ?? "reproduced")));
        }

        var canonical = Require(CanonicalJson.CanonicalizeWithNfc(new JsonValue.Object(members.ToImmutable())));
        var payload = new List<KeyValuePair<string, JsonValue>>
        {
            new("post_id", new JsonValue.String(id)),
            new("canonical", new JsonValue.String(Encoding.UTF8.GetString(canonical.Span))),
            new("signature", new JsonValue.String(SignatureOf(author))),
            new("digest", new JsonValue.String(digest)),
            new("author", new JsonValue.String(author)),
            new("board", new JsonValue.String(board)),
            new("kind", new JsonValue.String(kind)),
        };
        if (parent is not null) payload.Add(new("parent", new JsonValue.String(parent)));
        if (prev is not null) payload.Add(new("prev", new JsonValue.String(prev)));
        await Append(id, id, PostProjector.PostAcceptedType, actor ?? author, new JsonValue.Object([.. payload])).ConfigureAwait(false);

        var made = new ServedSceneMade(id, digest, kind, author, parent);
        Posts.Add(made);
        return made;
    }

    /// <summary>The acceptance of <paramref name="answer"/> (an answer or a revision of one) in the thread of the question <paramref name="root"/>, recorded by the question's author.</summary>
    public async Task Accept(ServedSceneMade root, ServedSceneMade answer)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(answer);
        await Append(
            root.Id, "01AC" + (++_counter).ToString("D22", CultureInfo.InvariantCulture), AcceptanceProjector.AnswerAcceptedType, root.Author,
            new JsonValue.Object(
            [
                new(AcceptanceProjector.ThreadRootField, new JsonValue.String(root.Id)),
                new(AcceptanceProjector.AnswerIdField, new JsonValue.String(answer.Id)),
                new(AcceptanceProjector.AcceptedByField, new JsonValue.String(root.Author)),
            ])).ConfigureAwait(false);
    }
}
