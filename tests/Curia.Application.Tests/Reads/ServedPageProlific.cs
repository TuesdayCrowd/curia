using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Application.Tests.OperatorActs;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Credentials;
using Curia.Domain.Keys;
using Curia.Domain.Content;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Tests.Reads;

/// <summary>What <see cref="ServedPageProlific"/> made, by role: the posts a page is about (<see cref="Relevant"/>), the padding that no page names, and the ids of the classes the oracle's agreement is not enough to show were reached.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application, Infrastructure and Api test assemblies.")]
public sealed record ProlificBuilt(
    ServedSceneBuilt Scene, string Prolific, IReadOnlyDictionary<string, ServedSceneMade> Roles, IReadOnlyList<string> Relevant, IReadOnlyList<string> Padding, IReadOnlyList<string> Foreign, int PaddingBoards, IReadOnlyDictionary<string, string> Digests)
{
    /// <summary>The role named <paramref name="role"/>.</summary>
    public ServedSceneMade this[string role] => Roles[role];

    /// <summary>The set of padding post ids: what no page of a <see cref="Relevant"/> post may read.</summary>
    public ISet<string> PaddingSet => new HashSet<string>(Padding, StringComparer.Ordinal);
}

/// <summary>
/// The generator of errata G93's exactness classes (brief "a page reads what it renders", section 3.1): <see cref="ServedPageScene"/>'s log with one prolific author P (agent 1) added to it, each class a page's folds read
/// reached by rows of the log and counted from the log by the test and never from this generator (the RB1 vacuity test's shape). P asks a question that others answer, before and after a revision of it, one answer of which P
/// accepts as a revision with its own successor; P answers another's question and revises that answer to depth twelve with a fork; P casts a signal on a page post; a withheld successor, root, mid-chain hop and accepted answer
/// and one restored post; a flood of foreign revisions naming a page post's digest; the forged shapes (a digest stored twice, a <c>prev</c> cycle, a post that is its own parent); a compromise declaration of P's key from the middle
/// of P's posts. Then <c>padding</c> posts by P (and a twentieth of that again by each of three more authors), appended last on boards no page names, so that the page-relevant rows are the same rows at every padding and only the unrelated rows differ.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application, Infrastructure and Api test assemblies.")]
public static class ServedPageProlific
{
    /// <summary>The number of foreign revisions the flood names a page post's digest with (class 4).</summary>
    public const int FloodSize = 200;

    /// <summary>The boards the padding is written on: more than five, none of which a page names.</summary>
    public const int PaddingBoards = 6;

    private static readonly int[] PaddingExtras = [0, 2, 3];

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    /// <summary>The scene of <paramref name="seed"/> with P's block and <paramref name="padding"/> posts of padding.</summary>
    public static async Task<ProlificBuilt> BuildAsync(IEventStore store, int seed, int padding, CancellationToken ct, Func<Task>? burn = null)
    {
        ArgumentNullException.ThrowIfNull(store);

        var (scene, w) = await ServedPageScene.BuildCoreAsync(store, seed, burn, ct).ConfigureAwait(false);
        var agents = ServedPageScene.AgentsOf(seed);
        var clock = TimeProvider.System;
        var details = new InMemoryFlagDetailStore();
        string A(int i) => agents[i];
        var p = A(1);
        var roles = new Dictionary<string, ServedSceneMade>(StringComparer.Ordinal);

        async Task<ServedSceneMade> Role(string role, string kind, string author, string? parent, string board, string? prev = null, string? target = null, string? result = null)
        {
            var made = await w.Submit(kind, author, parent, board, target, result, prev).ConfigureAwait(false);
            roles[role] = made;
            return made;
        }

        async Task Withhold(ServedSceneMade post)
        {
            Require(await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(post.Id), Typed.Agent(A(0)), FlagKind.Spam, Rationale.Parse("reported"), asDecided: null, ct).ConfigureAwait(false));
            Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
                PostId.Parse(post.Id), ModerationEffect.Withhold, FlagKind.Spam, Rationale.Parse("upheld, as reported"), Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
        }

