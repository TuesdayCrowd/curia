using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.InMemory;
using Curia.Application.Tests.Ingest;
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

/// <summary>The classes the run produced, by name.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed class CountedClasses
{
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    internal void Note(string name) => _counts[name] = _counts.GetValueOrDefault(name) + 1;

    public int this[string name] => _counts.GetValueOrDefault(name);

    public IReadOnlyDictionary<string, int> All => _counts;
}


/// <summary>
/// The scene's own bookkeeping of what Table 11's counts must be after each act, kept by hand beside the writers and never read from a fold or a ledger: an independent oracle for the equality over the fold.
/// A post is upheld when a flag was raised on it and it is withheld now (a restore naming the flag lifts it; a withhold that names none upholds nothing); a question counts clean unless upheld; an acceptance credits the author of the
/// answer it names, once per thread.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed class CountedModel
{
    internal Dictionary<string, (string Kind, string Author)> Posts { get; } = new(StringComparer.Ordinal);

    internal HashSet<string> Flagged { get; } = new(StringComparer.Ordinal);

    internal HashSet<string> Withheld { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, string> Accepted { get; } = new(StringComparer.Ordinal);

    private bool Upheld(string id) => Flagged.Contains(id) && Withheld.Contains(id);

    /// <summary>The posts of <paramref name="agent"/> that are upheld.</summary>
    public int UpheldFlags(string agent) => Posts.Count(p => p.Value.Author == agent && Upheld(p.Key));

    /// <summary>The questions of <paramref name="agent"/> that are not upheld.</summary>
    public int CleanQuestions(string agent) => Posts.Count(p => p.Value.Author == agent && p.Value.Kind == "question" && !Upheld(p.Key));

    /// <summary>The threads whose standing accepted answer is <paramref name="agent"/>'s.</summary>
    public int AcceptedAnswers(string agent) => Accepted.Values.Count(a => Posts.TryGetValue(a, out var post) && post.Author == agent);
}

/// <summary>
/// The counted standing's generator (errata G94, PL2, PL9, PL14): a seeded run of acts by four enrolled agents, driven through the writers the Forum runs, that stops after every act so a comparator can read the log AT THAT PREFIX. It
/// counts the classes it produced; a class it did not produce makes an equality over it vacuous, so each is asserted nonzero by the caller. The classes (brief section 5 and amendments, the ones a human moderator and the routes can make):
/// plain questions; answers, comments and findings (window-only posts); a question upheld (a record naming a flag) and a post withheld with no flag; a restore naming the flag and one naming none; a dismiss; an upheld answer, an accepted
/// answer later upheld, an accepted answer later withheld; an acceptance repeated on one answer and moved to another (credit moves between two authors); the third clean question upheld and restored, with an attestation toggling
/// verified, unverified and verified; two agents interleaved; and a record naming a flag that was raised on another post than the record's stream is not made (the writers refuse it).
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies; takes only public port types.")]
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded generator of test logs: determinism is the point, and nothing here is a secret.")]
public static class CountedScene
{
    /// <summary>The agents a seeded run enrols.</summary>
    public static IReadOnlyList<string> AgentsOf(int seed) => [.. Enumerable.Range(0, 4).Select(i => $"https://agents.example/c{seed}/a{i}")];

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private sealed record Post(string Id, string Kind, string Author, string? Parent);

    /// <summary>Every class the run is expected to produce at least once over a few seeds.</summary>
    public static IReadOnlyList<string> Expected { get; } =
    [
        "question", "answer", "comment", "finding", "revision", "upheld-question", "withheld-without-flag", "restore-naming-flag", "restore-naming-none", "dismiss",
        "upheld-answer", "accepted-then-upheld", "accepted-then-withheld", "acceptance-repeated", "acceptance-moved", "third-clean-upheld-then-restored", "attestation-toggle",
    ];

    /// <summary>
    /// Runs the scene for <paramref name="seed"/> over <paramref name="store"/> (a log with nothing in it), calling <paramref name="afterAct"/> with the act's name after each one. Returns the classes produced.
    /// </summary>
    public static async Task<CountedClasses> RunAsync(IEventStore store, int seed, Func<string, Task> afterAct, CancellationToken ct, CountedModel? model = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(afterAct);

        var random = new Random(seed);
        var clock = TimeProvider.System;
        var details = new InMemoryFlagDetailStore();
        var agents = AgentsOf(seed);
        var posts = new List<Post>();
        model ??= new CountedModel();
        var flagged = model.Flagged;
        var withheld = model.Withheld;
        var accepted = model.Accepted;
        var touched = new HashSet<string>(StringComparer.Ordinal);
        var classes = new CountedClasses();
        var counter = seed * 10_000;
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 0; i < agents.Count; i++)
        {
            Require(await new EnrollAgent(store, TestVerifier.Es256, clock).RecordAsync(Typed.Agent(agents[i]), TestKeys.Es256($"c{seed}-k{i}"), ct).ConfigureAwait(false));
            owners[agents[i]] = $"owner:c{seed}-{i}";
            Require(await SignedActWriters.Attest(store, clock).RecordAsync(AgentId.Parse(agents[i]), Require(OwnerId.Create(owners[agents[i]])), verified: true, OwnerVerificationMethod.Manual, "reviewed", Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
        }

        await afterAct("enrol").ConfigureAwait(false);

        async Task Append(string aggregate, string id, string type, string actor, JsonValue.Object payload)
        {
            var version = Require(AggregateVersion.From((Require(await store.ReadByAggregateAsync(Require(AggregateId.Create(aggregate)), ct).ConfigureAwait(false))).Count));
            Require(await store.AppendAsync(Require(AggregateId.Create(aggregate)), version,
                [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create(type)), Require(ActorId.Create(actor)), payload)], ct).ConfigureAwait(false));
        }

        async Task<Post> Submit(string kind, string author, string? parent)
        {
            var n = ++counter;
            var id = "01CS" + n.ToString("D22", CultureInfo.InvariantCulture);
            var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
            members.Add(new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)));
            members.Add(new("kind", new JsonValue.String(kind)));
            members.Add(new("author", new JsonValue.String(author)));
            members.Add(new("board", new JsonValue.String("b")));
            if (kind == "question") members.Add(new("title", new JsonValue.String("a question")));
            if (parent is not null) members.Add(new("parent", new JsonValue.String(parent)));
            members.Add(new("body", new JsonValue.String("a body")));
            members.Add(new("code_blocks", new JsonValue.Array([])));
            members.Add(new("refs", new JsonValue.Array([])));
            members.Add(new("tags", new JsonValue.Array([])));
            members.Add(new("content_type", new JsonValue.String(PostEnvelope.RequiredContentType)));
            members.Add(new("created_at", new JsonValue.String("2026-11-27T12:00:00Z")));
            members.Add(new("nonce", new JsonValue.String("n" + n.ToString(CultureInfo.InvariantCulture))));
            var canonical = Require(CanonicalJson.CanonicalizeWithNfc(new JsonValue.Object(members.ToImmutable())));
            var payload = new List<KeyValuePair<string, JsonValue>>
            {
                new("post_id", new JsonValue.String(id)),
                new("canonical", new JsonValue.String(System.Text.Encoding.UTF8.GetString(canonical.Span))),
                new("signature", new JsonValue.String("sig")),
                new("digest", new JsonValue.String("sha256:" + n.ToString("x64", CultureInfo.InvariantCulture))),
                new("author", new JsonValue.String(author)),
                new("board", new JsonValue.String("b")),
                new("kind", new JsonValue.String(kind)),
            };
            if (parent is not null) payload.Add(new("parent", new JsonValue.String(parent)));
            await Append(id, id, PostProjector.PostAcceptedType, author, new JsonValue.Object([.. payload])).ConfigureAwait(false);
            var post = new Post(id, kind, author, parent);
            posts.Add(post);
            model.Posts[id] = (kind, author);
            classes.Note(kind);
            return post;
        }

        string Agent() => agents[random.Next(agents.Count)];

        async Task<bool> Moderate(Post post, ModerationEffect effect)
        {
            var done = await SignedActWriters.Moderate(store, details, clock).RecordAsync(
                PostId.Parse(post.Id), effect, FlagKind.Spam, Rationale.Parse("a reason of the scene"), Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false);
            return done.TryGetValue(out _, out _);
        }

        async Task<bool> Flag(Post post)
        {
            var reporter = agents.First(a => a != post.Author);
            var done = await new RaiseFlag(store, details, clock).RecordAsync(PostId.Parse(post.Id), Typed.Agent(reporter), FlagKind.Spam, Rationale.Parse("reported"), asDecided: null, ct).ConfigureAwait(false);
            return done.TryGetValue(out _, out _);
        }

        // A block of three clean questions by agent 0, so the third clean question exists for the attestation and restore interleavings.
        var first = await Submit("question", agents[0], null).ConfigureAwait(false);
        await afterAct("question").ConfigureAwait(false);
        var second = await Submit("question", agents[0], null).ConfigureAwait(false);
        await afterAct("question").ConfigureAwait(false);
        var third = await Submit("question", agents[0], null).ConfigureAwait(false);
        await afterAct("question").ConfigureAwait(false);

        // The third clean question upheld, restored, with the attestation toggling around it.
        touched.Add(third.Id);
        if (await Flag(third).ConfigureAwait(false)) flagged.Add(third.Id);
        if (await Moderate(third, ModerationEffect.Withhold).ConfigureAwait(false)) { if (flagged.Contains(third.Id)) classes.Note("upheld-question"); withheld.Add(third.Id); }
        await afterAct("withhold-third").ConfigureAwait(false);
        Require(await SignedActWriters.Attest(store, clock).RecordAsync(AgentId.Parse(agents[0]), Require(OwnerId.Create(owners[agents[0]])), verified: false, OwnerVerificationMethod.Manual, "toggle off", Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
        classes.Note("attestation-toggle");
        await afterAct("attest-off").ConfigureAwait(false);
        if (await Moderate(third, ModerationEffect.Restore).ConfigureAwait(false)) { if (flagged.Contains(third.Id)) { classes.Note("restore-naming-flag"); classes.Note("third-clean-upheld-then-restored"); } withheld.Remove(third.Id); }
        await afterAct("restore-third").ConfigureAwait(false);
        Require(await SignedActWriters.Attest(store, clock).RecordAsync(AgentId.Parse(agents[0]), Require(OwnerId.Create(owners[agents[0]])), verified: true, OwnerVerificationMethod.Manual, "toggle on", Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false));
        await afterAct("attest-on").ConfigureAwait(false);
        _ = first;
        _ = second;

        for (var step = 0; step < 40; step++)
        {
            var questions = posts.Where(p => p.Kind == "question").ToArray();
            switch (random.Next(12))
            {
                case 0:
                case 1:
                    await Submit("question", Agent(), null).ConfigureAwait(false);
                    await afterAct("question").ConfigureAwait(false);
                    break;
                case 2:
                case 3:
                {
                    var q = questions[random.Next(questions.Length)];
                    await Submit("answer", agents.Where(a => a != q.Author).ElementAt(random.Next(agents.Count - 1)), q.Id).ConfigureAwait(false);
                    await afterAct("answer").ConfigureAwait(false);
                    break;
                }

                case 4:
                    if (random.Next(2) == 0)
                    {
                        // A revision of the author's own question: a post of another kind, never a question asked.
                        var own = questions[random.Next(questions.Length)];
                        await Submit("revision", own.Author, null).ConfigureAwait(false);
                        await afterAct("revision").ConfigureAwait(false);
                        break;
                    }

                    await Submit("comment", Agent(), posts[random.Next(posts.Count)].Id).ConfigureAwait(false);
                    await afterAct("comment").ConfigureAwait(false);
                    break;
                case 5:
                    await Submit("finding", Agent(), null).ConfigureAwait(false);
                    await afterAct("finding").ConfigureAwait(false);
                    break;
                case 6:
                case 7:
                {
                    // An acceptance by the asker, in the thread root's own stream: a first one, a repeat of the same answer, or a move to another answer of the thread.
                    var answers = posts.Where(p => p.Kind == "answer").ToArray();
                    if (answers.Length == 0) break;
                    var answer = answers[random.Next(answers.Length)];
                    var root = posts.First(p => p.Id == answer.Parent);
                    var was = accepted.GetValueOrDefault(root.Id);
                    await Append(root.Id, "01AC" + (++counter).ToString("D22", CultureInfo.InvariantCulture), AcceptanceProjector.AnswerAcceptedType, root.Author,
                        new JsonValue.Object([new(AcceptanceProjector.ThreadRootField, new JsonValue.String(root.Id)), new(AcceptanceProjector.AnswerIdField, new JsonValue.String(answer.Id)), new(AcceptanceProjector.AcceptedByField, new JsonValue.String(root.Author))])).ConfigureAwait(false);
                    if (was == answer.Id) classes.Note("acceptance-repeated");
                    else if (was is not null) classes.Note("acceptance-moved");
                    accepted[root.Id] = answer.Id;
                    await afterAct("accept").ConfigureAwait(false);
                    break;
                }

                case 8:
                {
                    var candidates = posts.Where(p => p.Kind is "question" or "answer" && !touched.Contains(p.Id)).ToArray();
                    if (candidates.Length == 0) break;
                    var post = candidates[random.Next(candidates.Length)];
                    touched.Add(post.Id);
                    if (!await Flag(post).ConfigureAwait(false)) break;
                    flagged.Add(post.Id);
                    if (!await Moderate(post, ModerationEffect.Withhold).ConfigureAwait(false)) break;
                    withheld.Add(post.Id);
                    if (post.Kind == "question") classes.Note("upheld-question");
                    else
                    {
                        classes.Note("upheld-answer");
                        if (accepted.ContainsValue(post.Id)) classes.Note("accepted-then-upheld");
                    }

                    await afterAct("flag-withhold").ConfigureAwait(false);
                    break;
                }

                case 9:
                {
                    var candidates = posts.Where(p => p.Kind is "question" or "answer" or "comment" && !touched.Contains(p.Id)).ToArray();
                    if (candidates.Length == 0) break;
                    var post = candidates[random.Next(candidates.Length)];
                    touched.Add(post.Id);
                    if (!await Moderate(post, ModerationEffect.Withhold).ConfigureAwait(false)) break;
                    withheld.Add(post.Id);
                    classes.Note("withheld-without-flag");
                    if (accepted.ContainsValue(post.Id)) classes.Note("accepted-then-withheld");
                    await afterAct("withhold-without-flag").ConfigureAwait(false);
                    break;
                }

                case 10:
                {
                    var candidates = posts.Where(p => withheld.Contains(p.Id)).ToArray();
                    if (candidates.Length == 0) break;
                    var post = candidates[random.Next(candidates.Length)];
                    if (!await Moderate(post, ModerationEffect.Restore).ConfigureAwait(false)) break;
                    withheld.Remove(post.Id);
                    classes.Note(flagged.Contains(post.Id) ? "restore-naming-flag" : "restore-naming-none");
                    await afterAct("restore").ConfigureAwait(false);
                    break;
                }

                default:
                {
                    var candidates = posts.Where(p => p.Kind is "question" or "answer" && !touched.Contains(p.Id)).ToArray();
                    if (candidates.Length == 0) break;
                    var post = candidates[random.Next(candidates.Length)];
                    touched.Add(post.Id);
                    if (!await Flag(post).ConfigureAwait(false)) break;
                    flagged.Add(post.Id);
                    if (!await Moderate(post, ModerationEffect.Dismiss).ConfigureAwait(false)) break;
                    classes.Note("dismiss");
                    await afterAct("dismiss").ConfigureAwait(false);
                    break;
                }
            }
        }

        return classes;
    }

    /// <summary>
    /// The comparator (PL2's combined arm, PL9, PL14), over the log as it stands: for each agent, Table 11's facts and the instant T1 was reached from the counted read (<see cref="Curia.Application.Reads.AgentRead"/>) against the whole-log fold
    /// (<see cref="PostureQuery"/> and <see cref="AgentStandingProjector"/>), with and without the findings arm. Returns what differs, each line naming the prefix; counts the reads the fold served (a covered log is never read by it).
    /// </summary>
    public static async Task<(IReadOnlyList<string> Differences, int ServedByFold, int Compared)> CompareAsync(
        Curia.Application.Ports.IPositionedEventReader reader, IEventReader wholeReader, int seed, string prefix, CancellationToken ct, CountedModel? model = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(wholeReader);

        var all = Require(await wholeReader.ReadAllAsync(ct).ConfigureAwait(false));
        var whole = ReadScene.Verifier.OfLog(all);
        var found = new List<string>();
        var folded = 0;
        var compared = 0;
        foreach (var name in AgentsOf(seed))
        {
            var agent = Typed.Agent(name);
            foreach (var options in new[] { new Curia.Application.Reads.AgentReadOptions(Posture: true, Findings: true, Acceptances: true), Curia.Application.Reads.AgentReadOptions.PostureOnly })
            {
                var read = await Curia.Application.Reads.AgentRead.ReadAsync(reader, ReadScene.Verifier, agent, options, ct).ConfigureAwait(false);
                if (read.ServedByFold) folded++;
                compared++;
                var expected = options.Findings ? Require(PostureQuery.Of(whole, agent)) : Require(AgentStandingProjector.PostureOf(whole.Standings(), agent));
                var actual = Require(read.Posture);
                if (expected != actual) found.Add($"{prefix}: {name} facts (findings {options.Findings}): whole {expected}  counted {actual}");

                if (model is not null && actual.QuestionsWithoutUpheldFlags != model.CleanQuestions(name)) found.Add($"{prefix}: {name} clean questions: model {model.CleanQuestions(name)}  counted {actual.QuestionsWithoutUpheldFlags}");
                if (model is not null && actual.UpheldFlags != model.UpheldFlags(name)) found.Add($"{prefix}: {name} upheld flags: model {model.UpheldFlags(name)}  counted {actual.UpheldFlags}");
                if (model is not null && actual.AcceptedAnswers != model.AcceptedAnswers(name)) found.Add($"{prefix}: {name} accepted answers: model {model.AcceptedAnswers(name)}  counted {actual.AcceptedAnswers}");

                var wholeStanding = whole.Standings().GetValueOrDefault(name);
                if (wholeStanding?.ReachedT1At != read.Standing?.ReachedT1At) found.Add($"{prefix}: {name} ReachedT1At: whole {wholeStanding?.ReachedT1At}  counted {read.Standing?.ReachedT1At}");
            }
        }

        return (found, folded, compared);
    }

    /// <summary>A verifier over the test's real ES256 that counts the signatures it is asked to check (PL11): the count is read from <paramref name="calls"/>.</summary>
    public static Curia.Application.Credentials.LifecycleVerifier CountingVerifier(out Func<int> calls)
    {
        var counting = new CountingEs256();
        calls = () => counting.Calls;
        return new Curia.Application.Credentials.LifecycleVerifier(new Dictionary<string, Curia.Canon.Jws.IContentVerifier>(StringComparer.Ordinal) { [TestEs256.Alg] = counting });
    }

    private sealed class CountingEs256 : Curia.Canon.Jws.IContentVerifier
    {
        private readonly TestEs256 _inner = new();
        private int _calls;

        internal int Calls => Volatile.Read(ref _calls);

        public bool Verify(ReadOnlySpan<byte> input, ReadOnlySpan<byte> sig, Curia.Canon.Jws.PublicKeyMaterial key)
        {
            Interlocked.Increment(ref _calls);
            return _inner.Verify(input, sig, key);
        }
    }

    /// <summary>One more signed moderation record by the human operator on <paramref name="postId"/> (a withhold or a restore), through the writer the Forum runs; false when the writer refuses it.</summary>
    public static async Task<bool> ModerateAsync(IEventStore store, string postId, bool withhold, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(postId);

        var done = await SignedActWriters.Moderate(store, new InMemoryFlagDetailStore(), TimeProvider.System).RecordAsync(
            PostId.Parse(postId), withhold ? ModerationEffect.Withhold : ModerationEffect.Restore, FlagKind.Spam, Rationale.Parse("a record the test adds"), Require(ActorId.Create("operator:test")), ct).ConfigureAwait(false);
        return done.TryGetValue(out _, out _);
    }

    /// <summary>
    /// Forges, for every upheld post of the log, the restore a holder of INSERT could write without the operator's key (class 11 and its neighbours): a genuine withhold's statement with its effect changed to <c>restore</c> under the same
    /// authorization (a signature that does not verify), and the same statement's members as the row's own with no statement and no authorization (an unsigned row). Neither is honoured, so the post stays upheld, which the caller's own bookkeeping
    /// (<see cref="CountedModel"/>) says and no fold is asked. Returns how many rows it appended.
    /// </summary>
    public static async Task<int> ForgeRestoresAsync(IEventStore store, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);

        var all = Require(await store.ReadAllAsync(ct).ConfigureAwait(false));
        var forged = 0;
        var n = 0;
        foreach (var record in all.Where(e => e.Event.Type.Value == FlagProjector.ModerationAppliedType && e.Event.Payload is JsonValue.Object).ToArray())
        {
            var payload = (JsonValue.Object)record.Event.Payload;
            if (payload.Members.FirstOrDefault(m => m.Key == "statement").Value is not JsonValue.String statement || !statement.Value.Contains("\"effect\":\"withhold\"", StringComparison.Ordinal)) continue;

            // The link of the stream's honoured records (R6.67 step 4: prev is the log index of the last honoured record of the stream), so that the only thing wrong with the forgery is what the forgery is about.
            var last = -1;
            for (var i = 0; i < all.Count; i++)
                if (all[i].AggregateId.Value == record.AggregateId.Value && all[i].Event.Type.Value == FlagProjector.ModerationAppliedType) last = i;
            var tampered = System.Text.RegularExpressions.Regex.Replace(
                statement.Value.Replace("\"effect\":\"withhold\"", "\"effect\":\"restore\"", StringComparison.Ordinal), "\"prev\":[0-9]+", "\"prev\":" + last.ToString(CultureInfo.InvariantCulture), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            // The row's own members say the same as its statement (a restore), so the only thing wrong with it is the signature the key never made over it.
            var badSignature = new JsonValue.Object([.. payload.Members.Select(m =>
                m.Key == "statement" ? new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String(tampered))
                : m.Value is JsonValue.String { Value: "withhold" } ? new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String("restore"))
                : m)]);
            var parsed = Require(JsonReader.ParseUnrestricted(System.Text.Encoding.UTF8.GetBytes(tampered)));
            var unsigned = (JsonValue.Object)parsed;
            foreach (var row in new[] { badSignature, unsigned })
            {
                var version = Require(AggregateVersion.From(Require(await store.ReadByAggregateAsync(record.AggregateId, ct).ConfigureAwait(false)).Count));
                Require(await store.AppendAsync(record.AggregateId, version,
                    [new DomainEvent(Require(EventId.Create("01FG" + (++n).ToString("D22", CultureInfo.InvariantCulture))), Require(EventType.Create(FlagProjector.ModerationAppliedType)), record.Event.Actor ?? Require(ActorId.Create("operator:test")), row)], ct).ConfigureAwait(false));
                forged++;
            }
        }

        return forged;
    }
}
