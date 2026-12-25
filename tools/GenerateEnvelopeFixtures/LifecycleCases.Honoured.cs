using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Canon;
using Curia.Canon.Acta;
using Curia.Canon.Canonical;
using Curia.Canon.Envelope;
using Curia.Canon.Jws;
using static GenerateEnvelopeFixtures.JsonBuilders;
using JsonValue = Curia.Canon.Json.JsonValue;

namespace GenerateEnvelopeFixtures;

/// <summary>
/// conformance/honoured/ (errata G68, R6.64): small whole logs, each with the verdict the Forum's procedure must reach for every lifecycle row
/// of an identity's stream, the status of every key an honoured row names, and the kids the honoured prefix binds. Run by <c>--honoured-cases</c>.
///
/// <para><b>Each case's <c>expected.json</c> is written from the case's construction, below, and never by running a verifier.</b> A row is
/// <c>honoured</c> or <c>skipped</c> with the predicate R6.64's order gives it, and each case holds one defect, so the predicate cannot come from
/// another cause. A skipped row moves nothing (R6.64): every <c>prev</c> in a case names the last row the procedure honours before it, not the
/// last row in the log, so that a defect other than the one named cannot decide the row first.</para>
///
/// <para>A declaration is signed ES256 by a fixed P-256 key, which is randomized, so the first run pins a declaration's signature bytes and every
/// later run keeps them (<see cref="HonouredDeclaration"/>); every other signature is Ed25519 and deterministic. "Garbage" is the string
/// <c>FORGED-NO-VALID-SIGNATURE</c>, which is not a JWS; "bad signature" is a well-formed JWS of the right header whose signature bytes are another
/// key's.</para>
/// </summary>
internal static partial class LifecycleCases
{
    private const string Garbage = "FORGED-NO-VALID-SIGNATURE";
    private const string KeyBound = "agent.key-bound";
    private const string KeyRetired = "agent.key-retired";
    private const string KeyCompromised = "agent.key-compromised";
    private const string MalformedDeclarationKeyKid = "conformance-malformed-declaration-key";

    /// <summary>One row of an agent's stream and the verdict R6.64 gives it; a null predicate is honoured.</summary>
    private sealed record HRow(int Index, string Type, string? Predicate)
    {
        public static HRow Honoured(int index, string type) => new(index, type, null);

        public static HRow Skipped(int index, string type, string predicate) => new(index, type, predicate);
    }

    /// <summary>What the procedure must conclude for one agent: its rows, the status of every key an honoured row names, and the kids bound, in log order.</summary>
    private sealed record HAgent(string Agent, IReadOnlyList<HRow> Rows, IReadOnlyList<(string Kid, string Status)> Keys, IReadOnlyList<string> Bound);

    private sealed record HCase(string Name, string Note, Log Log, HAgent Main, IReadOnlyList<HAgent>? Also = null);

    private sealed record HonouredDeclaration(P256LogKey Signer, string[] Kids, long FromIndex, long Prev)
    {
        public string Reason { get; init; } = "owner-reported";
        public string StatementTyp { get; init; } = CompromiseTyp;

        /// <summary>Signs with this key and states the signer's kid in the header: a well-formed JWS of the right header whose signature is another key's.</summary>
        public P256LogKey? SignWith { get; init; }

        public bool IsGarbage { get; init; }

        /// <summary>The kid the header states when it is not the signer's: the signature is the signer's, over a header naming another kid (vector 49). Its signature is pinned by log index.</summary>
        public string? HeaderKid { get; init; }
    }

