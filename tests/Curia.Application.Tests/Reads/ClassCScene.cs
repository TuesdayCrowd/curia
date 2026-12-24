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
using Curia.Domain.Credentials;
using Curia.Domain.Keys;
using Curia.Domain.Content;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Tests.Reads;

/// <summary>A clock a test can set: each reading is one second after the one before, so every row of a log has an instant of its own, and <see cref="Set"/> puts it anywhere (the log's instants then run backwards).</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed class SteppingClock : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            _now = _now.AddSeconds(1);
            return _now;
        }
    }

    /// <summary>The next reading is one second after <paramref name="instant"/>.</summary>
    public void Set(DateTimeOffset instant)
    {
        lock (_gate) _now = instant;
    }

    /// <summary>The instant of the last reading.</summary>
    public DateTimeOffset Last
    {
        get
        {
            lock (_gate) return _now;
        }
    }
}

/// <summary>What the class C scene made, by role: the posts and the agents, so a test can name a request that reaches each class.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record ClassCBuilt(IReadOnlyDictionary<string, SceneMade> Roles, IReadOnlyList<string> Agents, string Reader, Func<Task> Late, Func<Task> LateAccept, Func<Task> LateWithholdAll, Func<Task> LateDeclare);

/// <summary>
/// The generator of the class C reads (errata G87, seventh part, H8(b)): what the boards list and the inbox decide from, appended to a search scene's log, written through the store port and the writers the Forum runs, with the instants of
/// a <see cref="SteppingClock"/> the scene moves backwards once. Each class of the brief's list is a block below; <see cref="ClassCManifest"/> counts every class from the log's own rows, and a scene built <c>omitting</c> a class is how that
/// count is shown to go red. Deterministic in its seed.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class ClassCScene
{
    /// <summary>The class names <see cref="ExtendAsync"/> can be asked to omit, and <see cref="ClassCManifest"/> to find.</summary>
    public static readonly IReadOnlyList<string> Classes =
    [
        "many-boards", "latest-withheld", "board-all-restored", "clock-regression", "named-twin-board", "single-author-twice", "inbox-own-open", "inbox-own-resolved", "inbox-answered-open", "inbox-answered-resolved",
        "inbox-answered-withheld-question", "inbox-answer-withheld", "inbox-accepted-twice", "inbox-exotic-tags", "inbox-many-open", "inbox-twin-questions", "inbox-named-open", "inbox-comment-only", "inbox-revised-answer",
        "inbox-question-revision", "inbox-unnamed-board", "inbox-disputed", "long-board",
    ];

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private static string IdOf(long n) => "01CC" + ((n * 7919) % 1_000_003).ToString("D22", CultureInfo.InvariantCulture);

    private static string Hex(long n) => n.ToString("x64", CultureInfo.InvariantCulture);

    /// <summary>
    /// Appends the class C classes to the log <paramref name="built"/> describes. <paramref name="clock"/> is the clock the store stamps its rows with. The reader the inbox classes are built around is
    /// <see cref="ClassCBuilt.Reader"/> (agent 7: the prolific author of the search scene, T-whatever: the tier is not the point here).
    /// </summary>
    public static async Task<ClassCBuilt> ExtendAsync(IEventStore store, SearchSceneBuilt built, SteppingClock clock, int seed, Func<Task>? burn, CancellationToken ct, string? omit = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(built);
        ArgumentNullException.ThrowIfNull(clock);

        var details = new InMemoryFlagDetailStore();
        var agents = built.Agents;
        var roles = new Dictionary<string, SceneMade>(StringComparer.Ordinal);
        long counter = seed * 100000L + 50000L;
        bool On(string name) => !string.Equals(omit, name, StringComparison.Ordinal);
        string A(int i) => agents[i];

        async Task Burn()
        {
            if (burn is not null) await burn().ConfigureAwait(false);
        }

        async Task AppendRow(string aggregate, string id, string type, string actor, JsonValue.Object payload)
        {
            var version = Require(AggregateVersion.From(Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(aggregate)), ct).ConfigureAwait(false)).Count));
            Require(await store.AppendAsync(Require(AggregateId.Create(aggregate)), version, [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create(type)), Require(ActorId.Create(actor)), payload)], ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        async Task<SceneMade> Submit(string kind, string author, string board, string? title, string body, string[]? tags = null, string? parent = null, string? prev = null, string? role = null, string signature = "sig")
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
            members.Add(new("body", new JsonValue.String(body)));
            members.Add(new("code_blocks", new JsonValue.Array([])));
            members.Add(new("refs", new JsonValue.Array([])));
            members.Add(new("tags", new JsonValue.Array([.. (tags ?? []).Select(t => (JsonValue)new JsonValue.String(t))])));
            members.Add(new("content_type", new JsonValue.String(PostEnvelope.RequiredContentType)));
            members.Add(new("created_at", new JsonValue.String("2026-11-29T12:00:00Z")));
            members.Add(new("nonce", new JsonValue.String("c" + n.ToString(CultureInfo.InvariantCulture))));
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
            await AppendRow(id, id, PostProjector.PostAcceptedType, author, new JsonValue.Object([.. payload])).ConfigureAwait(false);
            var made = new SceneMade(id, digest, kind, author, board, n);
            if (role is not null) roles[role] = made;
            return made;
        }

        async Task<SceneMade> Twin(SceneMade of, string role)
        {
            var original = Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(of.Id)), ct).ConfigureAwait(false))[0];
            var members = ((JsonValue.Object)original.Event.Payload).Members;
            var n = ++counter;
            var id = IdOf(n);
            await AppendRow(id, id, PostProjector.PostAcceptedType, of.Author, new JsonValue.Object([.. members.Select(m => m.Key == "post_id" ? new KeyValuePair<string, JsonValue>("post_id", new JsonValue.String(id)) : m)])).ConfigureAwait(false);
            var made = of with { Id = id, Number = n };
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

        var reader = A(7);

        // many-boards: seventy boards, ten of them with a second author (so the order by posts and then by name, and a list longer than a page, are both in play).
        if (On("many-boards"))
            for (var i = 0; i < 70; i++)
            {
                var board = "mb-" + i.ToString("D3", CultureInfo.InvariantCulture);
                await Submit("question", A(i % 12), board, "many boards question " + i, "a body " + i, role: i == 0 ? "mb-first" : null).ConfigureAwait(false);
                if (i < 10) await Submit("answer", A((i + 5) % 12), board, null, "an answer " + i, parent: roles.TryGetValue("mb-first", out var first) ? first.Id : null).ConfigureAwait(false);
            }

        // latest-withheld: the last post of a board is withheld (the latest instant is then an earlier post's); a board whose every post is withheld and one of them restored.
        if (On("latest-withheld"))
        {
            var q1 = await Submit("question", A(0), "lw", "latest withheld one", "one").ConfigureAwait(false);
            await Submit("question", A(1), "lw", "latest withheld two", "two").ConfigureAwait(false);
            var q3 = await Submit("question", A(2), "lw", "latest withheld three", "three", role: "lw-last").ConfigureAwait(false);
            await Withhold(q3).ConfigureAwait(false);
            _ = q1;
        }

        if (On("board-all-restored"))
        {
            var a = await Submit("question", A(3), "lwr", "all restored one", "one").ConfigureAwait(false);
            var b = await Submit("question", A(4), "lwr", "all restored two", "two").ConfigureAwait(false);
            await Withhold(a).ConfigureAwait(false);
            await Withhold(b).ConfigureAwait(false);
            await Restore(b).ConfigureAwait(false);
        }

        // clock-regression: the clock runs backwards between two posts of a board, so the board's latest instant is its first post's and not its last (the store stamps what its clock says).
        if (On("clock-regression"))
        {
            var t = clock.Last;
            var crq = await Submit("question", A(3), "cr", "clock regression first", "first", role: "cr-q").ConfigureAwait(false);
            clock.Set(t.AddSeconds(-30));
            await Submit("question", A(3), "cr", "clock regression second", "second").ConfigureAwait(false);
            await Submit("answer", A(4), "cr", null, "third", parent: crq.Id).ConfigureAwait(false);
            clock.Set(t.AddSeconds(5));
        }

        // single-author-twice: one author, two posts on one board, and a second author with one.
        if (On("single-author-twice"))
        {
            await Submit("question", A(6), "sat", "twice one", "one").ConfigureAwait(false);
            await Submit("question", A(6), "sat", "twice two", "two").ConfigureAwait(false);
            await Submit("question", A(8), "sat", "twice three", "three").ConfigureAwait(false);
        }

        // named-twin-board: a question and its twin (one digest, two ids), the original withheld; the twin is on the named side though no record names it, and its author has an unnamed post on the board.
        if (On("named-twin-board"))
        {
            var original = await Submit("question", A(9), "ntb", "named twin original", "bytes twice").ConfigureAwait(false);
            await Twin(original, "ntb-twin").ConfigureAwait(false);
            await Submit("question", A(9), "ntb", "named twin neighbour", "an unnamed doc by the same author").ConfigureAwait(false);
            await Withhold(original).ConfigureAwait(false);
        }

        // inbox-own-open / inbox-own-resolved: the reader's own questions, one open and one with an acceptance.
        SceneMade? ownOpen = null;
        if (On("inbox-own-open"))
            ownOpen = await Submit("question", reader, "ib", "own open question", "mine, open", tags: ["rust"], role: "ib-own-open").ConfigureAwait(false);

        SceneMade? ownResolved = null;
        if (On("inbox-own-resolved"))
        {
            ownResolved = await Submit("question", reader, "ib", "own resolved question", "mine, resolved", role: "ib-own-resolved").ConfigureAwait(false);
            var helper = await Submit("answer", A(1), "ib", null, "an answer to the reader's question", parent: ownResolved.Id).ConfigureAwait(false);
            await Accept(ownResolved, helper).ConfigureAwait(false);
        }

        // inbox-answered-*: other agents' questions the reader answered: open; resolved; the question withheld; the answer withheld.
        if (On("inbox-answered-open"))
        {
            var q = await Submit("question", A(0), "ib", "answered open question", "asked by another", tags: ["Rust", "go"], role: "ib-answered-open").ConfigureAwait(false);
            await Submit("answer", reader, "ib", null, "the reader's answer", parent: q.Id).ConfigureAwait(false);
        }

        if (On("inbox-answered-resolved"))
        {
            var q = await Submit("question", A(1), "ib", "answered resolved question", "asked by another, resolved", role: "ib-answered-resolved").ConfigureAwait(false);
            var mine = await Submit("answer", reader, "ib", null, "the reader's answer, accepted", parent: q.Id).ConfigureAwait(false);
            await Accept(q, mine).ConfigureAwait(false);
        }

        if (On("inbox-answered-withheld-question"))
        {
            var q = await Submit("question", A(2), "ib", "answered withheld question", "asked, answered, withheld", role: "ib-answered-withheld-q").ConfigureAwait(false);
            await Submit("answer", reader, "ib", null, "the reader's answer to a withheld question", parent: q.Id).ConfigureAwait(false);
            await Withhold(q).ConfigureAwait(false);
        }

        if (On("inbox-answer-withheld"))
        {
            var q = await Submit("question", A(3), "ib", "answer withheld question", "the reader's answer is withheld", role: "ib-answer-withheld-q").ConfigureAwait(false);
            var mine = await Submit("answer", reader, "ib", null, "a withheld answer by the reader", parent: q.Id).ConfigureAwait(false);
            await Withhold(mine).ConfigureAwait(false);
        }

        // inbox-accepted-twice: an acceptance and then another answer's (the question stays resolved).
        if (On("inbox-accepted-twice"))
        {
            var q = await Submit("question", A(4), "ib", "accepted twice question", "two acceptances", role: "ib-accepted-twice").ConfigureAwait(false);
            var one = await Submit("answer", A(0), "ib", null, "first answer", parent: q.Id).ConfigureAwait(false);
            var two = await Submit("answer", A(1), "ib", null, "second answer", parent: q.Id).ConfigureAwait(false);
            await Accept(q, one).ConfigureAwait(false);
            await Accept(q, two).ConfigureAwait(false);
        }

        // inbox-exotic-tags: questions whose tags are cased, folded and long, and one with no tag, so a request's tags filter reaches each.
        if (On("inbox-exotic-tags"))
        {
            await Submit("question", A(5), "ibtags", "tags dotted capital I", "x", tags: ["İ"], role: "ibtag-dotted").ConfigureAwait(false);
            await Submit("question", A(5), "ibtags", "tags folds", "x", tags: ["ϴ", "ẞ", "Ω", "K", "Å", "ſ"], role: "ibtag-folds").ConfigureAwait(false);
            await Submit("question", A(5), "ibtags", "tags supplementary", "x", tags: ["\U00010400"], role: "ibtag-supplementary").ConfigureAwait(false);
            await Submit("question", A(5), "ibtags", "tags case", "x", tags: ["RUST", "Go"], role: "ibtag-case").ConfigureAwait(false);
            await Submit("question", A(5), "ibtags", "tags none", "x", role: "ibtag-none").ConfigureAwait(false);
            await Submit("question", A(5), "ibtags", "tags long", "x", tags: [new string('t', 120)], role: "ibtag-long").ConfigureAwait(false);
        }

        // inbox-many-open: one hundred and twenty open questions on one board, so a page of 100 has a continuation and the cursor is exercised over three limits.
        if (On("inbox-many-open"))
            for (var i = 0; i < 120; i++)
                await Submit("question", A(8 + (i % 4)), "ibmany", "many open " + i, "body " + i, tags: i % 7 == 0 ? ["seventh"] : null).ConfigureAwait(false);

        // inbox-twin-questions: two stored questions of one digest, both open: both are listed.
        if (On("inbox-twin-questions"))
        {
            var q = await Submit("question", A(6), "ibtwin", "twin question", "bytes twice", role: "ib-twin").ConfigureAwait(false);
            await Twin(q, "ib-twin-2").ConfigureAwait(false);
        }

        // inbox-named-open: thirty withheld questions on a board and one restored, so the named side is read whole and moderation decides each.
        if (On("inbox-named-open"))
        {
            SceneMade? last = null;
            for (var i = 0; i < 30; i++)
            {
                last = await Submit("question", A(10), "ibnamed", "named open " + i, "named " + i).ConfigureAwait(false);
                await Withhold(last).ConfigureAwait(false);
            }

            await Restore(last!).ConfigureAwait(false);
            roles["ib-named-restored"] = last!;
        }

        // inbox-comment-only: the reader commented on a question and answered none: it is open for the reader.
        if (On("inbox-comment-only"))
        {
            var q = await Submit("question", A(11), "ib", "comment only question", "the reader only commented", role: "ib-comment-only").ConfigureAwait(false);
            await Submit("comment", reader, "ib", null, "a comment", parent: q.Id).ConfigureAwait(false);
        }

        // inbox-revised-answer: the reader answered, and then revised its answer (a revision is not an answer): the question counts as answered by the answer.
        if (On("inbox-revised-answer"))
        {
            var q = await Submit("question", A(11), "ib", "revised answer question", "answered then revised", role: "ib-revised-answer").ConfigureAwait(false);
            var mine = await Submit("answer", reader, "ib", null, "first take", parent: q.Id).ConfigureAwait(false);
            await Submit("revision", reader, "ib", null, "second take", parent: q.Id, prev: mine.Digest).ConfigureAwait(false);
        }

        // inbox-question-revision: a question revised by its author: the revision is not a question, the original stays listed.
        if (On("inbox-question-revision"))
        {
            var q = await Submit("question", A(11), "ib", "revised question", "to be revised", role: "ib-revised-question").ConfigureAwait(false);
            await Submit("revision", A(11), "ib", null, "revised question body", parent: q.Id, prev: q.Digest).ConfigureAwait(false);
        }

        // inbox-unnamed-board: a board of other kinds only: a filter on a board whose questions are all others' and whose answers are all the reader's.
        if (On("inbox-unnamed-board"))
        {
            var q = await Submit("question", A(0), "ibalone", "alone question", "alone").ConfigureAwait(false);
            await Submit("answer", reader, "ibalone", null, "the reader's answer", parent: q.Id).ConfigureAwait(false);
        }

        // inbox-disputed: three open questions by an agent whose key is declared compromised between two pages (from its first question's index): their signatures name its kid, so the second and later pages list them disputed.
        if (On("inbox-disputed"))
        {
            var header = Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"alg":"ES256","kid":"q{{seed}}-k1","typ":"curia.post+jws"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "..AAAA";
            for (var i = 0; i < 3; i++)
                await Submit("question", A(1), "ibdis", "disputed question " + i, "signed by a key that is declared compromised later " + i, signature: header, role: "ibdis-" + i).ConfigureAwait(false);
        }

        // long-board: boards named at 3,000 and at 262,144 bytes (ADMIT's cap), each with a question, so a filter on them finds a post and the md5 key of the index's board statement is exercised at its maximum.
        if (On("long-board"))
        {
            await Submit("question", A(2), "L" + new string('x', 2999), "long board three thousand", "a board named at three thousand bytes", role: "long-3000").ConfigureAwait(false);
            await Submit("question", A(4), new string('y', 262_144), "long board at the cap", "a board named at the cap", role: "long-cap").ConfigureAwait(false);
            await Submit("answer", A(5), new string('y', 262_144), null, "an answer on the board at the cap", parent: roles["long-cap"].Id).ConfigureAwait(false);
        }

        // What lands between two pages: a question (open for everyone), an acceptance of the first listed open question, the withholding of every post of the many-open board's first five and a compromise declaration's absence (the
        // disputed class is the search scene's own).
        var lateDone = false;
        async Task Late()
        {
            if (lateDone) return;
            lateDone = true;
            await Submit("question", A(0), "ibmany", "late question", "lands between two pages", role: "ib-late").ConfigureAwait(false);
        }

        var lateAcceptDone = false;
        async Task LateAccept()
        {
            if (lateAcceptDone || !roles.TryGetValue("ib-answered-open", out var q)) return;
            lateAcceptDone = true;
            var answer = await Submit("answer", A(2), "ib", null, "an answer that will be accepted", parent: q.Id).ConfigureAwait(false);
            await Accept(q, answer).ConfigureAwait(false);
        }

        var lateWithheldDone = false;
        async Task LateWithholdAll()
        {
            if (lateWithheldDone) return;
            lateWithheldDone = true;
            foreach (var role in new[] { "mb-first", "ib-own-open", "ib-answered-open", "ib-twin", "ib-twin-2" })
                if (roles.TryGetValue(role, out var post)) await Withhold(post).ConfigureAwait(false);
        }

        // A compromise declaration after the first page: the agent's key is declared compromised from its first post's index, so its posts the inbox lists are disputed on the second page and not on the first. The declaration key
        // is published here (a second one: the search scene's disputed class holds the first, and its signer is gone).
        var declared = false;
        async Task LateDeclare()
        {
            if (declared) return;
            declared = true;
            using var declarer = new Curia.Application.Tests.InMemory.InMemoryLifecycleStatementSigner();
            var all = Require(await store.ReadAllAsync(ct).ConfigureAwait(false));
            var fromIndex = all.Select((e, i) => (e, i)).First(x => x.e.Event.Type.Value == PostProjector.PostAcceptedType && string.Equals(x.e.Event.Actor?.Value, A(1), StringComparison.Ordinal) && x.e.AggregateId.Value == roles.GetValueOrDefault("ibdis-0")?.Id).i;
            var acta = Require(ActaLog.Fold(all));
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
                .DeclareAsync(Typed.Agent(A(1)), Typed.Kid($"q{seed}-k1"), fromIndex, CompromiseReason.OwnerReported, declarer, Require(ActorId.Create("operator:ops")), ct).ConfigureAwait(false));
            await Burn().ConfigureAwait(false);
        }

        return new ClassCBuilt(roles, agents, reader, Late, LateAccept, LateWithholdAll, LateDeclare);
    }
}
