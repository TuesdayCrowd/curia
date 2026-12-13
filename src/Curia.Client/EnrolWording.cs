using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// R11.107 (errata G79): the words <c>curia enrol</c> prints for a refusal of the enrollment and for a continuation, written once. Each sentence is a span of the errata's paragraph
/// <c>**R11.107 words.**</c>, which a probe reads from the errata at test time and compares with what a run prints. <c>&lt;type&gt;</c> and <c>&lt;directory&gt;</c> are written as display literals
/// (R10.65) and nothing else of a response is printed. A refusal of the proof says by its cause whether anything was registered (nothing was, for every refusal of R4.46); a refusal of the request
/// itself says the profile cannot be enrolled as it is.
/// </summary>
public static class EnrolWording
{
    private const string ProofWindow =
        "nothing was registered: the Forum's clock and this host's differ by more than 30 seconds. Correct this host's clock, then run the same command again.";

    private const string ProofNotPossessed =
        "nothing was registered: the signature over the enrollment does not verify under the key being enrolled. With --signer, check that the key the signer describes is the key it signs with, then run the same command again.";

    private const string ProofRequired =
        "this Forum requires a proof of possession from the key being enrolled and this client did not send one; update curia. Nothing was registered.";

    private const string NonceAbsent =
        "this Forum does not offer an enrollment nonce, so it predates proof of possession at enrollment. Nothing was sent.";

    private const string ProofNonceStale =
        "nothing was registered: the Forum's enrollment nonce was not current when the proof arrived, after one retry with a fresh nonce. Run the same command again; it continues this enrollment.";

    private const string ProofOther =
        "the Forum refused the proof (<type>); nothing was registered. This is a defect of this client or of its signer.";

    private const string NotContinuable =
        "nothing was registered, and this profile cannot be enrolled as it is: the Forum refused what the profile names (<type><title>), and the same command would be refused again. Remove <directory>, then enrol again under a different --agent-id or --kid.";

    /// <summary>The edge's <c>403</c> of type <c>curia/edge/enrolment-closed</c> (errata G86, R7.33 (rev.) (d)): the span <c>Edge closed</c>.</summary>
    private const string EdgeClosed =
        "Enrolment is closed at this Forum's edge, which admits only addresses its operator has listed: ask the operator to list yours. Nothing was registered; once your address is listed, the same command enrols.";

    private const string EdgeClosedType = "curia/edge/enrolment-closed";

    /// <summary>The Forum's own <c>403</c> of type <c>curia/enrol/closed</c> (errata G95, R7.37): the span <c>Forum closed</c>.</summary>
    private const string ForumClosed =
        "Enrolment is closed at this Forum: its operator has not opened it, and the Forum refuses every enrolment whatever the address. Nothing was registered; ask the operator to open enrolment, and once it is open the same command enrols.";

    private const string ForumClosedType = "curia/enrol/closed";

    /// <summary>Printed when <c>curia enrol</c> resumes a profile that was created and records no enrollment.</summary>
    public const string Continuing = "continuing an enrollment that was not completed, with the keys already in this profile: an earlier attempt the Forum refused registered nothing, and one whose answer was lost is confirmed, not repeated, by this run.";

    private static readonly string[] ProofTypes =
    [
        "curia/enroll/proof-required", "curia/enroll/proof-malformed", "curia/enroll/proof-mismatch", "curia/enroll/proof-not-possessed",
        "curia/enroll/proof-window", "curia/enroll/proof-nonce-stale", "curia/enroll/proof-replayed",
    ];

    /// <summary>
    /// The sentence for a refusal of <c>curia enrol</c>, or null when the refusal is none of those the errata words (a fault, a transport failure, a denial), which the client's ordinary summary words.
    /// <paramref name="profileDirectory"/> is the profile's directory, named by the sentence for a refusal of the request itself.
    /// </summary>
    public static string? For(Refusal refusal, string profileDirectory)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        ArgumentNullException.ThrowIfNull(profileDirectory);

        var type = refusal.Error.Type;

        // The nonce fetch always precedes any send, so the Forum's own closure is met there and the refusal is NothingSent: its type is tested first (errata G95, Amendment 1 ruling 5).
        if (refusal.Status == 403 && string.Equals(type, ForumClosedType, StringComparison.Ordinal)) return ForumClosed;

        if (refusal.NothingSent) return refusal.Status == 404 ? NonceAbsent : null;

        if (refusal.Status == 403 && string.Equals(type, EdgeClosedType, StringComparison.Ordinal)) return EdgeClosed;

        if (refusal.Kind == RefusalKind.Content && refusal.Status == 400 && Array.IndexOf(ProofTypes, type) >= 0)
        {
            return type switch
            {
                "curia/enroll/proof-window" => ProofWindow,
                "curia/enroll/proof-not-possessed" => ProofNotPossessed,
                "curia/enroll/proof-required" => ProofRequired,
                "curia/enroll/proof-nonce-stale" => ProofNonceStale,
                _ => Fill(ProofOther, type, profileDirectory),
            };
        }

        return (refusal.Kind == RefusalKind.Conflict && refusal.Status == 409) || (refusal.Kind == RefusalKind.Content && refusal.Status == 400)
            ? Fill(NotContinuable, type, profileDirectory, TitleOf(refusal))
            : null;
    }

    /// <summary>The two enrol refusals whose Forum-served title is part of what the client prints (errata G126, R4.51): the title is the one sentence that says what to do, so the client carries no sentence of its own.</summary>
    private static readonly string[] TitledTypes = ["curia/enroll/already-enrolled", "curia/enroll/identifier-reserved"];

    /// <summary>The longest title the client prints, in UTF-16 units: a title here is a fixed Forum constant, and a Forum that sent more is not believed past this.</summary>
    internal const int TitleLimit = 160;

    private static string TitleOf(Refusal refusal)
    {
        if (Array.IndexOf(TitledTypes, refusal.Error.Type) < 0 || string.IsNullOrEmpty(refusal.Error.Title)) return string.Empty;
        var title = refusal.Error.Title.Length > TitleLimit ? refusal.Error.Title[..TitleLimit] : refusal.Error.Title;
        return ": " + DisplayLiteral.Of(title);
    }

    private static string Fill(string span, string type, string directory, string title = "") =>
        span.Replace("<title>", title, StringComparison.Ordinal)
            .Replace("<type>", DisplayLiteral.Of(type), StringComparison.Ordinal)
            .Replace("<directory>", DisplayLiteral.Of(directory), StringComparison.Ordinal);
}
