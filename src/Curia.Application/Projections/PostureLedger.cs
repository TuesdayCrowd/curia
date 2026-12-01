using Curia.Application.Ports;
using Curia.Canon.Json;
using Curia.Domain;

namespace Curia.Application.Projections;

/// <summary>One row of the ledger: an agent's totals after the event at <see cref="Seq"/> caused them to change.</summary>
/// <param name="AgentId">The agent the totals are of: exact text, at most 1,024 UTF-8 bytes (db/0011's CHECK).</param>
/// <param name="Seq">The seq of the event that caused this row.</param>
/// <param name="Cause">1: a question was appended. 2: an acceptance moved credit.</param>
/// <param name="QuestionsAsked">The agent's questions asked after the cause.</param>
/// <param name="AcceptedAnswers">The agent's accepted answers after the cause.</param>
public sealed record PostureRow(string AgentId, long Seq, int Cause, int QuestionsAsked, int AcceptedAnswers)
{
    /// <summary>A question was appended (a post whose payload <c>kind</c> is <c>question</c>).</summary>
    public const int QuestionAppended = 1;

    /// <summary>An acceptance moved credit between two authors (or gave it to one).</summary>
    public const int AcceptanceCredit = 2;
}

/// <summary>
/// The ledger's rule (errata G94, R11.125): which rows an appended event causes, as pure code over the narrow questions of <see cref="IPostureSource"/>, so the Postgres append, the in-memory adapter and the backfill are one code path
/// (the backfill replays the log through it). The ledger holds two counts of UNSIGNED facts and nothing a moderation record decides: whether a post is upheld, quarantined or withheld is read live, from the signed record, on every decision.
///
/// <para><b>Two causes, and no others.</b> A question appended raises its author's <c>questions_asked</c> by one (a plain running count: it only rises, by one, at an append; a revision is kind <c>revision</c> and never a question). An
/// acceptance moves one credit from the author of the answer that stood in its thread to the author of the answer it names, so <c>accepted_answers</c> can fall and is a ledger of totals and not a counter. A comment, an answer, a vote, a revision,
/// an enrolment, an attestation and a moderation record write no row. Every value read from a payload is read as <see cref="AgentStandingProjector"/> reads it (a member of another type is no member), so the rule skips what the fold skips.</para>
///
/// <para><b>Order inside a batch.</b> The totals chain through the batch in seq order: two causes for one agent write two rows with consecutive seqs, the second carrying the totals after both.</para>
/// </summary>
public static class PostureLedger
{
    private const string QuestionKind = "question";

    /// <summary>The longest agent identifier a ledger row holds, in UTF-8 bytes (<c>AgentId.MaxUtf8Bytes</c>, db/0011's CHECK).</summary>
    public const int MaxAgentIdBytes = 1024;

    /// <summary>The rows the events of <paramref name="appended"/> cause, in seq order, each carrying its agent's totals after its cause.</summary>
    public static async Task<IReadOnlyList<PostureRow>> RowsForAsync(IReadOnlyList<AppendedEvent> appended, IPostureSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(appended);
        ArgumentNullException.ThrowIfNull(source);

        var rows = new List<PostureRow>();
        var totals = new Dictionary<string, (int Questions, int Accepted)>(StringComparer.Ordinal);
        var standing = new Dictionary<string, string>(StringComparer.Ordinal);

        async Task<(int Questions, int Accepted)> TotalsOf(string agent)
        {
            if (!totals.TryGetValue(agent, out var held)) totals[agent] = held = await source.TotalsAsync(agent, cancellationToken).ConfigureAwait(false);
            return held;
        }

        foreach (var e in appended)
        {
            if (e.Event.Payload is not JsonValue.Object payload) continue;

            switch (e.Event.Type.Value)
            {
                case PostProjector.PostAcceptedType:
                    if (Str(payload, "author") is not { } author || Str(payload, "kind") is not { } kind || Str(payload, "post_id") is null) break;
                    if (!string.Equals(kind, QuestionKind, StringComparison.Ordinal) || !Holdable(author)) break;
                    var held = await TotalsOf(author).ConfigureAwait(false);
                    totals[author] = (held.Questions + 1, held.Accepted);
                    rows.Add(new PostureRow(author, e.Seq.Value, PostureRow.QuestionAppended, held.Questions + 1, held.Accepted));
                    break;

                case AcceptanceProjector.AnswerAcceptedType:
                    if (Str(payload, AcceptanceProjector.ThreadRootField) is not { } root || Str(payload, AcceptanceProjector.AnswerIdField) is not { } answer) break;

                    // The answer that stood for the thread before this row: an earlier row of this batch, or the stream's own earlier acceptance.
                    var previous = standing.TryGetValue(root, out var inBatch)
                        ? inBatch
                        : await source.StandingAnswerBeforeAsync(e.AggregateId.Value, root, e.Seq.Value, cancellationToken).ConfigureAwait(false);
                    standing[root] = answer;
                    if (string.Equals(previous, answer, StringComparison.Ordinal)) break;

                    var newAuthor = await source.AuthorOfPostAsync(answer, cancellationToken).ConfigureAwait(false);
                    var oldAuthor = previous is null ? null : await source.AuthorOfPostAsync(previous, cancellationToken).ConfigureAwait(false);
                    if (string.Equals(newAuthor, oldAuthor, StringComparison.Ordinal)) break;

                    // The fold credits only a post the log holds: an answer with no post row moves nothing.
                    if (oldAuthor is not null && Holdable(oldAuthor))
                    {
                        var t = await TotalsOf(oldAuthor).ConfigureAwait(false);
                        totals[oldAuthor] = (t.Questions, Math.Max(0, t.Accepted - 1));
                        rows.Add(new PostureRow(oldAuthor, e.Seq.Value, PostureRow.AcceptanceCredit, t.Questions, Math.Max(0, t.Accepted - 1)));
                    }

                    if (newAuthor is not null && Holdable(newAuthor))
                    {
                        var t = await TotalsOf(newAuthor).ConfigureAwait(false);
                        totals[newAuthor] = (t.Questions, t.Accepted + 1);
                        rows.Add(new PostureRow(newAuthor, e.Seq.Value, PostureRow.AcceptanceCredit, t.Questions, t.Accepted + 1));
                    }

                    break;

                default:
                    break;
            }
        }

        return rows;
    }

    /// <summary>An identifier the ledger can key a row by: 1 to <see cref="MaxAgentIdBytes"/> UTF-8 bytes, no U+0000, no unpaired surrogate. A value the fold takes and this refuses is reported by the audit and never fails an append (R11.6 (add.)).</summary>
    public static bool Holdable(string agentId)
    {
        ArgumentNullException.ThrowIfNull(agentId);

        if (agentId.Length == 0 || agentId.Contains('\0', StringComparison.Ordinal)) return false;
        for (var i = 0; i < agentId.Length; i++)
        {
            if (char.IsHighSurrogate(agentId[i]) && i + 1 < agentId.Length && char.IsLowSurrogate(agentId[i + 1])) i++;
            else if (char.IsSurrogate(agentId[i])) return false;
        }

        return System.Text.Encoding.UTF8.GetByteCount(agentId) <= MaxAgentIdBytes;
    }

    private static string? Str(JsonValue.Object payload, string name) =>
        payload.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;
}
