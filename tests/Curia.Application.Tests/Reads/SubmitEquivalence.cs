using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Ingest;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Retrieval;
using Curia.Application.Tests.InMemory;
using Curia.Canon;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Verification;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// The base's own decision of a submission, over the whole log, as the route made it at the tip of the class B stage (18517837): the log read whole, verified whole, folded whole (<see cref="LogFacts.OfHonoured"/>, the parent's own stream,
/// <see cref="SearchProjector.FoldHonoured"/>). It is the reference the scoped read is held to (H8(d)): the check functions that read facts are restated here over <c>facts.Posts</c> as they were, so a change to the accessors the
/// new path asks does not change the oracle. It never runs the new code over a whole log. Its adequacy is the falsification rows, not this file.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies; takes only public port types.")]
public static class WholeLogSubmission
{
    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private static string Say(int status, Error? error) => error is null ? "-" : $"{status} {error.Type} {error.Detail}";

    /// <summary>What the base decided of <paramref name="v"/>: each check's answer, and the position the guard would take.</summary>
    public static async Task<string> DecideAsync(IEventReader events, LifecycleVerifier verifier, VerifiedSubmission v, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(v);

        var log = Require(await events.ReadAllAsync(ct).ConfigureAwait(false));
        var verified = verifier.OfLog(log);
        var facts = LogFacts.OfHonoured(verified);
        var digest = Digests.Sha256(v.Canonical).ToPrefixed();
        var sb = new StringBuilder();

        sb.Append("twin=").Append(SubmissionChecks.AlreadyRecorded(log, digest) is { } id ? Say(409, IngestErrors.AlreadyRecorded(id)) : "-");

        if (v.Envelope.Kind is PostKind.Revision && v.Envelope.Prev is { Length: > 0 } prev)
            sb.Append(" revision=").Append(Revision(facts, prev, digest, v.Envelope.Board, v.Envelope.Parent));

        if (v.Envelope.Kind is PostKind.Answer or PostKind.Comment && v.Envelope.Parent is { } parent)
            sb.Append(" parent=").Append(await ParentAsync(events, facts, v, parent, ct).ConfigureAwait(false));

        if (PostKinds.RequiresTarget(v.Envelope.Kind))
            sb.Append(" signal=").Append(Signal(verified, facts, v));

        sb.Append(" after=").Append(facts.Position.Value);
        return sb.ToString();
    }

    private static string Revision(LogFacts facts, string prevDigest, string digest, string board, string? parent)
    {
        var posts = facts.Posts;
        string? Refusal()
        {
            if (posts.FirstOrDefault(p => string.Equals(p.Digest, digest, StringComparison.Ordinal)) is { } recorded)
                return Say(409, IngestErrors.AlreadyRecorded(recorded.PostId));

            var original = posts.FirstOrDefault(p => string.Equals(p.Digest, prevDigest, StringComparison.Ordinal));
            if (original is null)
                return Say(503, IngestErrors.RevisionCheckUnavailable());

            return SubmissionChecks.StandingSuccessor(posts, original, facts.Servable) is { } standing ? Say(409, standing) : null;
        }

        if (Refusal() is { } refusal) return refusal;

        var found = posts.FirstOrDefault(p => string.Equals(p.Digest, prevDigest, StringComparison.Ordinal));
        var boardRefusal = found is null ? IngestErrors.RevisionCheckUnavailable() : ParentPolicy.ReplyBoard(PostKind.Revision, board, found.PostId, found.Board);
        if (boardRefusal is not null) return Say(400, boardRefusal);

        return found is not null && !string.Equals(parent, found.PostId, StringComparison.Ordinal) ? Say(400, ParentErrors.RevisionParentNotOriginal(found.PostId)) : "-";
    }

    private static async Task<string> ParentAsync(IEventReader events, LogFacts facts, VerifiedSubmission v, string submittedParent, CancellationToken ct)
    {
        var reference = Require(ParentReference.Parse(submittedParent));
        var found = Require(await ParentLookup.FindAsync(events, reference, ct).ConfigureAwait(false));
        if (ParentPolicy.Refusal(v.Envelope.Kind, submittedParent, found) is { } refusal) return Say(400, refusal);
        if (found is not null && !facts.Servable(found.PostId)) return Say(400, ParentErrors.Withheld(submittedParent));
        return found is not null && ParentPolicy.ReplyBoard(v.Envelope.Kind, v.Envelope.Board, found.PostId, found.Board) is { } board ? Say(400, board) : "-";
    }

