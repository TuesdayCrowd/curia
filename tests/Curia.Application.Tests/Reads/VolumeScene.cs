using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.InMemory;
using Curia.Application.Tests.OperatorActs;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Credentials;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// The log generator of the moderation-volume probes (errata G94, amendment 3, PL22 to PL27): a few enrolled agents and posts whose text, board, digest and moderation the test chooses, so that a request's candidates are
/// withheld, restored or unhonoured posts on purpose (the probe whose subjects are never candidates is vacuous), and a stated number of records on posts that no request names. Posts are appended as the Forum stores them
/// (the canonical envelope and the digest the test states, so twins are made by naming one digest twice); the moderation records are the writers' own (signed, in the post's own stream). Public so that the Postgres tests run
/// the same scenes over the real adapter.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies; takes only public port types.")]
public sealed class VolumeScene
{
    private readonly IEventStore _store;
    private readonly CancellationToken _ct;
    private int _n;
    private readonly List<SubmitSceneMade> _made = [];

    private VolumeScene(IEventStore store, IReadOnlyList<string> agents, CancellationToken ct)
    {
        _store = store;
        Agents = agents;
        _ct = ct;
    }

    /// <summary>The enrolled agents, in order: the author, a second author, the reader, an author whose every post is withheld.</summary>
    public IReadOnlyList<string> Agents { get; }

    /// <summary>The vector index the cost probe searches, made once so that records added later are no neighbour of any request.</summary>
    public IVectorIndex? VectorIndex { get; set; }

    /// <summary>Whether <see cref="VectorIndex"/> holds the scene's posts.</summary>
    public bool VectorIndexed { get; set; }

    /// <summary>Every post the scene stored, in order.</summary>
    public IReadOnlyList<SubmitSceneMade> Made => _made;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    /// <summary>Enrols four agents (all but the reader attested) in <paramref name="store"/>.</summary>
    public static async Task<VolumeScene> CreateAsync(IEventStore store, int seed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);

        var agents = Enumerable.Range(0, 4).Select(i => $"https://agents.example/v{seed}/a{i}").ToArray();
        var clock = TimeProvider.System;
        for (var i = 0; i < agents.Length; i++)
        {
            Require(await new EnrollAgent(store, TestVerifier.Es256, clock).RecordAsync(Typed.Agent(agents[i]), TestKeys.Es256($"v{seed}-k{i}"), ct).ConfigureAwait(false));
            if (i != 2)
                Require(await SignedActWriters.Attest(store, clock).RecordAsync(AgentId.Parse(agents[i]), Require(OwnerId.Create($"owner:v{seed}-{i}")), verified: true, OwnerVerificationMethod.Manual, "reviewed", Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
        }

        return new VolumeScene(store, agents, ct);
    }

    /// <summary>
    /// A post: <paramref name="kind"/> (a question by default) by <paramref name="author"/> (index into <see cref="Agents"/>) on <paramref name="board"/>, with <paramref name="title"/> and <paramref name="body"/>. A twin is made by naming
    /// the <paramref name="digest"/> of an earlier post (the same canonical text, so the same bytes: the caller states both).
    /// </summary>
    public async Task<SubmitSceneMade> PostAsync(string board, string title, string body, int author = 0, string kind = "question", string? parent = null, string? digest = null, string? canonicalOf = null)
    {
        var n = ++_n;
        var id = "01VS" + n.ToString("D22", CultureInfo.InvariantCulture);
        var by = Agents[author];
        var twin = canonicalOf is null ? null : _made.First(m => m.Digest == canonicalOf);
        var canonicalText = twin?.Canonical;
        if (canonicalText is null)
        {
            var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
            members.Add(new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)));
            members.Add(new("kind", new JsonValue.String(kind)));
            members.Add(new("author", new JsonValue.String(by)));
            members.Add(new("board", new JsonValue.String(board)));
            if (kind == "question") members.Add(new("title", new JsonValue.String(title)));
            if (parent is not null) members.Add(new("parent", new JsonValue.String(parent)));
            members.Add(new("body", new JsonValue.String(body)));
            members.Add(new("code_blocks", new JsonValue.Array([])));
            members.Add(new("refs", new JsonValue.Array([])));
            members.Add(new("tags", new JsonValue.Array([])));
            members.Add(new("content_type", new JsonValue.String(PostEnvelope.RequiredContentType)));
            members.Add(new("created_at", new JsonValue.String("2026-11-27T12:00:00Z")));
            members.Add(new("nonce", new JsonValue.String("n" + n.ToString(CultureInfo.InvariantCulture))));
            canonicalText = System.Text.Encoding.UTF8.GetString(Require(CanonicalJson.CanonicalizeWithNfc(new JsonValue.Object(members.ToImmutable()))).Span);
        }

