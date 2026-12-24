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

namespace Curia.Application.Tests.Reads;

/// <summary>What <see cref="BoardPageScene"/> built: the posts by role and the moves that land between two pages (errata G92, R14.20).</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record BoardPageBuilt(
    IReadOnlyDictionary<string, SceneMade> Roles, IReadOnlyList<string> Agents,
    Func<Task> LateAppend, Func<Task> LateAppendShort, Func<Task> LateOtherBoard, Func<Task> LateWithholdLater, Func<Task> LateWithholdReturned, Func<Task> LateRestoreAhead, Func<Task> LateDeclare, Func<Task> LateRevision, Func<Task> LateAccept, Func<Task> LateRevisionAhead);

/// <summary>
/// The generator of the board's page (errata G92, R14.20): the boards a walk is compared on, appended to a search scene's log through the store port and the writers the Forum runs, each class counted from the log's own
/// rows by <see cref="BoardPageManifest"/>, and a scene built <c>omitting</c> a class is how that count is shown to go red. The page size of the probes is 3: <c>pg-main</c> is three full pages and a partial one.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class BoardPageScene
{
    /// <summary>The page size the probes walk at.</summary>
    public const int Limit = 3;

    /// <summary>The class names <see cref="ExtendAsync"/> can be asked to omit, and <see cref="BoardPageManifest"/> to find.</summary>
    public static readonly IReadOnlyList<string> Classes =
    [
        "three-pages-and-a-partial", "six-authors", "exactly-limit", "limit-plus-one", "twice-limit", "every-kind", "signals-on-board", "named-withheld", "named-restored", "named-limit-th", "named-limit-plus-one-th",
        "named-twin", "named-ahead", "unhonoured-record", "revision-chain-across-pages", "accepted-answer-other-page", "case-boards", "nfc-boards", "withheld-author-post",
    ];

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private static string IdOf(long n) => "01BP" + ((n * 7919) % 1_000_003).ToString("D22", CultureInfo.InvariantCulture);

    private static string Hex(long n) => n.ToString("x64", CultureInfo.InvariantCulture);

    public static async Task<BoardPageBuilt> ExtendAsync(IEventStore store, SearchSceneBuilt built, SteppingClock clock, int seed, CancellationToken ct, string? omit = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(built);
        ArgumentNullException.ThrowIfNull(clock);

        var details = new InMemoryFlagDetailStore();
        var agents = built.Agents;
        var roles = new Dictionary<string, SceneMade>(StringComparer.Ordinal);
        long counter = seed * 100000L + 70000L;
        bool On(string name) => !string.Equals(omit, name, StringComparison.Ordinal);
        string A(int i) => agents[i % 12];

        async Task AppendRow(string aggregate, string id, string type, string actor, JsonValue.Object payload)
        {
            var version = Require(AggregateVersion.From(Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(aggregate)), ct).ConfigureAwait(false)).Count));
            Require(await store.AppendAsync(Require(AggregateId.Create(aggregate)), version, [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create(type)), Require(ActorId.Create(actor)), payload)], ct).ConfigureAwait(false));
        }

        async Task<SceneMade> Submit(string kind, string author, string board, string? title, string body, string? parent = null, string? prev = null, string? role = null, string? target = null)
        {
            var n = ++counter;
            var id = IdOf(n);
            var digest = "sha256:" + Hex(n);
            var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
            members.Add(new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)));
            members.Add(new("kind", new JsonValue.String(kind)));
            members.Add(new("author", new JsonValue.String(author)));
            // The Forum canonicalizes a board to NFC and stores what it signed over: the payload's board is the canonical form's.
            board = board.Normalize(NormalizationForm.FormC);
            members.Add(new("board", new JsonValue.String(board)));
            if (title is not null) members.Add(new("title", new JsonValue.String(title)));
            if (parent is not null) members.Add(new("parent", new JsonValue.String(parent)));
            if (prev is not null) members.Add(new("prev", new JsonValue.String(prev)));
            if (kind != "vote") members.Add(new("body", new JsonValue.String(body)));
            members.Add(new("code_blocks", new JsonValue.Array([])));
            members.Add(new("refs", kind == "verification"
                ? new JsonValue.Array([new JsonValue.Object([new("kind", new JsonValue.String("url")), new("target", new JsonValue.String("https://example.test/" + n.ToString(CultureInfo.InvariantCulture)))])])
                : new JsonValue.Array([])));
            members.Add(new("tags", new JsonValue.Array([])));
            members.Add(new("content_type", new JsonValue.String(PostEnvelope.RequiredContentType)));
            members.Add(new("created_at", new JsonValue.String("2026-11-30T12:00:00Z")));
            members.Add(new("nonce", new JsonValue.String("bp" + n.ToString(CultureInfo.InvariantCulture))));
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
        }

        async Task Restore(SceneMade post) =>
            Require(await SignedActWriters.Moderate(store, details, clock).RecordAsync(
                PostId.Parse(post.Id), ModerationEffect.Restore, FlagKind.Spam, Rationale.Parse("restored on appeal"), Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));

        async Task Unhonoured(SceneMade subject) =>
            await AppendRow(subject.Id, IdOf(++counter), "moderation.applied", "operator:ops", new JsonValue.Object(
            [
                new("actor_id", new JsonValue.String("operator:ops")), new("adjudicates", new JsonValue.Array([])), new("category", new JsonValue.String("spam")), new("digest", new JsonValue.String(subject.Digest)),
                new("effect", new JsonValue.String("withhold")), new("moderator", new JsonValue.String("human")), new("post_id", new JsonValue.String(subject.Id)), new("rationale", new JsonValue.String("forged by the generator")),
            ])).ConfigureAwait(false);

        async Task Accept(SceneMade question, SceneMade answer) =>
            await AppendRow(question.Id, IdOf(++counter), AcceptanceProjector.AnswerAcceptedType, question.Author,
                new JsonValue.Object([new(AcceptanceProjector.ThreadRootField, new JsonValue.String(question.Id)), new(AcceptanceProjector.AnswerIdField, new JsonValue.String(answer.Id)), new(AcceptanceProjector.AcceptedByField, new JsonValue.String(question.Author))])).ConfigureAwait(false);

        // pg-main: eleven posts, three full pages and a partial one at Limit 3, by six authors, one of whom (A(0)) writes on every page; a question at the head, answers by others, comments, a revision chain whose root is on page 1
        // and whose tip is on page 4, a finding with a vote and a verification on it (never served, never counted), and an accepted answer whose question is on another page.
        if (On("three-pages-and-a-partial"))
        {
            string W(int i) => On("six-authors") ? A(i) : A(0);
            var q = await Submit("question", A(0), "pg-main", "main question", "the question", role: "main-q").ConfigureAwait(false);
            await Submit("answer", W(1), "pg-main", null, "first answer", parent: q.Id, role: "main-a1").ConfigureAwait(false);
            await Submit("comment", W(2), "pg-main", null, "a comment", parent: q.Id, role: "main-c1").ConfigureAwait(false);

            // The revision chain's root is the question on page 1 and its tip the last revision on page 4; omitted, the two revisions are comments.
            var chain = On("revision-chain-across-pages");
            var r1 = chain
                ? await Submit("revision", A(0), "pg-main", null, "question revised", parent: q.Id, prev: q.Digest, role: "main-r1").ConfigureAwait(false)
                : await Submit("comment", A(0), "pg-main", null, "a comment standing where the revision was", parent: q.Id, role: "main-r1").ConfigureAwait(false);
            await Submit("answer", W(3), "pg-main", null, "second answer", parent: q.Id, role: "main-a2").ConfigureAwait(false);
            await Submit("comment", W(4), "pg-main", null, "another comment", parent: q.Id, role: "main-c2").ConfigureAwait(false);
            var f = On("every-kind")
                ? await Submit("finding", W(5), "pg-main", "a finding", "it holds", role: "main-f").ConfigureAwait(false)
                : await Submit("comment", W(5), "pg-main", null, "a comment standing where the finding was", parent: q.Id, role: "main-f").ConfigureAwait(false);
            await Submit("answer", W(1), "pg-main", null, "third answer", parent: q.Id, role: "main-a3").ConfigureAwait(false);
            await Submit("comment", A(0), "pg-main", null, "a comment by the first author", parent: q.Id, role: "main-c3").ConfigureAwait(false);
            if (chain) await Submit("revision", A(0), "pg-main", null, "question revised again", parent: q.Id, prev: r1.Digest, role: "main-r2").ConfigureAwait(false);
            else await Submit("comment", A(0), "pg-main", null, "a comment standing where the second revision was", parent: q.Id, role: "main-r2").ConfigureAwait(false);
            await Submit("comment", W(2), "pg-main", null, "last comment", parent: q.Id, role: "main-last").ConfigureAwait(false);
            if (On("named-ahead")) await Withhold(roles["main-a2"]).ConfigureAwait(false);
            if (On("signals-on-board"))
            {
                await Submit("vote", A(6), "pg-main", null, string.Empty, target: f.Digest, role: "main-vote").ConfigureAwait(false);
                await Submit("verification", A(7), "pg-main", null, "ran it", target: f.Digest, role: "main-verification").ConfigureAwait(false);
            }

            if (On("accepted-answer-other-page")) await Accept(roles["main-q"], roles["main-a3"]).ConfigureAwait(false);
        }

        // Boards of exactly Limit, Limit + 1 and twice Limit posts.
        async Task Plain(string board, int count)
        {
            var q = await Submit("question", A(8), board, board + " question", "the question", role: board + "-question").ConfigureAwait(false);
            for (var i = 1; i < count; i++) await Submit(i % 2 == 0 ? "comment" : "answer", A(8 + i), board, null, "post " + i, parent: q.Id).ConfigureAwait(false);
        }

        if (On("exactly-limit")) await Plain("pg-3", Limit).ConfigureAwait(false);
        if (On("limit-plus-one")) await Plain("pg-4", Limit + 1).ConfigureAwait(false);
        if (On("twice-limit")) await Plain("pg-6", 2 * Limit).ConfigureAwait(false);

        // pg-named: twelve posts; the first, the Limit-th, the Limit + 1-th and one in the middle of the board are withheld; the one in the middle is restored; the last has a twin (the same digest under another id) and its twin is
        // named by a record; a record that is not honoured names a post that stays served.
        if (On("named-withheld") || On("named-limit-th") || On("named-limit-plus-one-th") || On("named-restored") || On("named-twin") || On("unhonoured-record") || On("withheld-author-post"))
        {
            var q = await Submit("question", A(0), "pg-named", "named question", "the question", role: "named-1").ConfigureAwait(false);
            var posts = new List<SceneMade> { q };
            for (var i = 2; i <= 12; i++)
            {
                var post = await Submit(i % 2 == 0 ? "answer" : "comment", A(i), "pg-named", null, "post " + i, parent: q.Id, role: "named-" + i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                posts.Add(post);
            }

            if (On("named-withheld")) await Withhold(posts[0]).ConfigureAwait(false);
            if (On("named-limit-th")) await Withhold(posts[Limit - 1]).ConfigureAwait(false);
            if (On("named-limit-plus-one-th")) await Withhold(posts[Limit]).ConfigureAwait(false);
            if (On("named-restored"))
            {
                await Withhold(posts[6]).ConfigureAwait(false);
                await Restore(posts[6]).ConfigureAwait(false);
            }

            if (On("named-twin"))
            {
                var twin = await Twin(posts[9], "named-twin").ConfigureAwait(false);
                await Withhold(twin).ConfigureAwait(false);
            }

            if (On("unhonoured-record")) await Unhonoured(posts[7]).ConfigureAwait(false);
            if (On("withheld-author-post")) await Withhold(posts[10]).ConfigureAwait(false);
        }

        // Boards that differ only in case and in NFC form.
        if (On("case-boards"))
            foreach (var board in new[] { "Pg-Case", "pg-case" })
                await Plain(board, Limit + 2).ConfigureAwait(false);

        if (On("nfc-boards"))
            foreach (var board in new[] { "café", "café" })
                await Plain(board, Limit + 1).ConfigureAwait(false);

        // What lands between two pages of pg-main.
        var done = new HashSet<string>(StringComparer.Ordinal);
        bool First(string name) => done.Add(name);
        Task Late(string name, Func<Task> act) => First(name) ? act() : Task.CompletedTask;

        Task LateAppend() => Late(nameof(LateAppend), async () => { await Submit("comment", A(1), "pg-main", null, "lands between two pages", parent: roles["main-q"].Id, role: "late-append").ConfigureAwait(false); });
        Task LateAppendShort() => Late(nameof(LateAppendShort), async () => { await Submit("comment", A(1), "pg-4", null, "lands on the board of limit plus one", parent: roles["pg-4-question"].Id, role: "late-append-short").ConfigureAwait(false); });
        Task LateOtherBoard() => Late(nameof(LateOtherBoard), async () => { await Submit("question", A(1), "pg-elsewhere", "elsewhere", "another board").ConfigureAwait(false); });
        Task LateWithholdLater() => Late(nameof(LateWithholdLater), () => Withhold(roles["main-c2"]));
        Task LateWithholdReturned() => Late(nameof(LateWithholdReturned), () => Withhold(roles["main-c1"]));
        Task LateRestoreAhead() => Late(nameof(LateRestoreAhead), () => Restore(roles["main-a2"]));
        Task LateRevision() => Late(nameof(LateRevision), async () => { await Submit("revision", A(0), "pg-main", null, "revised after page one", parent: roles["main-q"].Id, prev: roles["main-r2"].Digest, role: "late-revision").ConfigureAwait(false); });
        Task LateRevisionAhead() => Late(nameof(LateRevisionAhead), async () => { await Submit("revision", roles["main-c2"].Author, "pg-main", null, "a correction of a post on page two, appended after page one was read", parent: roles["main-q"].Id, prev: roles["main-c2"].Digest, role: "late-revision-ahead").ConfigureAwait(false); });
        Task LateAccept() => Late(nameof(LateAccept), () => Accept(roles["main-q"], roles["main-a1"]));

        // A compromise declaration after the first page: A(4)'s key is declared compromised from the post its second comment is, so the post of A(4) on a later page is disputed and the first page is not.
        async Task LateDeclare()
        {
            if (!First(nameof(LateDeclare))) return;
            using var declarer = new InMemoryLifecycleStatementSigner();
            var all = Require(await store.ReadAllAsync(ct).ConfigureAwait(false));
            var fromIndex = all.Select((e, i) => (e, i)).First(x => x.e.Event.Type.Value == PostProjector.PostAcceptedType && x.e.AggregateId.Value == roles["main-c2"].Id).i;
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
            Require(await new DeclareCompromise(store, SignedActWriters.Verifier, clock)
                .DeclareAsync(Typed.Agent(A(4)), Typed.Kid($"q{seed}-k4"), fromIndex, CompromiseReason.OwnerReported, declarer, Require(ActorId.Create("operator:ops")), ct).ConfigureAwait(false));
        }

        return new BoardPageBuilt(roles, agents, LateAppend, LateAppendShort, LateOtherBoard, LateWithholdLater, LateWithholdReturned, LateRestoreAhead, LateDeclare, LateRevision, LateAccept, LateRevisionAhead);
    }
}
