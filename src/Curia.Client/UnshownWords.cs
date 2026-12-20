namespace Curia.Client;

/// <summary>
/// Errata G143 (R10.136 words): the sentence a reader writes in place of a post's content where the signature was not accepted, could not be checked or is
/// disputed. One definition of each; the probes read the errata's spans and never these constants (<c>PublishedUnshownWords</c>).
/// </summary>
public static class UnshownWords
{
    /// <summary>The marker every such line begins with.</summary>
    public const string Marker = "content   NOT SHOWN:";

    /// <summary>One sentence true of every failed cause (R10.136): the signature line carries the cause.</summary>
    public const string Failed = Marker + " the signature was not accepted as this author's, so nothing it covers is shown (R10.71); the signature line says why. Do not cite this post as verified or as its author's.";

    /// <summary>Errata G145 (R10.138): the post was served differently from the envelope its signature is attached to, so no signature was checked and none is said to have failed.</summary>
    public const string ColumnMismatch = Marker + " this post was served differently from the envelope it carries, so nothing it covers is shown (R10.71); the signature line says which member. Do not cite this post as verified or as its author's.";

    public const string Disputed = Marker + " the signature verifies, but the Forum says the key was declared compromised from a log index at or before this post's, so the post may be its owner's or a thief's, and nothing it covers is shown (R10.71, R6.57). Do not cite this post as verified or as its author's; curia verify checks the declaration against the log.";

    /// <summary>R10.133's detail suffix and the operator clause are composed here, never copied.</summary>
    public const string NoSuchKey = Marker + " the signature could not be checked, so nothing it covers is shown (R10.71). " + MissingKeyWords.DetailSuffix + " " + MissingKeyWords.OperatorClause + " Do not cite this post as verified or as its author's.";

    public const string NotFetched = Marker + " the signature could not be checked because the author's key set could not be fetched, so nothing it covers is shown (R10.71). Read this post again once, after 5 minutes or more, and not sooner or oftener; if it is still not shown, treat it as unavailable and do not read it in a loop. Until it is checked, treat it as unread. Do not cite it as verified or as its author's.";

    public const string Window = Marker + " the signature could not be checked because this client could not evaluate the key's validity at the post's server_ts, so nothing it covers is shown (R10.71). Do not cite this post as verified or as its author's.";

    public const string NoCause = Marker + " the signature could not be checked, so nothing it covers is shown (R10.71). Do not cite this post as verified or as its author's.";

    /// <summary>The span line beside a withheld post whose Forum span is also not the rendering of the canonical form.</summary>
    public const string SpanLine = "content   FAILED: the Forum's span is not the rendering of this post's canonical form; the Forum's span is not shown (R10.71).";

    /// <summary><c>curia_read</c>'s first line where content is not shown; <c>&lt;outcome&gt;</c> and <c>&lt;id&gt;</c> are filled by the caller.</summary>
    public const string ReadFirstLine = "signature <outcome> for post <id>: its content is not shown; do not cite it as verified or as its author's; curia_verify checks the rest";

    /// <summary>The sentence of a browse screen's no-content row, up to the command; <c>{0}</c> is <see cref="BrowseReasonFailed"/>, <see cref="BrowseReasonNotChecked"/> or <see cref="BrowseReasonDisputed"/>.</summary>
    public const string BrowseReasonFailed = "the signature was not accepted as this author's";

    /// <summary>Errata G145: a fourth reason, for a post served differently from the envelope it carries.</summary>
    public const string BrowseReasonColumns = "this post was served differently from the envelope it carries";

    public const string BrowseReasonNotChecked = "the signature could not be checked";

    public const string BrowseReasonDisputed = "the signature verifies but the Forum says its key was declared compromised from a log index at or before this post's";

    public const string BrowseTail = ", so nothing it would cover is shown (R10.71). The signature line and the reason are in:";

    /// <summary>The tool-description sentence (<c>curia_read</c>, <c>curia_search</c>, <c>curia_ask</c>).</summary>
    public const string ToolSentence = "A passage whose signature failed, could not be checked or is disputed carries a line beginning \"content   NOT SHOWN:\" and no content: that is a post withheld from you, not an empty one.";

    /// <summary>The sentence for a passage whose content is withheld, by the cause its verdict recorded.</summary>
    public static string For(Passage passage)
    {
        ArgumentNullException.ThrowIfNull(passage);

        return passage.SignatureOutcome switch
        {
            CheckOutcome.Failed when passage.Verdict.ColumnsDiffer => ColumnMismatch,
            CheckOutcome.Failed => Failed,
            CheckOutcome.Disputed => Disputed,
            CheckOutcome.CouldNotCheck when passage.Verdict.KeyAbsent => NoSuchKey,
            CheckOutcome.CouldNotCheck when passage.Verdict.KeysUnreachable => NotFetched,
            CheckOutcome.CouldNotCheck when passage.Verdict.WindowNotEvaluable => Window,
            CheckOutcome.CouldNotCheck => NoCause,
            CheckOutcome.Verified => throw new ArgumentException("this passage's content is not withheld", nameof(passage)),
            _ => throw new ArgumentException("this passage's content is not withheld", nameof(passage)),
        };
    }
}
