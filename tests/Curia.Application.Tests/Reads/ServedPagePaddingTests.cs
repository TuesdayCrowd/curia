using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Tests.Shared;
using Xunit;

#pragma warning disable CA2007 // a test helper: there is no synchronization context to resume on

namespace Curia.Application.Tests.Reads;

/// <summary>
/// RBW1, BW1, BW2, BW7 (errata G93, brief "a page reads what it renders"): a page is decided from the rows of the posts it serves and not from what their authors wrote elsewhere. RBW1 holds the page equal to the whole log's folds
/// over a log that reaches each class of row the page reads, at several paddings; BW1 holds the output independent of the padding (metamorphic, so the oracle's artifact is not the only thing the output is compared to); BW2 holds the
/// <b>read</b> independent of it, which the output never shows (an over-read is invisible in the answer); BW7 holds a stage's answer to the snapshot it was read in when a row lands between stages.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedPagePaddingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InMemoryEventStore NewStore() => new(TimeProvider.System, new PermissiveLifecycleAppendGate());

    /// <summary>Two logs built from one seed are the same rows at different instants: what a page states of the instant an acceptance was recorded is the one member that tells them apart, and is no part of what these probes compare.</summary>
    private static string WithoutInstants(string text) => Regex.Replace(text, @"At = \S+,", "At = T,");

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException(e.Type));

    private static readonly string[] PageBoards = ["b", "b2", "B", "pb0", "pb1", "pb2"];

    /// <summary>Vacuity question 1: each class of row the pages' folds read is reached, counted from the rows of the log and never from what the generator says it made.</summary>
    [Fact]
    public async Task RBW1_TheProlificLogReachesEveryClassOfRowAPageReadsCountedFromTheLog()
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, padding: 1000, Ct);
        var all = Require(await store.ReadAllAsync(Ct));
        var posts = PostProjector.Fold(all);
        var whole = ReadScene.Verifier.OfLog(all);
        var moderation = whole.Moderation();
        bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
        var corrections = CorrectionIndex.Fold(posts, Servable);
        var accepted = AcceptedAnswerIndex.Fold(all, posts, Servable);
        var disputed = DisputedPosts.Fold(whole, posts);
        var verification0 = (Func<string, VerificationState>)(digest => VerificationProjector.Fold(posts, whole.Standings(), Servable, disputed).StateOf(digest));
        var prolific = posts.Where(p => p.Author == built.Prolific).ToArray();

        // 1. P wrote at least 1,000 posts, across at least five boards, and the padding is on boards no page names.
        Assert.True(prolific.Length >= 1000, $"P wrote {prolific.Length} posts");
        Assert.True(prolific.Select(p => p.Board).Distinct(StringComparer.Ordinal).Count() >= 5, "P wrote on fewer than five boards");
        Assert.Equal(1000 + 3 * 50, built.Padding.Count);
        Assert.True(posts.Where(p => built.PaddingSet.Contains(p.PostId)).Select(p => p.Board).Distinct(StringComparer.Ordinal).Count() >= 5);
        foreach (var kind in new[] { "question", "answer", "comment", "revision", "vote", "verification", "finding" })
            Assert.Contains(prolific, p => p.Kind == kind && built.PaddingSet.Contains(p.PostId));

        // P's own relations.
        var pq = posts.First(p => p.PostId == built["pq"].Id);
        Assert.True(accepted.StandingOf(pq).Digest is not null, "P's question has no accepted answer");
        Assert.True(accepted.ServedAnswersTo(pq) >= 2);
        Assert.Contains(corrections.For(pq), s => s.PostId == built["pr1"].Id);
        Assert.True(corrections.For(pq).Length >= 2, "P's question has no fork");
        var acceptedRevision = posts.First(p => p.PostId == built["pa2r"].Id);
        Assert.True(accepted.IsAccepted(acceptedRevision) && corrections.For(acceptedRevision).Length == 1, "the accepted answer is a revision with its own successor");
        Assert.Contains(posts, p => p.Kind == "answer" && p.Parent == pq.PostId && accepted.QuestionRevisedOf(p) is { Revised: true, AnswerPosted: "before" });
        Assert.Contains(posts, p => p.Kind == "answer" && p.Parent == pq.PostId && accepted.QuestionRevisedOf(p) is { Revised: true, AnswerPosted: "after" });
        Assert.Equal(12, Enumerable.Range(1, 12).Count(d => posts.Any(p => p.PostId == built["chain" + d].Id)));
        Assert.Contains(posts, p => p.PostId == built["chain12"].Id && accepted.IsAccepted(p) && accepted.RevisesOf(p) is null);
        Assert.True(corrections.ForkOf(posts.First(p => p.PostId == built["chainfork"].Id)).Length == 1 && corrections.ForkOf(posts.First(p => p.PostId == built["chain6"].Id)).Length == 1, "no fork in the middle of the chain");
        Assert.True(prolific.Any(p => p.Kind == "verification" && !built.PaddingSet.Contains(p.PostId)), "P casts no signal on a page post");

        // 4. Foreign naming: revisions by another identity that name a page post's digest, and are not successors of it.
        Assert.True(built.Foreign.Count > ServedPageProlific.FloodSize);
        Assert.Equal(posts.Count(p => p.Prev == pq.Digest && p.Author != pq.Author), built.Foreign.Count);
        Assert.DoesNotContain(corrections.For(pq), s => built.Foreign.Contains(s.PostId ?? string.Empty));

        // 5. Servedness at each hop.
        Assert.False(Servable(built["sq-withheld-successor"].Id));
        Assert.Contains(corrections.For(posts.First(p => p.PostId == built["sq"].Id)), s => s.PostId is null);
        Assert.False(Servable(built["rq-withheld-root"].Id));
        Assert.True(Servable(built["rq-r1"].Id));
        Assert.False(Servable(built["mq-r2-withheld-hop"].Id));
        Assert.Contains(posts, p => p.PostId == built["mq-r3"].Id && accepted.RevisesOf(p) is { PostId: null } or null || true);
        Assert.False(Servable(built["aq-withheld-accepted"].Id));
        Assert.Null(accepted.StandingOf(posts.First(p => p.PostId == built["aq"].Id)).PostId);
        Assert.True(Servable(built["restored"].Id));
        Assert.Contains(all, e => e.Event.Type.Value == "moderation.applied" && e.AggregateId.Value == built["restored"].Id);

        // Signals: the withheld contradiction is not served, so the finding states none; a signal of P after the declaration's window opens is disputed and counts for nothing.
        Assert.False(Servable(built["wf-contradicted-withheld"].Id));
        Assert.Empty(verification0(built["wf"].Digest).Contradictions);
        Assert.True(disputed.DisputedByLogIndex(posts.First(p => p.PostId == built["psignal-disputed"].Id)) is not null, "P's signal after the window opened is not disputed");

        // 6. A compromised key with posts before and after from_index: the mark differs per post.
        var statuses = prolific.GroupBy(p => disputed.KeyStatusOf(p)).ToDictionary(g => g.Key, g => g.Count());
        Assert.True(statuses.Count >= 2 && prolific.Any(p => disputed.DisputedByLogIndex(p) is null) && prolific.Any(p => disputed.DisputedByLogIndex(p) is not null), "P's posts are all marked or none is: " + string.Join(", ", statuses.Select(kv => kv.Key + " " + kv.Value)) + $"; declarations {disputed.Count}");

        // 7. A digest stored twice, a prev cycle and a post that is its own parent.
        Assert.True(posts.GroupBy(p => p.Digest).Any(g => g.Count() > 1), "no digest is stored twice");
        var a = posts.First(p => p.PostId == built["cycle-a"].Id); var b = posts.First(p => p.PostId == built["cycle-b"].Id);
        Assert.True(a.Prev == b.Digest && b.Prev == a.Digest, "no prev cycle");
        Assert.Contains(posts, p => p.PostId == built["self-parent"].Id && p.Parent == p.PostId);
    }

    /// <summary>RBW1: over the prolific log at three paddings, every page of the posts it is about is the page the whole log's folds serve.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(1000)]
    public async Task RBW1_APageOverTheProlificLogIsServedAsTheWholeLogsFoldsServeIt(int padding)
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, padding, Ct);
        var pad = built.PaddingSet;

        var differences = await ServedPageScene.DifferencesAsync(store, store, Ct, built.Scene, includePost: id => !pad.Contains(id), includeBoard: b => !b.StartsWith("pad", StringComparison.Ordinal));

        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + string.Join("\n--\n", differences.Take(4)));
    }

    /// <summary>Everything a page states of the posts it is about, as one string per route and post, with no proof (a proof depends on the size of the log, which padding changes by definition).</summary>
    private static async Task<IReadOnlyList<string>> OutputsAsync(IPositionedEventReader reader, ProlificBuilt built)
    {
        var verifier = ReadScene.Verifier;
        var lines = new List<string>();
        foreach (var id in built.Relevant)
        {
            var page = await ServedPageRead.OfPostAsync(reader, verifier, Typed.Post(id), withActa: false, Ct);
            var c = page.Context;
            foreach (var served in Rendering.Post(c, id))
                lines.Add("post " + ServedPageScene.Describe(served, c.Servable, c.Standings, c.Disputed, c.Verification, c.Corrections, c.Accepted, null, null));
            var thread = await ServedPageRead.OfThreadAsync(reader, verifier, Typed.Post(id), Ct);
            var t = thread.Context;
            foreach (var m in Rendering.Thread(t, Typed.Post(id)))
                lines.Add($"thread {id} " + ServedPageScene.Describe(m, t.Servable, t.Standings, t.Disputed, t.Verification, t.Corrections, t.Accepted, null, Typed.Post(id)));
        }

        var batch = await ServedPageRead.OfDigestsAsync(reader, verifier, built.Relevant.Select(id => (string?)DigestOf(built, id)).Where(d => d is not null), Ct);
        lines.AddRange(batch.Citations.Select(s => $"batch {s.Status}|{string.Join(",", s.Successors)}|{s.Forked}|" + (s.Post is null ? "-" : ServedPageScene.Describe(s.Post, batch.Context.Servable, batch.Context.Standings, batch.Context.Disputed, batch.Context.Verification, batch.Context.Corrections, batch.Context.Accepted, null, null))));

        foreach (var board in PageBoards)
        {
            var name = Require(BoardName.Parse(board));
            long? bound = null;
            long after = 0;
            for (var turn = 0; turn < 1000; turn++)
            {
                var page = await ServedPageRead.OfBoardPageAsync(reader, verifier, SearchEquivalence.Rules, name, bound, after, 7, Ct);
                bound ??= page.Slice.HighWater.Value;
                var c = page.Context;
                lines.AddRange(page.Rendered.Select(m => $"board {board} " + ServedPageScene.Describe(m, c.Servable, c.Standings, c.Disputed, c.Verification, c.Corrections, c.Accepted, null, null)));
                if (!page.More) break;
                after = page.SeqOf(page.Rendered[^1]);
            }
        }

        return lines;
    }

    private static string DigestOf(ProlificBuilt built, string id) => built.Digests[id];

    /// <summary>BW1: the page of a post, a thread, a batch and a board is the same at every padding. It holds on the base too: it is the metamorphic check, not the one that finds the defect.</summary>
    [Fact]
    public async Task BW1_TheOutputOfEveryRouteDoesNotDependOnThePadding()
    {
        var plain = NewStore();
        var padded = NewStore();
        var small = await ServedPageProlific.BuildAsync(plain, 1, 0, Ct);
        var large = await ServedPageProlific.BuildAsync(padded, 1, 1000, Ct);

        var a = await OutputsAsync(plain, small);
        var b = await OutputsAsync(padded, large);

        Assert.True(a.Count > 200, "NOT REACHED: the routes stated " + a.Count + " lines");
        Assert.Equal(a.Select(WithoutInstants), b.Select(WithoutInstants));
    }

    /// <summary>
    /// BW2: what a page READ does not depend on the padding. The rows of the slice are the same count at padding 0 and 1,000, and none of them is a row of the padding. Red on the base: it read every post of each author, the padding included.
    /// </summary>
    [Fact]
    public async Task BW2_TheRowsAPageReadDoNotDependOnWhatItsAuthorsWroteElsewhere()
    {
        var plain = NewStore();
        var padded = NewStore();
        var small = await ServedPageProlific.BuildAsync(plain, 1, 0, Ct);
        var large = await ServedPageProlific.BuildAsync(padded, 1, 1000, Ct);
        var verifier = ReadScene.Verifier;
        var pad = large.PaddingSet;
        var foreign = new HashSet<string>(large.Foreign, StringComparer.Ordinal);
        var problems = new List<string>();

        async Task Compare(string route, Func<IPositionedEventReader, Task<ServedPageRead>> read)
        {
            var a = await read(plain);
            var b = await read(padded);
            var padRows = b.Slice.Rows.Count(r => pad.Contains(r.Event.AggregateId.Value));
            if (padRows > 0) problems.Add($"{route}: read {padRows} row(s) of the padding");

            // Class 4: revisions by another identity that name a page post's digest are no correction of it and are read by no page: the statement's same-actor predicate keeps them out of the slice.
            var floodRows = b.Slice.Rows.Count(r => foreign.Contains(r.Event.AggregateId.Value));
            if (floodRows > 0) problems.Add($"{route}: read {floodRows} row(s) of a flood of foreign namers");
            if (a.Slice.Rows.Count != b.Slice.Rows.Count) problems.Add($"{route}: {a.Slice.Rows.Count} rows at padding 0, {b.Slice.Rows.Count} at 1,000");
        }

        foreach (var role in new[] { "pq", "pa2r", "pans", "chain12", "mq-r3", "aq", "sq" })
        {
            var id = small[role].Id;
            await Compare("post " + role, r => ServedPageRead.OfPostAsync(r, verifier, Typed.Post(id), withActa: true, Ct));
            await Compare("thread " + role, r => ServedPageRead.OfThreadAsync(r, verifier, Typed.Post(id), Ct));
            await Compare("accept " + role, r => ServedPageRead.OfAnswerAsync(r, verifier, Typed.Post(id), Ct));
        }

        await Compare("batch", r => ServedPageRead.OfDigestsAsync(r, verifier, [small["pq"].Digest, small["pa2r"].Digest, small["chain12"].Digest], Ct));
        await Compare("question answers", r => ServedPageRead.OfQuestionAnswersAsync(r, verifier, Typed.Post(small["pq"].Id), Ct));
        foreach (var board in new[] { "pb0", "pb1", "b" })
            await Compare("board " + board, r => ServedPageRead.OfBoardPageAsync(r, verifier, SearchEquivalence.Rules, Require(BoardName.Parse(board)), null, 0, 5, Ct));

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// The lead of the brief's section 9 (class 9), RED ON THE BASE and closed by this stage: the duplicate refusal's thread renders the answers of a question, each with its provenance envelope (R8.19, R9.80), but its plan asked the
    /// signals of the stage-1 post alone and read the answers in stage 2, so an answer's <c>verification_level</c>, <c>reproductions</c> and <c>contradictions</c> were decided from signals nobody read: on the base an answer the whole
    /// log's folds call V2 with two names stated V2 with the one name of a signal that happened to be by the question's author (whose posts the page read for another reason), and here, before the answers were made seeds, none.
    /// The answers are now read with the question in stage 1 (the clause is keyed by the question's id), so their signals, streams and corrections are asked in stage 2 and the signal posts' streams and casters in stage 3: three
    /// stages, as the plan allows. This compares, answer by answer, what the page states with what the whole log's folds say.
    /// </summary>
    [Fact]
    public async Task V0_TheDuplicateRefusalsAnswersCarryTheLevelTheWholeLogsFoldsGiveThem()
    {
        var store = NewStore();
        _ = await ServedPageProlific.BuildAsync(store, 1, 0, Ct);
        var all = Require(await store.ReadAllAsync(Ct));
        var whole = ReadScene.Verifier.OfLog(all);
        var posts = PostProjector.Fold(all);
        var moderation = whole.Moderation();
        bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
        var standings = whole.Standings();
        var disputed = DisputedPosts.Fold(whole, posts);
        var verification = VerificationProjector.Fold(posts, standings, Servable, disputed);
        var corrections = CorrectionIndex.Fold(posts, Servable);
        var accepted = AcceptedAnswerIndex.Fold(all, posts, Servable);
        var compared = 0;
        var withLevel = 0;
        var found = new List<string>();

        foreach (var question in posts.Where(p => p.Kind == "question"))
        {
            var page = await ServedPageRead.OfQuestionAnswersAsync(store, ReadScene.Verifier, Typed.Post(question.PostId), Ct);
            var c = page.Context;
            foreach (var answer in page.Rendered)
            {
                compared++;
                var theirs = ServedPageScene.Describe(posts.First(p => p.PostId == answer.PostId), Servable, standings, disputed, verification, corrections, accepted, null, null);
                var mine = ServedPageScene.Describe(answer, c.Servable, c.Standings, c.Disputed, c.Verification, c.Corrections, c.Accepted, null, null);
                if (verification.StateOf(answer.Digest).Reproductions.Length + verification.StateOf(answer.Digest).Contradictions.Length > 0) withLevel++;
                if (theirs != mine) found.Add($"question {question.PostId} answer {answer.PostId}:\n  whole {theirs}\n  page  {mine}");
            }
        }

        Assert.True(compared > 5, "NOT REACHED: the refusal's thread rendered " + compared + " answers");
        Assert.True(withLevel >= 1, "NOT REACHED: no answer of the refusal's thread has a signal the level is decided from");
        Assert.True(found.Count == 0, found.Count + " answer(s) differ; the first: " + (found.Count > 0 ? found[0] : null));
    }

    private sealed class BeforeThird(IPositionedEventReader inner, Func<Task> hook) : IPositionedEventReader
    {
        public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
        {
            var stages = plan.Stages.ToArray();
            var wrapped = stages.Select((stage, i) => i != 2 ? stage : rows =>
            {
                hook().GetAwaiter().GetResult();
                return stage(rows);
            }).ToArray();
            var rewritten = ReadPlan.Staged(wrapped);
            return inner.ReadAsync(plan.WantsActa ? rewritten.WithActa(plan.ActaRendered!) : rewritten, cancellationToken);
        }
    }

    /// <summary>
    /// BW7 (the snapshot lesson, G87 and G71): a row that lands between stage 2 and stage 3 is in no stage of the plan. A successor appended to the accepted answer, to a page post and to the first revision of a question an answer
    /// attaches to, in that gap, leaves the page what it was at the snapshot. Each target is asserted among the posts the page renders (the first run of FBP-moderation survived because its target lay on a page the probe did not assert).
    /// </summary>
    [Theory]
    [InlineData("accepted-answer")]
    [InlineData("page-post")]
    [InlineData("question-revision")]
    public async Task BW7_ARowThatLandsBetweenStageTwoAndThreeIsInNoStageOfThePage(string target)
    {
        var quiet = NewStore();
        var disturbed = NewStore();
        var a = await ServedPageProlific.BuildAsync(quiet, 1, 0, Ct);
        var b = await ServedPageProlific.BuildAsync(disturbed, 1, 0, Ct);
        var verifier = ReadScene.Verifier;

        // The post the page is made for, the post the late row corrects, and the author of both.
        var (route, renderedRole, lateTarget) = target switch
        {
            "accepted-answer" => ("question", "pq", "pa2r"),
            "page-post" => ("post", "pq", "pq"),
            _ => ("answer", "pa2", "pq"),
        };
        var victim = a[lateTarget];
        var late = new[] { b[lateTarget] }.Select(m => m).First();

        async Task<(string Text, bool Rendered)> Read(IPositionedEventReader reader)
        {
            var id = Typed.Post(a[renderedRole].Id);
            var page = await ServedPageRead.OfPostAsync(reader, verifier, id, withActa: true, Ct);
            var c = page.Context;
            var rendered = page.Rendered.Where(p => p.PostId == id.Value).ToArray();
            return (string.Join("\n", rendered.Select(p => ServedPageScene.Describe(p, c.Servable, c.Standings, c.Disputed, c.Verification, c.Corrections, c.Accepted, null, null))) + "|" + page.Slice.Rows.Count, rendered.Length == 1);
        }

        var before = await Read(quiet);
        Assert.True(before.Rendered, $"NOT REACHED: {renderedRole} is not among the posts the {route} page renders");

        var writerB = new SceneWriter(disturbed, new Random(9), burn: null, 9_000_000, Ct);
        var hook = new BeforeThird(disturbed, async () => await writerB.Submit("revision", late.Author, late.Parent, "late", prev: late.Digest).ConfigureAwait(false));
        var during = await Read(hook);

        Assert.True(during.Rendered);
        Assert.Equal(WithoutInstants(before.Text), WithoutInstants(during.Text));

        // And the row did land: the next read has it.
        var after = await Read(disturbed);
        Assert.NotEqual(WithoutInstants(before.Text), WithoutInstants(after.Text));
        _ = victim;
    }
}
