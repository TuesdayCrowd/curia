namespace Curia.Application.Projections;

/// <summary>
/// Errata G122, R10.122 words: every sentence of <c>restore-repair</c>'s and <c>restore-obligations</c>'s report, typed once. The report carries identifiers, counts and positions, and never a payload, a key or a root;
/// the one value of a lost row it prints is its leaf hash, which is neither (it is what the operator matches against <c>acta_nodes</c> and the old head). The owner's rule is carried by <see cref="DoNotAnnounce"/>:
/// a repaired Forum is not announced until every obligation is done.
/// </summary>
public static class RestoreRepairWording
{
    public const string Closed = "a gap was closed: {0} position(s) held by no source are not in the repaired log, and every log index after the first of them is lower than it was by the count in the table above it";

    public const string Consequence =
        "the repaired log is a new tree, not the old one: it holds no head over the closed range until you sign one (curia-operator sign-head); a client holding a head signed after position {0} will see consistency FAILED once, which is true; a log index you noted before the repair no longer points where it did; post ids and digests are unchanged";

    public const string NotInserted =
        "{0} signed row(s) were proven and not inserted, because each names a log index this repair changed or follows such a row in its chain; they are listed below with what is not in force until each is signed again";

    public const string Interim =
        "until each is recorded the Forum acts as if it had not happened: a key a dropped retirement retired is live again, a post a dropped moderation record withheld is served again, a post a dropped declaration disputed is not disputed, an owner a dropped attestation verified is not verified";

    public const string Operator = "you sign these with your own keys, in this order; a line that says \"after\" waits for the agent's row";

    public const string Agent = "only the agent's own key can sign this again: {0} must run curia {1} again once the Forum serves the repaired log; tell them now";

    public const string NamesALostEntry = "the row at old index {0} names position {1}, which no source holds, as its predecessor: the lost entry was a row of the {2} chain of {3}";

    public const string NotTyped =
        "a lost entry is not typed: a declaration, an attestation or a moderation record that no later row names cannot be found from the log; if one of the lost entries could have been such a row, re-issue it from your own records";

    public const string Tail =
        "{0} row(s) follow the last head any source proves: authored, not proven (their time and acceptance are not proven and this verb did not check their authorship); written to unproven-tail.jsonl and not inserted; an author who kept the act can send it again with curia resend";

    public const string LostPositionProven = "content lost, position proven";

    public const string BlockLost = "a block of {0} positions proven, all contents lost";

    public const string PositionUnprovable = "position unprovable: everything after it is unprovable as a log position";

    /// <summary>Per identity, the architect's ruling of 2026-12-12 on an enrolment key binding whose enrolment root was lost. No key text, and the word bound is said only of what it does not do.</summary>
    public const string KeptNotHonoured =
        "kept, not honoured: key binding whose enrolment root was lost, at repaired log index {0}; the Forum skips it as broken-link and binds no key from it; the identifier is now reserved and cannot be enrolled again (409 curia/enroll/identifier-reserved)";

    public const string OrphanObligation =
        "the owner must enrol again under a new identifier and that identity must be attested again: no attestation of the old identifier is carried over";

    /// <summary>The owner's rule (2026-12-12): a repaired Forum is not announced until every obligation is done.</summary>
    public const string DoNotAnnounce =
        "do not announce this Forum and do not invite anyone to it until curia-operator restore-obligations shows no open obligation; readiness R18 fails while one is open";

    public const string Unresolved = "a segment up to log position {0} could not be proven ({1}); nothing after the last proven head was written";

    public const string Refusal = "nothing was written";

    public const string ObligationDone = "done";

    public const string ObligationOpen = "open";

    /// <summary>An obligation only an agent can discharge, or one whose agent cannot be told from another: never the word satisfied.</summary>
    public const string DoneByTheAgent = "done: a matching honoured row exists; whether it is the same agent's act is not checkable here";

    public const string DoneNewIdentifier = "done: a root for a new identifier exists; whether it is the same agent's is not checkable here";

    public static string Fill(string template, params object[] values)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(values);
        var text = template;
        for (var i = 0; i < values.Length; i++)
            text = text.Replace("{" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", Convert.ToString(values[i], System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return text;
    }
}