    private static string Signal(VerifiedLog verified, LogFacts facts, VerifiedSubmission v)
    {
        var target = v.Envelope.Target!;
        var posts = facts.Posts;
        var servable = facts.Servable;
        var standings = verified.Standings();

        bool ServedToReaders(PostView p) => PostKinds.TryParse(p.Kind, out var kind) && PostKinds.IsServedToReaders(kind);
        var targetPost = posts.FirstOrDefault(p => string.Equals(p.Digest, target, StringComparison.Ordinal) && servable(p.PostId) && ServedToReaders(p));
        if (targetPost is null || !PostKinds.TryParse(targetPost.Kind, out var targetKind))
            return Say(422, VerificationErrors.TargetNotServable(target));

        string? OwnerOf(string agent) => standings.TryGetValue(agent, out var s) ? s.OwnerId : null;
        if (VerificationPolicy.Refusal(v.AuthorAgentId.Value, OwnerOf(v.AuthorAgentId.Value), targetPost.Author, OwnerOf(targetPost.Author), targetKind, v.Envelope.Board, targetPost.Board, VerificationPolicy.RaisesLevel(v.Envelope.Kind, v.Envelope.Endorse, v.Envelope.Result)) is { } refusal)
            return Say(422, refusal);

        if (v.Envelope.Kind is PostKind.Vote
            && SubmissionChecks.StandingVote(posts, facts.Servable, v.AuthorAgentId.Value, target) is { } alreadyVoted)
            return Say(409, alreadyVoted);

        return "-";
    }

    /// <summary>The corpus the base's near-duplicate half folded and what it decided on it: <c>board_new</c> and the verdict, from the whole log.</summary>
    public static async Task<string> DuplicateAsync(IEventReader events, LifecycleVerifier verifier, DuplicateCheck check, PostEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(envelope);

        var prepared = Require(await check.PrepareAsync(envelope, ct).ConfigureAwait(false));
        var corpus = SearchProjector.FoldHonoured(verifier.OfLog(Require(await events.ReadAllAsync(ct).ConfigureAwait(false))));
        var boardNew = envelope.Kind is PostKind.Question or PostKind.Finding ? (!NamedFilters.BoardHasServedPost(corpus, envelope.Board)).ToString() : "-";
        return Describe(boardNew, check.Assess(corpus, prepared));
    }

    internal static string Describe(string boardNew, Result<DuplicateAssessment> assessed)
    {
        var a = Require(assessed);
        return $"board_new={boardNew} verdict={a.Verdict} nearest={a.Nearest?.PostId ?? "-"}/{a.Nearest?.Digest ?? "-"} cosine={a.Cosine:R} overlap={a.LexicalOverlap:R} overridden={a.Overridden}";
    }
}

/// <summary>The comparison of the scoped read with the whole-log oracle, candidate by candidate (RS1).</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies; takes only public port types.")]
public static class SubmitEquivalence
{
    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    /// <summary>What the new path decides of <paramref name="v"/>, in the oracle's words.</summary>
    public static async Task<string> ScopedAsync(IPositionedEventReader reader, LifecycleVerifier verifier, VerifiedSubmission v, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(v);

        var read = await SubmitRead.ReadAsync(reader, verifier, v, ct).ConfigureAwait(false);
        var facts = read.Facts;
        var digest = SubmitRead.DigestOf(v);
        var sb = new StringBuilder();
        string Say(SubmissionRefusal? r) => r is null ? "-" : $"{r.Status} {r.Error.Type} {r.Error.Detail}";

        sb.Append("twin=").Append(Say(SubmissionDecider.AlreadyRecorded(facts, digest)));

        if (v.Envelope.Kind is PostKind.Revision && v.Envelope.Prev is { Length: > 0 } prev)
            sb.Append(" revision=").Append(Say(SubmissionDecider.Revision(facts, prev, digest, v.Envelope.Board, v.Envelope.Parent)));

        if (v.Envelope.Kind is PostKind.Answer or PostKind.Comment && v.Envelope.Parent is not null)
            sb.Append(" parent=").Append(Say(SubmissionDecider.Parent(facts, v)));

        if (PostKinds.RequiresTarget(v.Envelope.Kind))
            sb.Append(" signal=").Append(Say(SubmissionDecider.Signal(facts, v)));

        sb.Append(" after=").Append(facts.Position.Value);
        return sb.ToString();
    }

