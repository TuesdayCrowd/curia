using Curia.Application.Ports;
using Curia.Canon.Json;
using Curia.Domain;

namespace Curia.Application.Projections;

/// <summary>One agent whose latest ledger totals are not the log's, said by field.</summary>
/// <param name="AgentId">The agent, exact text (a caller's string: the operator writes it as a display literal).</param>
/// <param name="Field"><c>questions_asked</c> or <c>accepted_answers</c>.</param>
/// <param name="Ledger">What the ledger's latest row holds (0 when the agent has no row).</param>
/// <param name="Log">What the log accounts for.</param>
public sealed record PostureMismatch(string AgentId, string Field, int Ledger, int Log);

/// <summary>
/// What <see cref="PostureAudit.Check"/> found. <see cref="StoredPostureHasFindings"/> and <see cref="ModeratedAuthorHasFindings"/> are the two lines of <c>lifecycle-audit</c> and the two things <c>sign-head --if-grown</c> stops on.
/// </summary>
public sealed record PostureAuditFindings(
    bool Covered,
    long CursorMax,
    long LogMax,
    bool CursorAhead,
    IReadOnlyList<PostureMismatch> Mismatched,
    IReadOnlyList<long> Unaccounted,
    ModerationKeyRead Moderation)
{
    /// <summary>The largest number of moderated posts of one agent above which <c>lifecycle-audit</c> warns (the stated k*: about 25 at +5 ms, errata G94).</summary>
    public const int ModeratedPostsWarning = 25;

    /// <summary>The ledger disagrees with the log: a total that is not the log's, a row no log row accounts for, or a cursor beyond the log. A ledger that merely lags (behind the log) is no finding: it is uncovered, and the Forum serves by the fold.</summary>
    public bool StoredPostureHasFindings => Mismatched.Count > 0 || Unaccounted.Count > 0 || CursorAhead;

    /// <summary>A moderation row's key is not the database's md5 of its stream root's author, or a rootless stream holds one. A NULL key on a rooted stream is not a finding here: it is counted (<see cref="ModerationKeyRead.Unbackfilled"/>) and readiness R16 fails on it.</summary>
    public bool ModeratedAuthorHasFindings => Moderation.Mismatched.Count > 0 || Moderation.KeyedRootless.Count > 0;

    /// <summary>Either audit line is non-empty (the k warning is not one): <c>sign-head --if-grown</c> withholds a head.</summary>
    public bool WithholdsAHead => StoredPostureHasFindings || ModeratedAuthorHasFindings;

    /// <summary>One agent holds more moderated posts than <see cref="ModeratedPostsWarning"/>.</summary>
    public bool ModeratedPostsAboveWarning => Moderation.MaxModeratedPosts > ModeratedPostsWarning;
}

/// <summary>
/// The control for the counted standing's two stored facts (errata G94, R11.125, R11.126), which a holder of INSERT can write and which no signed head covers: the ledger, held to the log, and the moderation key column, held to its
/// recomputation. It reports and never heals; the Forum holds no UPDATE.
///
/// <para><b>The reference is not the writer.</b> The ledger's totals are written by <see cref="PostureLedger"/>'s forward arithmetic; here they are compared with a count of the log's question posts per author taken directly from the rows,
/// and with <see cref="AgentStandingProjector.Fold"/>'s accepted answers (the fold's own up-front sets, one pass). A defect in the rule is therefore a mismatch and not a restatement.</para>
///
/// <para><b>Only a covered ledger is compared.</b> A ledger whose cursor is behind the log's last row is a lag (the Forum serves by the fold meanwhile; <c>backfill-posture</c> fills it) and is said by <see cref="PostureAuditFindings.Covered"/>,
/// not found. A row the log does not account for (its seq is no row of the type its cause names, or an author other than its agent for a question) and a cursor beyond the log are findings whether or not it covers.</para>
/// </summary>
public static class PostureAudit
{
    private const string QuestionKind = "question";

    public static PostureAuditFindings Check(IReadOnlyList<AppendedEvent> log, PostureStoreRead store)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(store);

        var logMax = log.Count == 0 ? 0 : log[^1].Seq.Value;
        var covered = store.CursorMax == logMax;
        var ahead = store.CursorMax > logMax;

        var bySeq = new Dictionary<long, AppendedEvent>(log.Count);
        foreach (var e in log) bySeq[e.Seq.Value] = e;

        var unaccounted = new List<long>();
        foreach (var row in store.Rows)
        {
            if (!bySeq.TryGetValue(row.Seq, out var cause) || !Accounts(cause, row)) unaccounted.Add(row.Seq);
        }

        var mismatched = new List<PostureMismatch>();
        if (covered)
        {
            var asked = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in log)
            {
                if (e.Event.Type.Value != PostProjector.PostAcceptedType || e.Event.Payload is not JsonValue.Object p) continue;
                if (Str(p, "author") is not { } author || Str(p, "kind") is not { } kind || Str(p, "post_id") is null) continue;
                if (kind == QuestionKind) asked[author] = asked.GetValueOrDefault(author) + 1;
            }

            var accepted = AgentStandingProjector.Fold(log).ToDictionary(kv => kv.Key, kv => kv.Value.AcceptedAnswers, StringComparer.Ordinal);
            var latest = store.Rows.GroupBy(r => r.AgentId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.Seq).First(), StringComparer.Ordinal);

            var agents = new SortedSet<string>(asked.Keys.Concat(accepted.Keys).Concat(latest.Keys), StringComparer.Ordinal);
            foreach (var agent in agents)
            {
                // A value the fold takes and the ledger cannot key (an identifier the rule refuses) has no row; the log's total is then the finding.
                var wantQuestions = asked.GetValueOrDefault(agent);
                var wantAccepted = accepted.GetValueOrDefault(agent);
                var held = latest.TryGetValue(agent, out var row) ? row : null;
                var haveQuestions = held?.QuestionsAsked ?? 0;
                var haveAccepted = held?.AcceptedAnswers ?? 0;
                if (haveQuestions != wantQuestions) mismatched.Add(new PostureMismatch(agent, "questions_asked", haveQuestions, wantQuestions));
                if (haveAccepted != wantAccepted) mismatched.Add(new PostureMismatch(agent, "accepted_answers", haveAccepted, wantAccepted));
            }
        }

        return new PostureAuditFindings(covered, store.CursorMax, logMax, ahead, mismatched, unaccounted, store.Moderation);
    }

    /// <summary>Whether the event at a ledger row's seq is a cause of the kind the row names (and, for a question, is its agent's).</summary>
    private static bool Accounts(AppendedEvent cause, PostureRow row) => row.Cause switch
    {
        PostureRow.QuestionAppended => cause.Event.Type.Value == PostProjector.PostAcceptedType
            && cause.Event.Payload is JsonValue.Object p && Str(p, "kind") == QuestionKind && string.Equals(Str(p, "author"), row.AgentId, StringComparison.Ordinal),
        PostureRow.AcceptanceCredit => cause.Event.Type.Value == AcceptanceProjector.AnswerAcceptedType,
        _ => false,
    };

    private static string? Str(JsonValue.Object payload, string name) =>
        payload.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;
}
