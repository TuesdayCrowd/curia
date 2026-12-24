using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Ingest;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.InMemory;
using Curia.Application.Tests.OperatorActs;
using Curia.Canon;
using Curia.Canon.Canonical;
using Curia.Canon.Envelope;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Credentials;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Verification;

namespace Curia.Application.Tests.Reads;

/// <summary>A post the scene stored: its id, digest, kind, author and board, and the canonical text its digest is the hash of (so a candidate that sends the same text is a twin).</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record SubmitSceneMade(string Id, string Digest, string Kind, string Author, string Board, string? Parent, string? Prev, string? Target, string Canonical, string Body);

/// <summary>A submission the scene proposes to the decisions: every field a check reads, and the label of the shape it is.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record SubmitCandidate(string Label, PostKind Kind, string Author, string Board, string? Parent, string? Prev, string? Target, string? Twin = null, string Body = "a fresh body");

/// <summary>
/// RS1's generator (errata G87, sixth part, H8): the log a submission's checks read, built through the writers the Forum runs and the rows its folds read, holding every adversarial shape of the brief's list, and the submissions proposed to
/// it. The shapes are counted from the log and not from this generator (<see cref="ClassesOf"/>), and a missing one fails. The oracle is the base's own whole-log decision (<see cref="WholeLogSubmission"/>): it checks the read sets
/// of the plans, and nothing about the folds, whose adequacy is the falsification rows.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies; takes only public port types.")]
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded generator of test logs: determinism is the point, and nothing here is a secret.")]
public static class SubmitScene
{
    public const int AgentCount = 8;

    public static IReadOnlyList<string> AgentsOf(int seed) => [.. Enumerable.Range(0, AgentCount).Select(i => $"https://agents.example/w{seed}/a{i}")];

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private static readonly ActorId Operator = Require(ActorId.Create("operator:test"));

