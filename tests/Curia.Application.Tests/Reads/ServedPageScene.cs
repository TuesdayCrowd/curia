using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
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
using Curia.Domain.Verification;

namespace Curia.Application.Tests.Reads;

/// <summary>A post the scene made: its id, digest and who wrote it.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record ServedSceneMade(string Id, string Digest, string Kind, string Author, string? Parent);

/// <summary>
/// The shapes of RB19 (the thread closure follows <c>parent</c> and, for a correction of a member, <c>prev</c>): a correction <c>Rv</c> of an answer whose own <c>parent</c> is outside the thread; a comment <c>C</c> (an author the
/// page reads nowhere else) under it and a comment <c>D</c> under that; the same with a comment <c>C2</c> by an author the page does read; the alternation <c>Rc</c> (a correction of the last comment, again with an unrelated <c>parent</c>)
/// then a comment under it, <see cref="AlternationDepth"/> times; and the negative control, a revision of the answer by another author, with a comment beneath it, neither of which is a member.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record ServedSceneClosure(string Rv, string C, string D, string C2, string D2, IReadOnlyList<string> Alternation, string NotACorrection, string UnderNotACorrection)
{
    /// <summary>The posts that must be in the thread of the question and that no read of <c>parent</c> alone reaches.</summary>
    public IReadOnlyList<string> Members => [Rv, C, D, C2, D2, .. Alternation];

    /// <summary>The negative control: neither is a member and neither is read.</summary>
    public IReadOnlyList<string> NonMembers => [NotACorrection, UnderNotACorrection];
}

/// <summary>What the scene made, by role, so a test can say which classes of row a log reached.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record ServedSceneBuilt(IReadOnlyList<ServedSceneMade> Posts, string Question, string RevisionChainTip, string AcceptedRevision, string Deepest, string Withheld, string Unrelated, ServedSceneClosure Closure);

/// <summary>
/// RB1 (errata G87, fifth part): the log a served page reads, generated through the writers the Forum runs, holding every class of row a page's folds read: a question with answers, comments and a
/// twelve-deep comment chain; a correction chain and a fork; an accepted answer, a re-accepted one and an accepted revision of an answer; signals including a caster with no owner and a contradiction; a
/// withheld post; a revision whose own <c>parent</c> is unrelated; a reply on another board; boards that differ only in case. <see cref="DifferencesAsync"/> compares what a page's own read decides with what the
/// whole log's folds decide of the same log, for every post, thread, board and digest. The oracle is the base's own folds, run over the whole log exactly as the serving routes ran them, so it checks the
/// read sets and nothing about the folds themselves (its adequacy is the falsification rows).
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies; takes only public port types.")]
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded generator of test logs: determinism is the point, and nothing here is a secret.")]
public static class ServedPageScene
{
    /// <summary>How many times the alternation of RB19's S3 repeats (a correction of the last comment, then a comment under it).</summary>
    public const int AlternationDepth = 6;

    /// <summary>The agents a scene enrols, in order: six that the rest of the page reads, then five and the alternation's depth more that author nothing but RB19's shapes, so that the page reads one only by finding a post of it.</summary>
    public static IReadOnlyList<string> AgentsOf(int seed, int alternationDepth = AlternationDepth) => [.. Enumerable.Range(0, 11 + alternationDepth).Select(i => $"https://agents.example/p{seed}/a{i}")];

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private static string Hex(int n) => n.ToString("x64", CultureInfo.InvariantCulture);

