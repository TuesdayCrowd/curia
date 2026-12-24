using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Application.Tests.OperatorActs;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Content;
using Curia.Domain.Credentials;
using Curia.Domain.Keys;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Search;
using Curia.Tests.Shared;

namespace Curia.Application.Tests.Reads;

/// <summary>A post the search scene made, by role.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record SceneMade(string Id, string Digest, string Kind, string Author, string Board, long Number);

/// <summary>What the search scene built: the posts by role, and the agents, so a test can name a query that reaches each class.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record SearchSceneBuilt(
    IReadOnlyList<SceneMade> Posts, IReadOnlyDictionary<string, SceneMade> Roles, IReadOnlyList<string> Agents, Func<Task> Late, string LateDigest, Func<Task> Shift, Func<Task> EmptyTerm, Func<Task> EmptyListing, Func<Task> AuthorShift);

/// <summary>
/// S2's generator (errata G88, H2): a log built through the writers the Forum runs (enrolment, attestation, withholding and its restoration through the signed operator act) and, for a shape the route cannot make, through the store
/// port directly as a log written before R8.78 was: a digest stored twice. Each class of the brief's section 4 is a block below; <see cref="SearchSceneManifest"/> counts every class from the log's own rows, and a
/// scene built <c>omitting</c> a class is how that count is shown to go red (FSS27). Deterministic in its seed.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded generator of test logs: determinism is the point, and nothing here is a secret.")]
public static class SearchScene
{
    /// <summary>The agents of a scene: twelve, of which agent 5 is never attested and agents 1 and 2 share an owner; agent 7 is the prolific author, agent 10 the one whose posts are all withheld between two pages and agent 11 the one whose every post is on the named side.</summary>
    public static IReadOnlyList<string> AgentsOf(int seed) => [.. Enumerable.Range(0, 12).Select(i => $"https://agents.example/q{seed}/a{i}")];

    /// <summary>The class names <see cref="BuildAsync"/> can be asked to omit, and <see cref="SearchSceneManifest"/> to find.</summary>
    public static readonly IReadOnlyList<string> Classes =
    [
        "ties", "depth", "twins", "twins-named", "withheld", "restored", "revision", "stranger-revision", "signals", "annotation", "boards", "case-boards", "prolific-author",
        "tag-case", "tag-equals-token", "dotless-i", "supplementary-letter", "long-term", "title-repeat", "twin-heavy", "twin-slack", "named-large",
        "disputed", "disputed-prefix", "unhonoured-record", "cap-exact", "cap-over", "board-changes", "forged-key", "withheld-signal", "acceptance", "question-revision", "author-changes", "board-of-votes", "answers-one-author",
    ];

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    /// <summary>A post id that is not in <c>seq</c> order (a permutation of the counter), so that a tie broken by post id is told apart from one broken by <c>seq</c>.</summary>
    private static string IdOf(long n) => "01SQ" + ((n * 7919) % 1_000_003).ToString("D22", CultureInfo.InvariantCulture);

    private static string Hex(long n) => n.ToString("x64", CultureInfo.InvariantCulture);

