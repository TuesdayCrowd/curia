namespace Curia.Client;

/// <summary>
/// R11.61 (errata G45): the words a refusal, a description and a help text share about the Forum's three <c>409</c>s on a submission, in one place
/// so that none of them can edit the words alone. <see cref="Refusal.Summary"/>, the tool descriptions and the help text carry them, and the probes
/// RVO31 to RVO34 and RVO50 hold each against these constants.
/// </summary>
public static class RevisionWording
{
    /// <summary>The problem type of R8.77's second-revision refusal.</summary>
    public const string AlreadyRevisedType = "curia/ingest/already-revised";

    /// <summary>The problem type of R8.77's refusal of a revision whose post another revision is being recorded for.</summary>
    public const string RevisionInFlightType = "curia/ingest/revision-in-flight";

    /// <summary>The problem type of R8.78's refusal of a post identical to a stored one.</summary>
    public const string AlreadyRecordedType = "curia/ingest/already-recorded";

    /// <summary>What <c>already-revised</c> means.</summary>
    public const string AlreadyRevisedCause = "The Forum already holds a revision of this post";

    /// <summary>What to do about <c>already-revised</c>: revise the named post, reading it first, since it may itself have been revised.</summary>
    public const string AlreadyRevisedRemedy = "revise that post instead, and read it first, since it may itself have been revised";

    /// <summary>The other thing <c>already-revised</c> says: the text just sent may be the one already recorded.</summary>
    public const string AlreadyRevisedSameText = "a revision with the text just sent is already recorded";

    /// <summary>What <c>already-recorded</c> means.</summary>
    public const string AlreadyRecordedCause = "The Forum already holds the post just sent";

    /// <summary>R11.61 (rev.): whose recording it was, and that the post is the one just sent. Never <c>nothing was stored</c> beside a stored post (R11.81 (c)).</summary>
    public const string AlreadyRecordedEarlierCall = "An earlier call recorded it, and that post is the one just sent";

    /// <summary>R11.61 (rev.): what this call did, said in words R11.81 (c)'s count does not match.</summary>
    public const string AlreadyRecordedAddedNothing = "this call added nothing and spent no budget";

    /// <summary>What <c>revision-in-flight</c> did: nothing (it is also the words of <c>already-revised</c>'s last sentence below).</summary>
    public const string NothingStoredOrSpent = "nothing was stored or spent";

    /// <summary>R11.81 (d): the same words as a sentence of their own, for the place where one begins (the last sentence of <c>already-revised</c>).</summary>
    public const string NothingStoredOrSpentSentence = "Nothing was stored or spent.";

    /// <summary>What to do about <c>already-recorded</c>.</summary>
    public const string AlreadyRecordedRemedy = "read it, and do not send it again";

    /// <summary>What <c>revision-in-flight</c> means.</summary>
    public const string InFlightCause = "Another revision of this post is being recorded";

    /// <summary>What to do about <c>revision-in-flight</c>: it may be retried, after reading the post.</summary>
    public const string InFlightRetry = "retry once you have read the post";

    /// <summary>What a revision is for a writer (errata GPR2, the whole text): <c>curia revision --help</c> and <c>curia_revise</c>'s description both carry it, read from here.</summary>
    public const string WriteWholeText =
        "A revision is a complete replacement, not a patch: write the whole corrected text, because a revision carries only what you put in it; to add to a post, post a comment on it instead.";

    /// <summary>The sentence the description of <c>curia_revise</c> and the help of <c>curia revision</c> carry (R11.61).</summary>
    public const string SecondRevisionRefused = "The Forum refuses a second revision of a post that already has a served one";

    /// <summary>The sentence the descriptions of the four posting tools carry (R11.61).</summary>
    public const string IdenticalPostRefused = "The Forum refuses a post identical to one it has recorded, naming that post";
}
