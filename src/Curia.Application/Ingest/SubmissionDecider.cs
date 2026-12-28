using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Verification;

namespace Curia.Application.Ingest;

/// <summary>A refusal the route answers: the status it carries and the problem it names.</summary>
/// <param name="Status">The HTTP status the refusal is answered with.</param>
/// <param name="Error">The problem document's type, title and detail.</param>
public sealed record SubmissionRefusal(int Status, Error Error);

/// <summary>
/// The checks a submission makes against the log, extracted from the route (errata G87, sixth part, R8.93) so that the same decisions can be run over the facts of a whole log (the reference the tests hold the scoped read to) and
/// over those of a read plan's slice, and compared. Each function takes <see cref="LogFacts"/> and asks only of its accessors, which answer for a key the facts were read for and fail (<see cref="Curia.Application.Reads.OutOfScopeException"/>)
/// for any other (R11.118): there is no second implementation of any check, since <see cref="SubmissionChecks"/>, <see cref="ParentPolicy"/> and <see cref="VerificationPolicy"/> are the functions both ask.
/// The decider is handed no event reader.
/// </summary>
public static class SubmissionDecider
{
    private const int BadRequest = 400;
    private const int Conflict = 409;
    private const int Unprocessable = 422;
    private const int Unavailable = 503;
    private const int Fault = 500;

    /// <summary>R8.78: the bytes are recorded already, served or not.</summary>
    public static SubmissionRefusal? AlreadyRecorded(LogFacts facts, string digest)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return SubmissionChecks.AlreadyRecorded(facts, digest) is { } postId ? new SubmissionRefusal(Conflict, IngestErrors.AlreadyRecorded(postId)) : null;
    }

    /// <summary>
    /// R8.77, R8.78, R8.87: what a revision is refused with on <paramref name="facts"/>, in the order the route makes them: the recorded bytes and the standing successor (<c>503</c> when the original cannot be found), then the board.
    /// </summary>
    public static SubmissionRefusal? Revision(LogFacts facts, string prevDigest, string digest, string board, string? parent)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (SubmissionChecks.RevisionRefusal(facts, prevDigest, digest) is { } refusal)
        {
            return new SubmissionRefusal(
                string.Equals(refusal.Type, IngestErrors.RevisionCheckUnavailableType, StringComparison.Ordinal) ? Unavailable : Conflict,
                refusal);
        }

        if (SubmissionChecks.RevisionBoardRefusal(facts, prevDigest, board) is { } boardRefusal)
            return new SubmissionRefusal(BadRequest, boardRefusal);

        return SubmissionChecks.RevisionParentRefusal(facts, prevDigest, parent) is { } parentRefusal ? new SubmissionRefusal(BadRequest, parentRefusal) : null;
    }

    /// <summary>
    /// R8.70, R8.72, R8.87: an answer's or comment's parent is a post that exists, of the kind it needs, that moderation serves and that is on the submission's board; in that order. Any other kind has none.
    /// </summary>
    public static SubmissionRefusal? Parent(LogFacts facts, VerifiedSubmission v)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(v);

        if (v.Envelope.Kind is not (PostKind.Answer or PostKind.Comment) || v.Envelope.Parent is not { } submittedParent)
            return null;

        // VERIFY has parsed this text already (a parent the log cannot store is its 422), so a failure here is the Forum's own.
        if (!ParentReference.Parse(submittedParent).TryGetValue(out var parentReference, out var parentReferenceError))
            return new SubmissionRefusal(Fault, parentReferenceError!);

        ParentFacts? parentFacts = null;
        if (PostId.Parse(parentReference!.Value).TryGetValue(out var postId, out _))
        {
            if (!AggregateId.Create(postId!.Value).TryGetValue(out _, out var aggregateError))
                return new SubmissionRefusal(Unavailable, aggregateError!);

            parentFacts = facts.PostOf(postId);
        }

        if (ParentPolicy.Refusal(v.Envelope.Kind, submittedParent, parentFacts) is { } parentRefusal)
            return new SubmissionRefusal(BadRequest, parentRefusal);

        if (parentFacts is not null && !facts.Servable(parentFacts.PostId))
            return new SubmissionRefusal(BadRequest, ParentErrors.Withheld(submittedParent));

        return parentFacts is not null && ParentPolicy.ReplyBoard(v.Envelope.Kind, v.Envelope.Board, parentFacts.PostId, parentFacts.Board) is { } boardRefusal
            ? new SubmissionRefusal(BadRequest, boardRefusal)
            : null;
    }

    /// <summary>
    /// R8.58, R8.4, R8.55: the target rules and the one-vote rule for a vote or verification. One refusal for a target that is unknown and one that is withheld, so an attempted verification is not a probe of moderation state; the pair
    /// rules are <see cref="VerificationPolicy.Refusal"/>'s.
    /// </summary>
    public static SubmissionRefusal? Signal(LogFacts facts, VerifiedSubmission v)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(v);

        if (!PostKinds.RequiresTarget(v.Envelope.Kind)) return null;

        var target = v.Envelope.Target!;
        var targetPost = facts.PostsWithDigest(target).FirstOrDefault(p =>
            facts.Servable(p.PostId) && PostKinds.TryParse(p.Kind, out var served) && PostKinds.IsServedToReaders(served));
        if (targetPost is null || !PostKinds.TryParse(targetPost.Kind, out var targetKind))
            return new SubmissionRefusal(Unprocessable, VerificationErrors.TargetNotServable(target));

        if (VerificationPolicy.Refusal(
                v.AuthorAgentId.Value, facts.OwnerOf(v.AuthorAgentId.Value), targetPost.Author, facts.OwnerOf(targetPost.Author),
                targetKind, v.Envelope.Board, targetPost.Board,
                VerificationPolicy.RaisesLevel(v.Envelope.Kind, v.Envelope.Endorse, v.Envelope.Result)) is { } refusal)
            return new SubmissionRefusal(Unprocessable, refusal);

        // R8.55: at most one vote stands from an agent for a target. A verification report may be superseded by the same agent's later one (R8.56).
        return v.Envelope.Kind is PostKind.Vote && SubmissionChecks.AlreadyVoted(facts, v.AuthorAgentId.Value, target) is { } alreadyVoted
            ? new SubmissionRefusal(Conflict, alreadyVoted)
            : null;
    }
}
