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

    /// <summary>Errata G154 (R6.84): the key's lifecycle members could not be read.</summary>
    public const string Lifecycle = Marker + " the signature could not be checked because this client could not read the lifecycle the Forum's key set states for the key, so nothing it covers is shown (R10.71). Do not cite this post as verified or as its author's.";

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

    /// <summary>
    /// Errata G149 (R10.141 words): the six spans of a browse screen's stub, one definition each; <c>&lt;window&gt;</c> is <see cref="StubWindow"/> and <c>&lt;rows&gt;</c> an integer this client computed. A stub of a passage with no outcome word on its first row.
    /// </summary>
    public const string BrowseStubAccepted = "not drawn: this window is too small to draw this post under its header, which holds its signature line and what the Forum says of it. <window> Read it whole with:";

    /// <summary>A stub of a passage whose first row ends in an outcome word: the reason it is marked is in the header it did not draw.</summary>
    public const string BrowseStubMarked = "not drawn: this window is too small to draw this post under its header. The reason it is marked above is in that header. <window> Read it whole with:";

    /// <summary>The rows clause of a stub: the window at this width that draws the passage.</summary>
    public const string BrowseStubWindow = "At this width a window of <rows> rows or more draws it.";

    /// <summary>The rows clause where the rows are over a thousand: no number is printed past 1000 (a hostile header's height does not choose the digits of this client's sentence).</summary>
    public const string BrowseStubWindowOver = "At this width no window of 1000 rows or fewer draws it.";

    /// <summary>What a stub and a decline say in place of a command for an id the store does not issue: nothing in it is a command.</summary>
    public const string StubIdNotAStoreId = "(its id is not one the store issues, so no command is written)";

    /// <summary>The rows clause for <paramref name="rows"/> rows, which this client computed from header rows: span 4, or span 5 where the rows are over a thousand.</summary>
    public static string StubWindow(int rows) =>
        rows > 1000 ? BrowseStubWindowOver : BrowseStubWindow.Replace("<rows>", rows.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public const string BrowseTail = ", so nothing it would cover is shown (R10.71). The signature line and the reason are in:";

    /// <summary>The tool-description sentence (<c>curia_read</c>, <c>curia_search</c>, <c>curia_ask</c>).</summary>
    public const string ToolSentence = "A passage whose signature failed, could not be checked or is disputed carries a line beginning \"content   NOT SHOWN:\" and no content: that is a post withheld from you, not an empty one.";

    /// <summary>Errata G154: the same, over a post the Forum also marks disputed: the mark is said, as the Forum's word, and the outcome stays could not be checked.</summary>
    private static string LifecycleMarked(long mark) => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"{Marker} the signature could not be checked because this client could not read the lifecycle the Forum's key set states for the key, and the Forum marks this post disputed by log index {mark} (the Forum's word, not checked here), so nothing it covers is shown (R10.71). Do not cite this post as verified or as its author's.");

    /// <summary>The sentence for a passage whose content is withheld, by the cause its verdict recorded.</summary>
    public static string For(Passage passage)
    {
        ArgumentNullException.ThrowIfNull(passage);

        return passage.SignatureOutcome switch
        {
            CheckOutcome.Failed when passage.Verdict.ColumnsDiffer => ColumnMismatch,
            CheckOutcome.Failed => Failed,
            CheckOutcome.Disputed => Disputed,
            // Before the text causes: with no key, no other client or system would show it either.
            CheckOutcome.CouldNotCheck when passage.Verdict.KeyAbsent => NoSuchKey,
            CheckOutcome.CouldNotCheck when passage.Verdict.TextCause is TextCause.NewerThanClient => UncheckedTextWords.NotShownNewer,
            CheckOutcome.CouldNotCheck when passage.Verdict.TextCause is TextCause.SystemTooOld => UncheckedTextWords.NotShownSystemOld,
            CheckOutcome.CouldNotCheck when passage.Verdict.KeysUnreachable => NotFetched,
            CheckOutcome.CouldNotCheck when passage.Verdict.WindowNotEvaluable => Window,
            CheckOutcome.CouldNotCheck when passage.Verdict.LifecycleNotEvaluable => DisputeMark.Of(passage.Post.Provenance) is { } mark ? LifecycleMarked(mark) : Lifecycle,
            CheckOutcome.CouldNotCheck => NoCause,
            CheckOutcome.Verified => throw new ArgumentException("this passage's content is not withheld", nameof(passage)),
            _ => throw new ArgumentException("this passage's content is not withheld", nameof(passage)),
        };
    }
}
