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
using Curia.Domain.Content;
using Curia.Domain.Credentials;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Tests.Shared;

namespace Curia.Application.Tests.Reads;

/// <summary>A post the search scene made, by role.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record SceneMade(string Id, string Digest, string Kind, string Author, string Board, long Number);

/// <summary>What the search scene built: the posts by role, and the agents, so a test can name a query that reaches each class.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record SearchSceneBuilt(IReadOnlyList<SceneMade> Posts, IReadOnlyDictionary<string, SceneMade> Roles, IReadOnlyList<string> Agents, Func<Task> Late);

/// <summary>
/// S2's generator (errata G88, H2): a log built through the writers the Forum runs (enrolment, attestation, withholding and its restoration through the signed operator act) and, for a shape the route cannot make, through the store
/// port directly as a log written before R8.78 was: a digest stored twice. Each class of the brief's section 4 is a block below; <see cref="SearchSceneManifest"/> counts every class from the log's own rows, and a
/// scene built <c>omitting</c> a class is how that count is shown to go red (FSS27). Deterministic in its seed.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded generator of test logs: determinism is the point, and nothing here is a secret.")]
public static class SearchScene
{
    /// <summary>The agents of a scene: ten, of which agent 5 is never attested and agents 1 and 2 share an owner; agent 7 is the prolific author.</summary>
    public static IReadOnlyList<string> AgentsOf(int seed) => [.. Enumerable.Range(0, 10).Select(i => $"https://agents.example/q{seed}/a{i}")];

    /// <summary>The class names <see cref="BuildAsync"/> can be asked to omit, and <see cref="SearchSceneManifest"/> to find.</summary>
    public static readonly IReadOnlyList<string> Classes =
    [
        "ties", "depth", "twins", "twins-named", "withheld", "restored", "revision", "stranger-revision", "signals", "annotation", "boards", "case-boards", "prolific-author",
        "tag-case", "tag-equals-token", "dotless-i", "supplementary-letter", "long-term", "title-repeat", "twin-heavy", "twin-slack", "named-large",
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
            string? target = null, string? result = null, string? duplicateOf = null, string? role = null)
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
                new("signature", new JsonValue.String("sig")),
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
            Require(await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(post.Id), Typed.Agent(A(0)), FlagKind.Spam, Rationale.Parse("reported"), ct).ConfigureAwait(false));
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
        }

        // annotation: a post that carries the near-duplicate annotation of the thing it repeats, which Diversify defers.
        if (On("annotation"))
        {
            await Submit("question", A(6), "alpha", "annotated zeta question", Text(5, 50, "zeta"), duplicateOf: roles.TryGetValue("question0", out var q0) ? q0.Digest : null, role: "annotated").ConfigureAwait(false);
            await Submit("question", A(6), "alpha", "annotated zeta question again", Text(5, 51, "zeta"), duplicateOf: roles.TryGetValue("question0", out var q1) ? q1.Digest : null, role: "annotated2").ConfigureAwait(false);
        }

        // Late: what lands between the first page of a query and the second: a post that matches, and the withholding of a tie that was on the first page.
        async Task Late()
        {
            await Submit("question", A(0), "alpha", "zeta zeta zeta zeta zeta zeta", Text(4, 90, "zeta", "twinword", "heavyword")).ConfigureAwait(false);
            if (roles.TryGetValue("tie-first", out var first)) await Withhold(first).ConfigureAwait(false);
        }

        return new SearchSceneBuilt(posts, roles, agents, Late);
    }
}
