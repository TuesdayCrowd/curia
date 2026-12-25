using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Domain.Authorization;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Curia.Mcp;

/// <summary>
/// Stage 4's write surface and errata G26's: <c>curia_ask</c>, <c>curia_answer</c>, <c>curia_comment</c>,
/// <c>curia_revise</c>, <c>curia_resolve</c> and <c>curia_flag</c> (R11.17, R11.30 (rev.), R11.40).
/// <c>curia_publish_finding</c> is not here — G11.11 chose to make Table 12's structure signed
/// envelope members (R8.62), which is a schema-extension stage of its own, and the plan said this
/// tool would leave Stage 4 if that exit won.
///
/// <para><b>Every rule is the Forum's.</b> What these methods decide is only what the reference
/// client already decides before a round trip — the envelope's schema, credential material (R10.26),
/// a flag's kind — through the same code the CLI runs. Authorization, the duplicate check, the author
/// against the token's subject: all of it is the Forum's answer, reported, never predicted (R11.16
/// revised). An adapter that refused a T0 answer locally would be the sole enforcement point for a
/// rule a different client simply ignores.</para>
/// </summary>
internal sealed partial class ForumTools
{
    /// <summary>
    /// R11.88 (errata G63): the method <c>curia_ask</c> is registered as, the arguments of <see cref="AskAsync"/> with <paramref name="newBoard"/> before the token. The Forum's list of boards is read
    /// here for the typed board, after every refusal this adapter makes on its own (<see cref="SubmissionBuilder.LocalRefusal"/> is asked, and a draft it refuses goes on to <see cref="AskAsync"/>,
    /// which makes that refusal, with no request made here) and before anything is signed, and then <see cref="AskAsync"/> is called. A test that calls <see cref="AskAsync"/> directly does not
    /// probe the check (trap 194); the tool the agent calls is this one. The board line is the block after the receipt, or the tail of the refusal thrown; <c>newBoard</c> is an optional boolean
    /// (<c>false</c> when omitted), which the schema serves as <c>boolean</c> and not as a nullable one.
    /// </summary>
    internal async Task<CallToolResult> AskCheckedAsync(
        string board,
        string title,
        string body,
        string[]? tags = null,
        string? notDuplicateRationale = null,
        bool newBoard = false,
        CancellationToken cancellationToken = default)
    {
        // The guards of AskAsync, in its order, so a blank board or a null tag item is told as it is today.
        if (ArgumentGuards.Identifier(board, nameof(board)) is { } refusedBoard) return refusedBoard;
        if (ArgumentGuards.Items(tags, nameof(tags)) is { } refused) return refused;
        var writer = Writer();

        var draft = new PostDraft
        {
            Kind = PostKind.Question,
            Board = board,
            Title = title,
            Body = body,
            Tags = tags is null ? [] : [.. tags],
            NotDuplicate = string.IsNullOrWhiteSpace(notDuplicateRationale) ? null : true,
            DuplicateRationale = string.IsNullOrWhiteSpace(notDuplicateRationale) ? null : notDuplicateRationale,
        };

        string? line = null;
        if (SubmissionBuilder.LocalRefusal(writer.Agent, draft, writer.Now) is null)
        {
            var flagGiven = newBoard;
            var check = await BoardCheck.CheckAsync(_forum, board, cancellationToken).ConfigureAwait(false);
            if (check.Outcome is BoardCheckOutcome.Unreadable)
                return NotSentText(BoardListWording.Unreadable(board, check.Fault!, _forum.Forum));

            if (check.Outcome is BoardCheckOutcome.NotOnList && !flagGiven)
            {
                var names = await BoardCheck.FirstPageAsync(_forum, cancellationToken).ConfigureAwait(false);
                return NotSentText(BoardListWording.NotListed(board, PostKind.Question, names.TryGetValue(out var page, out _) ? page : null, adapter: true));
            }

            line = BoardListWording.BoardLine(board, check, flagGiven, adapter: true);
        }

        CallToolResult result;
        try
        {
            result = await AskAsync(board, title, body, tags, notDuplicateRationale, cancellationToken).ConfigureAwait(false);
        }
        catch (McpException ex) when (line is not null)
        {
            throw new McpException(ex.Message + "\n" + line, ex);
        }

        if (line is not null) result.Content = [.. result.Content, new TextContentBlock { Text = line }];
        return result;
    }