    /// <summary>
    /// Every candidate decided by both paths. The two position figures are compared as they come: the oracle's is the last row's <c>seq</c> of the whole log and the scoped read's the snapshot's high-water mark, which are one number
    /// on a log nothing is appended to (FRS21 is the row that makes them differ).
    /// </summary>
    public static async Task<IReadOnlyList<string>> DifferencesAsync(
        IPositionedEventReader scoped, IEventReader whole, IReadOnlyList<SubmitSceneMade> posts, int seed, CancellationToken ct, int? stride = null)
    {
        ArgumentNullException.ThrowIfNull(scoped);
        ArgumentNullException.ThrowIfNull(whole);

        var verifier = ReadScene.Verifier;
        var found = new List<string>();
        var candidates = SubmitScene.CandidatesOf(posts, seed);
        for (var i = 0; i < candidates.Count; i += stride ?? 1)
        {
            var c = candidates[i];
            var v = SubmitScene.Submission(c, posts, "c" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var expected = await WholeLogSubmission.DecideAsync(whole, verifier, v, ct).ConfigureAwait(false);
            var actual = await ScopedAsync(scoped, verifier, v, ct).ConfigureAwait(false);

            if (!string.Equals(expected, actual, StringComparison.Ordinal))
                found.Add($"[{c.Label} by {c.Author[^2..]} on {c.Board}]\n  whole  {expected}\n  scoped {actual}");
        }

        return found;
    }

    /// <summary>The near-duplicate half: for every discussion post's text sent again on its own board, on a known board and on a board no post bears, the oracle's verdict and <c>board_new</c> against the scoped read's.</summary>
    public static async Task<IReadOnlyList<string>> DuplicateDifferencesAsync(IPositionedEventReader scoped, IEventReader whole, IReadOnlyList<SubmitSceneMade> posts, int seed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scoped);
        ArgumentNullException.ThrowIfNull(whole);

        var verifier = ReadScene.Verifier;
        var embedder = new HashedNGramEmbedder();
        var index = new InMemoryVectorIndex();
        Require(await new EmbeddingIndexer(embedder, index).ReconcileAsync(whole, ct).ConfigureAwait(false));
        var check = new DuplicateCheck(embedder, index, RetrievalRows.Hashed.Thresholds);
        var agents = SubmitScene.AgentsOf(seed);
        var found = new List<string>();

        foreach (var p in posts.Where(p => PostKinds.TryParse(p.Kind, out var k) && PostKinds.IsDiscussion(k)))
        {
            var kind = Enum.Parse<PostKind>(p.Kind, ignoreCase: true);
            foreach (var board in new[] { p.Board, "b", "no-such-board", "bv", "bvotes", "bw", "b4", "bvq", "bt" })
            {
                var envelope = Require(PostEnvelope.Read((Curia.Canon.Json.JsonValue.Object)Require(Curia.Canon.Json.JsonReader.ParseUnrestricted(
                    Encoding.UTF8.GetBytes(p.Canonical.Replace($"\"board\":\"{p.Board}\"", $"\"board\":\"{board}\"", StringComparison.Ordinal))))));
                var expected = await WholeLogSubmission.DuplicateAsync(whole, verifier, check, envelope, ct).ConfigureAwait(false);

                var prepared = Require(await check.PrepareAsync(envelope, ct).ConfigureAwait(false));
                var read = await DuplicateRead.ReadAsync(scoped, verifier, prepared, envelope.Kind is PostKind.Question or PostKind.Finding, ct).ConfigureAwait(false);
                var actual = WholeLogSubmission.Describe(envelope.Kind is PostKind.Question or PostKind.Finding ? read.BoardNew.ToString()! : "-", check.Assess(read.Corpus, prepared));
                if (!string.Equals(expected, actual, StringComparison.Ordinal))
                    found.Add($"[{kind} text of {p.Id} on {board}]\n  whole  {expected}\n  scoped {actual}");
            }
        }

        _ = agents;
        return found;
    }
}