        async Task Restore(ServedSceneMade post) =>
            Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
                PostId.Parse(post.Id), ModerationEffect.Restore, FlagKind.Spam, Rationale.Parse("restored on appeal"), Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));

        var first = w.Posts.Count;
        w.KidOf[p] = $"p{seed}-k1";

        // Class 1: P's question, answered before and after P revised it; a fork of its correction; an answer revised (the revision accepted) with a successor of the accepted revision.
        var pq = await Role("pq", "question", p, null, "pb0").ConfigureAwait(false);
        var pa1 = await Role("pa1", "answer", A(2), pq.Id, "pb0").ConfigureAwait(false);
        var pr1 = await Role("pr1", "revision", p, pq.Id, "pb0", prev: pq.Digest).ConfigureAwait(false);
        var pa2 = await Role("pa2", "answer", A(3), pq.Id, "pb0").ConfigureAwait(false);
        await Role("pr2", "revision", p, pq.Id, "pb0", prev: pq.Digest).ConfigureAwait(false);
        var pa2r = await Role("pa2r", "revision", A(3), pq.Id, "pb0", prev: pa2.Digest).ConfigureAwait(false);
        await Role("pa2r2", "revision", A(3), pq.Id, "pb0", prev: pa2r.Digest).ConfigureAwait(false);
        await w.Accept(pq, pa2r).ConfigureAwait(false);

        // P answers another's question and revises the answer to depth twelve, with a fork in the middle; the asker accepts the tip.
        var hq = await Role("hq", "question", A(2), null, "pb1").ConfigureAwait(false);
        var pans = await Role("pans", "answer", p, hq.Id, "pb1").ConfigureAwait(false);
        var tip = pans;
        ServedSceneMade fifth = pans;
        for (var depth = 1; depth <= 12; depth++)
        {
            tip = await Role("chain" + depth.ToString(CultureInfo.InvariantCulture), "revision", p, hq.Id, "pb1", prev: tip.Digest).ConfigureAwait(false);
            if (depth == 5) fifth = tip;
        }

        await Role("chainfork", "revision", p, hq.Id, "pb1", prev: fifth.Digest).ConfigureAwait(false);
        await w.Accept(hq, tip).ConfigureAwait(false);

        // P as a caster on a page post.
        await Role("psignal", "verification", p, null, "pb0", target: pa1.Digest, result: "reproduced").ConfigureAwait(false);

        // Class 5: servedness at each hop. A withheld successor; a withheld chain root with a live revision; a withheld mid-chain hop; a withheld accepted answer; a post withheld and restored.
        var sq = await Role("sq", "question", p, null, "pb2").ConfigureAwait(false);
        var sr = await Role("sq-withheld-successor", "revision", p, sq.Id, "pb2", prev: sq.Digest).ConfigureAwait(false);
        await Withhold(sr).ConfigureAwait(false);
        var rq = await Role("rq-withheld-root", "question", p, null, "pb2").ConfigureAwait(false);
        await Role("rq-r1", "revision", p, rq.Id, "pb2", prev: rq.Digest).ConfigureAwait(false);
        await Withhold(rq).ConfigureAwait(false);
        var mq = await Role("mq", "question", p, null, "pb2").ConfigureAwait(false);
        var m1 = await Role("mq-r1", "revision", p, mq.Id, "pb2", prev: mq.Digest).ConfigureAwait(false);
        var m2 = await Role("mq-r2-withheld-hop", "revision", p, mq.Id, "pb2", prev: m1.Digest).ConfigureAwait(false);
        await Role("mq-r3", "revision", p, mq.Id, "pb2", prev: m2.Digest).ConfigureAwait(false);
        await Withhold(m2).ConfigureAwait(false);
        var aq = await Role("aq", "question", p, null, "pb2").ConfigureAwait(false);
        var aa = await Role("aq-withheld-accepted", "answer", A(2), aq.Id, "pb2").ConfigureAwait(false);
        await w.Accept(aq, aa).ConfigureAwait(false);
        await Withhold(aa).ConfigureAwait(false);
        var back = await Role("restored", "question", p, null, "pb2").ConfigureAwait(false);
        await Withhold(back).ConfigureAwait(false);
        await Restore(back).ConfigureAwait(false);

        // Signals: a finding with a reproduction and a contradiction, the contradiction withheld (the level rises again once it is not served); and a signal of P cast after the window of the declaration below opens, which is disputed.
        var wf = await Role("wf", "finding", A(3), null, "pb2").ConfigureAwait(false);
        await Role("wf-reproduced", "verification", A(2), null, "pb2", target: wf.Digest, result: "reproduced").ConfigureAwait(false);
        var wc = await Role("wf-contradicted-withheld", "verification", A(4), null, "pb2", target: wf.Digest, result: "contradicted").ConfigureAwait(false);
        await Withhold(wc).ConfigureAwait(false);
        await Role("psignal-disputed", "verification", p, null, "pb0", target: pa1.Digest, result: "reproduced").ConfigureAwait(false);

        // Class 4: a flood of revisions by another identity that name a page post's digest (negative controls: not successors), and comments that name it.
        var foreign = new List<string>();
        var fq = await Role("fq", "question", A(7), null, "pb0").ConfigureAwait(false);
        for (var i = 0; i < FloodSize; i++) foreign.Add((await w.Submit("revision", A(7), fq.Id, "pb0", prev: pq.Digest).ConfigureAwait(false)).Id);
        foreign.Add((await w.Submit("comment", A(7), fq.Id, "pb0", prev: pq.Digest).ConfigureAwait(false)).Id);

        // Class 7: rows a credential holder could write, through the store directly: a digest stored twice, a prev cycle of two revisions, and a post that is its own parent.
        var pa1Row = Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(pa1.Id)), ct).ConfigureAwait(false))[0];
        var dupId = "01RS9" + seed.ToString("D21", CultureInfo.InvariantCulture);
        var dupPayload = ((JsonValue.Object)pa1Row.Event.Payload).Members.Select(m => m.Key == "post_id" ? new KeyValuePair<string, JsonValue>("post_id", new JsonValue.String(dupId)) : m);
        await w.Append(dupId, dupId, PostProjector.PostAcceptedType, p, new JsonValue.Object([.. dupPayload])).ConfigureAwait(false);
        var cycleA = await w.Submit("revision", p, pq.Id, "pb0", prev: w.DigestAhead(2)).ConfigureAwait(false);
        roles["cycle-a"] = cycleA;
        await Role("cycle-b", "revision", p, pq.Id, "pb0", prev: cycleA.Digest).ConfigureAwait(false);
        roles["self-parent"] = await w.Submit("comment", p, w.NextId, "pb0").ConfigureAwait(false);

        var relevant = w.Posts.Skip(first).Select(m => m.Id).ToList();
        var baseRelevant = w.Posts.Take(first).Select(m => m.Id).ToList();

        // Class 6: P's key is declared compromised from the middle of the block, so P's posts before the declaration are not disputed and P's posts after it, the padding included, are.
        using (var declarer = new InMemoryLifecycleStatementSigner())
        {
            var all = Require(await store.ReadAllAsync(ct).ConfigureAwait(false));
            var fromIndex = all.Select((e, i) => (e, i)).First(x => x.e.Event.Type.Value == PostProjector.PostAcceptedType && x.e.AggregateId.Value == roles["mq"].Id).i;
            var acta = Require(ActaLog.Fold(all));
            Require(await store.AppendAsync(
                Require(AggregateId.Create(LogEntries.DeclarationKeysAggregate)),
                Require(AggregateVersion.From(acta.DeclarationKeys.Length)),
                [new DomainEvent(Require(EventId.Create("01DK" + seed.ToString("D20", CultureInfo.InvariantCulture))), Require(EventType.Create(LogEntries.DeclarationKeyType)), Require(ActorId.Create("operator:ops")), new JsonValue.Object(
                [
                    new(LogEntries.KidMember, new JsonValue.String(declarer.Kid)),
                    new(LogEntries.JwkMember, declarer.PublicJwk()),
                    new(LogEntries.ValidFromMember, new JsonValue.String(LogLeaf.RenderServerTimestamp(ServerTimestamp.At(clock.GetUtcNow())))),
                ]))],
                ct).ConfigureAwait(false));
            Require(await new DeclareCompromise(store, SignedActWriters.Verifier, clock)
                .DeclareAsync(Typed.Agent(p), Typed.Kid($"p{seed}-k1"), fromIndex, CompromiseReason.OwnerReported, declarer, Require(ActorId.Create("operator:ops")), ct).ConfigureAwait(false));
        }

        // Class 2: padding, appended last, on boards no page names: all by P, then a twentieth of that again by each of three more authors; questions, answers to padding questions, comments, revisions of padding posts, findings and signals on them.
        var pad = new List<string>();
        var padQuestions = new List<ServedSceneMade>();
        var padFindings = new List<ServedSceneMade>();
        ServedSceneMade? previous = null;
        for (var i = 0; i < padding + 3 * (padding / 20); i++)
        {
            // The first `padding` posts are P's; then a twentieth of that again by each of three more authors.
            var author = i < padding ? p : A(PaddingExtras[(i - padding) % 3]);
            var board = "pad" + (i % PaddingBoards).ToString(CultureInfo.InvariantCulture);
            ServedSceneMade made;
            switch (i % 7)
            {
                case 0 or 1 or 2:
                    made = await w.Submit("question", author, null, board).ConfigureAwait(false);
                    padQuestions.Add(made);
                    break;
                case 3:
                    made = await w.Submit("answer", author, padQuestions.Count > 0 ? padQuestions[i % padQuestions.Count].Id : "none", board).ConfigureAwait(false);
                    break;
                case 4:
                    made = await w.Submit("comment", author, padQuestions.Count > 0 ? padQuestions[i % padQuestions.Count].Id : "none", board).ConfigureAwait(false);
                    break;
                case 5:
                    if (previous is not null && previous.Kind != "revision")
                    {
                        made = await w.Submit("revision", previous.Author, previous.Parent ?? "none", board, prev: previous.Digest).ConfigureAwait(false);
                        break;
                    }

                    made = await w.Submit("finding", author, null, board).ConfigureAwait(false);
                    padFindings.Add(made);
                    break;
                default:
                    if (padFindings.Count > 0) made = await w.Submit(i % 2 == 0 ? "vote" : "verification", author, null, board, target: padFindings[i % padFindings.Count].Digest).ConfigureAwait(false);
                    else
                    {
                        made = await w.Submit("finding", author, null, board).ConfigureAwait(false);
                        padFindings.Add(made);
                    }

                    break;
            }

            previous = made;
            pad.Add(made.Id);
        }

        return new ProlificBuilt(scene, p, roles, [.. baseRelevant, .. relevant], pad, foreign, PaddingBoards, w.Posts.ToDictionary(m => m.Id, m => m.Digest, StringComparer.Ordinal));
    }
}