    public static int RunHonoured(string repoRoot)
    {
        var root = Path.Combine(repoRoot, "conformance", "honoured");
        Directory.CreateDirectory(root);

        using var firstDoc = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(repoRoot, "conformance", "envelope", "ed25519-minimal", "private-keys.json")));
        var firstJwk = firstDoc.RootElement.GetProperty("keys")[0];
        var k0 = Ed("conformance-ed25519-minimal", Jwk.Base64UrlDecode(firstJwk.GetProperty("d").GetString()!));
        var k1 = Ed("conformance-ed25519-second", Enumerable.Repeat((byte)0x02, 32).ToArray());
        var k2 = Ed("conformance-ed25519-third", Enumerable.Repeat((byte)0x03, 32).ToArray());
        var kz = Ed("conformance-ed25519-stranger", Enumerable.Repeat((byte)0x09, 32).ToArray());
        var ky = Ed("conformance-ed25519-other-identity", Enumerable.Repeat((byte)0x0A, 32).ToArray());

        // Errata G78 (R4.45, R6.64 (add.)): keys whose bytes another key already bound, under another kid. A relabelled key signs with the original's seed.
        var k0Seed = Jwk.Base64UrlDecode(firstJwk.GetProperty("d").GetString()!);
        var k0Reborn = Ed("conformance-ed25519-reborn", k0Seed);
        var k1Reborn = Ed("conformance-ed25519-second-relabelled", Enumerable.Repeat((byte)0x02, 32).ToArray());
        var k1OtherBytes = Ed(k1.Kid, Enumerable.Repeat((byte)0x04, 32).ToArray());
        var k9 = Ed("conformance-ed25519-ninth", Enumerable.Repeat((byte)0x0B, 32).ToArray());
        var kEs = P256Key("conformance-es256-x00", skip: 0);
        var kEsReborn = Relabel(kEs, "conformance-es256-x00-relabelled");

        var cases = new List<HCase>
        {
            HEnrolmentPairOnly(k0),
            HSecondEnrolmentThenBinding(k0, k1),
            HBindingWithoutStatementAfterHistory(k0, k1, k2),
            HRetirementHonoured(k0, k1),
            HRetirementGarbageAuthorization(k0, k1),
            HRetirementBadSignature(k0, k1, kz),
            HRetirementSignedBySibling(k0, k1),
            HRetirementOfUnboundKid(k0, k1, kz),
            HRetirementWrongPrev(k0, k1),
            HRetirementReplayed(k0, k1),
            HRetirementUnknownStatementTyp(k0, k1),
            HRetirementExtraMember(k0, k1),
            HRetirementPayloadNotAnObject(k0, k1),
            HRetirementNamesAnotherAgent(k0, k1, ky),
            HRotationHonoured(k0, k1),
            HRotationToAKidHoldingAnUnassignedCodePoint(k0, Ed("conformance-ed25519-" + char.ConvertFromUtf32(0x1ACF), Enumerable.Repeat((byte)0x0C, 32).ToArray())),
            HRotationGarbagePossession(k0, k1),
            HRotationPossessionByWrongKey(k0, k1, kz),
            HRotationSelfAuthorized(k0, k1),
            HRotationAuthorizedByRetiredKey(k0, k1, k2),
            HRotationKidAlreadyBound(k0, k1),
            HRotationJwkDiffersFromStatement(k0, k1, k2),
            HRotationWrongPrev(k0, k1),
            HRotationUnknownStatementTyp(k0, k1),
            HForgedRotationThenRotationAuthorizedByIt(k0, k1, k2),
            HSkippedRowDoesNotMoveTheChain(k0, k1),
            HForgedRowThenGenuineRetirement(root, k0, k1),
            HDeclarationHonoured(root, k0),
            HDeclarationSignedByLogKey(root, k0),
            HDeclarationKeyIsAlsoALogKey(root, k0),
            HLogKeyRepublishingTheDeclarationKeyHoldsNoPosition(root, k0),
            HLogKeyWithTheDeclarationKeysKidHoldsNoPosition(root, k0),
            HLogKeyWithTheDeclarationKeysBytesUnderAnotherKidHoldsNoPosition(root, k0),
            HOperatorKeyThenDeclarationKeyWithItsBytes(root, k0),
            HOperatorKeyKidRepeatedByALogKey(root, k0),
            HOperatorKeyBytesListedByALogKeyThenTheDeclarationKey(root, k0),
            HDeclarationKeyThenOperatorKeyWithItsBytes(root, k0),
            HDeclarationKeyNeverPublished(root, k0),
            HDeclarationKeyPublishedAfterTheDeclaration(root, k0),
            HDeclarationUnderTheSecondDeclarationKey(root, k0),
            HDeclarationBadSignature(root, k0),
            HDeclarationGarbageSignature(root, k0),
            HDeclarationKidsOmitCascade(root, k0, k1),
            HDeclarationKidNotBound(root, k0, kz),
            HDeclarationFromIndexBeforeBinding(root, k0),
            HDeclarationV1Statement(root, k0),
            HDeclarationUnknownReason(root, k0),
            HDeclarationCascadesThroughRotation(root, k0, k1),
            HMalformedDeclarationKeyEntryIsNoKey(root, k0),
            HRowInAnotherAggregateIsIgnored(k0, ky),
            HRetirementOfTheLastLiveKeyIsHonoured(k0),
            HMalformedRowBeforeGenuineDeclaration(root, k0, k1),
            HRotationAuthorizedByCompromisedKey(root, k0, k2),
            HRetirementOfACompromisedKey(root, k0),
            HDeclarationNamesARetiredKey(root, k0),
            HDeclarationKeyIsALogKeyPublishedAfterIt(root, k0),
            HDeclarationKeyEntryKidDiffersFromItsJwk(root, k0),
            HEnrolmentWithoutItsPair(root, k0),
            HMalformedKeyEntryDoesNotListTheGenuineKeysKid(root, k0),
            HEnrolmentNamesAnotherAgent(k0),
            HEnrolmentPayloadNotAnObject(k0),
            HRotationAuthorizationMadeByTheNewKey(k0, k1),
            HRotationNamesRetiredKeyBytes(k0, k1, k0Reborn),
            HRotationNamesCompromisedKeyBytes(root, k0, k1, k0Reborn),
            HRotationNamesCascadedKeyBytes(root, k0, k1, k9, k1Reborn),
            HRotationNamesActiveKeyBytes(k0, k1, k1Reborn),
            HRotationNamesAnEs256KeysBytes(root, kEs, kEsReborn),
            HRotationKidAlreadyBoundUnderOtherBytes(k0, k1, k1OtherBytes),
            HRotationNamesBytesOnlyASkippedRowStated(k0, k1),
            HSecondEnrolmentAfterPair(k0, k1),
            HSecondEnrolmentNamesAnotherAgent(k0),
            HSecondEnrolmentPayloadNotAnObject(k0),
            HSecondEnrolmentInARootlessStream(k0),
            HSecondEnrolmentBetweenRootAndPair(k0),
        };

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in cases)
        {
            if (!seen.Add(c.Name)) throw new InvalidOperationException($"honoured case {c.Name} is built twice");
            WriteHonoured(root, c);
        }

        Console.WriteLine($"honoured cases written under conformance/honoured/ ({cases.Count} written)");
        return 0;
    }

    // ---- cases (vector numbers are the plan's) -----------------------------------------------------

    private static HCase HEnrolmentPairOnly(Key k0)
    {
        var log = EnrolledAndBound(k0);
        return new HCase("enrolment-pair-only",
            "The enrolment's pair alone: the root, honoured as the Forum's own record, and no row beside it.",
            log, Agent_(rows: [], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HSecondEnrolmentThenBinding(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(Agent)), ("kid", Str(k1.Kid))));
        AddBinding(log, k1);
        return new HCase("second-enrolment-then-binding",
            "A second agent.enrolled at 2 is a row, decided by R6.64's steps 1 and 4 and then skipped as broken-link (errata G80, R4.48), and binds nothing; the statement-less binding of the second key at 3 is not in the pair's position (the second enrolment counts as a lifecycle entry), so it is skipped too.",
            log, Agent_(rows: [HRow.Skipped(2, "agent.enrolled", "broken-link"), HRow.Skipped(3, KeyBound, "broken-link")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>Errata G80 (R4.48, R6.64 (rev.)): a skipped later enrolment moves no prev; a genuine rotation after it, naming the pair at 1, is honoured.</summary>
    private static HCase HSecondEnrolmentAfterPair(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(Agent)), ("kid", Str(k1.Kid))));
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        return new HCase("second-enrolment-after-pair",
            "The enrolment and its pair at 0 and 1, a second agent.enrolled (the stream's agent, a new kid) at 2, and a genuine rotation from the first key to the second at 3 whose prev names the pair at 1. The second enrolment is skipped as broken-link and is never the previous honoured entry, so the rotation's prev 1 is right and the rotation is honoured: both keys are active.",
            log, Agent_(rows: [HRow.Skipped(2, "agent.enrolled", "broken-link"), HRow.Honoured(3, KeyBound)],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    /// <summary>Errata G80 (R4.48): the row S2 of the plan's Task 0 planted in another identity's stream; step 4 is decided before the later-root step.</summary>
    private static HCase HSecondEnrolmentNamesAnotherAgent(Key k0)
    {
        var log = EnrolledAndBound(k0);
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(OtherAgent)), ("kid", Str(k0.Kid))));
        return new HCase("second-enrolment-names-another-agent",
            "The enrolment and its pair at 0 and 1, and at 2 a later agent.enrolled in this stream whose agent_id is another agent's: the row a forger plants in one identity's stream to reach another's standing (Task 0, S2). Step 4 is decided before the later-root step, so the row is skipped as statement-mismatch and not broken-link; it binds nothing.",
            log, Agent_(rows: [HRow.Skipped(2, "agent.enrolled", "statement-mismatch")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>Errata G80 (R4.48): step 1 is decided before the later-root step.</summary>
    private static HCase HSecondEnrolmentPayloadNotAnObject(Key k0)
    {
        var log = EnrolledAndBound(k0);
        log.Add("agent.enrolled", Agent, Agent, Str("not-an-enrolment"));
        return new HCase("second-enrolment-payload-not-an-object",
            "The enrolment and its pair at 0 and 1, and at 2 a later agent.enrolled whose payload is a JSON string. Step 1 is decided before the later-root step, so the row is skipped as statement-mismatch; it binds nothing.",
            log, Agent_(rows: [HRow.Skipped(2, "agent.enrolled", "statement-mismatch")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>Errata G80 (R6.64 (rev.)): a later enrolment is a later root whether or not the first was honoured, and is never the root.</summary>
    private static HCase HSecondEnrolmentInARootlessStream(Key k0)
    {
        var log = new Log();
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(OtherAgent)), ("kid", Str(k0.Kid))));
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(Agent)), ("kid", Str(k0.Kid))));
        AddBinding(log, k0);
        return new HCase("second-enrolment-in-a-rootless-stream",
            "The stream's first agent.enrolled at 0 names another agent and is skipped as statement-mismatch, so the stream has no root. A later agent.enrolled at 1 names the stream's agent and its key: it is a later enrolment of the stream, so it is skipped as broken-link and is never the root. The pair at 2 is skipped as broken-link and nothing is bound.",
            log, Agent_(rows: [HRow.Skipped(0, "agent.enrolled", "statement-mismatch"), HRow.Skipped(1, "agent.enrolled", "broken-link"), HRow.Skipped(2, KeyBound, "broken-link")], keys: [], bound: []));
    }

    /// <summary>Errata G80 (R6.64 (rev.), ruling 6): a skipped later enrolment still counts as a lifecycle entry for the position of the enrolment's pair.</summary>
    private static HCase HSecondEnrolmentBetweenRootAndPair(Key k0)
    {
        var log = new Log();
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(Agent)), ("kid", Str(k0.Kid))));
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(Agent)), ("kid", Str(k0.Kid))));
        AddBinding(log, k0);
        return new HCase("second-enrolment-between-root-and-pair",
            "The enrolment at 0, a second agent.enrolled (the stream's agent and key) at 1, and the pair's binding at 2. The second enrolment is skipped as broken-link and counts as a lifecycle entry, so the binding is not in the pair's position and is skipped as broken-link: nothing is bound.",
            log, Agent_(rows: [HRow.Skipped(1, "agent.enrolled", "broken-link"), HRow.Skipped(2, KeyBound, "broken-link")], keys: [], bound: []));
    }

    private static HCase HBindingWithoutStatementAfterHistory(Key k0, Key k1, Key k2)
    {
        var log = RotatedOnce(k0, k1);
        AddBinding(log, k2);
        return new HCase("binding-without-statement-after-history",
            "The rotation at 2 is honoured; a statement-less binding of a third key at 3 is not the enrolment's pair, so it is skipped and binds nothing.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyBound, "broken-link")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementHonoured(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 2));
        return new HCase("retirement-honoured",
            "A rotation to the second key, then the enrolled key retires itself, signed by itself, prev naming the rotation: both rows are honoured.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Honoured(3, KeyRetired)],
                keys: [(k0.Kid, "retired"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementGarbageAuthorization(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 2) { AuthorizationText = Garbage });
        return new HCase("retirement-garbage-authorization",
            "A retirement of the enrolled key whose authorization is the string FORGED-NO-VALID-SIGNATURE, which is no JWS: it carries no retirement header typ.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "lifecycle-typ-mismatch")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementBadSignature(Key k0, Key k1, Key kz)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 2) { Signer = kz, HeaderKid = k0.Kid });
        return new HCase("retirement-bad-signature",
            "A retirement of the enrolled key whose authorization has the right header (the retirement typ and the key's kid) and a stranger's signature bytes.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "rotation-unauthorized")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementSignedBySibling(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 2) { Signer = k1, HeaderKid = k1.Kid });
        return new HCase("retirement-signed-by-sibling",
            "The enrolled key's retirement signed by its sibling, the second key, under the sibling's own header kid: a key can retire itself, not another.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "rotation-unauthorized")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementOfUnboundKid(Key k0, Key k1, Key kz)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(kz, kz, Prev: 2));
        return new HCase("retirement-of-unbound-kid",
            "A retirement that names a kid the log never bound (the stranger's), signed by a key the attacker holds under that kid: every signature holds and the key is not bound by the honoured prefix.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "rotation-unauthorized")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementWrongPrev(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 1));
        return new HCase("retirement-wrong-prev",
            "A genuine retirement of the enrolled key whose prev names the enrolment's binding at 1; the previous honoured entry is the rotation at 2.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "broken-link")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementReplayed(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        var retirement = new Ret(k0, k0, Prev: 2);
        AddRetirement(log, retirement);
        AddRetirement(log, retirement);
        return new HCase("retirement-replayed",
            "A genuine retirement at 3 and the same statement and signature again at 4: the replay's prev names 2, and the previous honoured entry is 3.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Honoured(3, KeyRetired), HRow.Skipped(4, KeyRetired, "broken-link")],
                keys: [(k0.Kid, "retired"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementUnknownStatementTyp(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 2) { StatementTyp = "curia.key-retirement/9" });
        return new HCase("retirement-unknown-statement-typ",
            "A retirement whose statement typ is curia.key-retirement/9, a version the Forum does not know, signed over that statement.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "unknown-lifecycle-kind")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementExtraMember(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 2) { ExtraEntryMember = true });
        return new HCase("retirement-extra-member",
            "A genuine retirement whose entry carries one member outside a retirement's closed set (note).",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "statement-mismatch")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementPayloadNotAnObject(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        log.Add(KeyRetired, Agent, Agent, Str("not an object"));
        return new HCase("retirement-payload-not-an-object",
            "An agent.key-retired row in the identity's stream whose payload is a JSON string.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "statement-mismatch")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRetirementNamesAnotherAgent(Key k0, Key k1, Key ky)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(ky, ky, Prev: 2) { AgentOverride = OtherAgent });
        AddPair(log, OtherAgent, ky);
        return new HCase("retirement-names-another-agent",
            "In X's stream at 3 a retirement whose agent_id is Y, the other identity (its pair follows at 4 and 5): the row is not X's act, and Y's status does not move.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyRetired, "statement-mismatch")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]),
            [new HAgent(OtherAgent, [], [(ky.Kid, "active")], [ky.Kid])]);
    }

    private static HCase HRotationHonoured(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        return new HCase("rotation-honoured",
            "The enrolled key authorizes a second key, which signs possession of its own binding, prev naming the enrolment's binding.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound)], keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    /// <summary>Errata G164 (R6.88): a statement written before writers refused an unassigned code point folds as it did.</summary>
    private static HCase HRotationToAKidHoldingAnUnassignedCodePoint(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        return new HCase("rotation-to-a-kid-holding-an-unassigned-code-point",
            "A genuine rotation whose new kid holds U+1ACF, which Unicode 16.0 does not assign: honoured, as the unassigned-code-point rule is for what is being written and not for what is folded (errata G164).",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound)], keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRotationGarbagePossession(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1) { PossessionText = Garbage });
        return new HCase("rotation-garbage-possession",
            "A rotation whose authorization is genuine and whose possession is the string FORGED-NO-VALID-SIGNATURE: the new key never signed.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "lifecycle-typ-mismatch")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HRotationPossessionByWrongKey(Key k0, Key k1, Key kz)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1) { PossSigner = kz });
        return new HCase("rotation-possession-by-wrong-key",
            "A rotation whose possession has the new key's header kid and the right header typ and a stranger's signature bytes.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "rotation-unauthorized")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HRotationSelfAuthorized(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1) { AuthorizedByOverride = k1.Kid, AuthSigner = k1, AuthHeaderKid = k1.Kid });
        return new HCase("rotation-self-authorized",
            "A rotation to the second key whose authorized_by is the second key itself, signed by it: KF5, a key does not authorize its own binding.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "statement-mismatch")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HRotationAuthorizedByRetiredKey(Key k0, Key k1, Key k2)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 2));
        AddRotation(log, new Rot(k0, k2, Prev: 3));
        return new HCase("rotation-authorized-by-retired-key",
            "The enrolled key is retired at 3 (honoured); a rotation to a third key at 4, prev naming 3, is authorized by the retired key.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Honoured(3, KeyRetired), HRow.Skipped(4, KeyBound, "rotation-unauthorized")],
                keys: [(k0.Kid, "retired"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRotationKidAlreadyBound(Key k0, Key k1)
    {
        var log = RotatedOnce(k0, k1);
        AddRotation(log, new Rot(k0, k1, Prev: 2));
        return new HCase("rotation-kid-already-bound",
            "A second rotation naming the second key again, authorized by the enrolled key, prev naming 2: every check holds but that the kid is already bound.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyBound, "statement-mismatch")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HRotationJwkDiffersFromStatement(Key k0, Key k1, Key k2)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1) { EntryJwkOverride = k2.Jwk });
        return new HCase("rotation-jwk-differs-from-statement",
            "A rotation whose entry states the third key's jwk beside a statement whose jwk is the second key's.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "statement-mismatch")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HRotationWrongPrev(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 0));
        return new HCase("rotation-wrong-prev",
            "A rotation whose prev names the enrolment at 0; the previous honoured lifecycle entry is the binding at 1.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "broken-link")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HRotationUnknownStatementTyp(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1) { StatementTyp = "curia.key-rotation/2" });
        return new HCase("rotation-unknown-statement-typ",
            "A rotation whose statement typ is curia.key-rotation/2, a version the Forum does not know, signed over that statement.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "unknown-lifecycle-kind")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>
    /// The plan's table says prev 2 for the second rotation. R6.64 decides a row's <c>prev</c> before its keys, against the last honoured entry, which is 1 here (the forged
    /// row at 2 is not honoured), so a prev of 2 is <c>broken-link</c> and the key is never reached. This case sets prev 1 so that the one defect is the one named: the
    /// authorizing key is bound by no honoured row.
    /// </summary>
    private static HCase HForgedRotationThenRotationAuthorizedByIt(Key k0, Key ka, Key kb)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, ka, Prev: 1) { AuthorizationText = Garbage, PossessionText = Garbage });
        AddRotation(log, new Rot(ka, kb, Prev: 1));
        return new HCase("forged-rotation-then-rotation-authorized-by-it",
            "A forged rotation of the enrolled key to a second key at 2 (garbage signatures), then a rotation from the second key to a third at 3 with valid signatures by both and prev 1, the last honoured entry: a skipped row binds no key, so the second key authorizes nothing.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "lifecycle-typ-mismatch"), HRow.Skipped(3, KeyBound, "rotation-unauthorized")],
                keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HSkippedRowDoesNotMoveTheChain(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        AddRetirement(log, new Ret(k0, k0, Prev: 1) { AuthorizationText = Garbage });
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        return new HCase("skipped-row-does-not-move-the-chain",
            "A forged retirement of the enrolled key at 2 (garbage authorization), then a genuine rotation at 3 whose prev is 1: the skipped row is not the entry before it, and the enrolled key is not retired.",
            log, Agent_(rows: [HRow.Skipped(2, KeyRetired, "lifecycle-typ-mismatch"), HRow.Honoured(3, KeyBound)],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HForgedRowThenGenuineRetirement(string root, Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1) { IsGarbage = true }, root, "forged-row-then-genuine-retirement");
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        AddRetirement(log, new Ret(k0, k0, Prev: 3));
        return new HCase("forged-row-then-genuine-retirement",
            "A forged declaration at 2 (garbage), a genuine rotation at 3 with prev 1 and a genuine retirement of the enrolled key at 4 with prev 3: the forged row moves nothing, and the retirement ends the key.",
            log, Agent_(rows: [HRow.Skipped(2, KeyCompromised, "lifecycle-typ-mismatch"), HRow.Honoured(3, KeyBound), HRow.Honoured(4, KeyRetired)],
                keys: [(k0.Kid, "retired"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HDeclarationHonoured(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-honoured");
        return new HCase("declaration-honoured",
            "The declaration key is published at 2 and a log key at 3; a declaration of the enrolled key from index 1, prev 1, signed by the declaration key is the first key published, before the declaration, and the cascade is the key alone.",
            log, Agent_(rows: [HRow.Honoured(4, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationSignedByLogKey(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Log, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-signed-by-log-key");
        return new HCase("declaration-signed-by-log-key",
            "A declaration signed by the log key, published at 3 as a log key: the header's kid names no declaration key.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "declaration-key-unpublished")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>
    /// Reshaped by errata G97 (R6.75): the log key first, the declaration key second. The old shape (declaration key at 2, log key at 3) is now <c>log-key-republishing-the-declaration-key-holds-no-position</c> and is honoured.
    /// This order is the one R6.75 leaves alone: a declaration key published after a log key stays listed beside it and fails R6.62's check.
    /// </summary>
    private static HCase HDeclarationKeyIsAlsoALogKey(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        PublishLogKey(log, ConformanceLogKeys.Declaration);
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-key-is-also-a-log-key");
        return new HCase("declaration-key-is-also-a-log-key",
            "One key published at 2 as a log key and at 3 as a declaration key, and a declaration it signed at 4: the log first published the key as a log key, so a declaration key that is also a log key never declares (R6.62; R6.75 leaves this order alone).",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "declaration-key-is-log-key")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>Errata G97 (R6.75): the declaration key at 2, then a log key stating its kid and bytes at 3; the log key holds no position, so the declaration at 4 is honoured.</summary>
    private static HCase HLogKeyRepublishingTheDeclarationKeyHoldsNoPosition(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, ConformanceLogKeys.Declaration);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "log-key-republishing-the-declaration-key-holds-no-position");
        return new HCase("log-key-republishing-the-declaration-key-holds-no-position",
            "The declaration key is published at 2 as a declaration key; at 3 a log.key entry states the same kid and the same public key. The log first published the key as a declaration key (R6.75), so the log key holds no position and publishes no key, R6.62's check finds no log key, and the declaration at 4 signed by the declaration key is honoured.",
            log, Agent_(rows: [HRow.Honoured(4, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    /// <summary>Errata G97 (R6.75): the log key carries the declaration key's kid over other bytes.</summary>
    private static HCase HLogKeyWithTheDeclarationKeysKidHoldsNoPosition(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, Renamed(ConformanceLogKeys.Log, ConformanceLogKeys.Declaration.Kid));
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "log-key-with-the-declaration-keys-kid-holds-no-position");
        return new HCase("log-key-with-the-declaration-keys-kid-holds-no-position",
            "The declaration key is published at 2; at 3 a log.key entry carries the declaration key's kid over the log key's own, different, public key. Its kid is one an earlier declaration key that holds a position lists (R6.75), so it holds no position, and the declaration at 4 is honoured.",
            log, Agent_(rows: [HRow.Honoured(4, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    /// <summary>Errata G97 (R6.75): the log key carries the declaration key's public key under another kid.</summary>
    private static HCase HLogKeyWithTheDeclarationKeysBytesUnderAnotherKidHoldsNoPosition(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, Renamed(ConformanceLogKeys.Declaration, "conformance-republished-declaration-key"));
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "log-key-with-the-declaration-keys-bytes-under-another-kid-holds-no-position");
        return new HCase("log-key-with-the-declaration-keys-bytes-under-another-kid-holds-no-position",
            "The declaration key is published at 2; at 3 a log.key entry states the same public key under another kid. Its public key is one an earlier declaration key that holds a position lists (R6.75), so it holds no position, and the declaration at 4 is honoured.",
            log, Agent_(rows: [HRow.Honoured(4, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    private const string OperatorClassKid = "conformance-operator-class-key";

    /// <summary>Errata G78's R6.66 operator-class standing, which both deciders owe (Amendment 1 ruling 1): an operator key at 2 states the declaration key's bytes, so the declaration key at 3 holds no position and the declaration at 4 names no declaration key.</summary>
    private static HCase HOperatorKeyThenDeclarationKeyWithItsBytes(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        log.PublishOaKey(OaOperatorKeyType, OaOperatorKeysAggregate, Renamed(ConformanceLogKeys.Declaration, OperatorClassKid));
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "operator-key-then-declaration-key-with-its-bytes");
        return new HCase("operator-key-then-declaration-key-with-its-bytes",
            "A log.operator-key at 2 states the declaration key's public key under another kid; at 3 a log.declaration-key states the same public key. The log first published the key as an operator key (R6.66), so the declaration key holds no position, and the declaration at 4 signed by it names no published declaration key.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "declaration-key-unpublished")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>R6.66: a log key that repeats an earlier operator key's kid holds no position, so R6.62 finds no log key and the declaration is honoured.</summary>
    private static HCase HOperatorKeyKidRepeatedByALogKey(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        log.PublishOaKey(OaOperatorKeyType, OaOperatorKeysAggregate, Renamed(ConformanceLogKeys.Unpublished, OperatorClassKid));
        PublishLogKey(log, Renamed(ConformanceLogKeys.Declaration, OperatorClassKid));
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "operator-key-kid-repeated-by-a-log-key");
        return new HCase("operator-key-kid-repeated-by-a-log-key",
            "A log.operator-key at 2 lists a kid and a key of its own; at 3 a log.key entry lists the same kid over the declaration key's public key. The operator key's class is fixed (R6.66), so the log key holds no position and publishes the declaration key's bytes as no log key; the declaration key is published at 4 and the declaration at 5 is honoured.",
            log, Agent_(rows: [HRow.Honoured(5, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    /// <summary>R6.66: both the log key and the declaration key state the operator key's bytes, so neither holds a position, and the declaration names no declaration key.</summary>
    private static HCase HOperatorKeyBytesListedByALogKeyThenTheDeclarationKey(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        log.PublishOaKey(OaOperatorKeyType, OaOperatorKeysAggregate, Renamed(ConformanceLogKeys.Declaration, OperatorClassKid));
        PublishLogKey(log, Renamed(ConformanceLogKeys.Declaration, "conformance-operator-class-log-key"));
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "operator-key-bytes-listed-by-a-log-key-then-the-declaration-key");
        return new HCase("operator-key-bytes-listed-by-a-log-key-then-the-declaration-key",
            "A log.operator-key at 2 states the declaration key's public key; a log.key at 3 states it under another kid and a log.declaration-key at 4 under its own. The operator key's class is fixed (R6.66): neither later entry holds a position, so the declaration at 5 names no published declaration key.",
            log, Agent_(rows: [HRow.Skipped(5, KeyCompromised, "declaration-key-unpublished")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>The control of the three operator-class cases: the declaration key first, then an operator key with its bytes. The operator entry is the one that holds no position (R6.66), and the declaration is honoured.</summary>
    private static HCase HDeclarationKeyThenOperatorKeyWithItsBytes(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        log.PublishOaKey(OaOperatorKeyType, OaOperatorKeysAggregate, Renamed(ConformanceLogKeys.Declaration, OperatorClassKid));
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-key-then-operator-key-with-its-bytes");
        return new HCase("declaration-key-then-operator-key-with-its-bytes",
            "The declaration key is published at 2; a log.operator-key at 3 states its public key under another kid. The operator entry holds no position (R6.66: the key was first published as a declaration key), the declaration key stays, and the declaration at 4 is honoured.",
            log, Agent_(rows: [HRow.Honoured(4, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationKeyNeverPublished(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        PublishLogKey(log, ConformanceLogKeys.Log);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Unpublished, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-key-never-published");
        return new HCase("declaration-key-never-published",
            "A declaration signed by a key the log never published (only a log key is), under that key's own kid.",
            log, Agent_(rows: [HRow.Skipped(3, KeyCompromised, "declaration-key-unpublished")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationKeyPublishedAfterTheDeclaration(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-key-published-after-the-declaration");
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        return new HCase("declaration-key-published-after-the-declaration",
            "A declaration at 2 signed by the declaration key, which the log publishes at 3, after it.",
            log, Agent_(rows: [HRow.Skipped(2, KeyCompromised, "declaration-key-unpublished")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationUnderTheSecondDeclarationKey(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        PublishDeclarationKey(log, ConformanceLogKeys.Unpublished);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Unpublished, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-under-the-second-declaration-key");
        return new HCase("declaration-under-the-second-declaration-key",
            "A second declaration key published at 4 and a declaration signed under it at 5: the first published is the one.",
            log, Agent_(rows: [HRow.Skipped(5, KeyCompromised, "declaration-key-not-first")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationBadSignature(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1) { SignWith = ConformanceLogKeys.Unpublished }, root, "declaration-bad-signature");
        return new HCase("declaration-bad-signature",
            "A declaration whose header names the declaration key (the right typ and kid) and whose signature bytes are another key's.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "declaration-signature-invalid")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationGarbageSignature(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1) { IsGarbage = true }, root, "declaration-garbage-signature");
        return new HCase("declaration-garbage-signature",
            "A declaration whose declaration member is the string FORGED-NO-VALID-SIGNATURE, which is no JWS.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "lifecycle-typ-mismatch")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationKidsOmitCascade(string root, Key k0, Key k1)
    {
        var (log, _) = DeclarationBase(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 4), root, "declaration-kids-omit-cascade");
        return new HCase("declaration-kids-omit-cascade",
            "A rotation at 4 binds the second key under the first; a declaration at 5 from index 1 names the first key alone, and the cascade recomputed from the honoured prefix is both.",
            log, Agent_(rows: [HRow.Honoured(4, KeyBound), HRow.Skipped(5, KeyCompromised, "declaration-mismatch")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HDeclarationKidNotBound(string root, Key k0, Key kz)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [kz.Kid], FromIndex: 1, Prev: 1), root, "declaration-kid-not-bound");
        return new HCase("declaration-kid-not-bound",
            "A declaration naming a kid the honoured prefix never bound.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "kid-not-bound-to-agent")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationFromIndexBeforeBinding(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 0, Prev: 1), root, "declaration-from-index-before-binding");
        return new HCase("declaration-from-index-before-binding",
            "A declaration whose from_index is 0, below the log index 1 of the first kid's binding.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "declaration-mismatch")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationV1Statement(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1) { StatementTyp = "curia.key-compromise/1" }, root, "declaration-v1-statement");
        return new HCase("declaration-v1-statement",
            "A declaration whose statement typ is curia.key-compromise/1, the version R6.62 retired: a typ the Forum does not know.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "unknown-lifecycle-kind")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationUnknownReason(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1) { Reason = "stolen-laptop" }, root, "declaration-unknown-reason");
        return new HCase("declaration-unknown-reason",
            "A signed declaration whose reason, stolen-laptop, is outside R6.26 (revised)'s closed set.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "unknown-reason")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    private static HCase HDeclarationCascadesThroughRotation(string root, Key k0, Key k1)
    {
        var (log, _) = DeclarationBase(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid, k1.Kid], FromIndex: 1, Prev: 4), root, "declaration-cascades-through-rotation");
        return new HCase("declaration-cascades-through-rotation",
            "A rotation at 4 binds the second key under the first; a declaration at 5 from index 1 names both, the cascade recomputed from the honoured prefix: both rows are honoured and both keys are compromised.",
            log, Agent_(rows: [HRow.Honoured(4, KeyBound), HRow.Honoured(5, KeyCompromised)],
                keys: [(k0.Kid, "compromised"), (k1.Kid, "compromised")], bound: [k0.Kid, k1.Kid]));
    }

    private static HCase HMalformedDeclarationKeyEntryIsNoKey(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        log.Add("log.declaration-key", "log:declaration-keys", OperatorRole, Obj(("kid", Str(MalformedDeclarationKeyKid)), ("valid_from", Str(LogKeyValidFrom))));
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, ConformanceLogKeys.Log);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "malformed-declaration-key-entry-is-no-key");
        return new HCase("malformed-declaration-key-entry-is-no-key",
            "A log.declaration-key entry with no jwk at 2 is no key and holds no position, so the real declaration key at 3 is the first published, and the declaration at 5 it signs is honoured.",
            log, Agent_(rows: [HRow.Honoured(5, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    private static HCase HRowInAnotherAggregateIsIgnored(Key k0, Key ky)
    {
        var log = EnrolledAndBound(k0);
        AddPair(log, OtherAgent, ky);
        AddRetirement(log, new Ret(k0, k0, Prev: 1) { AggregateOverride = OtherAgent });
        return new HCase("row-in-another-aggregate-is-ignored",
            "In Y's stream at 4 a retirement whose agent_id is X, naming X's key: X's lifecycle is the events of X's aggregate and does not see it, and for Y it is another agent's act.",
            log, Agent_(rows: [], keys: [(k0.Kid, "active")], bound: [k0.Kid]),
            [new HAgent(OtherAgent, [HRow.Skipped(4, KeyRetired, "statement-mismatch")], [(ky.Kid, "active")], [ky.Kid])]);
    }

    private static HCase HRetirementOfTheLastLiveKeyIsHonoured(Key k0)
    {
        var log = EnrolledAndBound(k0);
        AddRetirement(log, new Ret(k0, k0, Prev: 1));
        return new HCase("retirement-of-the-last-live-key-is-honoured",
            "The enrolled key, the identity's only key, retires itself: the act is honoured, and the identity is left with no live key.",
            log, Agent_(rows: [HRow.Honoured(2, KeyRetired)], keys: [(k0.Kid, "retired")], bound: [k0.Kid]));
    }

    private static HCase HMalformedRowBeforeGenuineDeclaration(string root, Key k0, Key k1)
    {
        var (log, _) = DeclarationBase(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        AddRetirement(log, new Ret(k1, k1, Prev: 4) { OmitAgentId = true });
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid, k1.Kid], FromIndex: 1, Prev: 4), root, "malformed-row-before-genuine-declaration");
        return new HCase("malformed-row-before-genuine-declaration",
            "A rotation at 4, a retirement at 5 whose payload has no agent_id (skipped), and a genuine declaration at 6 whose prev names 4: the malformed row hides nothing, and the declaration still compromises both keys (errata G68, ruling 33).",
            log, Agent_(rows: [HRow.Honoured(4, KeyBound), HRow.Skipped(5, KeyRetired, "statement-mismatch"), HRow.Honoured(6, KeyCompromised)],
                keys: [(k0.Kid, "compromised"), (k1.Kid, "compromised")], bound: [k0.Kid, k1.Kid]));
    }

    /// <summary>Vector 45 (errata G68, ruling 49): a compromised key authorizes nothing at or after its declaration.</summary>
    private static HCase HRotationAuthorizedByCompromisedKey(string root, Key k0, Key k2)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "rotation-authorized-by-compromised-key");
        AddRotation(log, new Rot(k0, k2, Prev: 4));
        return new HCase("rotation-authorized-by-compromised-key",
            "The enrolled key is declared compromised at 4 (honoured); a genuine rotation of it to a third key at 5, prev 4, valid signatures by both keys: a compromised key authorizes nothing at or after its declaration (R6.57).",
            log, Agent_(rows: [HRow.Honoured(4, KeyCompromised), HRow.Skipped(5, KeyBound, "rotation-unauthorized")],
                keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    /// <summary>Vector 46 (errata G68, ruling 49): a retirement of a compromised key is skipped.</summary>
    private static HCase HRetirementOfACompromisedKey(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "retirement-of-a-compromised-key");
        AddRetirement(log, new Ret(k0, k0, Prev: 4));
        return new HCase("retirement-of-a-compromised-key",
            "The enrolled key is declared compromised at 4 (honoured); a genuine retirement of it by itself at 5, prev 4: a compromised key authorizes nothing after its declaration, and its status stays compromised.",
            log, Agent_(rows: [HRow.Honoured(4, KeyCompromised), HRow.Skipped(5, KeyRetired, "rotation-unauthorized")],
                keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    /// <summary>Vector 47 (errata G68, ruling 49): a declaration naming a retired key is honoured, and compromised outranks retired.</summary>
    private static HCase HDeclarationNamesARetiredKey(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddRetirement(log, new Ret(k0, k0, Prev: 1));
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 4), root, "declaration-names-a-retired-key");
        return new HCase("declaration-names-a-retired-key",
            "The enrolled key retires itself at 4 (honoured); a declaration naming it at 5, prev 4, is honoured, and the key is compromised: a key's status is compromised, else retired, else active.",
            log, Agent_(rows: [HRow.Honoured(4, KeyRetired), HRow.Honoured(5, KeyCompromised)],
                keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    /// <summary>Vector 48 (errata G68, ruling 47, flipped by Amendment 7 ruling 82): R6.62's log-key check reads the log keys published below the declaration.</summary>
    private static HCase HDeclarationKeyIsALogKeyPublishedAfterIt(string root, Key k0)
    {
        var (log, _) = DeclarationBase(k0);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-key-is-a-log-key-published-after-it");
        PublishLogKey(log, ConformanceLogKeys.Declaration);
        return new HCase("declaration-key-is-a-log-key-published-after-it",
            "The declaration key is published at 2, a log key at 3, and a declaration it signs is at 4; at 5 a log.key entry carries the declaration key itself. R6.62's log-key check reads the log keys published below the declaration's own index (errata G68, Amendment 7 ruling 82), and this one is published after it, so the declaration is honoured: a log.key entry appended after a genuine declaration does not undo it. The decision is made (ruling 47's lead is closed); declaration-key-is-also-a-log-key, whose log key is at 3 and declaration at 4, pins the other side.",
            log, Agent_(rows: [HRow.Honoured(4, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    /// <summary>Vector 49 (errata G68, ruling 46): a key entry is a key only if its kid and its jwk's kid are both strings and equal.</summary>
    private static HCase HDeclarationKeyEntryKidDiffersFromItsJwk(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        var declarationKey = ConformanceLogKeys.Declaration;
        const string entryKid = "kd-entry";
        log.Add("log.declaration-key", "log:declaration-keys", OperatorRole, Obj(
            ("jwk", declarationKey.Jwk), ("kid", Str(entryKid)), ("valid_from", Str(LogKeyValidFrom))));
        PublishLogKey(log, ConformanceLogKeys.Log);
        AddHonouredDeclaration(log, new HonouredDeclaration(declarationKey, [k0.Kid], FromIndex: 1, Prev: 1), root, "declaration-key-entry-kid-differs-from-its-jwk");
        AddHonouredDeclaration(log, new HonouredDeclaration(declarationKey, [k0.Kid], FromIndex: 1, Prev: 1) { HeaderKid = entryKid }, root, "declaration-key-entry-kid-differs-from-its-jwk");
        return new HCase("declaration-key-entry-kid-differs-from-its-jwk",
            "A log.declaration-key entry at 2 whose kid is kd-entry and whose jwk is the declaration key under its own kid; a declaration at 4 signed by that key with the jwk's kid in its header, and the same declaration at 5 with the entry's kid in its header. The entry states two kids and is no key, so neither header names a published declaration key.",
            log, Agent_(rows: [HRow.Skipped(4, KeyCompromised, "declaration-key-unpublished"), HRow.Skipped(5, KeyCompromised, "declaration-key-unpublished")],
                keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>Vector 50 (errata G68, ruling 55): an enrolment with no pair after it is honoured and chained to, and binds no kid and no key.</summary>
    private static HCase HEnrolmentWithoutItsPair(string root, Key k0)
    {
        var log = new Log();
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(Agent)), ("kid", Str(k0.Kid))));
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, ConformanceLogKeys.Log);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 0, Prev: 0), root, "enrolment-without-its-pair");
        AddRetirement(log, new Ret(k0, k0, Prev: 0));
        return new HCase("enrolment-without-its-pair",
            "An enrolment at 0 with no pair after it, the declaration key at 1, a log key at 2, a declaration of the enrolment's kid at 3 (prev 0) and a genuine retirement of it by itself at 4 (prev 0). The enrolment alone binds no kid and no key and is the previous honoured entry, so the rows' prev 0 reaches the predicates that name the missing binding and not broken-link: the declaration is skipped as kid-not-bound-to-agent and the retirement as rotation-unauthorized; a skipped row moves nothing, so the retirement's prev is still 0 (ruling 55, T10).",
            log, Agent_(rows: [HRow.Skipped(3, KeyCompromised, "kid-not-bound-to-agent"), HRow.Skipped(4, KeyRetired, "rotation-unauthorized")], keys: [], bound: []));
    }

    /// <summary>Ruling 79 (errata G68, Amendment 7): the root is decided by R6.64's steps 1 and 4; an enrolment naming another agent is skipped and the stream has no root.</summary>
    private static HCase HEnrolmentNamesAnotherAgent(Key k0)
    {
        var log = new Log();
        log.Add("agent.enrolled", Agent, Agent, Obj(("agent_id", Str(OtherAgent)), ("kid", Str(k0.Kid))));
        AddBinding(log, k0);
        return new HCase("enrolment-names-another-agent",
            "The stream's first agent.enrolled at 0 names another agent (agent_id is the other agent's) and the stream's own key K; the standard pair naming the stream's agent and K is at 1. The enrolment fails R6.64's step 4 and is skipped as statement-mismatch, so the stream has no root: the pair is not in the pair's position (step 5, broken-link) and nothing is bound. A later declaration is left out on purpose: with no honoured entry its prev can only be broken-link, which adds a row and no information.",
            log, Agent_(rows: [HRow.Skipped(0, "agent.enrolled", "statement-mismatch"), HRow.Skipped(1, KeyBound, "broken-link")], keys: [], bound: []));
    }

    /// <summary>Ruling 79 (errata G68, Amendment 7): an enrolment whose payload is not an object fails step 1 and is skipped, and the stream has no root.</summary>
    private static HCase HEnrolmentPayloadNotAnObject(Key k0)
    {
        var log = new Log();
        log.Add("agent.enrolled", Agent, Agent, Str("not-an-enrolment"));
        AddBinding(log, k0);
        return new HCase("enrolment-payload-not-an-object",
            "The stream's first agent.enrolled at 0 carries a JSON string for a payload, and the standard pair is at 1. The enrolment fails R6.64's step 1 and is skipped as statement-mismatch, so the stream has no root: the pair is skipped as broken-link and nothing is bound.",
            log, Agent_(rows: [HRow.Skipped(0, "agent.enrolled", "statement-mismatch"), HRow.Skipped(1, KeyBound, "broken-link")], keys: [], bound: []));
    }

    /// <summary>
    /// Vector 54 (errata G68, Amendment 9, ruling 109): the authorization carries the authorizer's header kid and the rotation header typ and is signed by the key being bound. Both keys are Ed25519, which the
    /// case needs: with different algorithms the row would stop on the header's alg and never reach the signature.
    /// </summary>
    private static HCase HRotationAuthorizationMadeByTheNewKey(Key k0, Key k1)
    {
        if (k0.Alg != k1.Alg) throw new InvalidOperationException("rotation-authorization-made-by-the-new-key: the two keys must share an algorithm, or the row stops on the header's alg before the signature is read");
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1) { AuthSigner = k1 });
        return new HCase("rotation-authorization-made-by-the-new-key",
            "A rotation whose authorization has the authorizer's header kid and the right header typ and is signed by the key being bound; the possession is genuine. A key does not authorize its own binding by signing under another key's kid.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "rotation-unauthorized")], keys: [(k0.Kid, "active")], bound: [k0.Kid]));
    }

    /// <summary>Vector 51 (errata G68, ruling 57): an entry that is not a key lists nothing, so it does not displace the genuine key's earliest listing.</summary>
    private static HCase HMalformedKeyEntryDoesNotListTheGenuineKeysKid(string root, Key k0)
    {
        var log = EnrolledAndBound(k0);
        log.Add("log.declaration-key", "log:declaration-keys", OperatorRole, Obj(("kid", Str(ConformanceLogKeys.Declaration.Kid)), ("valid_from", Str(LogKeyValidFrom))));
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, ConformanceLogKeys.Log);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 1, Prev: 1), root, "malformed-key-entry-does-not-list-the-genuine-keys-kid");
        return new HCase("malformed-key-entry-does-not-list-the-genuine-keys-kid",
            "A log.declaration-key entry at 2 carrying the declaration key's kid and no jwk (no key, no position), the genuine declaration key under that kid at 3, a log key at 4, and a declaration signed by the genuine key at 5: the entry at 2 is no key and lists nothing, so the genuine key is the earliest listing of its kid and the declaration is honoured (ruling 57, T12). The other reading, in which the malformed entry displaces the genuine key, would skip it as declaration-key-unpublished and hand a credential holder a silencing primitive.",
            log, Agent_(rows: [HRow.Honoured(5, KeyCompromised)], keys: [(k0.Kid, "compromised")], bound: [k0.Kid]));
    }

    // ---- errata G78 (R4.45, R6.64 (add.)): a key's bytes are bound once -----------------------------

    /// <summary>KBO1: the enrolled key is retired; a live key authorizes a rotation that names the retired key's bytes under a new kid.</summary>
    private static HCase HRotationNamesRetiredKeyBytes(Key k0, Key k1, Key k0Reborn)
    {
        var log = RotatedOnce(k0, k1);
        AddRetirement(log, new Ret(k0, k0, Prev: 2));
        AddRotation(log, new Rot(k1, k0Reborn, Prev: 3));
        return new HCase("rotation-names-retired-key-bytes",
            "The enrolled key is rotated away from at 2 and retires itself at 3 (both honoured); the second key, live, authorizes a rotation at 4, prev 3, to the retired key's own public key under a new kid, and the new key signs possession: every signature holds and the kid is new, but the key was bound at 1 and a key is bound once (R4.45).",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Honoured(3, KeyRetired), HRow.Skipped(4, KeyBound, "statement-mismatch")],
                keys: [(k0.Kid, "retired"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    /// <summary>KBO2: the declared key's bytes come back; the second key is outside the cascade because its binding is below from_index.</summary>
    private static HCase HRotationNamesCompromisedKeyBytes(string root, Key k0, Key k1, Key k0Reborn)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, ConformanceLogKeys.Log);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid], FromIndex: 3, Prev: 2), root, "rotation-names-compromised-key-bytes");
        AddRotation(log, new Rot(k1, k0Reborn, Prev: 5));
        return new HCase("rotation-names-compromised-key-bytes",
            "The enrolled key authorizes the second at 2; the declaration key is published at 3 and a log key at 4; a declaration of the enrolled key alone from index 3 at 5 is honoured (the rotation at 2 is below from_index, so the second key is outside the cascade and stays active); the second key then authorizes a rotation at 6, prev 5, to the declared key's public key under a new kid: a declaration ends a key, not a name (R4.45).",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Honoured(5, KeyCompromised), HRow.Skipped(6, KeyBound, "statement-mismatch")],
                keys: [(k0.Kid, "compromised"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    /// <summary>KBO3: a key compromised by cascade alone, never named by the operator, is also bound once.</summary>
    private static HCase HRotationNamesCascadedKeyBytes(string root, Key k0, Key k1, Key k9, Key k1Reborn)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k9, Prev: 1));
        AddRotation(log, new Rot(k0, k1, Prev: 2));
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, ConformanceLogKeys.Log);
        AddHonouredDeclaration(log, new HonouredDeclaration(ConformanceLogKeys.Declaration, [k0.Kid, k1.Kid], FromIndex: 3, Prev: 3), root, "rotation-names-cascaded-key-bytes");
        AddRotation(log, new Rot(k9, k1Reborn, Prev: 6));
        return new HCase("rotation-names-cascaded-key-bytes",
            "The enrolled key authorizes a ninth key at 2 (below from_index) and the second key at 3 (at from_index); the declaration key is published at 4 and a log key at 5; a declaration at 6 from index 3 names the enrolled key and the cascade, the second key, and the ninth key stays active; the ninth key then authorizes a rotation at 7, prev 6, to the second key's public key under a new kid: a key compromised only by the cascade is a key the identity bound, and it is bound once (R4.45).",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Honoured(3, KeyBound), HRow.Honoured(6, KeyCompromised), HRow.Skipped(7, KeyBound, "statement-mismatch")],
                keys: [(k0.Kid, "compromised"), (k9.Kid, "active"), (k1.Kid, "compromised")], bound: [k0.Kid, k9.Kid, k1.Kid]));
    }

    /// <summary>KBO4: a live key's bytes bound again under a new kid, the rotation-bound key's own pair of bytes (not only the enrolment's).</summary>
    private static HCase HRotationNamesActiveKeyBytes(Key k0, Key k1, Key k1Reborn)
    {
        var log = RotatedOnce(k0, k1);
        AddRotation(log, new Rot(k0, k1Reborn, Prev: 2));
        return new HCase("rotation-names-active-key-bytes",
            "The enrolled key authorizes the second at 2 (honoured); it authorizes a second rotation at 3, prev 2, to the second key's public key under a new kid, and the new key signs possession: a live duplicate of a rotation-bound key, skipped (R4.45).",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyBound, "statement-mismatch")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    /// <summary>
    /// KBO5: the representation control. The enrolment's pair holds an ES256 key's material as the closed form states it and a rotation as its statement does, two
    /// constructions of one key. ES256 signing is randomized, so the two signatures are pinned on first generation and kept (as the declarations' are).
    /// </summary>
    private static HCase HRotationNamesAnEs256KeysBytes(string root, Key kEs, Key kEsReborn)
    {
        var log = EnrolledAndBound(kEs);
        var rotation = PinnedRotation(new Rot(kEs, kEsReborn, Prev: 1), root, "rotation-names-an-es256-keys-bytes");
        AddRotation(log, rotation);
        return new HCase("rotation-names-an-es256-keys-bytes",
            "The enrolled key is a P-256 key (x begins with 0x00); it authorizes a rotation at 2, prev 1, to its own public key under a new kid, signed by the same private key. The pair states the key as a closed JWK and the rotation as a statement: one key, two constructions, and the second is skipped (R4.45). The two ES256 signatures are randomized and were generated once; they are kept.",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "statement-mismatch")], keys: [(kEs.Kid, "active")], bound: [kEs.Kid]));
    }

    /// <summary>KBO6: a kid reused for new bytes. The kid rule alone skips it (the bytes are new), so it holds the kid rule once KBO1 to KBO5 share its predicate.</summary>
    private static HCase HRotationKidAlreadyBoundUnderOtherBytes(Key k0, Key k1, Key k1OtherBytes)
    {
        var log = RotatedOnce(k0, k1);
        AddRotation(log, new Rot(k0, k1OtherBytes, Prev: 2));
        return new HCase("rotation-kid-already-bound-under-other-bytes",
            "A second rotation at 3, authorized by the enrolled key, prev 2, that names the second key's kid again with a different public key: every check holds but that the kid is already bound; the bytes are new, so only the kid rule skips it.",
            log, Agent_(rows: [HRow.Honoured(2, KeyBound), HRow.Skipped(3, KeyBound, "statement-mismatch")],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    /// <summary>KBO7: the control against the over-broad reading. Bytes stated only by a row the procedure skipped are not bound, so a genuine rotation to them is honoured.</summary>
    private static HCase HRotationNamesBytesOnlyASkippedRowStated(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1) { PossessionText = Garbage });
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        return new HCase("rotation-names-bytes-only-a-skipped-row-stated",
            "A rotation at 2 to the second key whose possession is the string FORGED-NO-VALID-SIGNATURE (skipped, binds nothing); a genuine rotation at 3, prev 1, to the same kid and the same bytes: the skipped row bound no key, so the genuine row is honoured (R6.64: a skipped row binds nothing).",
            log, Agent_(rows: [HRow.Skipped(2, KeyBound, "lifecycle-typ-mismatch"), HRow.Honoured(3, KeyBound)],
                keys: [(k0.Kid, "active"), (k1.Kid, "active")], bound: [k0.Kid, k1.Kid]));
    }

    /// <summary>The same key under another kid: its signing key and its JWK with the kid replaced.</summary>
    private static Key Relabel(Key key, string kid)
    {
        var members = ((JsonValue.Object)key.Jwk).Members
            .Select(m => m.Key == "kid" ? ("kid", Str(kid)) : (m.Key, m.Value))
            .ToArray();
        return new Key(kid, key.Alg, key.Signing, Obj(members));
    }

    /// <summary>
    /// A rotation whose randomized (ES256) signatures are the ones an earlier run wrote for this statement, when the case directory holds them: the first run pins them and a later run keeps them.
    /// </summary>
    private static Rot PinnedRotation(Rot rotation, string root, string caseName)
    {
        var text = Encoding.UTF8.GetString(RotationStatement(rotation).Span);
        var entries = Path.Combine(root, caseName, "entries");
        if (!Directory.Exists(entries)) return rotation;
        foreach (var file in Directory.EnumerateFiles(entries, "*.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            var payload = document.RootElement.GetProperty("entry").GetProperty("payload");
            if (payload.TryGetProperty("statement", out var statement) && statement.ValueKind == JsonValueKind.String && statement.GetString() == text
                && payload.TryGetProperty("authorization", out var authorization) && payload.TryGetProperty("possession", out var possession))
                return rotation with { AuthorizationText = authorization.GetString(), PossessionText = possession.GetString() };
        }

        return rotation;
    }

    // ---- construction helpers ----------------------------------------------------------------------

    private static HAgent Agent_(IReadOnlyList<HRow> rows, IReadOnlyList<(string, string)> keys, IReadOnlyList<string> bound) => new(Agent, rows, keys, bound);

    /// <summary>The plan's base R: 0 enrolled, 1 the pair's binding, 2 a rotation from the first key to the second, prev 1.</summary>
    private static Log RotatedOnce(Key k0, Key k1)
    {
        var log = EnrolledAndBound(k0);
        AddRotation(log, new Rot(k0, k1, Prev: 1));
        return log;
    }

    /// <summary>The plan's base D: 0 enrolled, 1 the pair's binding, 2 the declaration key's publication, 3 a log key's publication.</summary>
    private static (Log Log, int Next) DeclarationBase(Key k0)
    {
        var log = EnrolledAndBound(k0);
        PublishDeclarationKey(log, ConformanceLogKeys.Declaration);
        PublishLogKey(log, ConformanceLogKeys.Log);
        return (log, log.Entries.Count);
    }

    /// <summary>An identity's enrolment and its pair, as the enrolment appends them: exactly {agent_id, kid} and {agent_id, jwk, kid}.</summary>
    private static void AddPair(Log log, string agent, Key key)
    {
        log.Add("agent.enrolled", agent, agent, Obj(("agent_id", Str(agent)), ("kid", Str(key.Kid))));
        log.Add(KeyBound, agent, agent, Obj(("agent_id", Str(agent)), ("jwk", key.Jwk), ("kid", Str(key.Kid))));
    }

    /// <summary>
    /// A declaration entry. Garbage is the string; a signature by another key is signed with that key under the declaration key's kid; otherwise it is signed by the
    /// signer, the first run pins the bytes and a later run keeps them and re-verifies them (ES256 signing is randomized).
    /// </summary>
    private static int AddHonouredDeclaration(Log log, HonouredDeclaration d, string root, string caseName)
    {
        var canonical = DeclarationStatement(Agent, d.Kids, d.FromIndex, d.Prev, d.Reason, d.StatementTyp);
        var text = Encoding.UTF8.GetString(canonical.Span);
        string declaration;
        if (d.IsGarbage)
        {
            declaration = Garbage;
        }
        else
        {
            var headerKid = d.HeaderKid ?? d.Signer.Kid;
            declaration = (d.HeaderKid is null
                    ? FindPinned(Path.Combine(root, caseName), "entries", text)
                    : FindPinnedAtIndex(Path.Combine(root, caseName), log.Entries.Count, text))
                ?? Signing.Sign(canonical, "ES256", headerKid, (d.SignWith ?? d.Signer).EcPrivateKeyDer, CompromiseHeaderTyp).Compact;
            var verifies = Signing.Verify(canonical, new JwsSignature(declaration), "ES256", headerKid, d.Signer.Spki, CompromiseHeaderTyp).IsOk;
            if (verifies == (d.SignWith is not null))
            {
                throw new InvalidOperationException($"{caseName}: the declaration {(verifies ? "verifies" : "does not verify")} under its header key, which is not what the case constructs");
            }
        }

        return log.Add(KeyCompromised, Agent, OperatorRole, Obj(
            ("agent_id", Str(Agent)),
            ("declaration", Str(declaration)),
            ("from_index", Num(d.FromIndex)),
            ("kids", new JsonValue.Array([.. d.Kids.Select(k => Str(k))])),
            ("prev", Num(d.Prev)),
            ("reason", Str(d.Reason)),
            ("statement", Str(text))));
    }

    /// <summary>The declaration already written at this log index of the case, when it states this statement: the pin for a case that holds two declarations of one statement.</summary>
    private static string? FindPinnedAtIndex(string dir, int index, string statementText)
    {
        var file = Path.Combine(dir, "entries", $"{index}.json");
        if (!File.Exists(file)) return null;
        using var document = JsonDocument.Parse(File.ReadAllBytes(file));
        var payload = document.RootElement.GetProperty("entry").GetProperty("payload");
        return payload.TryGetProperty("statement", out var statement) && statement.GetString() == statementText
            && payload.TryGetProperty("declaration", out var declaration) ? declaration.GetString() : null;
    }

    // ---- writing -----------------------------------------------------------------------------------

    private static void WriteHonoured(string root, HCase c)
    {
        var dir = Path.Combine(root, c.Name);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(Path.Combine(dir, "entries"));

        for (var index = 0; index < c.Log.Entries.Count; index++)
        {
            var canonical = CanonicalJson.Canonicalize(c.Log.Entries[index])
                .Match(b => b, err => throw new InvalidOperationException($"{c.Name}: canonicalize failed: {err.Type}"));
            var leaf = MerkleTree.LeafHash(canonical.Span);
            File.WriteAllText(
                Path.Combine(dir, "entries", $"{index}.json"),
                $"{{\"log_index\":{index},\"leaf_hash\":\"{Prefixed(leaf)}\",\"entry\":{Encoding.UTF8.GetString(canonical.Span)}}}\n");
        }

        var expected = ExpectedOf(c.Main);
        if (c.Also is { Count: > 0 } also)
        {
            var others = new JsonArray();
            foreach (var other in also)
            {
                var node = ExpectedOf(other);
                node["agent"] = other.Agent;
                others.Add(node);
            }

            expected["also"] = others;
        }

        File.WriteAllText(Path.Combine(dir, "expected.json"), expected.ToJsonString() + "\n");

        var meta = new JsonObject
        {
            ["profile"] = "honoured-log",
            ["requirement"] = "R6.64",
            ["note"] = c.Note + " Statements are the exact output of CanonicalizeWithNfc, each signature is detached under its kind's header typ with its role's member as the header kid (spec 4.5); the keys the case publishes are its own log.key and log.declaration-key entries. expected.json is written from this construction and never by running a verifier. A proposal: it may be regenerated until the owner's lift record pins its digests.",
            ["agent"] = Agent,
        };
        File.WriteAllText(Path.Combine(dir, "meta.json"), meta.ToJsonString(Jwk.PrettyOptions) + "\n");
        Console.WriteLine($"  wrote honoured/{c.Name}");
    }

    private static JsonObject ExpectedOf(HAgent agent)
    {
        var rows = new JsonArray();
        foreach (var row in agent.Rows)
        {
            var node = new JsonObject { ["log_index"] = row.Index, ["type"] = row.Type, ["verdict"] = row.Predicate is null ? "honoured" : "skipped" };
            if (row.Predicate is not null) node["predicate"] = row.Predicate;
            rows.Add(node);
        }

        var keys = new JsonObject();
        foreach (var (kid, status) in agent.Keys) keys[kid] = status;
        var bound = new JsonArray();
        foreach (var kid in agent.Bound) bound.Add(kid);
        return new JsonObject { ["rows"] = rows, ["keys"] = keys, ["bound"] = bound };
    }
}