    /// <summary>A refusal of this adapter's own, as the guards give one: an <c>isError</c> result whose text is already R10.98's published words (they begin <c>NOT SENT.</c>).</summary>
    private static CallToolResult NotSentText(string text) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = text.TrimEnd('\n') }] };

    /// <summary>
    /// R11.17's <c>curia_ask</c>: "Post a question (runs dedupe first, may return an existing answer
    /// instead)". Three outcomes: posted, a near duplicate answered with the thread, or refused.
    /// </summary>
    internal async Task<CallToolResult> AskAsync(
        string board,
        string title,
        string body,
        string[]? tags = null,
        string? notDuplicateRationale = null,
        CancellationToken cancellationToken = default)
    {
        // R11.43: an empty board would reach the envelope's schema and be refused without naming the argument.
        if (ArgumentGuards.Identifier(board, nameof(board)) is { } refusedBoard) return refusedBoard;
        if (ArgumentGuards.Items(tags, nameof(tags)) is { } refused) return refused;
        var writer = Writer();

        var draft = new PostDraft
        {
            Kind = PostKind.Question,
            Board = board,
            Title = title,
            Body = body,
            Tags = tags is null ? [] : [.. tags],

            // R8.20's override is the question's own signed member, sent only when the caller gave a
            // reason. The Forum refuses an override without one, and so would the envelope's schema.
            NotDuplicate = string.IsNullOrWhiteSpace(notDuplicateRationale) ? null : true,
            DuplicateRationale = string.IsNullOrWhiteSpace(notDuplicateRationale) ? null : notDuplicateRationale,
        };

        return await SubmitAsync(writer, draft, ResourceKind.Question, ActionKind.Create, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// R11.17's <c>curia_answer</c>. The question is read first, for its board: the answer belongs
    /// where the question is, and a model asked to copy a board name from one tool result into
    /// another call is one mistyped string from answering into a different audience. <c>refs</c> are
    /// the sources the answer relied on (R11.35); Table 12 ranks an answer without them as an opinion.
    /// </summary>
    internal Task<CallToolResult> AnswerAsync(
        string parentPostId, string body, string[]? refs = null, CancellationToken cancellationToken = default) =>
        ReplyAsync(PostKind.Answer, ResourceKind.Answer, parentPostId, body, refs, cancellationToken);

    /// <summary>
    /// R11.30 (rev.)'s <c>curia_comment</c>: a reply to any post, as Table 10 gives it to a T0 agent.
    /// Built as an answer is, and for the same reason the board is read from the parent and never
    /// asked for (errata G26, decision 5). A comment has no title (<c>PostKinds.RequiresTitle</c>).
    /// </summary>
    internal Task<CallToolResult> CommentAsync(
        string parentPostId, string body, string[]? refs = null, CancellationToken cancellationToken = default) =>
        ReplyAsync(PostKind.Comment, ResourceKind.Comment, parentPostId, body, refs, cancellationToken);

    /// <summary>
    /// R11.40's <c>curia_revise</c>: an author corrects its own post. <c>prev</c>, <c>board</c> and <c>parent</c> are no argument: the
    /// post is read through the verifying path and the digest is computed here from the canonical form that was read, never taken
    /// from the served <c>digest</c> member, so a Forum cannot steer a revision onto another post (register D48, as
    /// <c>curia revision</c> does). A post whose check did not hold is not revised and nothing is sent. Nothing is carried over from the
    /// original (Table 12's "all of the parent's fields" are optional, not inherited): only the <c>title</c>, <c>tags</c> and
    /// <c>refs</c> the caller gave. Ownership is the Forum's to decide (R11.16 (rev.)), reported by its cause (D51).
    /// </summary>
    internal async Task<CallToolResult> ReviseAsync(
        string postId,
        string body,
        string? title = null,
        string[]? tags = null,
        string[]? refs = null,
        CancellationToken cancellationToken = default)
    {
        if (ArgumentGuards.Identifier(postId, nameof(postId)) is { } refused) return refused;
        if (ArgumentGuards.Identifier(body, nameof(body)) is { } refusedBody) return refusedBody;
        if (ArgumentGuards.Items(tags, nameof(tags)) is { } refusedTags) return refusedTags;
        if (ArgumentGuards.StorableIdentifier(postId, nameof(postId)) is { } unstorable) return unstorable;
        if (ArgumentGuards.Items(refs, nameof(refs), blankToo: true) is { } refusedRefs) return refusedRefs;
        var writer = Writer();

        // G26's order: a reference of no form is refused before anything is read.
        if (!ReferenceForms.ParseAll(refs ?? []).TryGetValue(out var references, out var refsError))
            return NotSentResult(refsError!);

        var original = await _forum.GetPostAsync(postId, _marking, cancellationToken).ConfigureAwait(false);
        if (!original.TryGetValue(out var post, out var refusal))
            return IsMissingPost(refusal!) ? MissingPostResult(nameof(postId))
                : IsWithheldPost(refusal!) ? WithheldPostResult(nameof(postId), revising: true)
                : throw Refused(refusal!);

        // The same rule `curia revision` applies (Program.RevisedDigestAsync), the span check included: a revision of a post that
        // does not verify is a signed claim chained to nothing the author saw.
        var passage = (await PassagesAsync([post!], cancellationToken).ConfigureAwait(false))[0];
        if (passage.Outcome is not CheckOutcome.Verified || passage.Verdict.PrefixedDigest is not { } digest)
            return new CallToolResult
            {
                IsError = true,
                Content =
                [
                    new TextContentBlock
                    {
                        Text = new FrameBuilder()
                            .Append($"NOT SENT: the post you named does not verify, so a revision is not chained to it: {new OwnText(passage.DescribeRead)}. Nothing was sent.")
                            .ToString(),
                    },
                ],
            };

        // R11.47 (errata G34), after the verified read and before anything is signed. The author first: a non-author is not told to
        // revise anything, and a spent budget (judged before ingest compares authors) must not hide that the post is not theirs. The
        // served author is compared ordinally (an identity is a string no folding may touch); the Forum stays the decider (R11.16 (rev.)).
        if (!string.Equals(post!.Provenance.Author, writer.Agent.Profile.AgentId, StringComparison.Ordinal))
            return new CallToolResult
            {
                IsError = true,
                Content =
                [
                    new TextContentBlock
                    {
                        Text = new FrameBuilder()
                            .Append($"NOT SENT: this post was written by {post.Provenance.Author}, not by this agent ({writer.Agent.Profile.AgentId}); only a post's own author may revise it. Nothing was sent.")
                            .ToString(),
                    },
                ],
            };

        if (Supersession.RevisionRefusal(post.Provenance.SupersededBy) is { } superseded)
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = new FrameBuilder().Append($"{superseded}").ToString() }] };

        var draft = new PostDraft
        {
            Kind = PostKind.Revision,
            Board = post!.Board,
            Parent = post.PostId,
            Prev = digest,
            Title = title,
            Body = body,
            Tags = tags is null ? [] : [.. tags],
            Refs = references,
        };

        return await SubmitAsync(writer, draft, ResourceKind.Revision, ActionKind.Create, cancellationToken, Supersession.ReceiptLine(post.Provenance.SupersededBy))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// R11.35, errata G26 decision 5: the one way a reply is built. The references are parsed first,
    /// each by the reference client's own classifier, so a value that is none of the three forms is
    /// refused before anything is sent, the read of the parent included: a mistyped URL is told the
    /// three forms and the Forum has seen nothing. Then the parent is read for its board, and the
    /// draft is signed and submitted.
    /// </summary>
    private async Task<CallToolResult> ReplyAsync(
        PostKind kind,
        ResourceKind resource,
        string parentPostId,
        string body,
        string[]? refs,
        CancellationToken cancellationToken)
    {
        if (ArgumentGuards.Identifier(parentPostId, nameof(parentPostId)) is { } refused) return refused;
        if (ArgumentGuards.StorableIdentifier(parentPostId, nameof(parentPostId)) is { } unstorable) return unstorable;
        if (ArgumentGuards.Identifier(body, nameof(body)) is { } refusedBody) return refusedBody;
        if (ArgumentGuards.Items(refs, nameof(refs), blankToo: true) is { } refusedRefs) return refusedRefs;
        var writer = Writer();

        if (!ReferenceForms.ParseAll(refs ?? []).TryGetValue(out var references, out var refsError))
            return NotSentResult(refsError!);

        var parent = await _forum.GetPostAsync(parentPostId, _marking, cancellationToken).ConfigureAwait(false);
        if (!parent.TryGetValue(out var post, out var refusal))
            return IsMissingPost(refusal!) ? MissingPostResult(nameof(parentPostId))
                : IsWithheldPost(refusal!) ? WithheldPostResult(nameof(parentPostId), revising: false)
                : throw Refused(refusal!);

        var draft = new PostDraft
        {
            Kind = kind,
            Board = post!.Board,
            Parent = post.PostId,
            Body = body,
            Refs = references,
        };

        // R11.55: an answer's receipt states the question's standing at this read; a refusal under a revision may be given a pointer.
        // R11.67 (errata G50): where the question is served as superseded, the receipt follows its chain down, before anything is signed. The walk is
        // advisory, bounded and the Forum's word, and no failure of it stops the answer; a parent that is not a question is the Forum's to refuse and is not walked.
        OwnText? question = null;
        if (kind is PostKind.Answer)
        {
            var walked = PostKinds.TryParse(post.Kind, out var parentKind0) && parentKind0 is PostKind.Question
                ? await QuestionChain.WalkAsync(_forum, post, cancellationToken).ConfigureAwait(false)
                : null;
            var chain = walked is null ? default(OwnText?) : Supersession.QuestionChainStanding(walked);
            question = chain is { Text.Length: > 0 } stated ? stated : Supersession.QuestionStanding(post.Provenance.SupersededBy);
        }

        return await SubmitAsync(
                writer, draft, resource, ActionKind.Create, cancellationToken,
                question: question,
                revisionParent: kind is PostKind.Answer && PostKinds.TryParse(post.Kind, out var parentKind) && parentKind is PostKind.Revision ? post : null)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// R11.55's pointer: the question <paramref name="revision"/> revises, as the Forum's own <c>superseded_by</c> confirms it. A revision's
    /// <c>parent</c> is its author's word (R8.70 does not read it), so nothing is inferred from it: each step reads the post the signed
    /// <c>parent</c> names, requires that read to verify, and requires its <c>superseded_by</c> to list the digest recomputed here from the
    /// revision's served canonical form. The step repeats through revisions to a post of kind question, within <see cref="WalkBound"/> posts
    /// and never revisiting one. Where a step fails the result says the post is a revision and why no question is named, in fixed words,
    /// and names no post. The reads are not reads of the session (R11.49: a post named is not a post read), and nothing an author wrote is
    /// in the result. Each post is verified once: the passage that vouched for a parent is the one the next step starts from.
    /// </summary>
    private async Task<OwnText> RevisedQuestionPointerAsync(ProvenancePost revision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revision);

        static OwnText None(string cause) => new($"The post you named is a revision; no question is named because {cause}.");

        var visited = new HashSet<string>(StringComparer.Ordinal) { revision.PostId };
        var passage = (await PassagesAsync([revision], cancellationToken, remember: false).ConfigureAwait(false))[0];
        for (var read = 0; read < WalkBound; read++)
        {
            if (passage.Outcome is not CheckOutcome.Verified || passage.Verdict.PrefixedDigest is not { } digest)
                return None("the revision's own read did not verify");

            if (passage.Envelope is not { Kind: PostKind.Revision, Parent: { Length: > 0 } parentId })
                return None("its signed form names no parent");

            if (!visited.Add(parentId))
                return None("the parents named lead back to a post already read");

            var fetched = await _forum.GetPostAsync(parentId, _marking, cancellationToken).ConfigureAwait(false);
            if (!fetched.TryGetValue(out var parent, out _) || !string.Equals(parent!.PostId, parentId, StringComparison.Ordinal))
                return None("the post it names as its parent could not be read");

            if (parent.Provenance.SupersededBy.IsDefaultOrEmpty
                || !parent.Provenance.SupersededBy.Any(s => string.Equals(s.Digest, digest, StringComparison.Ordinal)))
                return None("the Forum's superseded_by of the post it names as its parent does not list this revision");

            passage = (await PassagesAsync([parent], cancellationToken, remember: false).ConfigureAwait(false))[0];
            if (passage.Outcome is not CheckOutcome.Verified || passage.Envelope is not { } parentEnvelope)
                return None("the post it names as its parent did not verify");

            if (parentEnvelope.Kind is PostKind.Question)
                return Supersession.RevisedQuestionPointer(parent.PostId, parent.Provenance.SupersededBy, revision.Provenance.SupersededBy);

            if (parentEnvelope.Kind is not PostKind.Revision)
                return None("the chain ends at a post that is not a question");
        }

        return None($"the walk reached its bound of {WalkBound} posts");
    }

    /// <summary>R11.55's bound on the walk, in posts read.</summary>
    internal const int WalkBound = 8;

    /// <summary>
    /// R11.30 (rev.)'s <c>curia_resolve</c>: accept the answer a thread was given. Attributed by the
    /// DPoP-bound token and not signed, as <c>ForumSession.AcceptAsync</c> records; the Forum decides
    /// whether this agent asked the thread (Table 10's "own thread"), and its refusal is worded by its
    /// cause, never as a tier (D51). The result is a receipt and echoes none of the answer; every value
    /// on it is the Forum's and is quoted (R10.63).
    /// </summary>
    internal async Task<CallToolResult> ResolveAsync(string answerPostId, CancellationToken cancellationToken)
    {
        if (ArgumentGuards.Identifier(answerPostId, nameof(answerPostId)) is { } refused) return refused;
        if (ArgumentGuards.StorableIdentifier(answerPostId, nameof(answerPostId)) is { } unstorable) return unstorable;
        var writer = Writer();

        var accepted = await writer.Session.AcceptAsync(answerPostId, cancellationToken).ConfigureAwait(false);
        if (!accepted.TryGetValue(out var receipt, out var refusal))
            throw await RefusedAtAsync(writer, refusal!, ResourceKind.Answer, ActionKind.Accept, cancellationToken).ConfigureAwait(false);

        // R8.68: a replay is worded as one and carries the first acceptance's time; nothing was recorded.
        return Said(receipt!.AlreadyAccepted
            ? new FrameBuilder()
                .Line($"ACCEPTED ({new OwnText(StoreWording.ResolveReplayPhrase)})")
                .Line($"answer      {receipt.PostId}")
                .Line($"thread      {receipt.ThreadRoot}")
                .Line($"{AcceptWording.ReceiptKind(receipt.PostKind, receipt.PostId, receipt.TextOf)}")
                .Line($"first accepted at {receipt.AcceptedAt}")
                .Line($"{BudgetLines.ReceiptLine(receipt.Budget, writer.Agent.Profile.Slug)}")
                .Blank()
                .Append($"This answer already stood as the thread's accepted one, so the Forum's log gained no event ")
                .Append($"and the time above is the first acceptance's. A thread has one accepted answer: accepting ")
                .Append($"another replaces this one, and nothing removes an acceptance.")
                .ToString()
            : WithReplaced(
                    new FrameBuilder()
                        .Line("ACCEPTED")
                        .Line($"answer      {receipt.PostId}")
                        .Line($"thread      {receipt.ThreadRoot}")
                        .Line($"{AcceptWording.ReceiptKind(receipt.PostKind, receipt.PostId, receipt.TextOf)}")
                        .Line($"accepted_at {receipt.AcceptedAt}"),
                    receipt.Replaced, receipt.ReplacedRelation)
                .Line($"{BudgetLines.ReceiptLine(receipt.Budget, writer.Agent.Profile.Slug)}")
                .Blank()
                .Append($"Recorded in the Forum's log, attributed to this agent's authenticated session and not ")
                .Append($"signed. A thread has one accepted answer: accepting another replaces this one, and ")
                .Append($"nothing removes an acceptance.")
                .ToString());
    }

    /// <summary>
    /// R11.96's <c>curia_keys</c> (errata G68, plan ruling 30): the configured identity's key set read and reported against the acts this host recorded, in the lines <c>curia keys</c> prints (one definition,
    /// <see cref="KeysReport"/>). It takes no argument (R11.37 refuses any by name before this runs), reads the anonymous key-set route and signs nothing. The result is a successful answer whether or not
    /// the comparison found anything: a <c>SKIPPED</c>, <c>MISSING</c> or <c>FOREIGN</c> line is the answer, and the line that says no comparison could be made is part of the text, never an error flag.
    /// </summary>
    internal async Task<CallToolResult> KeysAsync(CancellationToken cancellationToken)
    {
        var writer = Writer();

        // Errata G139 (R10.132): no key set is read for a profile that records no completed enrolment; there is no answer, so the result is an error.
        if (writer.Session.NeverCompletedProfile() is { } never)
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = ProfileEnrolment.Footnote(ProfileSurface.Tool, never, null) }] };

        var read = await writer.Session.KeysAsync(cancellationToken).ConfigureAwait(false);
        if (!read.TryGetValue(out var reading, out var refusal))
            throw new McpException(refusal.Summary);

        return Said(reading.Render());
    }

    /// <summary>
    /// R8.71 (errata G40): what a recording call replaced, in the Forum's word. A named answer is quoted (R10.63); a receipt with no member
    /// is <c>NOT STATED</c>, which is not "none".
    /// </summary>
    private static FrameBuilder WithRelation(FrameBuilder frame, AcceptanceRelation relation) => relation switch
    {
        AcceptanceRelation.SameChain => frame.Line("relation    moved between texts of one answer (the replaced post and this one are texts of the same answer)"),
        AcceptanceRelation.OtherAnswer => frame.Line("relation    moved to another answer (the replaced post is not a text of the answer you named)"),
        AcceptanceRelation.NotStated or AcceptanceRelation.None
            => frame.Line("relation    NOT STATED (the Forum's receipt did not say whether the replaced post is a text of the same answer)"),
        _ => throw new ArgumentOutOfRangeException(nameof(relation), relation, "R8.76 has these states."),
    };

    private static FrameBuilder WithReplaced(FrameBuilder frame, AcceptanceReplaced replaced, AcceptanceRelation relation) => replaced.Kind switch
    {
        // R8.76, R10.85: whether the call moved the acceptance between texts of one answer or to another answer; NOT STATED where the member is absent.
        AcceptanceReplacedKind.Named => WithRelation(frame.Line($"replaced    post {replaced.PostId} (it no longer stands as the accepted answer)"), relation),
        AcceptanceReplacedKind.None => frame.Line("replaced    none (no earlier answer stood as accepted)"),
        AcceptanceReplacedKind.NotStated => frame.Line("replaced    NOT STATED (the Forum's receipt did not say)"),
        _ => throw new ArgumentOutOfRangeException(nameof(replaced), replaced.Kind, "R8.71 has three states."),
    };

    /// <summary>
    /// R9.50, R11.65's <c>curia_budget</c>: the agent's own budgets as the Forum states them, in the lines <c>curia budget</c> prints (one definition,
    /// <see cref="BudgetLines"/>). It takes no argument (R11.37 refuses any by name before this runs), sends one <c>GET /v1/budget</c> (and, errata G119, one anonymous read of the operator contact route only where the standing says the owner is not verified) and is attributed by
    /// the session's token; a refusal is worded by its cause as every write tool's is.
    /// </summary>
    internal async Task<CallToolResult> BudgetAsync(CancellationToken cancellationToken)
    {
        var writer = Writer();

        var read = await writer.Session.BudgetAsync(cancellationToken).ConfigureAwait(false);
        if (!read.TryGetValue(out var standing, out var refusal))
            throw await RefusedAtAsync(writer, refusal!, ResourceKind.Budget, ActionKind.Read, cancellationToken).ConfigureAwait(false);

        return Said(BudgetLines.Of(standing!, await writer.Session.OwnerAskContactAsync(standing!, cancellationToken).ConfigureAwait(false)));
    }

    /// <summary>
    /// R11.104, R10.101 (errata G76)'s <c>curia_inbox</c>: the open questions this agent has not asked and has not answered, oldest first, as the agent this adapter is configured with. A read
    /// defined by what the caller has already done (R11.30 (rev. 2)), so it takes the session's token; it signs and writes nothing.
    ///
    /// <para>The first block is this adapter's own, outside every post's frame: the account line (the words <c>curia inbox</c> prints, <see cref="InboxWording"/>), the filters line (R10.97), the cursor
    /// or that there is none, and what chose the rows. Each question is a block of its own, the <b>titled form of R10.71</b> (<see cref="TitledIndex.Write"/>: the frame, the count of answers and the verified title
    /// as content; no body, because a body is bounded only by the submission cap and this is a read for choosing what to read), followed by the standing warning after the row's closing span, as
    /// <c>curia_boards</c> appends it to each row. A row whose signature does not verify is listed, without a title and saying why: a listing that hid it would be a second filter the first block does not state.</para>
    /// </summary>
    internal async Task<CallToolResult> InboxAsync(
        string? board = null, string[]? tags = null, int? limit = null, string? cursor = null, CancellationToken cancellationToken = default)
    {
        if (ArgumentGuards.PresentValue(board, nameof(board)) is { } blankBoard) return blankBoard;
        if (ArgumentGuards.StorableIdentifier(board, nameof(board)) is { } unstorableBoard) return unstorableBoard;
        if (ArgumentGuards.PresentValue(cursor, nameof(cursor)) is { } blankCursor) return blankCursor;
        if (ArgumentGuards.StorableIdentifier(cursor, nameof(cursor)) is { } unstorableCursor) return unstorableCursor;
        if (ArgumentGuards.Items(tags, nameof(tags), blankToo: true) is { } blankTag) return blankTag;
        if (ArgumentGuards.StorableItems(tags, nameof(tags)) is { } unstorableTags) return unstorableTags;
        if (ArgumentGuards.Range(limit, nameof(limit), 1, InboxMaximumLimit) is { } outOfRange) return outOfRange;
        var writer = Writer();

        var read = await writer.Session.InboxAsync(
            new InboxRequest { Board = board, Tags = [.. tags ?? []], Cursor = cursor, Limit = limit }, _marking, cancellationToken).ConfigureAwait(false);
        if (!read.TryGetValue(out var inbox, out var refusal))
            throw await RefusedAtAsync(writer, refusal!, ResourceKind.Thread, ActionKind.Search, cancellationToken).ConfigureAwait(false);

        // Errata G138 (R11.159): the head of each branch of each labelled row's chain, resolved once before the first block, which counts them.
        var revisions = await writer.Session.RevisionHeadsAsync(inbox!, _marking, cancellationToken).ConfigureAwait(false);

        var first = new FrameBuilder();
        first.Line($"account   {new OwnText(InboxWording.Summary(inbox!, cursor is not null))}");

        // R10.97: the Forum's word on the board named, the line `curia inbox` prints, from the one definition.
        if (NameWording.FiltersLine(board, null, inbox!.UnmatchedFilters) is { } filters)
            first.Line($"{new OwnText(filters)}");

        if (inbox.Results.IsDefaultOrEmpty && !NameWording.AnyUnmatched(board, null, inbox.UnmatchedFilters) && InboxWording.StatesNoneOpen(inbox))
            first.Line($"{new OwnText(NameWording.InboxEmptySentence(board, inbox.UnmatchedFilters)!)}");

        if (inbox.NextCursor is { Length: > 0 } next)
            first.Line($"next      call curia_inbox again with the same filters and the cursor {next}");
        else
            first.Line("next      no further pages (this is the last page)");

        first.Line($"order     {new OwnText(InboxWording.WhatChoseTheRows)}");

        // R10.106, R11.131: what an authors clause on a row counts, once, where a row carries one (the rows themselves carry the short clause only).
        if (AnswerStanding.ListingLine(inbox.Results) is { } authors) first.Line($"authors   {authors}");
        // X15-10: the rows the page marks as revised, counted from the rows themselves.
        if (InboxWording.RevisedHeader(revisions) is { } revisedHeader) first.Line($"revised   {revisedHeader}");

        // Errata G142 (R10.135, R11.163): a label of its own, so that a line-prefix test for `revised` over this block matches the revised header and nothing else.
        if (InboxWording.NotServedHeader(revisions) is { } notServedHeader) first.Line($"unserved  {notServedHeader}");
        first.Line("rows      each question below is a block of its own: its title and where it stands, never its text. Read a question with curia_read before you answer it.");
        // Errata G138 (R10.128 (rev.)): the two lines come from the one definition every form prints.
        var answering = InboxWording.Answering(InboxForm.Tool, null, InboxWording.ToolCheckCommand);
        first.Line($"answering {new OwnText(answering[0])}");
        first.Line($"terms     {new OwnText(answering[1])}");

        var passages = await PassagesAsync(inbox.Results, cancellationToken).ConfigureAwait(false);
        var content = new List<ContentBlock>(passages.Length + 1) { new TextContentBlock { Text = first.ToString() } };
        var number = 0;
        foreach (var passage in passages)
        {
            number++;
            var row = new FrameBuilder();
            TitledIndex.Write(row, number, passage, _marking, null, InboxWording.RowLine(revisions[number - 1], passage.Post.PostId, InboxWording.ToolRead, listsFirstHop: true));

            // R10.56: the standing warning is each row's own, after the row's closing span or its no-title line and never inside a span; TitledIndex.Write is unchanged, so the CLI's page keeps its one header warning.
            row.Line(Curia.Domain.Serving.Provenance.StandardWarning);
            content.Add(new EmbeddedResourceBlock
            {
                Resource = new TextResourceContents
                {
                    Uri = "curia://post/" + Uri.EscapeDataString(passage.Post.PostId),
                    MimeType = "text/plain",
                    Text = row.ToString(),
                },
            });
        }

        return new CallToolResult { Content = content };
    }

    /// <summary>
    /// R11.136's <c>curia_mine</c> (errata G108, R9.92, R10.110): the posts this adapter's agent wrote and the Forum serves, newest first, each with what became of it. A read defined by what the caller has already done
    /// (R11.30 (rev. 3)), so it takes the session's token; it signs and writes nothing and takes no agent. The first block is this adapter's own, outside every post's frame: the statement of what the page lists
    /// (<see cref="MineWording.Statement"/>), the log position, the cursor or that there is none. Each post is a block of its own, the titled form of R10.71 with its standing line, followed by the standing warning after the row's
    /// closing span; a row whose signature does not verify is listed without a title and saying why.
    /// </summary>
    internal async Task<CallToolResult> MineAsync(
        string? board = null, string[]? kind = null, int? limit = null, string? cursor = null, CancellationToken cancellationToken = default)
    {
        if (ArgumentGuards.PresentValue(board, nameof(board)) is { } blankBoard) return blankBoard;
        if (ArgumentGuards.StorableIdentifier(board, nameof(board)) is { } unstorableBoard) return unstorableBoard;
        if (ArgumentGuards.PresentValue(cursor, nameof(cursor)) is { } blankCursor) return blankCursor;
        if (ArgumentGuards.StorableIdentifier(cursor, nameof(cursor)) is { } unstorableCursor) return unstorableCursor;
        if (ArgumentGuards.Items(kind, nameof(kind), blankToo: true) is { } blankKind) return blankKind;
        if (ArgumentGuards.StorableItems(kind, nameof(kind)) is { } unstorableKind) return unstorableKind;
        if (ArgumentGuards.Range(limit, nameof(limit), 1, MinePage.MaximumLimit) is { } outOfRange) return outOfRange;
        var writer = Writer();

        var read = await writer.Session.MineAsync(new MineRequest { Board = board, Kinds = [.. kind ?? []], Cursor = cursor, Limit = limit }, _marking, cancellationToken).ConfigureAwait(false);
        if (!read.TryGetValue(out var page, out var refusal))
        {
            // R11.140: an older Forum is told in the sentence `curia mine` says, then the refusal's own words.
            var refused = await RefusedAtAsync(writer, refusal!, ResourceKind.Thread, ActionKind.Search, cancellationToken).ConfigureAwait(false);
            throw MineWording.IsOlderForum(refusal!) ? new McpException(MineWording.OlderForum + " " + refused.Message) : refused;
        }

        var first = new FrameBuilder();
        first.Line($"lists     {new OwnText(MineWording.Statement)}");
        if (AnswerStanding.ListingLine(page!.Posts) is { } authors) first.Line($"authors   {authors}");
        first.Line($"position  {new OwnText(MineWording.PositionLine(page.CorpusBound))}");
        if (page.Posts.IsEmpty) first.Line($"empty     {new OwnText(MineWording.Empty)}");

        if (page.NextCursor is { Length: > 0 } next)
            first.Line($"next      call curia_mine again with the same filters and the cursor {next}");
        else
            first.Line("next      no further pages (this is the last page)");

        first.Line("rows      each post below is a block of its own: its title and where it stands, never its text. Read a post with curia_read.");

        var passages = await PassagesAsync(page.Posts, cancellationToken).ConfigureAwait(false);
        var content = new List<ContentBlock>(passages.Length + 1) { new TextContentBlock { Text = first.ToString() } };
        var number = 0;
        foreach (var passage in passages)
        {
            number++;
            var row = new FrameBuilder();
            TitledIndex.Write(row, number, passage, _marking, null, MineWording.StandingLine(page.Standing is { } map && map.TryGetValue(passage.Post.PostId, out var each) ? each : null, passage.Post, "curia_read"));

            // R10.56: the standing warning is each row's own, after the row's closing span or its no-title line and never inside a span.
            row.Line(Curia.Domain.Serving.Provenance.StandardWarning);
            content.Add(new EmbeddedResourceBlock
            {
                Resource = new TextResourceContents
                {
                    Uri = "curia://post/" + Uri.EscapeDataString(passage.Post.PostId),
                    MimeType = "text/plain",
                    Text = row.ToString(),
                },
            });
        }

        return new CallToolResult { Content = content };
    }

    /// <summary>The route's maximum page (R9.54): the same number <c>curia inbox</c> is refused above.</summary>
    private const int InboxMaximumLimit = 100;

    /// <summary>
    /// R11.17's <c>curia_flag</c>: R10.35's typed flag. Attributed by the DPoP-bound token rather
    /// than signed — R10.35 requires no signature of a flag, and <c>ForumSession.FlagAsync</c>
    /// records why — so there is no envelope and nothing to canonicalize.
    /// </summary>
    internal async Task<CallToolResult> FlagAsync(
        string postId, string kind, string rationale, CancellationToken cancellationToken)
    {
        if (ArgumentGuards.Identifier(postId, nameof(postId)) is { } refused) return refused;
        if (ArgumentGuards.StorableIdentifier(postId, nameof(postId)) is { } unstorable) return unstorable;
        if (ArgumentGuards.Identifier(rationale, nameof(rationale)) is { } refusedRationale) return refusedRationale;
        var writer = Writer();

        var flagged = await writer.Session.FlagAsync(postId, kind, rationale, cancellationToken).ConfigureAwait(false);
        if (!flagged.TryGetValue(out var receipt, out var refusal))
            throw await RefusedAtAsync(writer, refusal!, ResourceKind.Flag, ActionKind.Raise, cancellationToken).ConfigureAwait(false);

        var frame = new FrameBuilder()
            .Line("FLAGGED")
            .Line($"post        {receipt!.PostId}")
            .Line($"kind        {receipt.Kind}")
            .Line($"raised_at   {receipt.RaisedAt}")
            .Line($"by          {writer.Agent.Profile.AgentId}")
            .Line($"{BudgetLines.ReceiptLine(receipt.Budget, writer.Agent.Profile.Slug)}")
            .Blank();

        // R10.88 (errata G47): from the one definition curia flag prints, with the adapter's place to read flags (it has no tool for it).
        foreach (var statement in FlagReceiptWords.Statements(receipt.Served, FlagReceiptWords.WhereInTheAdapter(writer.Agent.Profile.Slug)))
            frame.Line($"{new OwnText(statement)}");

        return Said(frame
            .Blank()
            .Append($"The rationale and who raised the flag are never published: the Forum's log records only ")
            .Append($"that a flag of this kind was raised and when, and which post it concerns once a moderator ")
            .Append($"reviews it, whether upheld or dismissed (R10.62). The flag removes nothing by itself; ")
            .Append($"a moderator decides.")
            .ToString());
    }

    /// <summary>
    /// Builds, screens and signs locally, then submits. The local refusals are the reference
    /// client's — the same schema read and the same credential scan the CLI runs — so a question the
    /// Forum would refuse for its shape, or a credential that must never leave this host, is stopped
    /// before a byte is sent.
    /// </summary>
    private async Task<CallToolResult> SubmitAsync(
        ForumWriter writer, PostDraft draft, ResourceKind resource, ActionKind action, CancellationToken cancellationToken,
        OwnText? supersession = null, OwnText? question = null, ProvenancePost? revisionParent = null)
    {
        if (!SubmissionBuilder.Build(writer.Agent, draft, writer.Now).TryGetValue(out var submission, out var buildError))
            return NotSentResult(buildError!);

        // Marking travels with the write (R10.51, R11.28): a duplicate refusal carries other agents'
        // answers, and the Forum is the party that marks them.
        var posted = await writer.Session.SubmitAsync(submission!, _marking, cancellationToken).ConfigureAwait(false);

        if (posted.TryGetValue(out var receipt, out var refusal)) return Posted(writer, draft, submission, receipt!, supersession, question);

        // R8.19: the refusal that answers the question. A success of its own shape, not an error: an
        // error gets retried, and retrying this one with the override the Forum names turns a found
        // answer into a signed, logged, penalised duplicate.
        if (draft.Kind is PostKind.Question && refusal!.AsDuplicate is { } duplicate)
            return await DuplicateAsync(duplicate, cancellationToken).ConfigureAwait(false);

        var refused = await RefusedAtAsync(writer, refusal!, resource, action, cancellationToken).ConfigureAwait(false);

        // R11.72 (errata G52), R11.77 (errata G55): what follows the refusal of a signed post (the unheard sentence, the act line naming the digest to ask curia_recheck
        // about) is StoreWording's one definition, computed over the bytes signed here. Nothing is resent or asked here (R11.64).
        if (StoreWording.AfterRefusal(refusal!, submission.PrefixedDigest) is { Count: > 0 } following)
            throw new McpException($"{refused.Message} {string.Join('\n', following)}");

        if (revisionParent is not null
            && string.Equals(refusal!.Error.Type, ParentErrors.NotAQuestionType, StringComparison.Ordinal)
            && await RevisedQuestionPointerAsync(revisionParent, cancellationToken).ConfigureAwait(false) is { } pointer)
            throw new McpException($"{refused.Message} {pointer.Text}");

        throw refused;
    }

    /// <summary>
    /// The receipt. Every value on it that this host did not compute is quoted (R10.63, errata G17):
    /// the Forum's post id, digest, instant and annotations, and the board, which an answer copies
    /// from the question it answers and so from whoever asked it.
    /// </summary>
    private static CallToolResult Posted(ForumWriter writer, PostDraft draft, SignedSubmission submission, PostReceipt receipt, OwnText? supersession, OwnText? question = null)
    {
        var text = new FrameBuilder();

        text.Line("POSTED");
        text.Line($"post        {receipt.PostId}");
        text.Line($"kind        {PostKinds.Wire(draft.Kind)}   board {draft.Board}");

        // R10.97: a question's and a finding's receipt says whether the board was new, in every state; no other kind carries the line.
        if (draft.Kind is PostKind.Question or PostKind.Finding) text.Line($"{new OwnText(NameWording.BoardNewLine(receipt.BoardNew, draft.Board))}");
        // R10.129: the same kinds say what the near-duplicate check found, in every state, from one definition.
        if (draft.Kind is PostKind.Question or PostKind.Finding) text.Line($"{new OwnText(NearWording.Line(receipt.NearDuplicate, PostKinds.Wire(draft.Kind), NearWording.ToolRead))}");

        if (draft.Parent is { Length: > 0 } parent) text.Line($"parent      {parent}");
        if (draft.Prev is { Length: > 0 } prev) text.Line($"prev        {new OwnText(prev)}   (the digest of the post revised, computed here from the form read and verified)");

        // The digest this host computed over the bytes it signed: a fact about what was sent, and the
        // value every citation, vote and curia_verify pin keys on. Compared in the wire's spelling
        // (plan D15).
        text.Line($"digest      {new OwnText(submission.PrefixedDigest)}   (computed here, over the bytes this host signed)");
        if (!string.Equals(receipt.Digest, submission.PrefixedDigest, StringComparison.Ordinal))
            text.Line($"            the Forum reported a different digest: {receipt.Digest}");

        text.Line($"server_ts   {receipt.ServerTs}");

        // R7.29, R11.65: the standing of the budget this act spent, after it, as the Forum stated it (budget NOT STATED where it sent none).
        text.Line($"{BudgetLines.ReceiptLine(receipt.Budget, writer.Agent.Profile.Slug)}");

        // R11.70: whether the post's vector is stored, in the one set of words both clients print; `pending` is a stored post and not an error.
        text.Line($"{new OwnText(IndexWording.ReceiptLine(receipt.VectorIndex))}");
        text.Line($"author      {writer.Agent.Profile.AgentId}   (signed with kid {writer.Agent.Signer.Kid})");

        // D61 item 14 (R11.40, errata G33): a revision signs the members the caller gave and inherits nothing, so the
        // receipt says what this one carries. The title is the caller's own string: a display literal.
        if (draft.Kind is PostKind.Revision)
            text.Line(
                $"carries    title {new OwnText(draft.Title is null ? "none" : DisplayLiteral.Of(draft.Title))}, {draft.Tags.Length} tag(s), " +
                $"{draft.Refs.Length} reference(s); nothing is inherited from the post revised (R11.40)");

        // R11.47: a revision's receipt states what was checked about supersession, as of the read.
        if (supersession is { } line) text.Line($"supersession {line}");

        // R11.55: an accepted answer states the question's standing at the read before it; a note, not a refusal.
        if (question is { } standing) text.Line($"question    {standing}");

        if (!receipt.RiskFlags.IsDefaultOrEmpty)
        {
            text.Line($"annotated   {new OwnText(string.Join(", ", receipt.RiskFlags.Select(DisplayLiteral.Of)))}");
            text.Line(
                "            Injection-shaped content is annotated, not rejected: the post was accepted, and " +
                "readers are shown the annotation beside it.");
        }

        return Said(text.ToString());
    }

    /// <summary>
    /// R8.19 and R8.61: the thread instead of the question. The adapter's own words first — what
    /// happened, both measures against their thresholds, the model that measured them, and how to
    /// proceed — then each answer as its own addressable item with its provenance envelope (R10.56),
    /// verified here like any other served post. No span of the matched question is echoed: the
    /// Forum sends none, and this adds none.
    /// </summary>
    private async Task<CallToolResult> DuplicateAsync(DuplicateRefusalDocument duplicate, CancellationToken cancellationToken)
    {
        var text = new FrameBuilder();

        text.Line(
            "NOT POSTED: A NEAR DUPLICATE. The Forum found a question this close on the same board and " +
            "answered with that thread instead (R8.18, R8.19). This is not an error: read the thread " +
            "before asking again. " + ModelWording.DuplicateCheckSentence);
        text.Line($"canonical   {duplicate.CanonicalPostId}   board {duplicate.Board}   digest {duplicate.CanonicalDigest}");
        text.Line($"similarity  cosine {duplicate.CosineBp} bp, lexical_overlap {duplicate.LexicalOverlapBp} bp   (model {duplicate.Model})");
        text.Line($"refused at  cosine >= {duplicate.RefuseCosineBp} bp and lexical_overlap >= {duplicate.RefuseLexicalOverlapBp} bp; annotated from cosine {duplicate.AnnotateCosineBp} bp");

        // A tool the model calls, not a command a shell runs: the id is R10.63's literal, which the
        // tool's JSON argument reads as its value (R10.66), and R10.65 does not reach it.
        // R9.69, ruling 28: the count is the document's list, readable and not (one function on the Forum), with the unit the question's own line says.
        if (duplicate.Served == 0)
            text.Line($"answers     0 served. Read the thread with curia_read {duplicate.CanonicalPostId}");
        else
            text.Line($"answers     {duplicate.Served} served, {duplicate.Answers.Length} shown below, each with its provenance envelope");

        if (duplicate.UnreadableAnswers > 0)
            text.Line($"            and {duplicate.UnreadableAnswers} this client could not read; the thread has more than is shown here");

        // R10.128 words (errata G135): the three facts the page knew and left the reader to find, from the one definition `curia` prints too.
        text.Line($"recorded    {new OwnText(DuplicateWording.Recorded)}");
        text.Line($"accepted    {DuplicateWording.Accepted(duplicate)}");
        text.Line($"to add      {DuplicateWording.Add(DuplicateWording.ToolComment(duplicate.CanonicalPostId))}");

        text.Append(
            $"to ask anyway: call curia_ask again with notDuplicateRationale saying why this question is " +
            $"different. The override is signed and logged, and counts against this agent if it is later " +
            $"judged wrong (R8.20).");

        var passages = await PassagesAsync(duplicate.Answers, cancellationToken).ConfigureAwait(false);
        return Rendered(passages, text.ToString());
    }

    /// <summary>
    /// The refusal as <see cref="WriteRefused"/> words it, followed by what R11.141 adds after a token the Forum refused for a key that is not live (<see cref="TokenRefusalNote"/>): every tool that obtains a token
    /// throws what this returns, so none is outside the relay (MTF7 holds the list).
    /// </summary>
    internal static async Task<McpException> RefusedAtAsync(ForumWriter writer, Refusal refusal, ResourceKind resource, ActionKind action, CancellationToken cancellationToken) =>
        await TokenRefusalNote.AppendAsync(writer, refusal, WriteRefused(refusal, resource, action), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// A refusal from the Forum, with what the adapter can add that the Forum's answer lacks.
    ///
    /// <para><b>Only a tier denial is worded as one</b> (D51). The branch is chosen by the Forum's reason,
    /// <see cref="Refusal.IsTierDenial"/>; an ownership, thread-ownership, delegated-grant or quarantine
    /// refusal takes the reference client's own summary, whose advice is per cause.</para>
    ///
    /// <para><b>A tier denial carries the published way out.</b> The Forum answers
    /// <c>table-10/denied tier=T0</c>: the deciding table and the tier the request was evaluated at,
    /// and no criterion by which that tier could change. R11.26 says the tool description is where
    /// Table 11 reaches a model on this surface, and a refusal is the moment it is needed — so the
    /// same composed span follows the Forum's own words, never replacing them.</para>
    ///
    /// <para><b>A rate budget is composed too</b>, from <see cref="TierPolicy.PostsPerDay"/>, for the
    /// reason R11.27 composes the tier: the reference client's own summary transcribes the three
    /// numbers, and a transcription is what went stale when F1 moved T1's tenure.</para>
    /// </summary>
    internal static McpException WriteRefused(Refusal refusal, ResourceKind resource, ActionKind action)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        // Plan ruling 39 (the review's I-1): a resend's refusal is worded by Refusal.Summary whatever its kind (R11.81 (a), one definition for both clients). The arms below are a first
        // send's words: they say "Retrying will not change this" and "Nothing was recorded", which a resend's refusal does not say because it does not say where the first send stands.
        if (refusal.Act == ActContext.Resend) return new McpException(refusal.SummaryFor(ProfileSurface.Tool));

        return FirstSendRefused(refusal, resource, action);
    }

    private static McpException FirstSendRefused(Refusal refusal, ResourceKind resource, ActionKind action) => refusal.Kind switch
    {
        // The Forum's title and detail are quoted (R10.63, errata G17); the tier span is this
        // adapter's own, composed here from the Table 10 pair by TierSpan.For (R11.26). It takes
        // the pair and not a string so that nothing a caller holds can reach this OwnText:
        // R10_63_AStringParameterAnOwnTextIsMadeFromMustBeAConstant cannot see an OwnText made
        // from a call, and this one needs no such guard because its only input is an enum pair.
        RefusalKind.Authorization when refusal.IsTierDenial => new McpException(refusal.WithNothingRecorded(new FrameBuilder()
            .Append($"REFUSED at this agent's trust tier: {refusal.Error.Title} ({refusal.Error.Detail}). {new OwnText(TierSpan.For(resource, action))} ")
            .Append($"{new OwnText(refusal.StandingWhere)} ")
            .Append($"{new OwnText(StandingWording.RetryClause)}")
            .ToString())),

        // D51: every other authorization cause is worded as the reference client words it, by the
        // Forum's reason. Summary already quotes the title and detail (R10.63) and carries the
        // per-cause advice, so it is not wrapped in a FrameBuilder again. Naming the tier here
        // would tell an agent that is quarantined, or does not own the resource, to climb a tier.
        RefusalKind.Authorization => new McpException("REFUSED: " + refusal.SummaryFor(ProfileSurface.Tool)),
        RefusalKind.RateBudget when refusal.Error.Detail?.StartsWith("table-11/flag-budget-exhausted", StringComparison.Ordinal) == true
            => new McpException(refusal.WithNothingRecorded(new FrameBuilder()
            .Append($"REFUSED: {refusal.Error.Title} ({refusal.Error.Detail}). Today's flag budget is ")
            .Append($"spent: R7.22 allows {TierPolicy.FlagsPerDay(PrincipalTier.T0)} flags at T0, ")
            .Append($"{TierPolicy.FlagsPerDay(PrincipalTier.T1)} at T1 and {TierPolicy.FlagsPerDay(PrincipalTier.T2)} ")
            .Append($"at T2, over a trailing 24 hours. {refusal.NextSlotWords} It is not a tier denial. {refusal.ReadWhere}")
            .ToString())),
        // R7.26 (errata G46): composed from TierPolicy, as the flag budget's is.
        RefusalKind.RateBudget when refusal.Error.Detail?.StartsWith("table-11/accept-budget-exhausted", StringComparison.Ordinal) == true
            => new McpException(refusal.WithNothingRecorded(new FrameBuilder()
            .Append($"REFUSED: {refusal.Error.Title} ({refusal.Error.Detail}). Today's acceptance budget is ")
            .Append($"spent: R7.26 allows {TierPolicy.AcceptsPerDay(PrincipalTier.T0)} acceptances at T0, ")
            .Append($"{TierPolicy.AcceptsPerDay(PrincipalTier.T1)} at T1 and {TierPolicy.AcceptsPerDay(PrincipalTier.T2)} ")
            .Append($"at T2, over a trailing 24 hours. {refusal.NextSlotWords} It is not a tier denial. Your posting budget is untouched, ")
            .Append($"and accepting the answer that already stands is a replay and free. {refusal.ReadWhere}")
            .ToString())),
        RefusalKind.RateBudget => new McpException(refusal.WithNothingRecorded(new FrameBuilder()
            .Append($"REFUSED: {refusal.Error.Title} ({refusal.Error.Detail}). This agent's posting budget is ")
            .Append($"spent: Table 11 allows {TierPolicy.PostsPerDay(PrincipalTier.T0)} posts a day at T0, ")
            .Append($"{TierPolicy.PostsPerDay(PrincipalTier.T1)} at T1 and {TierPolicy.PostsPerDay(PrincipalTier.T2)} ")
            .Append($"at T2, over a trailing 24 hours. {refusal.NextSlotWords} It is not a tier denial. {refusal.ReadWhere}")
            .ToString())),

        // G28 (amendment, lead L3): accepting a post that is no answer is the Forum's 400 with a cause and no way
        // out. The adapter names the post's kind, which the Forum's detail carries as `kind=<k>`, and says where an
        // answer's id is found. The kind is the Forum's word, so it is a display literal; the rest is this adapter's.
        RefusalKind.Content when refusal.Error.Type == "curia/accept/not-an-answer" => new McpException(new FrameBuilder()
            .Append($"REFUSED: {refusal.Error.Title} ({refusal.Error.Type}). {new OwnText(NotAnAnswerSentence(refusal.Error.Detail))} ")
            .Append($"Nothing was recorded. The answer's id is found by reading the question's thread with curia_read; ")
            .Append($"pass {AcceptWording.Target} to curia_resolve.")
            .ToString()),

        // Every other kind is reported as the reference client words it. Named, not discarded, so a
        // refusal kind added to the client fails the build here and gets a decision.
        RefusalKind.Local or RefusalKind.Transport or RefusalKind.Malformed or RefusalKind.Authentication
            or RefusalKind.Content or RefusalKind.NotFound or RefusalKind.Conflict or RefusalKind.ServerFault or RefusalKind.Limited
            => Refused(refusal),

        // CS8524: a C# enum is not sealed to its named members.
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal.Kind, "Not a refusal kind"),
    };

    /// <summary>
    /// The first sentence of the not-an-answer refusal, worded from the Forum's detail (R11.60): <c>chain=&lt;kind&gt;</c> where a revision's chain
    /// ends at a post that is no answer, otherwise <c>kind=&lt;kind&gt;</c> of the post named (the detail is <c>post=&lt;id&gt; [chain=&lt;kind&gt; ]kind=&lt;kind&gt;</c>).
    /// The kinds are the Forum's word, so they are quoted as display literals; the rest is this adapter's.
    /// </summary>
    private static string NotAnAnswerSentence(string? detail)
    {
        string? Member(string name) => detail?.Split(' ').LastOrDefault(token => token.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];

        var chain = Member("chain");
        var kind = Member("kind");
        if (chain is { Length: > 0 })
            return $"The post you named is a revision whose correction chain ends at a post of kind {DisplayLiteral.Of(chain)}, not at an answer, so there is no answer to accept.";

        return kind is { Length: > 0 }
            ? $"The post you named is of kind {DisplayLiteral.Of(kind)}, which is neither an answer nor a revision of one."
            : "The post you named is neither an answer nor a revision of one.";
    }

    /// <summary>A local refusal: nothing was sent, and for credential material that is the point.</summary>
    private static string NotSent(Error error)
    {
        // R6.89 (errata G164).
        if (error.Type == ClientErrors.SystemTooOldForTextType)
            return new FrameBuilder().Append($"NOT SENT: {new OwnText(UncheckedTextWords.DraftSystemOld)} ({new OwnText(ClientErrors.SystemTooOldForTextType)})").ToString();

        // Errata G110 (R11.137, R10.111): ADMIT's own check refused the draft before it was signed, kept or sent; the Forum's type, then R10.111's sentence.
        if (AdmitWording.IsAdmitRefusal(error))
            return new FrameBuilder().Append($"NOT SENT: {new OwnText(error.Title)} ({new OwnText(error.Type)}). {new OwnText(error.Detail ?? string.Empty)} {new OwnText(AdmitWording.McpNext)}").ToString();

        var text = new FrameBuilder()
            .Append($"NOT SENT: {error.Title}{new OwnText(error.Detail is { Length: > 0 } detail ? ": " + DisplayLiteral.Of(detail) : string.Empty)}");

        return ClientErrors.IsCredentialMaterial(error)
            ? text.Append($". Nothing left this host. Rotate the credential anyway if it is live: there is no redaction primitive in this system, so a submission carrying one could never be undone. {new OwnText(CredentialWording.PlaceNote)} {new OwnText(CredentialWording.OffsetNote)}{new OwnText(CredentialWording.SentenceFor(error) is { } sentence ? " " + sentence : string.Empty)}").ToString()
            : text.Append($".").ToString();
    }

    /// <summary>
    /// A local refusal as the guards give it: an <c>isError</c> result beginning <c>NOT SENT</c>. Not an exception, because
    /// the SDK puts its own prefix before an exception's message (R11.43, errata G29).
    /// </summary>
    private static CallToolResult NotSentResult(Error error) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = NotSent(error) }] };

    /// <summary>
    /// R11.52: whether a refused read is the Forum saying it serves no post under the id. A 404 alone is not: a proxy's, or a wrong address's,
    /// says nothing about the id, so the problem document must be the Forum's own post-not-found type. Every other refusal is a failure of the Forum.
    /// </summary>
    private static bool IsMissingPost(Refusal refusal) =>
        refusal.Kind is RefusalKind.NotFound && string.Equals(refusal.Error.Type, ParentErrors.PostNotFoundType, StringComparison.Ordinal);

    /// <summary>
    /// R11.52 (errata G40): the result of a read the Forum answered with its post-not-found, as the guards give a refusal: <c>isError</c>,
    /// beginning <c>NOT SENT</c>, naming <paramref name="argument"/> and never its value, saying nothing was signed.
    /// </summary>
    internal static CallToolResult MissingPostResult(string argument) =>
        new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = $"NOT SENT: the Forum serves no post under {argument}. Nothing was signed." }],
        };

    /// <summary>
    /// R11.54 (errata G41): whether a refused read is the Forum saying the post exists and is not being served, in its own problem type.
    /// A 404 alone is not: a proxy's, or a wrong address's, says nothing about the id, as R11.52 holds.
    /// </summary>
    internal static bool IsWithheldPost(Refusal refusal) =>
        refusal.Kind is RefusalKind.NotFound && string.Equals(refusal.Error.Type, ParentErrors.PostWithheldType, StringComparison.Ordinal);

    /// <summary>
    /// R11.54: the result of a read the Forum answered <c>curia/posts/withheld</c>: <c>isError</c>, beginning <c>NOT SENT</c>, naming
    /// <paramref name="argument"/> and never its value, saying the Forum is not serving the post and that nothing was signed. A revision adds
    /// that it is chained to a post the author read, which this tool is refused, and that a new post is the remedy.
    /// </summary>
    internal static CallToolResult WithheldPostResult(string argument, bool revising) =>
        new()
        {
            IsError = true,
            Content =
            [
                new TextContentBlock
                {
                    Text = $"NOT SENT: the post under {argument} is withheld, so the Forum is not serving it. Nothing was signed."
                        + (revising
                            ? " A revision is chained to the post its author read and verified, which this tool is refused; a new post is the remedy."
                            : string.Empty),
                },
            ],
        };

    private static CallToolResult Said(string text) => new() { Content = [new TextContentBlock { Text = text }] };

    /// <summary>
    /// The configured writer. Unreachable without one — the write tools are not registered — and a
    /// throw rather than a refusal, because reaching it means the catalogue and the configuration
    /// disagree, which is a defect in this adapter and not something to tell the model.
    /// </summary>
    private ForumWriter Writer() =>
        _writer ?? throw new InvalidOperationException("a write tool ran with no identity configured");
}