        var theDigest = digest ?? twin?.Digest ?? "sha256:" + n.ToString("x64", CultureInfo.InvariantCulture);
        var payload = new List<KeyValuePair<string, JsonValue>>
        {
            new("post_id", new JsonValue.String(id)),
            new("canonical", new JsonValue.String(canonicalText)),
            new("signature", new JsonValue.String("sig")),
            new("digest", new JsonValue.String(theDigest)),
            new("author", new JsonValue.String(by)),
            new("board", new JsonValue.String(board)),
            new("kind", new JsonValue.String(kind)),
        };
        if (parent is not null) payload.Add(new("parent", new JsonValue.String(parent)));
        Require(await _store.AppendAsync(Require(AggregateId.Create(id)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create(PostProjector.PostAcceptedType)), Require(ActorId.Create(by)), new JsonValue.Object([.. payload]))], _ct).ConfigureAwait(false));

        var made = new SubmitSceneMade(id, theDigest, kind, by, board, parent, null, null, canonicalText, body);
        _made.Add(made);
        return made;
    }

    /// <summary>One signed moderation record on <paramref name="postId"/> by the human operator through the writer the Forum runs; false when the writer refuses it.</summary>
    public Task<bool> ModerateAsync(string postId, bool withhold) => CountedScene.ModerateAsync(_store, postId, withhold, _ct);

    /// <summary>An acceptance row in <paramref name="questionId"/>'s stream: <paramref name="answerId"/> accepted as its answer (errata G94, fourth part: a resolved question is not in the inbox's set).</summary>
    public async Task AcceptAsync(string questionId, string answerId, string by)
    {
        var version = Require(AggregateVersion.From(Require(await _store.ReadByAggregateAsync(Require(AggregateId.Create(questionId)), _ct).ConfigureAwait(false)).Count));
        Require(await _store.AppendAsync(Require(AggregateId.Create(questionId)), version,
            [new DomainEvent(Require(EventId.Create("01AC" + (++_n).ToString("D22", CultureInfo.InvariantCulture))), Require(EventType.Create(AcceptanceProjector.AnswerAcceptedType)), Require(ActorId.Create(by)),
                new JsonValue.Object([
                    new(AcceptanceProjector.ThreadRootField, new JsonValue.String(questionId)),
                    new(AcceptanceProjector.AnswerIdField, new JsonValue.String(answerId)),
                    new(AcceptanceProjector.AcceptedByField, new JsonValue.String(by)),
                ]))], _ct).ConfigureAwait(false));
    }

    /// <summary>
    /// A record in <paramref name="postId"/>'s stream that no honoured act is: a moderation row with no statement and no authorization (what a holder of INSERT could write). The post stays served and the row is named.
    /// </summary>
    public async Task AppendUnhonouredRecordAsync(string postId)
    {
        var version = Require(AggregateVersion.From(Require(await _store.ReadByAggregateAsync(Require(AggregateId.Create(postId)), _ct).ConfigureAwait(false)).Count));
        Require(await _store.AppendAsync(Require(AggregateId.Create(postId)), version,
            [new DomainEvent(Require(EventId.Create("01UN" + (++_n).ToString("D22", CultureInfo.InvariantCulture))), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:test")),
                new JsonValue.Object([new("post_id", new JsonValue.String(postId)), new("effect", new JsonValue.String("withhold"))]))], _ct).ConfigureAwait(false));
    }

    /// <summary>
    /// <paramref name="count"/> answers (to <paramref name="parentQuestion"/>) on the board <c>noise</c> whose text matches no probe, each withheld by a signed record: records on posts that are no question and that no request of the probes names.
    /// </summary>
    public async Task AddUnrelatedRecordsAsync(int count, string parentQuestion)
    {
        for (var i = 0; i < count; i++)
        {
            var post = await PostAsync("noise", "irrelevant " + i.ToString(CultureInfo.InvariantCulture), "background " + i.ToString(CultureInfo.InvariantCulture), author: 1, kind: "answer", parent: parentQuestion).ConfigureAwait(false);
            if (!await ModerateAsync(post.Id, withhold: true).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a record of the volume scene");
        }
    }
}
