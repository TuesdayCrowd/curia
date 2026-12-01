namespace Curia.Application.Ports;

/// <summary>
/// What the ledger's rule (<see cref="Curia.Application.Projections.PostureLedger"/>) reads of the log while an append is being made (errata G94, R11.125): three narrow questions, each answered by one indexed statement in the append's own
/// transaction (the Postgres adapter) or by the adapter's own list (the in-memory adapter, R11.4). It reads nothing a moderation record decides, and verifies no signature: the ledger holds counts of unsigned facts alone.
/// </summary>
public interface IPostureSource
{
    /// <summary>The agent's latest totals, as the ledger holds them: (questions asked, accepted answers); (0, 0) for an agent with no row.</summary>
    Task<(int QuestionsAsked, int AcceptedAnswers)> TotalsAsync(string agentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The answer that stood for thread <paramref name="threadRoot"/> before the row at <paramref name="beforeSeq"/>: the answer the latest earlier <c>answer.accepted</c> row of the thread's own stream names, or null.
    /// </summary>
    Task<string?> StandingAnswerBeforeAsync(string rootAggregate, string threadRoot, long beforeSeq, CancellationToken cancellationToken = default);

    /// <summary>The author of the post <paramref name="postId"/>, from its own stream's root row (the fold credits an accepted answer to the post's payload author); null when the log holds no such post.</summary>
    Task<string?> AuthorOfPostAsync(string postId, CancellationToken cancellationToken = default);
}
