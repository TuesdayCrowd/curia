using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Ingest;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Reads;

/// <summary>
/// What a submission's checks and its append's guard decide from, read for one attempt in one snapshot (errata G87, sixth part, R8.93, R11.113 (rev. 2)): the posts that bear the envelope's digest, the post it revises and the
/// posts that revise it, the post it votes for or verifies and the signals on it, the post it replies to, and the streams that decide whether each is served, who wrote it and who owns its author. Two stages, and a plan
/// whose clauses are a function of the envelope and of the rows the first stage returned, never of the log. It replaces the whole-log read and its folds: <see cref="PostProjector"/>, <see cref="SubmissionChecks"/>
/// and <see cref="VerifiedLog.ModerationOf"/> are run over exactly those rows, and a decision that asks about a post, digest or agent the plan did not read for fails with
/// <see cref="OutOfScopeException"/> (R11.118), never answers "none".
///
/// <para><b>The position is the slice's high-water mark.</b> The guard of the append judges what was appended after <see cref="Facts"/>'s <see cref="LogFacts.Position"/>, so every check the guard relies on is decided on this
/// read and the position is this snapshot's own end of the log (never the sequence of the last row read, which is far below it, and never an earlier read's).</para>
/// </summary>
public sealed class SubmitRead
{
    private SubmitRead(LogSlice slice, VerifiedLog verified)
    {
        Slice = slice;
        Verified = verified;
        Facts = LogFacts.OfSlice(slice, verified);
    }

    /// <summary>The rows, with their log indices and what they were read for.</summary>
    public LogSlice Slice { get; }

    /// <summary>The log over the rows: decides which acts are honoured.</summary>
    public VerifiedLog Verified { get; }

    /// <summary>The facts the checks and the guard are built from; their <see cref="LogFacts.Position"/> is <see cref="LogSlice.HighWater"/>.</summary>
    public LogFacts Facts { get; }

    /// <summary>The read for <paramref name="submission"/>: every check of <see cref="SubmissionDecider"/> and the append's guard are decided on it.</summary>
    public static async Task<SubmitRead> ReadAsync(IPositionedEventReader reader, LifecycleVerifier verifier, VerifiedSubmission submission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(submission);

        var slice = await reader.ReadAsync(PlanFor(submission), cancellationToken).ConfigureAwait(false);
        return new SubmitRead(slice, verifier.OfSlice(slice));
    }

    /// <summary>
    /// The read that answers only whether the envelope's bytes are recorded (R8.78): the early refusal of a revision, whose checks and guard are decided on the read taken under its gate. It carries no guard.
    /// </summary>
    public static async Task<SubmitRead> ReadTwinAsync(IPositionedEventReader reader, LifecycleVerifier verifier, VerifiedSubmission submission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(submission);

        var slice = await reader.ReadAsync(ReadPlan.Of(ReadClause.PostsWithDigest([DigestOf(submission)])), cancellationToken).ConfigureAwait(false);
        return new SubmitRead(slice, verifier.OfSlice(slice));
    }

    /// <summary>The digest of the bytes the author signed (R8.78).</summary>
    public static string DigestOf(VerifiedSubmission submission)
    {
        ArgumentNullException.ThrowIfNull(submission);
        return Digests.Sha256(submission.Canonical).ToPrefixed();
    }

    /// <summary>The plan for <paramref name="submission"/>: the clauses its kind needs, then the streams of what they found.</summary>
    public static ReadPlan PlanFor(VerifiedSubmission submission)
    {
        ArgumentNullException.ThrowIfNull(submission);

        var envelope = submission.Envelope;
        var digest = DigestOf(submission);
        var author = submission.AuthorAgentId.Value;
        var digests = new List<string> { digest };
        var first = new List<ReadClause> { ReadClause.Keys(), ReadClause.Aggregates([author]) };

        if (envelope.Kind is PostKind.Answer or PostKind.Comment && envelope.Parent is { } parent && PostId.Parse(parent).TryGetValue(out var parentId, out _))
            first.Add(ReadClause.Aggregates([parentId!.Value]));

        if (envelope.Kind is PostKind.Revision && envelope.Prev is { Length: > 0 } prev)
        {
            digests.Add(prev);
            first.Add(ReadClause.PostsWithPrev([prev]));
        }

        var target = PostKinds.RequiresTarget(envelope.Kind) ? envelope.Target : null;
        if (target is not null)
        {
            digests.Add(target);
            first.Add(ReadClause.SignalsOn([target]));
        }

        first.Add(ReadClause.PostsWithDigest(digests));

        IReadOnlyList<ReadClause> Second(IReadOnlyList<AppendedEvent> rows)
        {
            var posts = PostProjector.Fold([.. rows.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType)]);
            var streams = new List<string>();

            // The standing of each post a decision turns on (R10.36): the successors of the original, the posts that bear the target's digest (and their authors, for the owner pair) and the submitter's votes for it.
            if (envelope.Kind is PostKind.Revision && envelope.Prev is { Length: > 0 } revised)
                streams.AddRange(posts.Where(p => string.Equals(p.Prev, revised, StringComparison.Ordinal)).Select(p => p.PostId));

            if (target is not null)
            {
                var named = posts.Where(p => string.Equals(p.Digest, target, StringComparison.Ordinal)).ToArray();
                streams.AddRange(named.Select(p => p.PostId));
                streams.AddRange(named.Select(p => p.Author));
                streams.AddRange(posts.Where(p => string.Equals(p.Author, author, StringComparison.Ordinal) && string.Equals(VerificationProjector.TargetOf(p), target, StringComparison.Ordinal)).Select(p => p.PostId));
            }

            return [ReadClause.Aggregates(streams)];
        }

        return ReadPlan.Staged(_ => [.. first], Second);
    }
}