    /// <summary>The envelope of a submission, as the Forum's VERIFY would hold it: every member the checks read.</summary>
    public static JsonValue.Object EnvelopeOf(string kind, string author, string board, string? parent, string? prev, string? target, string nonce, string body)
    {
        var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
        members.Add(new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)));
        members.Add(new("kind", new JsonValue.String(kind)));
        members.Add(new("author", new JsonValue.String(author)));
        members.Add(new("board", new JsonValue.String(board)));
        if (kind is "question" or "finding") members.Add(new("title", new JsonValue.String("title " + body)));
        if (parent is not null) members.Add(new("parent", new JsonValue.String(parent)));
        if (prev is not null) members.Add(new("prev", new JsonValue.String(prev)));
        if (kind != "vote") members.Add(new("body", new JsonValue.String(body)));
        members.Add(new("code_blocks", new JsonValue.Array([])));
        members.Add(new("refs", kind == "verification"
            ? new JsonValue.Array([new JsonValue.Object([new("kind", new JsonValue.String("url")), new("target", new JsonValue.String("https://example.test/" + nonce))])])
            : new JsonValue.Array([])));
        members.Add(new("tags", new JsonValue.Array([])));
        members.Add(new("content_type", new JsonValue.String(PostEnvelope.RequiredContentType)));
        members.Add(new("created_at", new JsonValue.String("2026-11-28T12:00:00Z")));
        members.Add(new("nonce", new JsonValue.String(nonce)));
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
            members.Add(new("result", new JsonValue.String("reproduced")));
        }

        return new JsonValue.Object(members.ToImmutable());
    }

    /// <summary>The verified submission a candidate is, with the bytes the digest is the hash of.</summary>
    public static VerifiedSubmission Submission(SubmitCandidate c, IReadOnlyList<SubmitSceneMade> posts, string nonce)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(posts);

        string canonicalText;
        if (c.Twin is not null)
            canonicalText = posts.First(p => p.Id == c.Twin).Canonical;
        else
            canonicalText = Encoding.UTF8.GetString(Require(CanonicalJson.CanonicalizeWithNfc(EnvelopeOf(PostKinds.Wire(c.Kind), c.Author, c.Board, c.Parent, c.Prev, c.Target, nonce, c.Body))).Span);

        var bytes = Require(CanonicalJson.CanonicalizeWithNfc(Require(JsonReader.ParseUnrestricted(Encoding.UTF8.GetBytes(canonicalText)))));
        var root = (JsonValue.Object)Require(JsonReader.ParseUnrestricted(bytes.Span));
        var envelope = Require(PostEnvelope.Read(root));
        return new VerifiedSubmission(
            new VerifiedContent(bytes, new JwsProtectedHeader("ES256", "k", "curia/post+jws", false, [])),
            new JwsSignature("x"), envelope, Require(AgentId.Parse(envelope.Author)), AggregateVersion.New);
    }

    public static async Task<IReadOnlyList<SubmitSceneMade>> BuildAsync(IEventStore store, int seed, Func<Task>? burn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);

        var random = new Random(seed);
        var clock = TimeProvider.System;
        var details = new InMemoryFlagDetailStore();
        var agents = AgentsOf(seed);
        var posts = new List<SubmitSceneMade>();
        var counter = seed * 1000;

        async Task Burn()
        {
            if (burn is not null && random.Next(3) == 0) await burn().ConfigureAwait(false);
        }

        for (var i = 0; i < agents.Count - 1; i++)
        {
            Require(await new EnrollAgent(store, TestVerifier.Es256, clock).RecordAsync(Typed.Agent(agents[i]), TestKeys.Es256($"w{seed}-k{i}"), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);

            // Agent 5 is never attested (a caster with no owner); a1 and a2 share an owner (R8.40); the last agent is never enrolled (no standing at all).
            if (i == 5) continue;
            Require(await SignedActWriters.Attest(store, clock).RecordAsync(
                AgentId.Parse(agents[i]), Require(OwnerId.Create(i == 2 ? "owner:1" : $"owner:{i}")), verified: true, OwnerVerificationMethod.Manual, "reviewed", Operator, ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task AppendRaw(string aggregate, string id, string type, string actor, JsonValue.Object payload)
        {
            var version = Require(AggregateVersion.From(Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(aggregate)), ct).ConfigureAwait(false)).Count));
            Require(await store.AppendAsync(
                Require(AggregateId.Create(aggregate)), version, [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create(type)), Require(ActorId.Create(actor)), payload)], ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task<SubmitSceneMade> Submit(string kind, string author, string? parent, string board = "b", string? target = null, string? prev = null, string? body = null, string? sameCanonicalAs = null)
        {
            var n = ++counter;
            var id = "01WS" + n.ToString("D22", CultureInfo.InvariantCulture);
            body ??= $"body number {n} about topic{n} and thing{n * 7}";
            string canonicalText;
            if (sameCanonicalAs is not null) canonicalText = posts.First(p => p.Id == sameCanonicalAs).Canonical;
            else canonicalText = Encoding.UTF8.GetString(Require(CanonicalJson.CanonicalizeWithNfc(EnvelopeOf(kind, author, board, parent, prev, target, "n" + n.ToString(CultureInfo.InvariantCulture), body))).Span);

            var digest = Digests.Sha256(Require(CanonicalJson.CanonicalizeWithNfc(Require(JsonReader.ParseUnrestricted(Encoding.UTF8.GetBytes(canonicalText)))))).ToPrefixed();
            var payload = new List<KeyValuePair<string, JsonValue>>
            {
                new("post_id", new JsonValue.String(id)),
                new("canonical", new JsonValue.String(canonicalText)),
                new("signature", new JsonValue.String("sig")),
                new("digest", new JsonValue.String(digest)),
                new("author", new JsonValue.String(author)),
                new("board", new JsonValue.String(board)),
                new("kind", new JsonValue.String(kind)),
            };
            if (parent is not null) payload.Add(new("parent", new JsonValue.String(parent)));
            if (prev is not null) payload.Add(new("prev", new JsonValue.String(prev)));
            await AppendRaw(id, id, PostProjector.PostAcceptedType, author, new JsonValue.Object([.. payload])).ConfigureAwait(false);

            var made = new SubmitSceneMade(id, digest, kind, author, board, parent, prev, target, canonicalText, body);
            posts.Add(made);
            return made;
        }

        async Task Withhold(SubmitSceneMade post)
        {
            Require(await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(post.Id), Typed.Agent(agents[0]), FlagKind.Spam, Rationale.Parse("reported"), asDecided: null, ct).ConfigureAwait(false));
            Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
                PostId.Parse(post.Id), ModerationEffect.Withhold, FlagKind.Spam, Rationale.Parse("upheld, as reported"), Operator, ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task Restore(SubmitSceneMade post)
        {
            Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
                PostId.Parse(post.Id), ModerationEffect.Restore, FlagKind.Spam, Rationale.Parse("restored on appeal"), Operator, ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task Unhonoured(SubmitSceneMade post)
        {
            // A moderation record the Forum does not honour: no operator statement (R6.67). It names the post, so the post is a moderation subject, and it withholds nothing.
            await AppendRaw(
                post.Id, "01UH" + (++counter).ToString("D22", CultureInfo.InvariantCulture), FlagProjector.ModerationAppliedType, "operator:test",
                new JsonValue.Object(
                [
                    new(FlagProjector.PostIdField, new JsonValue.String(post.Id)),
                    new(FlagProjector.ActorIdField, new JsonValue.String("operator:test")),
                    new(FlagProjector.RationaleField, new JsonValue.String("moderated, with no statement")),
                    new(FlagProjector.ModeratorField, new JsonValue.String(ModeratorKinds.Wire(ModeratorKind.Human))),
                    new(FlagProjector.EffectField, new JsonValue.String(ModerationEffects.Wire(ModerationEffect.Withhold))),
                    new(FlagProjector.CategoryField, new JsonValue.String(FlagKinds.Wire(FlagKind.Spam))),
                    new(FlagProjector.AdjudicatesField, new JsonValue.Array([])),
                ])).ConfigureAwait(false);
        }

        string A(int i) => agents[i];

        // A question, its answers, a comment, and a twelve-deep chain of comments.
        var q1 = await Submit("question", A(0), null).ConfigureAwait(false);
        var a1 = await Submit("answer", A(1), q1.Id).ConfigureAwait(false);
        var a2 = await Submit("answer", A(2), q1.Id).ConfigureAwait(false);
        var chainParent = q1;
        for (var depth = 0; depth < 12; depth++)
            chainParent = await Submit("comment", A(3 + depth % 3), chainParent.Id).ConfigureAwait(false);

        // Corrections: a chain of the question, a fork, a revision by another author (no correction), one revision on another board than its original's (a reply filed before R8.87), one of an answer.
        var r1 = await Submit("revision", A(0), q1.Id, prev: q1.Digest).ConfigureAwait(false);
        await Submit("revision", A(0), q1.Id, prev: r1.Digest).ConfigureAwait(false);
        await Submit("revision", A(0), q1.Id, prev: q1.Digest).ConfigureAwait(false);
        await Submit("revision", A(3), q1.Id, prev: q1.Digest).ConfigureAwait(false);
        await Submit("revision", A(1), q1.Id, prev: a1.Digest, board: "b9").ConfigureAwait(false);

        // A question whose only successor is withheld (a candidate revision of it is not refused), restored in a delta by the guard's probe; one whose successor has a record the Forum does not honour (still served).
        var q4 = await Submit("question", A(0), null, board: "b4").ConfigureAwait(false);
        var q4r = await Submit("revision", A(0), q4.Id, prev: q4.Digest, board: "b4").ConfigureAwait(false);
        await Withhold(q4r).ConfigureAwait(false);
        var q5 = await Submit("question", A(0), null, board: "b5").ConfigureAwait(false);
        var q5r = await Submit("revision", A(0), q5.Id, prev: q5.Digest, board: "b5").ConfigureAwait(false);
        await Unhonoured(q5r).ConfigureAwait(false);
        var q6 = await Submit("question", A(0), null, board: "b6").ConfigureAwait(false);
        var q6r = await Submit("revision", A(0), q6.Id, prev: q6.Digest, board: "b6").ConfigureAwait(false);
        await Withhold(q6r).ConfigureAwait(false);
        await Restore(q6r).ConfigureAwait(false);

        // A revision of an original that is then withheld (the revision's own check finds the original unserved, and a second revision of it is not refused for it).
        var qw = await Submit("question", A(0), null, board: "bwo").ConfigureAwait(false);
        await Submit("revision", A(0), qw.Id, prev: qw.Digest, board: "bwo").ConfigureAwait(false);
        await Withhold(qw).ConfigureAwait(false);

        // Signals: a finding and its votes and verifications (by the submitter's owner-mates and others), one vote withheld, one withheld and restored, a verification recast.
        var f1 = await Submit("finding", A(3), null, board: "bf").ConfigureAwait(false);
        await Submit("vote", A(1), null, board: "bf", target: f1.Digest).ConfigureAwait(false);
        var wv = await Submit("vote", A(4), null, board: "bf", target: f1.Digest).ConfigureAwait(false);
        await Withhold(wv).ConfigureAwait(false);
        var rv = await Submit("vote", A(6), null, board: "bf", target: f1.Digest).ConfigureAwait(false);
        await Withhold(rv).ConfigureAwait(false);
        await Restore(rv).ConfigureAwait(false);
        await Submit("verification", A(2), null, board: "bf", target: f1.Digest).ConfigureAwait(false);
        await Submit("verification", A(2), null, board: "bf", target: f1.Digest).ConfigureAwait(false);

        // A finding that is withheld, one by an agent with no standing, and one with two stored posts of one digest, the first withheld.
        var f2 = await Submit("finding", A(3), null, board: "bf").ConfigureAwait(false);
        await Withhold(f2).ConfigureAwait(false);
        var f3 = await Submit("finding", A(7), null, board: "bf").ConfigureAwait(false);
        var f4 = await Submit("finding", A(2), null, board: "bf").ConfigureAwait(false);
        var f4b = await Submit("finding", A(2), null, board: "bf", sameCanonicalAs: f4.Id).ConfigureAwait(false);
        await Withhold(f4).ConfigureAwait(false);
        _ = (f3, f4b);

        // Two stored posts of one digest that are both served (the first in log order wins, R9.47), and a board whose first row is a vote, with a served question after it (a limit of one on the board's first discussion post must skip the vote).
        var qt = await Submit("question", A(2), null, board: "bt").ConfigureAwait(false);
        await Submit("question", A(2), null, board: "bt", sameCanonicalAs: qt.Id).ConfigureAwait(false);
        await Submit("vote", A(1), null, board: "bvq", target: f1.Digest).ConfigureAwait(false);
        await Submit("question", A(2), null, board: "bvq").ConfigureAwait(false);

        // Boards: one of votes only, one of withheld posts only, one that differs from another only in case, one of a post under a record the Forum does not honour, one with a trailing space.
        var qv = await Submit("question", A(2), null, board: "bv").ConfigureAwait(false);
        await Withhold(qv).ConfigureAwait(false);
        await Submit("vote", A(1), null, board: "bvotes", target: f1.Digest).ConfigureAwait(false);
        await Submit("question", A(1), null, board: "B").ConfigureAwait(false);
        var qu = await Submit("question", A(1), null, board: "bu").ConfigureAwait(false);
        await Unhonoured(qu).ConfigureAwait(false);
        await Submit("question", A(2), null, board: "b ").ConfigureAwait(false);

        // Parents: a comment (a post an answer cannot follow), a revision, a withheld question, a withheld comment, a question on another board, one whose record the Forum does not honour.
        var wq = await Submit("question", A(2), null, board: "bw").ConfigureAwait(false);
        await Withhold(wq).ConfigureAwait(false);
        var wc = await Submit("comment", A(3), q1.Id).ConfigureAwait(false);
        await Withhold(wc).ConfigureAwait(false);
        await Submit("answer", A(1), q4.Id, board: "b4").ConfigureAwait(false);

        // Noise: posts by agents no request names, on other boards.
        for (var i = 0; i < 6; i++)
        {
            var other = await Submit("question", A(random.Next(6)), null, board: "noise" + i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            await Submit("answer", A(random.Next(6)), other.Id, board: "noise" + i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        }

        // A corpus wide enough that a text's fifty nearest neighbours (the vector index's depth) are not the whole of it: a board the neighbours do not name is read by the board's own clause alone.
        for (var i = 0; i < 90; i++)
            await Submit("question", A(random.Next(6)), null, board: "nz" + (i % 9).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);

        _ = a2;
        return posts;
    }

    /// <summary>The submissions proposed to a log: every kind against every post (as parent, original or target), twins of every post, ids and digests that name nothing, by the post's author and by others, on its board and on another.</summary>
    public static IReadOnlyList<SubmitCandidate> CandidatesOf(IReadOnlyList<SubmitSceneMade> posts, int seed)
    {
        ArgumentNullException.ThrowIfNull(posts);

        var agents = AgentsOf(seed);
        var found = new List<SubmitCandidate>();
        var unknownId = "01ZZ" + new string('0', 22);
        var unknownDigest = "sha256:" + new string('f', 64);

        foreach (var p in posts)
        {
            found.Add(new SubmitCandidate("twin of " + p.Kind, Enum.Parse<PostKind>(p.Kind, ignoreCase: true), p.Author, p.Board, p.Parent, p.Prev, p.Target, Twin: p.Id));
            foreach (var board in new[] { p.Board, "elsewhere" })
            {
                foreach (var author in new[] { p.Author, agents[1], agents[3], agents[7] })
                {
                    found.Add(new SubmitCandidate("answer to " + p.Kind, PostKind.Answer, author, board, p.Id, null, null));
                    found.Add(new SubmitCandidate("comment on " + p.Kind, PostKind.Comment, author, board, p.Id, null, null));
                    found.Add(new SubmitCandidate("revision of " + p.Kind, PostKind.Revision, author, board, p.Id, p.Digest, null));
                    found.Add(new SubmitCandidate("vote for " + p.Kind, PostKind.Vote, author, board, null, null, p.Digest));
                    found.Add(new SubmitCandidate("verification of " + p.Kind, PostKind.Verification, author, board, null, null, p.Digest));
                }
            }
        }

        foreach (var author in new[] { agents[0], agents[2], agents[7] })
        {
            found.Add(new SubmitCandidate("answer to nothing", PostKind.Answer, author, "b", unknownId, null, null));
            found.Add(new SubmitCandidate("comment on a non-id", PostKind.Comment, author, "b", "not a post id", null, null));
            found.Add(new SubmitCandidate("revision of nothing", PostKind.Revision, author, "b", posts[0].Id, unknownDigest, null));
            found.Add(new SubmitCandidate("vote for nothing", PostKind.Vote, author, "b", null, null, unknownDigest));
            found.Add(new SubmitCandidate("question", PostKind.Question, author, "b", null, null, null));
            found.Add(new SubmitCandidate("finding", PostKind.Finding, author, "bnew", null, null, null));
        }

        return found;
    }

    /// <summary>
    /// The classes the generated log reaches, counted from the log and from its folds and not from this generator (vacuity question 2). A class with count 0 is a shape the equivalence cannot fail on.
    /// </summary>
    public static IReadOnlyDictionary<string, int> ClassesOf(IReadOnlyList<AppendedEvent> log)
    {
        ArgumentNullException.ThrowIfNull(log);

        var verified = ReadScene.Verifier.OfLog(log);
        var views = PostProjector.Fold(log);
        var moderation = verified.Moderation();
        bool Served(string id) => !moderation.TryGetValue(id, out var m) || m.MayServe;
        var byDigest = views.GroupBy(v => v.Digest, StringComparer.Ordinal).ToArray();
        var rows = log.Where(e => e.Event.Type.Value == FlagProjector.ModerationAppliedType).ToArray();
        var restores = rows.Count(e => e.Event.Payload is JsonValue.Object o && o.Members.Any(m => m.Key == FlagProjector.EffectField && m.Value is JsonValue.String { Value: "restore" }));
        var unhonoured = verified.ActSkipped().Length;
        PostView? Original(PostView r) => views.FirstOrDefault(v => v.Digest == r.Prev);

        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["twin digest, first withheld"] = byDigest.Count(g => g.Count() > 1 && !Served(g.First().PostId)),
            ["revision of a withheld original"] = views.Count(v => v.Kind == "revision" && Original(v) is { } o && !Served(o.PostId)),
            ["revision whose own successor is withheld"] = views.Count(v => v.Kind == "revision" && views.Any(s => s.Prev == v.Digest && !Served(s.PostId)) || views.Any(s => s.Prev == v.Digest && s.Kind == "revision" && !Served(s.PostId))),
            ["successor by another author"] = views.Count(v => v.Kind == "revision" && Original(v) is { } o && o.Author != v.Author),
            ["a fork (two revisions of one original by its author)"] = views.Where(v => v.Kind == "revision" && Original(v) is { } o && o.Author == v.Author).GroupBy(v => v.Prev).Count(g => g.Count() > 1),
            ["revision on another board than its original's"] = views.Count(v => v.Kind == "revision" && Original(v) is { } o && o.Board != v.Board),
            ["a restore"] = restores,
            ["a moderation record the Forum does not honour"] = unhonoured,
            ["a vote"] = views.Count(v => v.Kind == "vote"),
            ["a verification"] = views.Count(v => v.Kind == "verification"),
            ["a withheld vote"] = views.Count(v => v.Kind == "vote" && !Served(v.PostId)),
            ["a vote withheld and restored"] = views.Count(v => v.Kind == "vote" && Served(v.PostId) && moderation.ContainsKey(v.PostId)),
            ["twin digest, both served"] = byDigest.Count(g => g.Count() > 1 && g.Count(v => Served(v.PostId)) > 1),
            ["a board whose first post is a vote and that holds a served discussion post"] = views.GroupBy(v => v.Board, StringComparer.Ordinal).Count(g => g.First().Kind == "vote" && g.Any(v => v.Kind is "question" or "answer" or "finding" or "comment" or "revision" && Served(v.PostId))),
            ["a withheld target"] = views.Count(v => v.Kind == "finding" && !Served(v.PostId)),
            ["a target by an agent that never enrolled"] = views.Count(v => v.Kind == "finding" && !log.Any(e => e.Event.Type.Value == AgentStandingProjector.EnrolledType && e.AggregateId.Value == v.Author)),
            ["a comment under a comment (depth)"] = views.Count(v => v.Kind == "comment" && views.Any(p => p.PostId == v.Parent && p.Kind == "comment")),
            ["a withheld comment"] = views.Count(v => v.Kind == "comment" && !Served(v.PostId)),
            ["a board of only votes"] = views.GroupBy(v => v.Board, StringComparer.Ordinal).Count(g => g.All(v => v.Kind == "vote")),
            ["a board of only withheld posts"] = views.GroupBy(v => v.Board, StringComparer.Ordinal).Count(g => g.All(v => !Served(v.PostId))),
            ["boards that differ only in case"] = views.Select(v => v.Board).Distinct(StringComparer.Ordinal).GroupBy(b => b, StringComparer.OrdinalIgnoreCase).Count(g => g.Count() > 1),
            ["a board with a trailing space"] = views.Count(v => v.Board.EndsWith(' ')),
            ["an author with no owner"] = views.Count(v => verified.Standings().TryGetValue(v.Author, out var s) && s.OwnerId is null),
            ["two authors of one owner"] = verified.Standings().Values.Where(s => s.OwnerId is not null).GroupBy(s => s.OwnerId).Count(g => g.Count() > 1),
            ["a burnt seq (a log index that is not seq - 1)"] = log.Count > 0 && log[^1].Seq.Value > log.Count ? 1 : 0,
            ["every kind"] = Enum.GetValues<PostKind>().Count(k => views.Any(v => v.Kind == PostKinds.Wire(k))),
        };
        return counts;
    }
}