    public static async Task<SearchSceneBuilt> BuildAsync(IEventStore store, int seed, Func<Task>? burn, CancellationToken ct, string? omit = null, int namedLarge = 60, int twinHeavy = 450)
    {
        ArgumentNullException.ThrowIfNull(store);

        var random = new Random(seed);
        var clock = TimeProvider.System;
        var details = new InMemoryFlagDetailStore();
        var agents = AgentsOf(seed);
        var posts = new List<SceneMade>();
        var roles = new Dictionary<string, SceneMade>(StringComparer.Ordinal);
        long counter = seed * 100000L;
        bool On(string name) => !string.Equals(omit, name, StringComparison.Ordinal);

        async Task Burn()
        {
            if (burn is not null && random.Next(4) == 0) await burn().ConfigureAwait(false);
        }

        for (var i = 0; i < agents.Count; i++)
        {
            Require(await new EnrollAgent(store, TestVerifier.Es256, clock).RecordAsync(Typed.Agent(agents[i]), TestKeys.Es256($"q{seed}-k{i}"), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
            if (i == 5) continue;
            Require(await SignedActWriters.Attest(store, clock).RecordAsync(
                AgentId.Parse(agents[i]), Require(OwnerId.Create(i == 2 ? "owner:1" : $"owner:{i}")), verified: true, OwnerVerificationMethod.Manual, "reviewed",
                Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        string A(int i) => agents[i];

        async Task AppendRow(string aggregate, string id, string type, string actor, JsonValue.Object payload)
        {
            var version = Require(AggregateVersion.From(Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(aggregate)), ct).ConfigureAwait(false)).Count));
            Require(await store.AppendAsync(Require(AggregateId.Create(aggregate)), version, [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create(type)), Require(ActorId.Create(actor)), payload)], ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task<SceneMade> Submit(
            string kind, string author, string board, string? title, string? body, string[]? tags = null, string? parent = null, string? prev = null,
            string? target = null, string? result = null, string? duplicateOf = null, string? role = null, string signature = "sig")
        {
            var n = ++counter;
            var id = IdOf(n);
            var digest = "sha256:" + Hex(n);
            var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
            members.Add(new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)));
            members.Add(new("kind", new JsonValue.String(kind)));
            members.Add(new("author", new JsonValue.String(author)));
            members.Add(new("board", new JsonValue.String(board)));
            if (title is not null) members.Add(new("title", new JsonValue.String(title)));
            if (parent is not null) members.Add(new("parent", new JsonValue.String(parent)));
            if (prev is not null) members.Add(new("prev", new JsonValue.String(prev)));
            if (kind != "vote") members.Add(new("body", new JsonValue.String(body ?? "a body")));
            members.Add(new("code_blocks", new JsonValue.Array([])));
            members.Add(new("refs", kind == "verification"
                ? new JsonValue.Array([new JsonValue.Object([new("kind", new JsonValue.String("url")), new("target", new JsonValue.String("https://example.test/" + n.ToString(CultureInfo.InvariantCulture)))])])
                : new JsonValue.Array([])));
            members.Add(new("tags", new JsonValue.Array([.. (tags ?? []).Select(t => (JsonValue)new JsonValue.String(t))])));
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
                new("signature", new JsonValue.String(signature)),
                new("digest", new JsonValue.String(digest)),
                new("author", new JsonValue.String(author)),
                new("board", new JsonValue.String(board)),
                new("kind", new JsonValue.String(kind)),
            };
            if (parent is not null) payload.Add(new("parent", new JsonValue.String(parent)));
            if (prev is not null) payload.Add(new("prev", new JsonValue.String(prev)));
            if (duplicateOf is not null) payload.Add(new("possible_duplicate", new JsonValue.Object([new("of", new JsonValue.String(duplicateOf)), new("cosine_micro", new JsonValue.Number(950_000))])));
            await AppendRow(id, id, PostProjector.PostAcceptedType, author, new JsonValue.Object([.. payload])).ConfigureAwait(false);

            var made = new SceneMade(id, digest, kind, author, board, n);
            posts.Add(made);
            if (role is not null) roles[role] = made;
            return made;
        }

        // A stored duplicate: the same bytes under a new post id, appended through the store port as a log written before R8.78 refused it was (P: twins are byte-identical).
        async Task<SceneMade> Twin(SceneMade of, string role)
        {
            var original = Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(of.Id)), ct).ConfigureAwait(false))[0];
            var members = ((JsonValue.Object)original.Event.Payload).Members;
            var n = ++counter;
            var id = IdOf(n);
            var payload = new JsonValue.Object([.. members.Select(m => m.Key == "post_id" ? new KeyValuePair<string, JsonValue>("post_id", new JsonValue.String(id)) : m)]);
            await AppendRow(id, id, PostProjector.PostAcceptedType, of.Author, payload).ConfigureAwait(false);
            var made = of with { Id = id, Number = n };
            posts.Add(made);
            roles[role] = made;
            return made;
        }

        async Task Withhold(SceneMade post)
        {
            Require(await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(post.Id), Typed.Agent(A(0)), FlagKind.Spam, Rationale.Parse("reported"), asDecided: null, ct).ConfigureAwait(false));
            Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
                PostId.Parse(post.Id), ModerationEffect.Withhold, FlagKind.Spam, Rationale.Parse("upheld, as reported"), Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task Restore(SceneMade post)
        {
            Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
                PostId.Parse(post.Id), ModerationEffect.Restore, FlagKind.Spam, Rationale.Parse("restored on appeal"), Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task Accept(SceneMade question, SceneMade answer) =>
            await AppendRow(
                question.Id, IdOf(++counter), AcceptanceProjector.AnswerAcceptedType, question.Author,
                new JsonValue.Object(
                [
                    new(AcceptanceProjector.ThreadRootField, new JsonValue.String(question.Id)),
                    new(AcceptanceProjector.AnswerIdField, new JsonValue.String(answer.Id)),
                    new(AcceptanceProjector.AcceptedByField, new JsonValue.String(question.Author)),
                ])).ConfigureAwait(false);

        string[] Words(int n, int salt)
        {
            var vocabulary = new[] { "river", "stone", "cache", "queue", "lock", "merge", "yield", "parse", "token", "shard", "index", "cursor", "digest", "epoch", "trace", "probe" };
            return [.. Enumerable.Range(0, n).Select(i => vocabulary[(salt + (i * 7)) % vocabulary.Length])];
        }

        string Text(int words, int salt, params string[] extra) => string.Join(' ', Words(words, salt).Concat(extra));

        // The questions every answer and comment hangs from, on six boards: the boards that differ in case, in a trailing space and in script are the filters' classes.
        var boards = new List<string> { "alpha", "beta" };
        if (On("boards")) boards.Add("ops");
        if (On("case-boards")) { boards.Add("Ops"); boards.Add("b "); boards.Add("\u00dcn\u00ef"); }
        var questions = new List<SceneMade>();
        for (var i = 0; i < 12; i++)
            questions.Add(await Submit("question", A(i % 5), boards[i % boards.Count], Text(3, i, "question", "alpha"), Text(10, i + 1), tags: i % 3 == 0 ? ["Rust", "go"] : ["rust"], role: $"question{i}").ConfigureAwait(false));

        SceneMade Q(int i) => questions[i % questions.Count];

        // ties: three hundred posts that score one for "zeta", so the score is equal and seq decides (the 200 cut falls inside the tie).
        if (On("ties"))
            for (var i = 0; i < 300; i++)
                await Submit("answer", A(i % 7 == 0 ? 3 : i % 7), Q(i).Board, null, Text(4, i, "zeta"), parent: Q(i).Id, role: i == 0 ? "tie-first" : null).ConfigureAwait(false);

        // depth: more than 450 posts of one term in all, scores varying (title, tags, repeats), so the cut at 200 and the 100, 200, 201 around it are all inside the set.
        if (On("depth"))
            for (var i = 0; i < 160; i++)
                await Submit(i % 2 == 0 ? "answer" : "comment", A(i % 9 == 5 ? 6 : i % 9), Q(i + 3).Board, null, Text(3, i + 5, "zeta", i % 3 == 0 ? "zeta" : "kappa"), tags: i % 4 == 0 ? ["zeta"] : null, parent: Q(i + 3).Id).ConfigureAwait(false);

        if (On("title-repeat"))
        {
            await Submit("question", A(0), "alpha", "zeta zeta zeta", Text(5, 1), role: "title-three").ConfigureAwait(false);
            await Submit("question", A(1), "beta", "zeta", Text(5, 2, "zeta", "zeta"), tags: ["zeta"], role: "title-body-tag").ConfigureAwait(false);
        }

        // prolific-author: one agent with three hundred posts (the share cap of Diversify), under one owner.
        if (On("prolific-author"))
            for (var i = 0; i < 300; i++)
                await Submit("comment", A(7), Q(i).Board, null, Text(3, i, "prolific", i % 5 == 0 ? "zeta" : "river"), parent: Q(i).Id).ConfigureAwait(false);

        // Tags of both cases and of two folds; a number that is a tag and a token; the five letters whose tag and term differ, U+017F and a supplementary letter.
        if (On("tag-case"))
        {
            await Submit("answer", A(0), "alpha", null, Text(4, 9, "tagged"), tags: ["Rust", "RUST", "rust"], parent: Q(0).Id, role: "tag-case").ConfigureAwait(false);
            await Submit("answer", A(1), "alpha", null, Text(4, 10, "tagged"), tags: ["rust", "GO"], parent: Q(0).Id, role: "tag-two").ConfigureAwait(false);
        }

        if (On("tag-equals-token"))
            await Submit("answer", A(2), "beta", null, Text(4, 11, "2024"), tags: ["2024"], parent: Q(1).Id, role: "tag-2024").ConfigureAwait(false);

        if (On("dotless-i"))
        {
            await Submit("answer", A(3), "beta", null, "kisa K\u0131sa \u0130stanbul ISTANBUL istanbul", tags: ["\u0130"], parent: Q(1).Id, role: "dotless").ConfigureAwait(false);
            await Submit("answer", A(3), "beta", null, "\u03f4 \u1e9e \u2126 \u212a \u212b \u017f", tags: ["\u03f4", "\u1e9e", "\u2126", "\u212a", "\u212b", "\u017f"], parent: Q(1).Id, role: "folds").ConfigureAwait(false);
        }

        if (On("supplementary-letter"))
            await Submit("answer", A(4), "beta", null, "\U00010400\U00010428 deseret letters and \U0001e900\U0001e922 adlam", tags: ["\U00010400"], parent: Q(1).Id, role: "supplementary").ConfigureAwait(false);

        if (On("long-term"))
        {
            await Submit("answer", A(4), "beta", null, new string('x', 64) + " " + new string('y', 65) + " " + new string('z', 3000), parent: Q(1).Id, role: "long-terms").ConfigureAwait(false);
            await Submit("answer", A(4), "beta", null, "#" + new string('q', 43) + " hash key", tags: ["#" + new string('q', 43)], parent: Q(1).Id, role: "hash-key").ConfigureAwait(false);

            // forged-key (R9.77): a tag spelled as the key a 65-byte term hashes to. A tag is keyed by its folded text and a key that starts with # is always hashed, so the tag does not match the term.
            if (On("forged-key"))
                await Submit("answer", A(4), "beta", null, "a forged key tag", tags: [SearchIndex.Key(new string('y', 65))], parent: Q(1).Id, role: "forged-key").ConfigureAwait(false);
        }

        // duplicates (twins): the first is the target of the dedupe; each shape is a digest stored more than once.
        if (On("twins"))
        {
            var t1 = await Submit("answer", A(2), "alpha", null, Text(4, 20, "twinword", "zeta"), parent: Q(0).Id, role: "twin-a").ConfigureAwait(false);
            await Twin(t1, "twin-a2").ConfigureAwait(false);
            await Twin(t1, "twin-a3").ConfigureAwait(false);
            var t2 = await Submit("answer", A(2), "alpha", null, Text(4, 21, "twinword", "zeta"), parent: Q(0).Id, role: "twin-b").ConfigureAwait(false);
            await Twin(t2, "twin-b2").ConfigureAwait(false);
        }

        if (On("twins-named") && On("twins"))
        {
            // the first withheld; the first served and a later one withheld and restored; two named and one unnamed.
            await Withhold(roles["twin-a"]).ConfigureAwait(false);
            await Withhold(roles["twin-b2"]).ConfigureAwait(false);
            if (On("restored")) await Restore(roles["twin-b2"]).ConfigureAwait(false);
        }

        // twin-heavy: more than two hundred of the best unnamed rows of one query are twins of an earlier row (a log from before R8.78), so the first statement cannot give 200 distinct digests.
        if (On("twin-heavy"))
        {
            for (var i = 0; i < 12; i++)
            {
                var heavy = await Submit("answer", A(i % 4), "beta", "heavyword heavyword", Text(2, i, "heavyword"), parent: Q(1).Id, role: $"heavy{i}").ConfigureAwait(false);
                for (var k = 0; k < twinHeavy / 12; k++) await Twin(heavy, $"heavy{i}-twin{k}").ConfigureAwait(false);
            }
        }

        // twin-slack: a hundred digests stored twice that score best, then a hundred and fifty stored once: three hundred and fifty rows in all, so the first statement (which fetches four hundred) is exhausted and needs no second one, and a statement that fetched only the depth would.
        if (On("twin-slack"))
        {
            for (var i = 0; i < 100; i++)
            {
                var pair = await Submit("answer", A(i % 4), "beta", null, Text(2, i, "mildword", "mildword"), parent: Q(1).Id).ConfigureAwait(false);
                await Twin(pair, $"mild{i}-twin").ConfigureAwait(false);
            }

            for (var i = 0; i < 150; i++)
                await Submit("answer", A(i % 4), "beta", null, Text(2, i + 3, "mildword"), parent: Q(1).Id).ConfigureAwait(false);
        }

        // withheld: the top-scoring post, a restored one, and many matching (the named side past the first chunk).
        if (On("withheld"))
        {
            var top = await Submit("question", A(3), "alpha", "zeta zeta zeta zeta", Text(5, 3, "zeta"), role: "withheld-top").ConfigureAwait(false);
            await Withhold(top).ConfigureAwait(false);
            var mid = await Submit("answer", A(3), "alpha", null, Text(5, 4, "zeta", "zeta"), parent: Q(0).Id, role: "withheld-restored").ConfigureAwait(false);
            await Withhold(mid).ConfigureAwait(false);
            if (On("restored")) await Restore(mid).ConfigureAwait(false);
        }

        if (On("named-large"))
        {
            SceneMade? lastNamed = null;
            for (var i = 0; i < namedLarge; i++)
            {
                lastNamed = await Submit("comment", A(8), "named", null, Text(3, i, "zeta", "namedword"), parent: Q(2).Id).ConfigureAwait(false);
                await Withhold(lastNamed).ConfigureAwait(false);
            }

            // the last of them is restored: a served doc at the far end of the named side (a statement that stops at the thousandth named doc loses it)
            if (lastNamed is not null && On("restored")) await Restore(lastNamed).ConfigureAwait(false);
        }

        // revision: a correction by the original's author (the original is listed beside it), and a revision by a stranger (which is no correction).
        if (On("revision"))
        {
            var original = await Submit("answer", A(1), "alpha", null, Text(4, 30, "revisable", "zeta"), parent: Q(0).Id, role: "revisable").ConfigureAwait(false);
            await Submit("revision", A(1), "alpha", null, Text(4, 31, "revisable", "corrected"), parent: Q(0).Id, prev: original.Digest, role: "correction").ConfigureAwait(false);
            if (On("stranger-revision"))
                await Submit("revision", A(4), "alpha", null, Text(4, 32, "revisable", "stranger"), parent: Q(0).Id, prev: original.Digest, role: "stranger").ConfigureAwait(false);
        }

        // signals: a finding and answers with votes and verifications, by attested agents of one owner and by an unattested one; levels V0, V1 and V2 and a contradiction.
        if (On("signals"))
        {
            var finding = await Submit("finding", A(3), "alpha", "signalword finding", Text(5, 40, "signalword"), role: "finding").ConfigureAwait(false);
            await Submit("vote", A(1), "alpha", null, null, target: finding.Digest).ConfigureAwait(false);
            await Submit("verification", A(2), "alpha", null, null, target: finding.Digest, result: "reproduced").ConfigureAwait(false);
            await Submit("verification", A(5), "alpha", null, null, target: finding.Digest, result: "reproduced").ConfigureAwait(false);
            var answer = await Submit("answer", A(0), "alpha", null, Text(5, 41, "signalword", "zeta"), parent: Q(0).Id, role: "signal-answer").ConfigureAwait(false);
            await Submit("verification", A(4), "alpha", null, null, target: answer.Digest, result: "reproduced").ConfigureAwait(false);
            await Submit("verification", A(6), "alpha", null, null, target: answer.Digest, result: "contradicted").ConfigureAwait(false);
            var question = await Submit("question", A(5), "beta", "signalword question", Text(5, 42, "signalword"), role: "signal-question").ConfigureAwait(false);
            await Submit("vote", A(1), "beta", null, null, target: question.Digest).ConfigureAwait(false);

            // withheld-signal (R10.36): a reproduction that moderation withholds carries no weight, so its answer stays at V0.
            if (On("withheld-signal"))
            {
                var weak = await Submit("answer", A(0), "alpha", null, Text(5, 43, "signalword", "weakword"), parent: Q(0).Id, role: "weak-answer").ConfigureAwait(false);
                var report = await Submit("verification", A(4), "alpha", null, null, target: weak.Digest, result: "reproduced", role: "withheld-report").ConfigureAwait(false);
                await Withhold(report).ConfigureAwait(false);
            }
        }

        // annotation: a post that carries the near-duplicate annotation of the thing it repeats, which Diversify defers.
        if (On("annotation"))
        {
            await Submit("question", A(6), "alpha", "annotated zeta question", Text(5, 50, "zeta"), duplicateOf: roles.TryGetValue("question0", out var q0) ? q0.Digest : null, role: "annotated").ConfigureAwait(false);
            await Submit("question", A(6), "alpha", "annotated zeta question again", Text(5, 51, "zeta"), duplicateOf: roles.TryGetValue("question0", out var q1) ? q1.Digest : null, role: "annotated2").ConfigureAwait(false);
        }

        // acceptance (R9.36, R9.71): a question whose accepted answer has a correction by its author (the answer's author is on no page of the query, and the correction names another question as its parent, so only the author's posts find it), one whose other answer is withheld, and a question revised between two of its answers.
        if (On("acceptance"))
        {
            var accepted = await Submit("question", A(0), "alpha", "accword question", Text(4, 80, "accword"), role: "acc-question").ConfigureAwait(false);
            var answer = await Submit("answer", A(2), "alpha", null, Text(4, 81, "accanswer"), parent: accepted.Id, role: "acc-answer").ConfigureAwait(false);
            if (On("revision"))
                await Submit("revision", A(2), "alpha", null, Text(4, 82, "accanswer", "corrected"), parent: Q(5).Id, prev: answer.Digest, role: "acc-correction").ConfigureAwait(false);
            var dropped = await Submit("answer", A(3), "alpha", null, Text(4, 83, "accanswer"), parent: accepted.Id, role: "acc-withheld-answer").ConfigureAwait(false);
            await Withhold(dropped).ConfigureAwait(false);
            await Accept(accepted, answer).ConfigureAwait(false);
        }

        // answers-one-author (errata G101, R9.91): a question with five answers by one agent, one by a second, and one by a third that moderation withholds and that has no other answer under it, so the served count (6) and the
        // distinct authors (2) differ and a withheld author must not be counted.
        if (On("answers-one-author"))
        {
            var many = await Submit("question", A(4), "alpha", "onewho question", Text(4, 90, "onewho"), role: "one-author-question").ConfigureAwait(false);
            for (var i = 0; i < 5; i++)
                await Submit("answer", A(0), "alpha", null, Text(4, 91 + i, "onewho", $"first{i}"), parent: many.Id, role: $"one-author-answer{i}").ConfigureAwait(false);
            await Submit("answer", A(1), "alpha", null, Text(4, 97, "onewho", "second"), parent: many.Id, role: "one-author-other").ConfigureAwait(false);
            var only = await Submit("answer", A(2), "alpha", null, Text(4, 98, "onewho", "third"), parent: many.Id, role: "one-author-withheld").ConfigureAwait(false);
            await Withhold(only).ConfigureAwait(false);
        }

        // question-revision (R9.71): an answer posted before the question's author revised it, and one posted after.
        if (On("question-revision"))
        {
            var revised = await Submit("question", A(1), "beta", "revword question", Text(4, 84, "revword"), role: "rev-question").ConfigureAwait(false);
            await Submit("answer", A(4), "beta", null, Text(4, 85, "revanswer"), parent: revised.Id, role: "rev-answer-before").ConfigureAwait(false);
            if (On("revision"))
                await Submit("revision", A(1), "beta", "revword question edited", Text(4, 86, "revword"), parent: revised.Id, prev: revised.Digest, role: "rev-revision").ConfigureAwait(false);
            await Submit("answer", A(4), "beta", null, Text(4, 87, "revanswer"), parent: revised.Id, role: "rev-answer-after").ConfigureAwait(false);
        }

        // board-of-votes (R9.55): a board whose only posts are votes names no discussion post, so a filter on it is unmatched.
        if (On("board-of-votes"))
            await Submit("vote", A(1), "votesonly", null, null, target: roles.TryGetValue("question0", out var voted) ? voted.Digest : "sha256:" + new string('0', 64)).ConfigureAwait(false);

        // author-changes (R9.55, R9.82): an author whose every post is withheld between two pages while a new one lands (the author is judged on the current log, not on the bound), and an author whose every post is named, one restored.
        var authorShift = new List<SceneMade>();
        if (On("author-changes"))
        {
            for (var i = 0; i < 3; i++)
                authorShift.Add(await Submit("answer", A(10), "authshift", null, Text(3, i, "authshiftword"), parent: Q(4).Id).ConfigureAwait(false));
            for (var i = 0; i < 3; i++)
            {
                var named = await Submit("comment", A(11), "authnamed", null, Text(3, i + 9, "authnamedword"), parent: Q(4).Id).ConfigureAwait(false);
                await Withhold(named).ConfigureAwait(false);
                if (i == 2 && On("restored")) await Restore(named).ConfigureAwait(false);
            }
        }

        var authorShifted = false;
        async Task AuthorShift()
        {
            if (authorShifted || authorShift.Count == 0) return;
            authorShifted = true;
            foreach (var post in authorShift) await Withhold(post).ConfigureAwait(false);
            await Submit("answer", A(10), "authshift", null, Text(3, 5, "authshiftword"), parent: Q(4).Id).ConfigureAwait(false);
        }

        // disputed (R6.57): an author whose key is declared compromised from the index of their second post. The first post lies below from_index and is no dispute; the posts at and after it are disputed, so search omits
        // them and counts them. The declaration comes last (ingest refuses a post under a compromised key), so every post of the author precedes it.
        if (On("disputed"))
        {
            var header = Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"alg":"ES256","kid":"q{{seed}}-k9","typ":"curia.post+jws"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "..AAAA";
            if (On("disputed-prefix"))
                await Submit("answer", A(9), "alpha", null, Text(3, 60, "zeta", "disputedword"), parent: Q(0).Id, role: "disputed-prefix", signature: header).ConfigureAwait(false);
            var fromIndex = Require(await store.ReadAllAsync(ct).ConfigureAwait(false)).Count;
            for (var i = 0; i < 4; i++)
                await Submit(i % 2 == 0 ? "answer" : "comment", A(9), i < 2 ? "alpha" : "beta", null, Text(3, 61 + i, "zeta", "disputedword"), parent: Q(i).Id, role: $"disputed{i}", signature: header).ConfigureAwait(false);

            using var declarer = new Curia.Application.Tests.InMemory.InMemoryLifecycleStatementSigner();
            var acta = Require(ActaLog.Fold(Require(await store.ReadAllAsync(ct).ConfigureAwait(false))));
            Require(await store.AppendAsync(
                Require(AggregateId.Create(LogEntries.DeclarationKeysAggregate)),
                Require(AggregateVersion.From(acta.DeclarationKeys.Length)),
                [new DomainEvent(Require(EventId.Create(IdOf(++counter))), Require(EventType.Create(LogEntries.DeclarationKeyType)), Require(ActorId.Create("operator:ops")), new JsonValue.Object(
                [
                    new(LogEntries.KidMember, new JsonValue.String(declarer.Kid)),
                    new(LogEntries.JwkMember, declarer.PublicJwk()),
                    new(LogEntries.ValidFromMember, new JsonValue.String(LogLeaf.RenderServerTimestamp(ServerTimestamp.At(clock.GetUtcNow())))),
                ]))],
                ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
            Require(await new DeclareCompromise(store, SignedActWriters.Verifier, clock)
                .DeclareAsync(Typed.Agent(A(9)), Typed.Kid($"q{seed}-k9"), fromIndex, CompromiseReason.OwnerReported, declarer, Require(ActorId.Create("operator:ops")), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        // unhonoured-record (errata G70): moderation records the Forum does not honour, one with no statement and one whose statement and authorization are not the operator-acts key's. Each subject stays served though it is named.
        if (On("unhonoured-record"))
        {
            var bare = await Submit("answer", A(0), "forged", null, Text(3, 70, "zeta", "unhonouredword"), parent: Q(0).Id, role: "unhonoured-bare").ConfigureAwait(false);
            var garbage = await Submit("answer", A(1), "forged", null, Text(3, 71, "zeta", "unhonouredword"), parent: Q(0).Id, role: "unhonoured-garbage").ConfigureAwait(false);
            foreach (var (subject, withStatement) in new[] { (bare, false), (garbage, true) })
            {
                var members = new List<KeyValuePair<string, JsonValue>>
                {
                    new("actor_id", new JsonValue.String("operator:ops")), new("adjudicates", new JsonValue.Array([])), new("category", new JsonValue.String("spam")), new("digest", new JsonValue.String(subject.Digest)),
                    new("effect", new JsonValue.String("withhold")), new("moderator", new JsonValue.String("human")), new("post_id", new JsonValue.String(subject.Id)), new("rationale", new JsonValue.String("forged by the generator")),
                };
                if (withStatement)
                {
                    members.Add(new("statement", new JsonValue.String("{}")));
                    members.Add(new("authorization", new JsonValue.String("x")));
                }

                await AppendRow(subject.Id, IdOf(++counter), "moderation.applied", "operator:ops", new JsonValue.Object([.. members])).ConfigureAwait(false);
            }
        }

        // cap (R9.77): a post of exactly 4,096 distinct keys is indexed whole; one of 4,097 is indexed on its first 4,096 and its last key, captail, is past the cutoff (a kept key repeated after it still counts every occurrence).
        string CapBody(int keys) => string.Join(' ', Enumerable.Range(1, keys).Select(k => "cap" + k.ToString("D5", CultureInfo.InvariantCulture)));
        if (On("cap-exact"))
            await Submit("answer", A(1), "beta", null, CapBody(4096), parent: Q(1).Id, role: "cap-exact").ConfigureAwait(false);
        if (On("cap-over"))
            await Submit("answer", A(1), "beta", null, CapBody(4096) + " captail cap00001", parent: Q(1).Id, role: "cap-over").ConfigureAwait(false);

        // board-changes: three small boards whose continuation page is read after the board changed: a post lands on one and its best is withheld; every post of the others is withheld.
        var shifting = new List<SceneMade>();
        var emptiedTerm = new List<SceneMade>();
        var emptiedListing = new List<SceneMade>();
        if (On("board-changes"))
            for (var i = 0; i < 8; i++)
            {
                shifting.Add(await Submit("answer", A(i % 4), "shifting", null, Text(3, i, "shiftword", i % 2 == 0 ? "shiftword" : "kappa"), parent: Q(3).Id).ConfigureAwait(false));
                emptiedTerm.Add(await Submit("answer", A(i % 4), "emptied", null, Text(3, i + 2, "emptyword"), parent: Q(3).Id).ConfigureAwait(false));
                emptiedListing.Add(await Submit("comment", A(i % 4), "emptied-l", null, Text(3, i + 4), parent: Q(3).Id).ConfigureAwait(false));
            }

        var shifted = false;
        async Task Shift()
        {
            if (shifted || shifting.Count == 0) return;
            shifted = true;
            await Submit("answer", A(0), "shifting", null, Text(3, 99, "shiftword", "shiftword", "shiftword"), parent: Q(3).Id).ConfigureAwait(false);
            await Withhold(shifting[0]).ConfigureAwait(false);
        }

        async Task EmptyAll(List<SceneMade> board)
        {
            foreach (var post in board.ToArray())
                await Withhold(post).ConfigureAwait(false);
            board.Clear();
        }

        // Late: what lands between the first page of a query and the second: a post that matches, and the withholding of a tie that was on the first page.
        var lateDone = false;
        async Task Late()
        {
            if (lateDone) return;
            lateDone = true;
            await Submit("question", A(0), "alpha", "zeta zeta zeta zeta zeta zeta", Text(4, 90, "zeta", "twinword", "heavyword")).ConfigureAwait(false);
            if (roles.TryGetValue("tie-first", out var first)) await Withhold(first).ConfigureAwait(false);
        }

        // the digest the first post Late lands will have: it is the first write after the build, and a digest is its number
        return new SearchSceneBuilt(posts, roles, agents, Late, "sha256:" + Hex(counter + 1), Shift, () => EmptyAll(emptiedTerm), () => EmptyAll(emptiedListing), AuthorShift);
    }
}