    public static async Task<ServedSceneBuilt> BuildAsync(IEventStore store, int seed, Func<Task>? burn, CancellationToken ct, int alternationDepth = AlternationDepth)
    {
        ArgumentNullException.ThrowIfNull(store);

        var random = new Random(seed);
        var clock = TimeProvider.System;
        var details = new InMemoryFlagDetailStore();
        var agents = AgentsOf(seed, alternationDepth);
        var posts = new List<ServedSceneMade>();
        var counter = seed * 1000;

        async Task Burn()
        {
            if (burn is not null && random.Next(3) == 0) await burn().ConfigureAwait(false);
        }

        for (var i = 0; i < agents.Count; i++)
        {
            Require(await new EnrollAgent(store, TestVerifier.Es256, clock).RecordAsync(Typed.Agent(agents[i]), TestKeys.Es256($"p{seed}-k{i}"), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);

            // Agent 5 is never attested (a caster with no owner); a1 and a2 share an owner (R8.40).
            if (i == 5) continue;
            Require(await SignedActWriters.Attest(store, clock).RecordAsync(
                AgentId.Parse(agents[i]), Require(OwnerId.Create(i == 2 ? "owner:1" : $"owner:{i}")), verified: true, OwnerVerificationMethod.Manual, "reviewed",
                Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task Append(string aggregate, string id, string type, string actor, JsonValue.Object payload)
        {
            var version = Require(AggregateVersion.From(Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(aggregate)), ct).ConfigureAwait(false)).Count));
            Require(await store.AppendAsync(
                Require(AggregateId.Create(aggregate)), version, [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create(type)), Require(ActorId.Create(actor)), payload)], ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task<ServedSceneMade> Submit(string kind, string author, string? parent, string board = "b", string? target = null, string? result = null, string? prev = null, string body = "a body")
        {
            var n = ++counter;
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
                new("signature", new JsonValue.String("sig")),
                new("digest", new JsonValue.String(digest)),
                new("author", new JsonValue.String(author)),
                new("board", new JsonValue.String(board)),
                new("kind", new JsonValue.String(kind)),
            };
            if (parent is not null) payload.Add(new("parent", new JsonValue.String(parent)));
            if (prev is not null) payload.Add(new("prev", new JsonValue.String(prev)));
            await Append(id, id, PostProjector.PostAcceptedType, author, new JsonValue.Object([.. payload])).ConfigureAwait(false);

            var made = new ServedSceneMade(id, digest, kind, author, parent);
            posts.Add(made);
            return made;
        }

        async Task Accept(ServedSceneMade root, ServedSceneMade answer)
        {
            await Append(
                root.Id, "01AC" + (++counter).ToString("D22", CultureInfo.InvariantCulture), AcceptanceProjector.AnswerAcceptedType, root.Author,
                new JsonValue.Object(
                [
                    new(AcceptanceProjector.ThreadRootField, new JsonValue.String(root.Id)),
                    new(AcceptanceProjector.AnswerIdField, new JsonValue.String(answer.Id)),
                    new(AcceptanceProjector.AcceptedByField, new JsonValue.String(root.Author)),
                ])).ConfigureAwait(false);
        }

        string A(int i) => agents[i];

        // A question, its answers, a comment, and a twelve-deep chain of comments.
        var q1 = await Submit("question", A(0), null).ConfigureAwait(false);
        var a1 = await Submit("answer", A(1), q1.Id).ConfigureAwait(false);
        var a2 = await Submit("answer", A(2), q1.Id).ConfigureAwait(false);
        var a3 = await Submit("answer", A(1), q1.Id).ConfigureAwait(false);
        var chainParent = q1;
        ServedSceneMade deepest = q1;
        for (var depth = 0; depth < 12; depth++)
        {
            deepest = await Submit("comment", A(3 + depth % 3), chainParent.Id).ConfigureAwait(false);
            chainParent = deepest;
        }

        // A correction chain of the question, a fork, and a revision by someone else (no correction, R9.28).
        var r1 = await Submit("revision", A(0), q1.Id, prev: q1.Digest).ConfigureAwait(false);
        var r2 = await Submit("revision", A(0), q1.Id, prev: r1.Digest).ConfigureAwait(false);
        await Submit("revision", A(0), q1.Id, prev: q1.Digest).ConfigureAwait(false);
        await Submit("revision", A(3), q1.Id, prev: q1.Digest).ConfigureAwait(false);

        // An answer revised twice, one revision whose own parent is unrelated (nobody reads it, R8.75), and the revision accepted.
        var a1r = await Submit("revision", A(1), q1.Id, prev: a1.Digest).ConfigureAwait(false);
        var a1r2 = await Submit("revision", A(1), a2.Id, prev: a1r.Digest).ConfigureAwait(false);

        // A comment under a revision, and a revision of that comment: the page of a thread places both.
        var underRevision = await Submit("comment", A(4), r1.Id).ConfigureAwait(false);
        await Submit("revision", A(4), q1.Id, prev: underRevision.Digest).ConfigureAwait(false);

        // Signals on an answer and on a finding: a vote, reproductions and a contradiction, by agents of one owner and by an unattested one.
        var finding = await Submit("finding", A(3), null).ConfigureAwait(false);
        await Submit("vote", A(1), null, target: finding.Digest).ConfigureAwait(false);
        await Submit("verification", A(2), null, target: finding.Digest, result: "reproduced").ConfigureAwait(false);
        await Submit("verification", A(4), null, target: finding.Digest, result: "contradicted").ConfigureAwait(false);
        await Submit("verification", A(5), null, target: finding.Digest, result: "reproduced").ConfigureAwait(false);
        await Submit("verification", A(4), null, target: a2.Digest, result: "reproduced").ConfigureAwait(false);
        await Submit("verification", A(0), null, target: a2.Digest, result: "reproduced").ConfigureAwait(false);

        // A second question with answers on another board and one on a board that differs only in case; one answer withheld.
        var q2 = await Submit("question", A(2), null, board: "b2").ConfigureAwait(false);
        var q2a = await Submit("answer", A(0), q2.Id, board: "b2").ConfigureAwait(false);
        var withheld = await Submit("answer", A(3), q2.Id, board: "b2").ConfigureAwait(false);
        await Submit("question", A(1), null, board: "B").ConfigureAwait(false);
        var unrelated = await Submit("comment", A(5), q2.Id, board: "b2").ConfigureAwait(false);

        // RB19 (the thread closure). The correction Rv of a1 by a1's author names q2, outside the thread, as its own parent (an author's word, R9.48): it is a member by its chain's root. S1: a comment C under it by
        // an author nothing else brings in; S2: a comment D under that, and the same under a comment C2 by an author the page reads (agent 4); S3: a correction of C by C's author, again with an unrelated parent, a comment
        // under it by another unread author, and so on AlternationDepth times; S5: a revision of a1 by another author (no correction) and a comment under it, which are not members.
        var rv = await Submit("revision", A(1), q2.Id, prev: a1.Digest).ConfigureAwait(false);
        var s1 = await Submit("comment", A(6), rv.Id).ConfigureAwait(false);
        var s2 = await Submit("comment", A(7), s1.Id).ConfigureAwait(false);
        var s2b = await Submit("comment", A(4), rv.Id).ConfigureAwait(false);
        var s2c = await Submit("comment", A(8), s2b.Id).ConfigureAwait(false);
        var alternation = new List<string>();
        var last = s1;
        for (var step = 0; step < alternationDepth; step++)
        {
            var correction = await Submit("revision", last.Author, q2.Id, prev: last.Digest).ConfigureAwait(false);
            last = await Submit("comment", A(9 + step), correction.Id).ConfigureAwait(false);
            alternation.Add(correction.Id);
            alternation.Add(last.Id);
        }

        var notACorrection = await Submit("revision", A(9 + alternationDepth), q2.Id, prev: a1.Digest).ConfigureAwait(false);
        var underNotACorrection = await Submit("comment", A(10 + alternationDepth), notACorrection.Id).ConfigureAwait(false);
        var closure = new ServedSceneClosure(rv.Id, s1.Id, s2.Id, s2b.Id, s2c.Id, alternation, notACorrection.Id, underNotACorrection.Id);

        // Acceptances: one answer, replaced by another, the question's own revision chain untouched; the second question's answer, and the accepted revision of an answer.
        await Accept(q1, a1).ConfigureAwait(false);
        await Accept(q1, a2).ConfigureAwait(false);
        await Accept(q2, q2a).ConfigureAwait(false);
        await Accept(q1, a1r2).ConfigureAwait(false);

        // A withheld answer: a flag raised and upheld.
        Require(await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(withheld.Id), Typed.Agent(A(0)), FlagKind.Spam, Rationale.Parse("reported"), ct).ConfigureAwait(false));
        Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
            PostId.Parse(withheld.Id), ModerationEffect.Withhold, FlagKind.Spam, Rationale.Parse("upheld, as reported"), Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));

        // Noise: posts by agents no page names, on other boards, with their own revisions.
        for (var i = 0; i < 6; i++)
        {
            var other = await Submit("question", A(random.Next(6)), null, board: "noise" + i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            await Submit("answer", A(random.Next(6)), other.Id, board: "noise" + i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        }

        return new ServedSceneBuilt(posts, q1.Id, r2.Id, a1r2.Id, deepest.Id, withheld.Id, unrelated.Id, closure);
    }

    /// <summary>
    /// What a page decides of one post, as one string: every fold member the serving boundary reads, through the folds it is given. The same function describes the page's folds and the whole log's, so a
    /// difference in the string is a difference in what the two decided.
    /// </summary>
    internal static string Describe(
        PostView p, Func<string, bool> servable, ImmutableDictionary<string, AgentStanding> standings, DisputedPosts disputed, VerificationFold verification,
        CorrectionIndex corrections, AcceptedAnswerIndex accepted, IActaView? acta, PostId? threadRoot)
    {
        var sb = new StringBuilder();
        sb.Append(p.PostId).Append('|').Append(servable(p.PostId));
        var standingKnown = standings.TryGetValue(p.Author, out var standing);
        sb.Append('|').Append(standingKnown && standing!.OwnerVerified).Append('|').Append(standingKnown ? standing!.OwnerId : "-");
        var state = verification.StateOf(p.Digest);
        sb.Append('|').Append(VerificationLevels.Wire(state.Level)).Append('|').Append(string.Join(",", state.Reproductions)).Append('|').Append(string.Join(",", state.Contradictions));
        sb.Append('|').Append(disputed.KeyStatusOf(p)).Append('|').Append(disputed.DisputedByLogIndex(p));
        sb.Append('|').Append(string.Join(",", corrections.For(p).Select(s => s.Digest + ":" + s.PostId)));
        sb.Append('|').Append(string.Join(",", corrections.ForkOf(p).Select(s => s.Digest + ":" + s.PostId)));
        var isQuestion = p.Kind == PostKinds.Wire(PostKind.Question);
        if (isQuestion)
        {
            var standingAnswer = accepted.StandingOf(p);
            sb.Append("|Q:").Append(standingAnswer).Append(accepted.ServedAnswersTo(p)).Append(string.Join(",", accepted.ServedAnswersOf(p).Select(a => a.PostId)));
        }

        sb.Append('|').Append(accepted.RevisesOf(p)).Append('|').Append(p.Kind == PostKinds.Wire(PostKind.Answer) ? accepted.QuestionRevisedOf(p).ToString() : "-");
        sb.Append('|').Append(threadRoot is null ? accepted.IsAccepted(p) : accepted.IsAcceptedIn(p, threadRoot));
        if (acta is not null && acta.IndexOf(p.PostId) is { } index)
        {
            var size = acta.LatestHead is { } head && index < head.TreeSize ? head.TreeSize : acta.TreeSize;
            var proof = acta.Inclusion(index, size);
            sb.Append("|L").Append(index).Append(':').Append(size).Append(':').Append(proof is null ? "-" : Convert.ToHexString(proof.Root.AsSpan()) + string.Concat(proof.AuditPath.Select(h => Convert.ToHexString(h.AsSpan()))));
        }
        else
        {
            sb.Append("|noacta");
        }

        return sb.ToString();
    }

    /// <summary>
    /// What differs between a page's own read (<paramref name="reader"/>) and the whole log's folds (<paramref name="wholeReader"/>) of the same log, for every post, thread, board and digest. Empty when they agree.
    /// </summary>
    public static async Task<IReadOnlyList<string>> DifferencesAsync(IPositionedEventReader reader, IEventReader wholeReader, CancellationToken ct, ServedSceneBuilt? built = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(wholeReader);

        var verifier = ReadScene.Verifier;
        var all = Require(await wholeReader.ReadAllAsync(ct).ConfigureAwait(false));
        var whole = verifier.OfLog(all);

        // The base's own folds, over the whole log, as the serving routes ran them.
        var wholePosts = PostProjector.Fold(all);
        var moderation = whole.Moderation();
        bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
        var standings = whole.Standings();
        var disputed = DisputedPosts.Fold(whole, wholePosts);
        var verification = VerificationProjector.Fold(wholePosts, standings, Servable, disputed);
        var corrections = CorrectionIndex.Fold(wholePosts, Servable);
        var accepted = AcceptedAnswerIndex.Fold(all, wholePosts, Servable);
        var wholeActa = ActaLog.Fold(all).Match<ActaLog?>(a => a, _ => null);
        var found = new List<string>();

        string DescribeWhole(PostView p, PostId? root = null) => Describe(p, Servable, standings, disputed, verification, corrections, accepted, wholeActa, root);

        // Every post, by id.
        foreach (var post in wholePosts)
        {
            var id = Require(PostId.Parse(post.PostId, "post_id"));
            var page = await ServedPageRead.OfPostAsync(reader, verifier, id, withActa: true, ct).ConfigureAwait(false);
            var context = page.Context;
            var served = context.Posts.FirstOrDefault(p => p.PostId == post.PostId && context.Servable(p.PostId) && PostKinds.TryParse(p.Kind, out var kind) && PostKinds.IsServedToReaders(kind));
            var expected = wholePosts.FirstOrDefault(p => p.PostId == post.PostId && Servable(p.PostId) && PostKinds.TryParse(p.Kind, out var kind) && PostKinds.IsServedToReaders(kind));
            if ((served is null) != (expected is null)) { found.Add($"post {post.PostId}: served {served is not null}, whole {expected is not null}"); continue; }
            if (expected is null) continue;
            var a = DescribeWhole(expected);
            var b = Describe(served!, context.Servable, context.Standings, context.Disputed, context.Verification, context.Corrections, context.Accepted, context.Acta, null);
            if (a != b) found.Add($"post {post.PostId}:\n  whole {a}\n  page  {b}");
        }

        // Every thread, of every kind of post the route accepts as a root (a post that has descendants, a post that has none, and a revision, whose own parent nobody reads): the root is any post id.
        foreach (var post in wholePosts)
        {
            var root = Require(PostId.Parse(post.PostId, "root_post_id"));
            var page = await ServedPageRead.OfThreadAsync(reader, verifier, root, ct).ConfigureAwait(false);
            var context = page.Context;

            // RB19's negative control: the prev edge is limited to a correction by the member's author, so a revision by another author, and what hangs from it, are no rows of the question's page.
            if (built is not null && post.PostId == built.Question)
                foreach (var heldBack in built.Closure.NonMembers)
                    if (page.Slice.Rows.Any(r => r.Event.Event.Id.Value == heldBack)) found.Add($"thread {post.PostId}: the read holds {heldBack}, no member and no correction of one");
            var mine = PostProjector.Thread(context.Posts, root, context.Corrections).Where(p => context.Servable(p.PostId) && PostKinds.TryParse(p.Kind, out var k) && PostKinds.IsDiscussion(k)).ToArray();
            var theirs = PostProjector.Thread(wholePosts, root, corrections).Where(p => Servable(p.PostId) && PostKinds.TryParse(p.Kind, out var k) && PostKinds.IsDiscussion(k)).ToArray();
            if (!mine.Select(p => p.PostId).SequenceEqual(theirs.Select(p => p.PostId))) { found.Add($"thread {post.PostId}: page {string.Join(",", mine.Select(p => p.PostId))} whole {string.Join(",", theirs.Select(p => p.PostId))}"); continue; }
            foreach (var (m, t) in mine.Zip(theirs))
            {
                var a = DescribeWhole(t, root);
                var b = Describe(m, context.Servable, context.Standings, context.Disputed, context.Verification, context.Corrections, context.Accepted, context.Acta, root);
                if (a != b) found.Add($"thread {post.PostId} post {m.PostId}:\n  whole {a}\n  page  {b}");
            }
        }

        // Every board, and boards that are not.
        foreach (var board in wholePosts.Select(p => p.Board).Distinct(StringComparer.Ordinal).Concat(["nothing", "b ", string.Empty]))
        {
            if (!BoardName.Parse(board).TryGetValue(out var boardName, out _))
            {
                if (wholePosts.Any(p => p.Board == board)) found.Add($"board {board}: no BoardName but posts on it");
                continue;
            }

            // The walk of the board, page by page at several sizes, against the whole log's folds (errata G92): the old whole-board fold is the oracle, kept here and not in src.
            var theirs = wholePosts.Where(p => p.Board == board && Servable(p.PostId) && PostKinds.TryParse(p.Kind, out var k) && PostKinds.IsDiscussion(k)).ToArray();
            foreach (var size in new[] { 1, 3, 100 })
            {
                var walked = new List<string>();
                long? bound = null;
                long after = 0;
                for (var turn = 0; turn < 10_000; turn++)
                {
                    var page = await ServedPageRead.OfBoardPageAsync(reader, verifier, SearchEquivalence.Rules, boardName!, bound, after, size, ct).ConfigureAwait(false);
                    var context = page.Context;
                    bound ??= page.Slice.HighWater.Value;
                    foreach (var m in page.Rendered)
                    {
                        if (walked.Count >= theirs.Length) { found.Add($"board {board} size {size}: the walk holds more than the whole board's {theirs.Length}"); break; }
                        var t = theirs[walked.Count];
                        walked.Add(m.PostId);
                        if (t.PostId != m.PostId) { found.Add($"board {board} size {size}: position {walked.Count - 1} page {m.PostId} whole {t.PostId}"); continue; }
                        var wholeText = DescribeWhole(t);
                        var pageText = Describe(m, context.Servable, context.Standings, context.Disputed, context.Verification, context.Corrections, context.Accepted, context.Acta, null);
                        if (wholeText != pageText) found.Add($"board {board} size {size} post {m.PostId}:\n  whole {wholeText}\n  page  {pageText}");
                    }

                    if (!page.More) break;
                    after = page.SeqOf(page.Rendered[^1]);
                }

                if (walked.Count != theirs.Length) found.Add($"board {board} size {size}: walked {walked.Count} posts, whole {theirs.Length}");
            }
        }

        // Digests: every post's, an unknown one and a malformed one, in one batch and one by one.
        var digests = wholePosts.Select(p => p.Digest).Concat(["sha256:" + new string('0', 64), "not a digest", string.Empty]).ToArray();
        foreach (var batch in new[] { digests, [.. digests.Take(5)], [wholePosts[0].Digest] })
        {
            var page = await ServedPageRead.OfDigestsAsync(reader, verifier, batch, ct).ConfigureAwait(false);
            var context = page.Context;
            foreach (var requested in batch)
            {
                var mine = CitationCheck.Resolve(requested, context.Posts, context.Servable);
                var theirs = CitationCheck.Resolve(requested, wholePosts, Servable);
                var a = $"{theirs.Status}|{string.Join(",", theirs.Successors)}|{theirs.Forked}|{(theirs.Post is null ? "-" : DescribeWhole(theirs.Post))}|{(theirs.Post is null ? "" : string.Join(",", corrections.ForkOf(theirs.Post).Select(s => s.Digest)))}";
                var b = $"{mine.Status}|{string.Join(",", mine.Successors)}|{mine.Forked}|{(mine.Post is null ? "-" : Describe(mine.Post, context.Servable, context.Standings, context.Disputed, context.Verification, context.Corrections, context.Accepted, context.Acta, null))}|{(mine.Post is null ? "" : string.Join(",", context.Corrections.ForkOf(mine.Post).Select(s => s.Digest)))}";
                if (a != b) found.Add($"digest {requested} (batch of {batch.Length}):\n  whole {a}\n  page  {b}");
            }
        }

        return found;
    }
}
