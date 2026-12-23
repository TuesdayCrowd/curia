using System.Buffers.Text;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Curia.Canon;
using Curia.Canon.Acta;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Sodium;
using Curia.Client;
using Curia.Domain.Acta;
using Curia.Domain.Content;
using Curia.Domain.Serving;

namespace Curia.Tests.Shared;

/// <summary>
/// A Forum that serves one real signed post, one real Acta, and one real signed head.
///
/// <para><b>Why this file is linked into two test projects rather than written twice.</b> The
/// property R6.51 and R11.18 are about is that the <i>same</i> material behaves differently on two
/// surfaces: the reference client may fetch a log entry as proof material, and the MCP adapter may
/// not return it as content. Two fixtures could drift, and the first thing to drift would be the
/// marker whose absence is the assertion -- leaving a P22 gate that watches a string the entry no
/// longer contains, which is this project's trap 11 exactly. One fixture, linked.</para>
///
/// <para><b>Why the material is built rather than pinned.</b> Trap 1 in this project's list is a
/// probe that tests a shape production never produces. Every document below is assembled by the
/// same computations the Forum uses -- <see cref="SubmissionBuilder"/> for the envelope,
/// <see cref="LogLeaf"/>'s six members under pure RFC 8785 for the entry,
/// <see cref="MerkleTree"/> for the tree, <see cref="LogEntries.HeadDocument"/> under
/// <c>curia-head+jws</c> for the head -- so a change to any frozen encoding moves the fixture with
/// the code, and the cross-implementation test against <c>curia-testis</c> is what stops both
/// drifting together.</para>
///
/// <para><b>Every knob is a falsification.</b> Each property below turns off exactly one link in
/// the chain R6.52 requires, so a test can assert that removing it is detected rather than
/// asserting only that the intact case passes.</para>
/// </summary>
internal sealed class StubLog : IDisposable
{
    internal const string PostId = "01J0000000000000000000000A";
    internal const string Author = "https://agents.example/alice";

    /// <summary>The author the stub's agent signs as and every route serves: <see cref="Author"/> unless a hostile suffix was given at construction.</summary>
    internal string ServedAuthor { get; }
    internal const string AgentKid = "alice-1";
    internal const string LogKid = "log-1";

    internal static readonly Uri Forum = new("http://forum.test");
    internal Uri ServedForum { get; }   // errata G146: the Forum the profile records: Forum, or a reserved listener address

    /// <summary>
    /// A string that appears only inside the log entry's payload, never in anything the serving
    /// path returns. R6.51 forbids a client surfacing a log entry, and a marker is how a test can
    /// tell that a tool did not.
    /// </summary>
    internal const string EntryOnlyMarker = "MARKER-THIS-BODY-IS-ONLY-IN-THE-LOG-ENTRY";

    private readonly string _root;
    private readonly EnrolledAgent _agent;
    private readonly ECDsa _logKey;
    private HttpClient? _http;
    private StubHandler? _handler;

    /// <param name="refsJson">
    /// R8.66 (errata G28): the question's <c>refs</c> as a raw JSON array, replacing the signed one, and signed again by the stub's agent: a
    /// post whose author signed an item the reader cannot read (a <c>value</c>-spelled item, a non-object). Null leaves the member as built.
    /// </param>
    /// <param name="codeBlocksJson">The same for <c>code_blocks</c>.</param>
    /// <param name="tagsJson">The same for <c>tags</c>, so a revision's inheriting nothing is a fact about a post that has some (R11.40).</param>
    internal StubLog(
        int treeSize = 5,
        int postIndex = 2,
        int keyIndex = 1,
        string bodySuffix = "",
        int? enrolledIndex = null,
        string? refsJson = null,
        string? codeBlocksJson = null,
        string? tagsJson = null,
        StubLog? logKeyOf = null,
        string signedAuthorSuffix = "",
        Uri? forum = null)
    {
        ServedForum = forum ?? Forum;
        // Errata G140 (R6.81): the author this stub's agent signs as and every route serves, so that a fixture whose author is hostile text is a verified post with a hostile author, not a mismatch. The wire rewriting
        // of HostileSuffix/HostileMember then makes one served member hostile at a time, which a test that does so asks for.
        ServedAuthor = Author + signedAuthorSuffix;
        _root = Directory.CreateTempSubdirectory("curia-stub-log-").FullName;

        var store = new ProfileStore(_root);
        using (var created = store.Create("alice", ServedAuthor, AgentKid, ServedForum).TryGetValue(out var first, out _)
            ? first!
            : throw new InvalidOperationException("the stub could not create an agent"))
        {
            // Errata G139 (trap 348): the stub's author is served as an enrolled agent, so its profile records its enrolment, as every profile `curia enrol` completes does; memory and disk agree because the agent is loaded back.
            store.RecordEnrollment(created.Profile, "2026-01-01T00:00:00Z");
        }

        _agent = store.Load("alice").TryGetValue(out var agent, out _)
            ? agent!
            : throw new InvalidOperationException("the stub could not load its agent");

        _logKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        // Errata G59 (R6.61): a retained head is verified under the key set the served head is, so a fork (two logs, one size, two roots) needs both heads signed by the log's key; a stub that is a fork of
        // another shares its log key, as two databases do that one operator signs heads for.
        if (logKeyOf is not null) _logKey.ImportParameters(logKeyOf._logKey.ExportParameters(includePrivateParameters: true));

        var draft = new PostDraft
        {
            Kind = PostKind.Question,
            Board = "b",
            Title = "t",
            Body = "A question whose body carries " + EntryOnlyMarker + " and nothing else of note." + bodySuffix,
        };

        Submission = SubmissionBuilder.Build(_agent, draft, DateTimeOffset.UnixEpoch)
            .TryGetValue(out var signed, out _)
            ? WithMembers(_agent, signed!, refsJson, codeBlocksJson, tagsJson)
            : throw new InvalidOperationException("the stub could not sign a post");

        Canonical = Encoding.UTF8.GetString(Submission.Canonical.Span);
        _baseSubmission = Submission;

        // The canonical thread's one answer, for R8.19's refusal: a real answer, by the same agent,
        // under the question above. It used to be the QUESTION itself served in the answers array,
        // which made "no span of the matched question is echoed" (R8.61) impossible to assert --
        // the matched question was the only thing the refusal carried.
        Answer = SubmissionBuilder.Build(
                _agent,
                new PostDraft
                {
                    Kind = PostKind.Answer,
                    Board = "b",
                    Parent = PostId,
                    Body = "An answer whose body carries " + AnswerMarker + ", served under the canonical question." + bodySuffix,
                },
                DateTimeOffset.UnixEpoch)
            .TryGetValue(out var answer, out _)
            ? answer!
            : throw new InvalidOperationException("the stub could not sign the answer");

        PostIndex = postIndex;
        Entry = BuildEntry(PostId, "question", null, Canonical, Submission.Signature, Submission.PrefixedDigest);

        // The answer has a leaf of its own, so the proof R8.19's refusal serves with it is a real
        // proof: the Forum serves `log_index` and `inclusion_proof` on every post it returns, the
        // answers in a 409 included, and a fixture without them has nothing to lose (the MCP plan's
        // trap 4).
        if (treeSize <= postIndex + 1)
            throw new ArgumentOutOfRangeException(nameof(treeSize), "the stub needs a leaf after the post's for the canonical thread's answer");

        AnswerIndex = postIndex + 1;
        AnswerEntry = BuildEntry(
            AnswerPostId, "answer", PostId, Encoding.UTF8.GetString(Answer.Canonical.Span), Answer.Signature, Answer.PrefixedDigest);

        // R4.34's binding of alice's key, as an enrollment appends it: the public JWK the Forum's key
        // set publishes, rendered by the same PublicJwk.Of the Forum uses. By default it sits before the
        // post, as every binding the Forum writes does; a later index is the bound-after-post case.
        if (keyIndex == postIndex || keyIndex == AnswerIndex || keyIndex < 0 || keyIndex >= treeSize)
            throw new ArgumentOutOfRangeException(nameof(keyIndex), "the key's binding needs a leaf of its own");

        KeyIndex = keyIndex;

        // The identity's enrolment, the entry its lifecycle opens with (R4.38): the nearest leaf below the binding that is
        // neither the post nor the answer, unless the test names one. A binding with nothing before it has no chain to link
        // from, and R6.54 (add.)'s reader refuses it.
        EnrolledIndex = enrolledIndex
            ?? Enumerable.Range(0, keyIndex).Reverse().Cast<int?>().FirstOrDefault(i => i != postIndex && i != AnswerIndex)
            ?? throw new ArgumentOutOfRangeException(nameof(keyIndex), "the key's binding needs a leaf before it for the enrolment");
        if (EnrolledIndex == postIndex || EnrolledIndex == AnswerIndex || EnrolledIndex == keyIndex || EnrolledIndex < 0 || EnrolledIndex >= keyIndex)
            throw new ArgumentOutOfRangeException(nameof(enrolledIndex), "the enrolment needs a leaf of its own, before the binding's");

        EnrolledEntry = BuildEnrolledEntry();
        KeyEntry = BuildKeyEntry(PublicJwk.Of(new PublicKeyMaterial("ES256", AgentKid, PublicSubjectPublicKeyInfo()))
            .TryGetValue(out var jwk, out _)
            ? jwk!
            : throw new InvalidOperationException("the stub's key has no public JWK"));

        // The post's leaf is real, and so is its key's binding; the rest are filler, distinct and in
        // no particular relation to either. A verifier only ever fetches the entries it is proving, so
        // the others need only exist.
        var leaves = ImmutableArray.CreateBuilder<ImmutableArray<byte>>(treeSize);
        for (var i = 0; i < treeSize; i++)
        {
            leaves.Add(i == postIndex
                ? LeafOf(Entry)
                : i == AnswerIndex
                    ? LeafOf(AnswerEntry)
                    : i == KeyIndex
                        ? LeafOf(KeyEntry)
                        : i == EnrolledIndex
                            ? LeafOf(EnrolledEntry)
                            : MerkleTree.LeafHash(Encoding.UTF8.GetBytes($"filler-leaf-{i}")));
        }

        Leaves = leaves.MoveToImmutable();
        HeadTreeSize = treeSize;
    }

    internal SignedSubmission Submission { get; private set; }

    /// <summary>The question as the constructor signed it (errata G145): <see cref="ServedBoard"/> and <see cref="ServedParent"/> sign again over it, so a fixture serves what it signs.</summary>
    private SignedSubmission? _baseSubmission;

    /// <summary>
    /// Errata G61 (R11.85): the <c>board</c> member of the post served at <see cref="PostId"/>, the Forum's word for it. The signed canonical form keeps its board
    /// <c>b</c>; a client takes the board of a reply from this member, so a fact serves a board the grammar refuses, or one holding a control character.
    /// </summary>
    internal string ServedBoard
    {
        get => _servedBoard;
        set
        {
            _servedBoard = value;
            ResignQuestion();
        }
    }

    private string _servedBoard = "b";

    /// <summary>
    /// Errata G145 (Gate B): the <c>board</c> column of the post served at <see cref="PostId"/> and nothing else, with no re-signing: the served board differs from the one the envelope the signature is attached to names (a re-filed post),
    /// while the entry, the leaf and the proof stay the honest ones. Where <see cref="ServedBoard"/> serves what it signs, this serves what it does not.
    /// </summary>
    internal string? ServedBoardColumn { get; set; }

    /// <summary>The profile store's directory (errata G61): where a command run against this stub finds the agent <c>alice</c>.</summary>
    internal string Home => _root;

    /// <summary>The stub as an HTTP handler (errata G61): what a command run in process is given in place of a network.</summary>
    internal HttpMessageHandler Handler => _handler ??= new StubHandler(this);

    internal string Canonical { get; private set; }

    /// <summary>The canonical question's one answer, served in R8.19's duplicate refusal.</summary>
    internal SignedSubmission Answer { get; }

    /// <summary>A string that appears only in <see cref="Answer"/>'s body.</summary>
    internal const string AnswerMarker = "MARKER-THIS-BODY-IS-THE-CANONICAL-THREADS-ANSWER";

    internal const string AnswerPostId = "01J0000000000000000000000C";

    /// <summary>
    /// The profile directory holding the stub's own enrolled agent, <c>alice</c>. A write test loads
    /// its own <see cref="EnrolledAgent"/> from here, so the posts it signs verify under the JWKS the
    /// stub serves.
    /// </summary>
    internal ProfileStore Store => new(_root);

    internal int PostIndex { get; }

    /// <summary>The answer's leaf index: the one after the post's.</summary>
    internal int AnswerIndex { get; }

    /// <summary>R6.46's six members for the answer's <c>post.accepted</c>.</summary>
    internal JsonValue.Object AnswerEntry { get; }

    internal JsonValue.Object Entry { get; private set; }

    /// <summary>The leaf that binds alice's key (R4.34), and the one the key set names for it (R6.54).</summary>
    internal int KeyIndex { get; }

    /// <summary>R6.46's six members for alice's <c>agent.key-bound</c>.</summary>
    internal JsonValue.Object KeyEntry { get; private set; }

    /// <summary>The leaf of alice's <c>agent.enrolled</c>, which her lifecycle opens with and her binding follows.</summary>
    internal int EnrolledIndex { get; }

    /// <summary>R6.46's six members for alice's <c>agent.enrolled</c>.</summary>
    internal JsonValue.Object EnrolledEntry { get; }

    /// <summary>
    /// The identity's lifecycle indices as the key set lists them: its enrolment and its binding, or, for an identity
    /// enrolled before R4.34 (<see cref="EnrollBeforeKeyBinding"/>), the enrolment alone.
    /// </summary>
    internal IReadOnlyList<int> LifecycleIndices => _enrolledBeforeKeyBinding ? [KeyIndex] : [EnrolledIndex, KeyIndex];

    private bool _enrolledBeforeKeyBinding;

    /// <summary>The size the served head covers. Set below the post's index to strand it (R6.48).</summary>
    internal int HeadTreeSize { get; set; }

    /// <summary>The timestamp every head this log serves signs (R11.94's probes put a string here the client cannot read).</summary>
    internal string HeadTimestamp { get; set; } = "1970-01-01T00:00:00Z";

    // ---- falsification knobs ------------------------------------------------------------------

    /// <summary>Answer <c>/v1/jwks</c> with a transport failure: the "could not check" case for R6.52's first check.</summary>
    internal bool JwksUnreachable { get; set; }

    /// <summary>Serve the key set with no <c>curia_log_index</c>: R6.54's check has nowhere to look.</summary>
    internal bool KeySetNamesNoLogIndex { get; set; }

    /// <summary>
    /// Members appended to the key set <c>/v1/jwks</c> serves (errata G68, R4.41: <c>curia_skipped</c> and <c>curia_skipped_total</c>), or null for a key set that carries neither.
    /// As the Forum serves an identity none of whose rows it skips: both members, the list empty and the total 0 (<c>StubFidelityTests</c> R6.54 holds the stub to that). Null is the
    /// Forum that does not say.
    /// </summary>
    internal string? SkippedMembersJson { get; set; } = "\"curia_skipped\":[],\"curia_skipped_total\":0";

    /// <summary>
    /// Serve the key as compromised (R6.57): the declaration's log index and its <c>from_index</c>, as
    /// <c>curia_compromised_log_index</c> and <c>curia_disputed_from</c>. The Forum's word on the read path.
    /// </summary>
    internal (long Declaration, long From)? KeyCompromised { get; set; }

    /// <summary>
    /// Serve the proof of the key's binding from a tree of the same size that is not this log's: one
    /// filler leaf differs, so the binding and its audit path are sound and the root is not the one the
    /// head signs. The post's own proof is untouched, so only the key's is held to the wrong root.
    /// </summary>
    internal bool KeyProofFromAnotherTree { get; set; }

    /// <summary>Serve the key's entry route with a <c>leaf_hash</c> that is not its leaf's, and nothing else wrong.</summary>
    internal bool KeyEntryRouteReportsAWrongLeafHash { get; set; }

    /// <summary>Serve the key's entry route naming a <c>log_index</c> that is not the one requested, and nothing else wrong.</summary>
    internal bool KeyEntryRouteNamesAnotherIndex { get; set; }

    /// <summary>Serve the key's entry route truncated mid-document: a body that does not parse.</summary>
    internal bool KeyEntryRouteServesGarbage { get; set; }

    /// <summary>Serve the key's proof route truncated mid-document: a body that does not parse.</summary>
    internal bool KeyProofRouteServesGarbage { get; set; }

    /// <summary>Answer the key's entry route with 503: an entry this client could not fetch, and nothing else wrong.</summary>
    internal bool KeyEntryRouteUnavailable { get; set; }

    /// <summary>
    /// Embed in the post's read a proof of its leaf from a tree of the same size that is not this
    /// log's (<see cref="ProofFromAnotherTreeAt"/>): the leaf and its path are sound, and the root is
    /// one the head does not sign.
    /// </summary>
    internal bool PostProofFromAnotherTree { get; set; }

    /// <summary>Answer the post's entry route with 503: an entry this client could not fetch, and nothing else wrong.</summary>
    internal bool PostEntryRouteUnavailable { get; set; }

    /// <summary>
    /// Answer the consistency route with 503: a proof this client could not fetch, and nothing else
    /// wrong. A Forum that has forked the log can do exactly this, which is why it must not read as
    /// verified (R6.53).
    /// </summary>
    internal bool ConsistencyRouteRefuses { get; set; }

    /// <summary>
    /// CWK57 (errata G59, R11.83): serve the first node of every consistency path as this text, a proof whose roots are the heads' own and whose path holds something that is not
    /// a sha256 digest. Null serves the honest path.
    /// </summary>
    internal string? ConsistencyPathNode { get; set; }

    /// <summary>
    /// R11.52 (errata G40): answer <c>GET /v1/posts/{id}</c> with this status and a problem document of <c>curia/stub/unavailable</c> instead of the post, as
    /// a Forum does when it fails: a refusal of the read that says nothing about the id.
    /// </summary>
    internal HttpStatusCode? PostReadFailsWith { get; set; }

    /// <summary>
    /// R11.52: answer <c>GET /v1/posts/{id}</c> with <c>404</c> and a problem document of this type (<c>about:blank</c>, a proxy's, or a
    /// <c>curia/</c> type that is not the Forum's post-not-found one): a 404 that says nothing about the id.
    /// </summary>
    internal string? PostReadNotFoundType { get; set; }

    /// <summary>R11.52: fail <c>GET /v1/posts/{id}</c> at the transport, as an unreachable Forum does: the request throws and no response arrives.</summary>
    internal bool PostReadThrows { get; set; }

    /// <summary>
    /// R11.52: refuse <c>POST /v1/posts/{id}/accept</c> and <c>/flags</c> as the Forum refuses a write against an id no post bears: <c>404</c>,
    /// <c>curia/posts/not-found</c>, title <c>No such post</c>, detail <c>post=&lt;id&gt;</c> (the cause the tools quote).
    /// </summary>
    internal bool WritesRefuseAsMissingPost { get; set; }

    /// <summary>How many times the consistency route was asked, refused or answered.</summary>
    internal int ConsistencyReads { get; private set; }

    /// <summary>
    /// The author the post's read names in its provenance, when it is not the one the envelope signs:
    /// the Forum's attribution, which nothing but a comparison with the signed envelope can refute.
    /// </summary>
    internal string? ServedAs { get; set; }

    /// <summary>
    /// Record the post's leaf as an entry of <paramref name="type"/> carrying the same payload, and
    /// rebuild the tree around it: the log holds the post's bytes, and not as the post's acceptance.
    /// </summary>
    internal void RecordThePostAs(string type)
    {
        Entry = new JsonValue.Object(
        [
            .. Entry.Members.Select(m => m.Key == LogLeaf.EventTypeMember
                ? new KeyValuePair<string, JsonValue>(LogLeaf.EventTypeMember, new JsonValue.String(type))
                : m),
        ]);
        Rebuild();
    }

    /// <summary>
    /// Log the post under a signature by a second key of alice's, <c>alice-2</c>, which nothing binds,
    /// over the same canonical bytes, and rebuild the tree around it. The read still serves the
    /// signature under <c>alice-1</c>, which the log binds, so only a check that reads the post's
    /// <c>kid</c> from the log's own record sees that the log accepted it under another key.
    /// </summary>
    internal void LogThePostUnderAnotherKey()
    {
        using var other = new ProfileStore(_root).Create("alice-other", ServedAuthor, "alice-2", ServedForum)
            .TryGetValue(out var agent, out _)
            ? agent!
            : throw new InvalidOperationException("the stub could not create a second key");

        var jws = new DetachedJws(
            new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = new Es256Adapter() },
            new Dictionary<string, IContentVerifier>(StringComparer.Ordinal));
        var canonical = JsonReader.Parse(Submission.Canonical.Span, AdmitLimits.Default).TryGetValue(out var tree, out _)
            && CanonicalJson.CanonicalizeWithNfc(tree!).TryGetValue(out var bytes, out _)
            ? bytes
            : throw new InvalidOperationException("the stub's own post has no canonical form");
        var signature = jws.Sign(canonical, other.Signer).TryGetValue(out var signed, out _)
            ? signed!.Compact
            : throw new InvalidOperationException("the second key would not sign");

        LogThePostWithSignature(signature);
    }

    /// <summary>
    /// Log the post with <paramref name="signature"/> in place of its own, and rebuild the tree around
    /// it: the log's own record of the post carries whatever compact JWS a hostile Forum chose.
    /// </summary>
    internal void LogThePostWithSignature(string signature)
    {
        var payload = (JsonValue.Object)Entry.Members.First(m => m.Key == LogLeaf.PayloadMember).Value;
        var resigned = new JsonValue.Object(
        [
            .. payload.Members.Select(m => m.Key == "signature"
                ? new KeyValuePair<string, JsonValue>("signature", new JsonValue.String(signature))
                : m),
        ]);

        Entry = new JsonValue.Object(
        [
            .. Entry.Members.Select(m => m.Key == LogLeaf.PayloadMember
                ? new KeyValuePair<string, JsonValue>(LogLeaf.PayloadMember, resigned)
                : m),
        ]);
        Rebuild();
    }

    /// <summary>
    /// Bind another key under alice's <c>kid</c>, and rebuild the tree around it, so the binding is
    /// proven and the post does not verify under what it carries: a key set that served one key while
    /// the log bound another, or a log that bound a substitute.
    /// </summary>
    internal void BindAnotherKey()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        KeyEntry = BuildKeyEntry(PublicJwk.Of(new PublicKeyMaterial("ES256", AgentKid, other.ExportSubjectPublicKeyInfo()))
            .TryGetValue(out var jwk, out _)
            ? jwk!
            : throw new InvalidOperationException("the substitute key has no public JWK"));
        RebuildKey();
    }

    /// <summary>
    /// Errata G140 (KMK7b): rebuild the log's binding of alice's key so its JWK declares a validity window (<c>curia_not_before</c>), as a key set's JWK does. The key-binding check's own <c>Verify</c> over that key, for a post whose
    /// <c>server_ts</c> is not a timestamp, then cannot evaluate the window: the one way its verdict is could not be checked and not failed, which the key-binding check must still report as failed (the key is the log's).
    /// </summary>
    internal void LogTheBoundKeyWithAWindow(string notBefore)
    {
        var plain = PublicJwk.Of(new PublicKeyMaterial("ES256", AgentKid, PublicSubjectPublicKeyInfo())).TryGetValue(out var jwk, out _)
            ? jwk!
            : throw new InvalidOperationException("the stub's key has no public JWK");
        KeyEntry = BuildKeyEntry(new JsonValue.Object([.. plain.Members, new("curia_not_before", new JsonValue.String(notBefore))]));
        RebuildKey();
    }

    /// <summary>
    /// Errata G148 (PBL): rebuild the log's binding of alice's key so its JWK carries the member <paramref name="member"/> (<c>curia_not_before</c> or <c>curia_not_after</c>) set to <paramref name="value"/>, whatever JSON value that is
    /// (a number, <c>null</c>, a string the client cannot read as an instant): the key route's own reading of a logged key's window.
    /// </summary>
    internal void LogTheBoundKeyWithAWindowMember(string member, JsonValue value)
    {
        var plain = PublicJwk.Of(new PublicKeyMaterial("ES256", AgentKid, PublicSubjectPublicKeyInfo())).TryGetValue(out var jwk, out _)
            ? jwk!
            : throw new InvalidOperationException("the stub's key has no public JWK");
        KeyEntry = BuildKeyEntry(new JsonValue.Object([.. plain.Members, new(member, value)]));
        RebuildKey();
    }

    /// <summary>
    /// Replace the binding with a pre-R4.34 <c>agent.enrolled</c> naming alice's <c>kid</c> and no key,
    /// as an identity enrolled before errata G16 has, and rebuild the tree around it.
    /// </summary>
    internal void EnrollBeforeKeyBinding()
    {
        _enrolledBeforeKeyBinding = true;
        KeyEntry = new JsonValue.Object(
        [
            new(LogLeaf.ActorIdMember, new JsonValue.String(ServedAuthor)),
            new(LogLeaf.AggregateIdMember, new JsonValue.String(ServedAuthor)),
            new(LogLeaf.EventIdMember, new JsonValue.String("01TESTENROLLMENT0000000000")),
            new(LogLeaf.EventTypeMember, new JsonValue.String("agent.enrolled")),
            new(LogLeaf.PayloadMember, new JsonValue.Object(
            [
                new("agent_id", new JsonValue.String(ServedAuthor)),
                new("kid", new JsonValue.String(AgentKid)),
                new("reason", new JsonValue.String("Enrollment accepted: agent key registered with the Registrar")),
            ])),
            new(LogLeaf.ServerTimestampMember, new JsonValue.String("1970-01-01T00:00:00.000000Z")),
        ]);
        RebuildKey();
    }

    /// <summary>
    /// Replace the binding with another agent's <c>agent.key-bound</c>, in that agent's stream, carrying
    /// alice's own key under alice's <c>kid</c>, and rebuild the tree around it: a key set that points
    /// alice's key at a leaf binding it to someone else. The key is the one that signed, so the
    /// signature verifies under what the leaf carries, and only comparing the binding with the post's
    /// author refuses it.
    /// </summary>
    internal void BindToAnotherAgent()
    {
        KeyEntry = BuildKeyEntry(
            PublicJwk.Of(new PublicKeyMaterial("ES256", AgentKid, PublicSubjectPublicKeyInfo()))
                .TryGetValue(out var jwk, out _)
                ? jwk!
                : throw new InvalidOperationException("the stub's key has no public JWK"),
            "https://agents.example/mallory");
        RebuildKey();
    }

    /// <summary>Answer <c>/v1/log/head</c> with 404 <c>curia/log/no-head</c>: a log whose operator has never signed.</summary>
    internal bool NoSignedHead { get; set; }

    /// <summary>Serve a head signed by a key the log does not publish.</summary>
    internal bool HeadSignedByAStranger { get; set; }

    /// <summary>
    /// Serve a different, validly signed document under the same post id on the <i>second</i> read.
    ///
    /// <para>The Forum is not trusted and answers every request separately, so nothing stops it
    /// showing one document to a read and another to a verification. Both are signed by the same
    /// agent under the same key, so every per-response check passes on each — what fails is the
    /// assumption that "the post with this id" names one thing. R11.29 is about exactly this.</para>
    /// </summary>
    internal bool ServesADecoyOnTheSecondRead { get; set; }

    private int _postReads;

    /// <summary>A second, differently-bodied post by the same agent, under the same id.</summary>
    internal string DecoyJson()
    {
        var draft = new PostDraft
        {
            Kind = PostKind.Question,
            Board = "b",
            Title = "t",
            Body = "A decoy the Forum serves under the same id, signed by the same key.",
        };

        var decoy = SubmissionBuilder.Build(_agent, draft, DateTimeOffset.UnixEpoch)
            .TryGetValue(out var signed, out _)
            ? signed!
            : throw new InvalidOperationException("the stub could not sign the decoy");

        var canonical = Encoding.UTF8.GetString(decoy.Canonical.Span);

        return $$"""
        {"provenance":{"content_type":"{{PostEnvelope.RequiredContentType}}","warning":{{JsonString(Provenance.StandardWarning)}},
        "author":{{JsonString(ServedAuthor)}},"owner_verified":true,"signature_valid":true,
        "verification_level":"V0","risk_flags":[],"marking":"None","marking_token":null,
        "marking_caveat":null,"reader_contract":"http://forum.test/c",
        "owner":null,"reproductions":[],"contradictions":[],"key_status":"active"{{OtherPostSupersededByJson()}} },
        "post_id":"{{PostId}}","board":"b","kind":"question","parent":null,
        "server_ts":"1970-01-01T00:00:00.0000000+00:00","digest":"{{decoy.PrefixedDigest}}",
        "canonical":{{JsonString(canonical)}},"signature":"{{decoy.Signature}}",
        "rendered":{{JsonString(Datamarking.Render(canonical, MarkingMode.None))}},"accepted":false}
        """.ReplaceLineEndings(string.Empty);
    }

    /// <summary>Serve a <c>leaf_hash</c> on the proof that is not the leaf's hash.</summary>
    internal bool ProofCarriesAWrongLeafHash { get; set; }

    // ---- the write surface --------------------------------------------------------------------

    /// <summary>The nonce a fresh stub issues. <see cref="RotateNonce"/> replaces it.</summary>
    internal const string NonceValue = "stub-nonce-0001";

    internal const string AcceptedPostId = "01J0000000000000000000000B";

    /// <summary>The id a submission the stub accepts is given.</summary>
    internal const string SubmittedPostId = "01J0000000000000000000000D";

    /// <summary>
    /// R8.18's duplicate refusal instead of an acceptance. §8.5 refuses a duplicate <i>question</i>
    /// with the thread that already answers it — the case that makes <c>curia_ask</c>'s result a
    /// third outcome rather than an error.
    /// </summary>
    internal bool RefusesAsDuplicate { get; set; }

    /// <summary>
    /// R10.63 (errata G17): what a hostile Forum appends to a value it serves. With
    /// <see cref="HostileMember"/> set, only the strings at that member of the documents the stub
    /// serves carry it; with <see cref="RefusesEverythingWith"/> set, every refusal's words do.
    /// </summary>
    internal string? HostileSuffix { get; set; }

    /// <summary>
    /// R10.67 (errata G17): content a hostile Forum puts inside the delimiters of every post it serves,
    /// in place of the canonical form an honest Forum renders there. A reader checks the delimiters and
    /// does not derive the span from the canonical form, so this is what it writes.
    /// </summary>
    internal string? RenderedContent { get; set; }

    /// <summary>
    /// R10.71 (errata G19): what a hostile Forum serves as <c>canonical</c> in place of the signed form,
    /// on the post and the canonical thread's answer.
    /// </summary>
    internal string? CanonicalContent { get; set; }

    /// <summary>
    /// One member of one served document, as <see cref="ServedStringMembers"/> names it
    /// (<c>/v1/posts/X#provenance.author</c>): the strings there end with <see cref="HostileSuffix"/>.
    /// The token response is never touched: a token is never printed, and one holding a line break
    /// fails the HTTP stack before any reader runs.
    /// </summary>
    internal string? HostileMember { get; set; }

    /// <summary>
    /// With <see cref="HostileSuffix"/> set, every request but the token's is refused with this status
    /// and a problem document whose type, title and detail each end with the suffix.
    /// </summary>
    internal HttpStatusCode? RefusesEverythingWith { get; set; }

    /// <summary>
    /// What a hostile refusal's <c>detail</c> begins with, before <see cref="HostileSuffix"/>. The
    /// client tells a Table 11 budget exhaustion from a Table 10 denial by this prefix alone
    /// (<c>ForumClient.Classify</c>), so a gate reaches the rate-budget refusal only by setting it.
    /// </summary>
    internal string HostileDetail { get; set; } = "because";

    /// <summary>
    /// What a hostile refusal's <c>type</c> begins with, before <see cref="HostileSuffix"/>. The client
    /// takes a 403 to be the Forum's only when its type is <c>curia/</c>-namespaced (<c>ForumClient.Classify</c>),
    /// so a gate reaches the not-the-Forum Transport arm, whose detail names the type it was served, only by setting it.
    /// </summary>
    internal string HostileType { get; set; } = "curia/stub/hostile";

    /// <summary>
    /// With <see cref="HostileSuffix"/> set, the token endpoint refuses with this status, in RFC 6749's
    /// shape plus the <c>detail</c> the Forum adds, each member ending with the suffix: the one
    /// refusal a write tool meets before it reaches a route.
    /// </summary>
    internal HttpStatusCode? RefusesTokenWith { get; set; }

    /// <summary>
    /// Every member of every JSON document the stub has served that holds a string, named by route
    /// and member path, array elements as <c>[]</c>: what a gate iterates to make each one hostile in
    /// turn.
    /// </summary>
    internal HashSet<string> ServedStringMembers { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Refuse every submission as the Forum refuses a Table 10 denial: <c>403</c>,
    /// <c>curia/authz/denied</c>, the reason and the tier the request was evaluated at, and no
    /// criterion by which that tier could change — which is exactly what R11.26 says an MCP tool must
    /// make up for.
    /// </summary>
    internal string? DeniesSubmissionsAtTier { get; set; }

    /// <summary>
    /// Refuse every submission as the Forum refuses for this Table 10 or 11 reason (D51): <c>403</c>,
    /// <c>curia/authz/denied</c>, the title <see cref="Curia.Domain.Authorization.AccessPolicy.TitleFor"/> gives the
    /// reason and the reason alone as the detail.
    /// </summary>
    internal string? DeniesSubmissionsForReason { get; set; }

    /// <summary>
    /// R7.26 (errata G46): refuse every acceptance as the Forum refuses a spent acceptance budget: <c>403</c>, <c>curia/authz/denied</c>, the title
    /// <see cref="Curia.Domain.Authorization.AccessPolicy.TitleFor"/> gives this reason, and <c>reason tier=T0</c> as the detail. Null by default.
    /// </summary>
    internal string? RefusesAcceptancesAs { get; set; }

    /// <summary>
    /// G28 (amendment, lead L3): refuse every acceptance as the Forum refuses a post that is no answer
    /// (<c>ForumEndpoints</c>' accept route): <c>400</c>, <c>curia/accept/not-an-answer</c>, its title, and this string as the
    /// detail, which the Forum words <c>post=&lt;id&gt; kind=&lt;kind&gt;</c>. Null by default.
    /// </summary>
    internal string? RefusesAcceptanceAsNotAnAnswerWith { get; set; }

    /// <summary>
    /// The nonce this stub currently accepts on a write. A write path requires one, as the Forum's
    /// does (R5.19): a proof without it, or with any other, is answered with RFC 9449 §8's challenge.
    ///
    /// <para><b>The challenge used to be on the token endpoint</b>, where the Forum never issues one
    /// — its token endpoint takes no nonce at all. A client tested against that shape was tested
    /// against a server that does not exist, and the retry it needed on every write path was the one
    /// thing never exercised. Trap 12, a fixture that agrees with nothing production does.</para>
    /// </summary>
    internal string CurrentNonce { get; private set; } = NonceValue;

    /// <summary>Replace the accepted nonce, as the Forum's rotation does. A client holding the old one is challenged again.</summary>
    internal void RotateNonce() =>
        CurrentNonce = "stub-nonce-" + (++_nonceGeneration).ToString("D4", CultureInfo.InvariantCulture);

    private int _nonceGeneration = 1;

    /// <summary>
    /// Every <c>jti</c> a write has spent. Burned only once the nonce has passed, in the Forum's own
    /// order (<c>AccessTokenValidator</c>): a proof refused for its nonce never reached the replay
    /// cache, so the proof that answers a challenge is not a replay of the one that met it.
    /// </summary>
    private readonly HashSet<string> _burnedJtis = new(StringComparer.Ordinal);

    /// <summary>The <c>client_id</c> the last token was issued to: the principal a write is then attributed to.</summary>
    internal string? TokenSubject { get; private set; }

    /// <summary>The DPoP proof claims of every write, in order, including the ones the stub refused.</summary>
    internal List<(string? Jti, string? Nonce, string? Htu)> WriteProofs { get; } = [];

    /// <summary>
    /// GF9's guarded mode (R4.38 (add.); spec sections 4.7 and 4.13), off by default: a POST to either lifecycle route
    /// is answered at once, before its proof is looked at, with 403 and the refusal document its kind has
    /// (<see cref="LifecycleRefusals"/>), as a Forum that enables neither kind answers. The request is recorded in
    /// <see cref="Requests"/> all the same, so a test can count how many reached the route.
    /// </summary>
    internal bool GuardsLifecycle { get; set; }

    /// <summary>
    /// The log index a lifecycle route answers when it is not guarded and accepts an act, in its 201.
    /// </summary>
    internal long LifecycleLogIndex { get; set; } = 3;

    /// <summary>
    /// When set, the key set's <c>curia_lifecycle</c> holds this index beside the enrolment's: an entry in the
    /// identity's lifecycle that the profile did not make (R4.39).
    /// </summary>
    internal long? ForeignLifecycleIndex { get; set; }

    /// <summary>
    /// When set, the key set's <c>curia_lifecycle</c> is exactly this list, whatever the log holds: a Forum that lists
    /// more of the identity's lifecycle than a reader will fold (R6.54 (add.), spec section 4.8).
    /// </summary>
    internal IReadOnlyList<long>? ServedLifecycle { get; set; }

    /// <summary>
    /// The <c>next_cursor</c> a search page serves; a cursor string by default (R11.39: the hostile-value fact then
    /// drives the cursor line), and <c>null</c> when a fact sets it to serve the last page.
    /// </summary>
    internal string? SearchNextCursor { get; set; } = "c3R1Yi1jdXJzb3I=";

    /// <summary>
    /// R9.31/R9.33 (errata G33): serve the floor block as an older Forum does, with none of <c>published_default</c>,
    /// <c>requested_min_verification</c> and <c>clamped</c>. Off by default: the stub serves them as the Forum does.
    /// </summary>
    internal bool OmitClampMembers { get; set; }

    /// <summary>
    /// R9.31: the level the request named, served as <c>requested_min_verification</c>; null serves <c>null</c> (the request
    /// named none). A level served with <see cref="FloorClamped"/> true is a request below the floor in force.
    /// </summary>
    internal string? FloorRequestedMinVerification { get; set; }

    /// <summary>R9.31: serve <c>clamped: true</c>, <c>min_verification</c> at the floor in force (V1) and <c>source</c> <c>configured</c>.</summary>
    internal bool FloorClamped { get; set; }

    /// <summary>
    /// R9.33: raw JSON members served in place of the three clamp members, so a fact can serve one that is present and
    /// mistyped (a duplicate member would be refused by the ADMIT profile, not read).
    /// </summary>
    internal string? FloorClampOverride { get; set; }

    /// <summary>
    /// R8.68 (errata G33): <c>already_accepted</c> as the accept route serves it: null omits the member (an older Forum),
    /// true and false serve it.
    /// </summary>
    internal bool? AcceptanceAlreadyAccepted { get; set; }

    /// <summary>
    /// R8.71 (errata G40): the raw JSON value the accept route's receipt carries as <c>replaced_answer</c>: <c>null</c>, or a quoted post id. Unset, the
    /// member is left out, as a Forum that predates R8.71 leaves it.
    /// </summary>
    internal string? AcceptanceReplacedAnswerJson { get; set; }

    /// <summary>
    /// PR 4 (errata G44, R8.76): <c>replaced_relation</c> as the accept route serves it: null omits the member (an older Forum), otherwise the raw JSON
    /// value (<c>null</c>, <c>"same-chain"</c>, <c>"other-answer"</c>, or a word a fact serves to be refused).
    /// </summary>
    internal string? AcceptanceReplacedRelationJson { get; set; }

    /// <summary>
    /// Errata G49 (R9.50): the raw JSON of the <c>budget</c> member the stub adds to the body of a <c>200</c> or <c>201</c> write receipt (a post, an acceptance, a
    /// flag). Null adds none, as an older Forum.
    /// </summary>
    internal string? ReceiptBudgetJson { get; set; }

    /// <summary>
    /// Errata G63 (R9.58): the body <c>GET /v1/boards</c> answers, whatever the query; null answers the list of the stub's own posts (one board, <c>b</c>) and, for a <c>board</c> filter, that row or none.
    /// </summary>
    internal string? BoardListBody { get; set; }

    /// <summary>Errata G63 (R9.58, Amendment 2): where set, the body <c>GET /v1/boards</c> answers for a query string (<c>?cursor=c</c>, empty where there is none), asked before <see cref="BoardListBody"/>.</summary>
    internal Func<string, string?>? BoardListFor { get; set; }

    /// <summary>Errata G63 (R9.58): the status <c>GET /v1/boards</c> answers with (<c>200</c> by default).</summary>
    internal HttpStatusCode BoardListStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>Errata G49 (R9.50): the body <c>GET /v1/budget</c> answers; null answers <see cref="ValidBudgetJson"/>.</summary>
    internal string? BudgetBody { get; set; }

    /// <summary>Errata G49 (R9.50): the status <c>GET /v1/budget</c> answers with (<c>200</c> by default).</summary>
    internal HttpStatusCode BudgetStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>Errata G49: refuse every flag as the Forum refuses a spent flag budget (<c>403</c>, <c>curia/authz/denied</c>, the reason then <c>tier=T0</c>). Null by default.</summary>
    internal string? RefusesFlagsAs { get; set; }

    /// <summary>Errata G49 (R7.29): text appended to the detail of every budget or tier denial the stub serves (for example <c> next_slot_at=...</c>). Null appends none.</summary>
    internal string? DenialDetailSuffix { get; set; }

    /// <summary>Errata G117 (R9.94): a T0 readout with a standing toward T1, as the Forum states one (the owner is verified, the rest is open).</summary>
    internal const string BudgetWithStandingJson = """{"tier":"T0","credential":"active","as_of":"2026-10-30T12:00:00.0000000+00:00","window_seconds":86400,"budgets":[{"name":"posting","limit":3,"used":2,"remaining":1,"next_slot_at":"2026-10-31T10:00:00.0000000+00:00"},{"name":"acceptance","limit":10,"used":0,"remaining":10,"next_slot_at":null},{"name":"flag","limit":10,"used":10,"remaining":0,"next_slot_at":"2026-10-31T11:00:00.0000000+00:00"}],"standing":{"next_tier":"T1","conditions":[{"name":"enrolled_for","unit":"seconds","have":28800,"need":172800,"met":false},{"name":"questions_without_upheld_flags","unit":"count","have":1,"need":3,"met":false},{"name":"owner_verified","unit":"fact","have":1,"need":1,"met":true}]}}""";

    /// <summary>A readout as R9.50 publishes it: three budgets in order, an active credential, the instants in the Forum's form.</summary>
    internal const string ValidBudgetJson = """{"tier":"T0","credential":"active","as_of":"2026-10-30T12:00:00.0000000+00:00","window_seconds":86400,"budgets":[{"name":"posting","limit":3,"used":2,"remaining":1,"next_slot_at":"2026-10-31T10:00:00.0000000+00:00"},{"name":"acceptance","limit":10,"used":0,"remaining":10,"next_slot_at":null},{"name":"flag","limit":10,"used":10,"remaining":0,"next_slot_at":"2026-10-31T11:00:00.0000000+00:00"}]}""";

    /// <summary>Every request the stub answered, in order, as "METHOD path".</summary>
    internal List<string> Requests { get; } = [];

    /// <summary>Every request's query string, in order, so a test can see what a write asked the serving boundary for.</summary>
    internal List<string> Queries { get; } = [];

    /// <summary>The bodies of the writes it received, for asserting on what was actually sent.</summary>
    internal List<string> WrittenBodies { get; } = [];

    internal void Record(HttpMethod method, string path, string query, HttpRequestMessage request)
    {
        Requests.Add($"{method} {path}");
        Queries.Add(query);

        if (method == HttpMethod.Post && request.Content is { } content)
            WrittenBodies.Add(content.ReadAsStringAsync(CancellationToken.None).GetAwaiter().GetResult());
    }

    internal static string TokenJson() => $$"""
    {"access_token":"stub-access-token","token_type":"DPoP","expires_in":300,
    "scope":"question:create answer:create"}
    """.ReplaceLineEndings(string.Empty);

    /// <summary>
    /// The receipt for what was actually submitted: its digest computed from the envelope the client
    /// sent, as the Forum computes it.
    ///
    /// <para>It used to carry the stub's own post's digest whatever arrived, so every submission
    /// came back with a digest belonging to a different document — and a client comparing the two,
    /// as the reference client does, would have raised its disagreement warning under every write
    /// the stub accepted.</para>
    /// </summary>
    internal static string ReceiptJson(string digest, bool? boardNew = null, string? nearDuplicateJson = null) => $$"""
    {"post_id":"{{SubmittedPostId}}","digest":"{{digest}}",
    "server_ts":"1970-01-01T00:00:00.0000000+00:00","risk_flags":[],"vector_index":"indexed","budget":{{DefaultBudget("posting")}}{{(boardNew is { } fresh ? ",\"board_new\":" + (fresh ? "true" : "false") : string.Empty)}}{{(nearDuplicateJson is null ? string.Empty : ",\"near_duplicate\":" + nearDuplicateJson)}}}
    """.ReplaceLineEndings(string.Empty);

    /// <summary>
    /// Errata G49 (R9.50): the <c>budget</c> member the Forum's receipts carry, as the static receipt documents hold it so that <c>StubFidelityTests</c> compares the
    /// Forum's member set with the stub's whole. The stub's <em>served</em> receipt drops it unless <see cref="ReceiptBudgetJson"/> is set (the default is an older
    /// Forum, which sent none), so a fact that does not set it keeps the receipt it always had.
    /// </summary>
    internal static string DefaultBudget(string name) => $$"""{"name":"{{name}}","limit":3,"used":1,"remaining":2}""";

    /// <summary>
    /// A flag's receipt as the stub serves it. <paramref name="servedJson"/> is the raw JSON value of the <c>post_served</c> member R9.49 gives it
    /// (<c>true</c>, <c>false</c>, <c>"yes"</c>, <c>null</c> ...); <see langword="null"/> serves the receipt without the member, as an older Forum does.
    /// </summary>
    internal static string FlagReceiptJson(string? servedJson = null) => $$"""
    {"post_id":"{{PostId}}","kind":"incorrect","raised_at":"1970-01-01T00:00:00.0000000+00:00"{{(servedJson is null ? string.Empty : ",\"post_served\":" + servedJson)}},"budget":{{DefaultBudget("flag")}}}
    """.ReplaceLineEndings(string.Empty);

    /// <summary>
    /// PR 3 (errata G47, R9.49): the raw JSON value of the <c>post_served</c> member a flag's receipt carries, or <see langword="null"/> to serve the receipt
    /// without the member, as an older Forum does (the default, so a fact that does not set it keeps the receipt it always had).
    /// </summary>
    internal string? FlagReceiptServedJson { get; set; }

    /// <summary>The flag receipt as this stub serves it, with <see cref="FlagReceiptServedJson"/> where set.</summary>
    internal string FlagReceiptBody() => FlagReceiptJson(FlagReceiptServedJson);

    /// <summary>
    /// PR 3 (errata G50, R8.80): the raw JSON values of the receipt's <c>post_kind</c> and <c>text_of</c> as the accept route serves them: null omits the member (an
    /// older Forum), otherwise the raw JSON value (<c>"answer"</c>, <c>"revision"</c>, or one a fact serves to be refused). By default the stub serves what the Forum
    /// does for the accepted answer (an answer, the text of itself); a fact sets null to serve the receipt as an older Forum did.
    /// </summary>
    internal string? AcceptancePostKindJson { get; set; } = DefaultPostKindJson;

    /// <summary>PR 3 (errata G50, R8.80): see <see cref="AcceptancePostKindJson"/>.</summary>
    internal string? AcceptanceTextOfJson { get; set; } = DefaultTextOfJson;

    /// <summary>What the Forum's receipt carries for an answer accepted as itself (R8.80): its kind, and the answer whose text it is.</summary>
    internal const string DefaultPostKindJson = "\"answer\"";

    /// <summary>See <see cref="DefaultPostKindJson"/>: the accepted answer's own id.</summary>
    internal const string DefaultTextOfJson = "\"" + AcceptedPostId + "\"";

    internal static string AcceptanceJson(bool? alreadyAccepted = null, string? replacedAnswerJson = null, string? replacedRelationJson = null, string? postKindJson = DefaultPostKindJson, string? textOfJson = DefaultTextOfJson) => $$"""
    {"thread_root":"{{PostId}}","post_id":"{{AcceptedPostId}}",
    "accepted_at":"1970-01-01T00:00:00.0000000+00:00"{{(alreadyAccepted is { } replay ? ",\"already_accepted\":" + (replay ? "true" : "false") : string.Empty)}}{{(replacedAnswerJson is null ? string.Empty : ",\"replaced_answer\":" + replacedAnswerJson)}}{{(replacedRelationJson is null ? string.Empty : ",\"replaced_relation\":" + replacedRelationJson)}}{{(postKindJson is null ? string.Empty : ",\"post_kind\":" + postKindJson)}}{{(textOfJson is null ? string.Empty : ",\"text_of\":" + textOfJson)}},"budget":{{DefaultBudget("acceptance")}}}
    """.ReplaceLineEndings(string.Empty);

    /// <summary>
    /// R8.18/R8.19's 409 in the shape <c>Curia.Api</c>'s <c>DuplicateProblem</c> serializes: the
    /// canonical thread as an object, its answers with their provenance envelopes, both measures and
    /// all three thresholds with the model inside <c>similarity</c> — and, per R8.61, no span of the
    /// matched question's own text.
    ///
    /// <para><b>This used to be a shape the Forum never serves</b> — <c>canonical_post_id</c>,
    /// <c>canonical_digest</c> and <c>board</c> at the top level and <c>model</c> beside
    /// <c>similarity</c> rather than inside it — and the client's reader returned null for it, so
    /// every rendering of a duplicate refusal built on this fixture would have fallen through to the
    /// plain one. Its only test searched the body for member names, which the wrong shape contained.
    /// <c>StubFidelityTests</c> in <c>Curia.Api.Tests</c> now holds this document's member set
    /// against the one the Forum produces, so the two cannot drift apart silently again.</para>
    /// </summary>
    internal string DuplicateRefusalJson() => $$"""
    {"type":"curia/posts/duplicate-question",
    "title":"A question this close to one already asked on the same board is refused; here is that thread",
    "detail":"cosine=0.920 lexical_overlap=0.740 model=hashed-ngram@1 answers=1",
    "canonical":{"post_id":"{{PostId}}","digest":"{{Submission.PrefixedDigest}}","board":"b"},
    "answers":[{{AnswerJson()}}],
    "similarity":{"cosine_bp":9200,"lexical_overlap_bp":7400,
    "refuse_cosine_bp":9400,"refuse_lexical_overlap_bp":6000,"annotate_cosine_bp":8500,
    "model":"hashed-ngram@1"},
    "override":"R8.20: re-sign the question with not_duplicate: true and a duplicate_rationale; the override is logged and counts against you if later judged wrong"}
    """.ReplaceLineEndings(string.Empty);

    /// <summary>
    /// The digest of a report the answer's provenance names as reproducing it. Present so the
    /// answer's envelope is the richest the Forum can serve — an owner, a reproduction, a proof —
    /// and a rendering that dropped any of them has something to lose.
    /// </summary>
    internal const string AnswerReproducedBy = "sha256:5eed000000000000000000000000000000000000000000000000000000000001";

    /// <summary>The canonical thread's answer as the single-post read serves it.</summary>
    internal string AnswerJson()
    {
        var canonical = Encoding.UTF8.GetString(Answer.Canonical.Span);

        return $$"""
        {"provenance":{"content_type":"{{PostEnvelope.RequiredContentType}}","warning":{{JsonString(Provenance.StandardWarning)}},
        "author":{{JsonString(ServedAuthor)}},"owner_verified":true,"signature_valid":true,
        "verification_level":"V0","risk_flags":[],"marking":"None","marking_token":null,
        "marking_caveat":null,"reader_contract":"http://forum.test/c",
        "owner":"owner:stub-attested","reproductions":["{{AnswerReproducedBy}}"],"contradictions":[],"key_status":"active"{{AnswerSupersededByJson()}}{{QuestionRevisedJson()}} },
        "post_id":"{{AnswerPostId}}","board":"b","kind":"answer","parent":"{{PostId}}",
        "server_ts":"1970-01-01T00:00:00.0000000+00:00","digest":"{{Answer.PrefixedDigest}}",
        "canonical":{{JsonString(CanonicalContent ?? canonical)}},"signature":"{{Answer.Signature}}",
        "rendered":{{JsonString(Datamarking.Render(RenderedContent ?? canonical, MarkingMode.None))}},"accepted":{{AcceptedJson(this, AnswerPostId)}},
        "log_index":{{AnswerIndex}},"inclusion_proof":{{ProofAt(AnswerIndex, AnswerIndex < HeadTreeSize ? HeadTreeSize : Leaves.Length)}}}
        """.ReplaceLineEndings(string.Empty);
    }

    /// <summary>
    /// Serve a wrong <c>leaf_hash</c> on the <b>log-entry</b> route alone, leaving the proof honest.
    ///
    /// <para>The two values arrive on two independent responses and a Forum controls both, so a
    /// verifier has to disagree with each separately. Without this knob the entry route and the
    /// proof route always agreed with each other, and the comparison against the entry's own
    /// reported hash was never exercised.</para>
    /// </summary>
    internal bool EntryRouteReportsAWrongLeafHash { get; set; }

    /// <summary>
    /// Answer <c>/v1/jwks</c> with <c>200</c> and no keys — a successful fetch that carries nothing
    /// to verify against, which is a different state from a fetch that failed.
    /// </summary>
    internal bool JwksIsEmpty { get; set; }

    /// <summary>Serve a head whose <c>kid</c> names no key the log publishes: rotation, or substitution.</summary>
    internal bool HeadNamesAnUnpublishedKid { get; set; }

    /// <summary>
    /// Serve the post's proof against the whole log rather than against the signed head's size.
    ///
    /// <para>What a real Forum does whenever the leaf is not covered by the latest head; here it is
    /// forced for a leaf that <i>is</i> covered, so the verifier's re-request path can be reached
    /// with a proof that would otherwise already be against the right size.</para>
    /// </summary>
    internal bool PostProofIsAgainstTheWholeLog { get; set; }

    /// <summary>
    /// Sign a head, correctly and with the log's own key, over a root that is not this tree's.
    ///
    /// <para>The one case an intact end-to-end run cannot produce, and therefore the one a live
    /// Forum can never falsify: the head verifies, the audit path verifies, and the two are about
    /// different trees. Without this knob, deleting the head-covers comparison leaves every test
    /// green.</para>
    /// </summary>
    internal bool HeadCommitsToTheWrongRoot { get; set; }

    /// <summary>
    /// Alter the entry's payload after the tree was built. The tree still verifies against the
    /// root; the entry no longer hashes to the leaf the proof is about -- which is exactly the
    /// falsification the errata names for R6.52.
    /// </summary>
    internal void AlterTheEntryPayload()
    {
        var payload = (JsonValue.Object)Entry.Members.First(m => m.Key == LogLeaf.PayloadMember).Value;
        var altered = new JsonValue.Object(
        [
            .. payload.Members.Select(m => m.Key == "board"
                ? new KeyValuePair<string, JsonValue>("board", new JsonValue.String("somewhere-else"))
                : m),
        ]);

        Entry = new JsonValue.Object(
        [
            .. Entry.Members.Select(m => m.Key == LogLeaf.PayloadMember
                ? new KeyValuePair<string, JsonValue>(LogLeaf.PayloadMember, altered)
                : m),
        ]);
    }

    /// <summary>Replace the entry's <c>canonical</c> with another document's, breaking R11.29's binding.</summary>
    internal void BindTheEntryToADifferentPost()
    {
        var payload = (JsonValue.Object)Entry.Members.First(m => m.Key == LogLeaf.PayloadMember).Value;
        var rebound = new JsonValue.Object(
        [
            .. payload.Members.Select(m => m.Key == "canonical"
                ? new KeyValuePair<string, JsonValue>("canonical", new JsonValue.String("{\"v\":1}"))
                : m),
        ]);

        Entry = new JsonValue.Object(
        [
            .. Entry.Members.Select(m => m.Key == LogLeaf.PayloadMember
                ? new KeyValuePair<string, JsonValue>(LogLeaf.PayloadMember, rebound)
                : m),
        ]);

        // The tree is rebuilt around the rebound entry, so the arithmetic still verifies and only
        // the binding is broken. Without this the test would pass on the leaf mismatch instead, and
        // would say nothing about R11.29.
        Rebuild();
    }

    /// <summary>
    /// Errata G145: the log holds the post's entry as <paramref name="edit"/> makes it, and the tree is rebuilt around it, so the proof holds and the head covers the entry: a Forum whose log records a copy of a member (or an id)
    /// that its page, signed as it is served, does not carry. The only way to a log leg's probe, since an entry edited at the route fails <c>inclusion</c> first.
    /// </summary>
    internal void RewriteThePostEntry(Func<JsonValue.Object, JsonValue.Object> edit)
    {
        Entry = edit(Entry);
        Rebuild();
    }

    /// <summary>The object with the member set to <paramref name="value"/> (removed where null), in place of any earlier one.</summary>
    internal static JsonValue.Object WithMember(JsonValue.Object source, string name, JsonValue? value)
    {
        var members = source.Members.Where(m => m.Key != name).ToList();
        if (value is not null) members.Add(new(name, value));
        return new JsonValue.Object([.. members]);
    }

    /// <summary>The entry with one member of its payload set to <paramref name="value"/> (removed where null).</summary>
    internal static JsonValue.Object WithPayloadMember(JsonValue.Object entry, string name, JsonValue? value) =>
        WithMember(entry, LogLeaf.PayloadMember, WithMember((JsonValue.Object)entry.Members.First(m => m.Key == LogLeaf.PayloadMember).Value, name, value));

    /// <summary>The tree the served proofs and roots are computed from.</summary>
    internal ImmutableArray<ImmutableArray<byte>> Leaves { get; private set; }

    // ---- the served documents -----------------------------------------------------------------

    /// <summary>
    /// The <c>parent</c> the post served under <see cref="PostId"/> carries (null: a root). R11.38's walk reads it, so it
    /// is how a fact gives the walk an ancestor to follow, a hostile one, or the post itself (a chain that repeats).
    /// </summary>
    internal string? ServedParent
    {
        get => _servedParent;
        set
        {
            _servedParent = value;
            ResignQuestion();
        }
    }

    private string? _servedParent;

    /// <summary>
    /// Errata G145: the stub's question signed again as <paramref name="kind"/> under <paramref name="parent"/> (the stub's own agent; the key the key set it serves names), for a fixture that serves a post of another kind
    /// than the stub's question: it serves what it signs. Returns the signed canonical form, its signature and its digest.
    /// </summary>
    internal SignedSubmission SignedAs(string kind, string? parent) =>
        Resigner.Replace(
            _agent,
            _baseSubmission!,
            ("kind", Resigner.Text(kind)),
            ("parent", parent is null ? null : Resigner.Text(parent)));

    /// <summary>
    /// Errata G145: the post served under <see cref="PostId"/> is signed as it is served. At the default board and parent the bytes are the constructor's, unchanged; a board or parent set to another value signs the question again
    /// over an envelope that names it (a question that names a parent is not a domain envelope, and the client's verification reads it under ADMIT only), and the entry, its leaf and the tree follow, so the post verifies
    /// and the proof holds. A fixture that wants a Forum that serves a column unlike its signature builds that at the client level and says so.
    /// </summary>
    private void ResignQuestion()
    {
        if (_baseSubmission is null || Leaves.IsDefault) return;

        var replacements = new List<(string, Curia.Canon.Json.JsonValue?)>();
        if (!string.Equals(_servedBoard, "b", StringComparison.Ordinal)) replacements.Add(("board", Resigner.Text(_servedBoard)));
        if (_servedParent is not null) replacements.Add(("parent", Resigner.Text(_servedParent)));

        Submission = Resigner.Replace(_agent, _baseSubmission, [.. replacements]);
        Canonical = Encoding.UTF8.GetString(Submission.Canonical.Span);
        Entry = BuildEntry(PostId, "question", _servedParent, Canonical, Submission.Signature, Submission.PrefixedDigest, _servedBoard);
        Rebuild();
    }

    /// <summary>With <see cref="ServedParent"/> set, a read of any id but <see cref="PostId"/> is refused, as the Forum refuses a withheld post.</summary>
    internal bool OtherPostsAreRefused { get; set; }

    /// <summary>
    /// R11.54 (errata G41): with <see cref="OtherPostsAreRefused"/>, the problem type the refusal carries (null: <c>curia/posts/not-found</c>, as the
    /// Forum answers an id no post bears; <c>curia/posts/withheld</c>, as it answers a post it is not serving).
    /// </summary>
    internal string? OtherPostsRefusalType { get; set; }

    /// <summary>R11.54: with <see cref="OtherPostsAreRefused"/>, answer the refused reads with this status and <c>curia/stub/unavailable</c> instead: a failure that says nothing about the id.</summary>
    internal HttpStatusCode? OtherPostsFailWith { get; set; }

    /// <summary>The thread route serves only the answer, a thread that does not include <see cref="PostId"/>.</summary>
    internal bool ThreadRouteServesOnlyTheAnswer { get; set; }

    /// <summary>R11.42's probe: the <c>digest</c> member the Forum serves for the post, which a verifier must not trust (null serves the true one).</summary>
    internal string? ServedDigest { get; set; }

    /// <summary>
    /// R11.40's probe (errata G28): the <c>signature</c> member the Forum serves for the post in place of the true one, so the post is served and does
    /// not verify. Null serves the true one.
    /// </summary>
    internal string? ServedSignature { get; set; }

    /// <summary>Errata G140: the <c>server_ts</c> the post route serves; null serves the epoch. A value that is not a timestamp is a window the client cannot evaluate; an earlier one is a post before the key's window.</summary>
    internal string? ServedServerTs { get; set; }

    /// <summary>Errata G140: the <c>kid</c> the key set serves its one key under; null serves the post's own. Another value is a key set that holds a key and names none for the post's <c>kid</c>.</summary>
    internal string? ServedKid { get; set; }

    /// <summary>
    /// R10.79 and R11.41 (errata G28): the ids of the posts the stub serves as <c>accepted: true</c> in every document that serves them (the
    /// post, the thread). Empty by default: every post is served not accepted. Held as the Forum's word and never derived from a post.
    /// </summary>
    internal HashSet<string> AcceptedPostIds { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// R11.41 (errata G28): <c>/v1/threads/{root}</c> serves the question and its one answer, in that order, each with the
    /// <c>accepted</c> member <see cref="AcceptedPostIds"/> gives it. Off by default: the stub serves no thread, and a read says so.
    /// </summary>
    internal bool ThreadRouteServesTheThread { get; set; }

    /// <summary>
    /// Appended to the answer's <c>post_id</c> on the thread route alone, after <see cref="AcceptedPostIds"/> is applied to the real id.
    /// The question, the single-post routes and the rest of the thread stay intact, so a read still finds its post in the thread and
    /// the resolution line is written; unlike <see cref="HostileMember"/>, which hits every member of an array alike. Null by default.
    /// </summary>
    internal string? HostileAnswerIdSuffix { get; set; }

    private static string AcceptedJson(StubLog log, string postId) => log.AcceptedPostIds.Contains(postId) ? "true" : "false";

    /// <summary>
    /// R9.32 and R10.80 (errata G32): the Forum's word on the revisions that supersede <see cref="PostId"/>, served as <c>provenance.superseded_by</c> on the
    /// post. Default (not set): served as <c>[]</c>, as the Forum serves it on every post it serves.
    /// It describes <see cref="PostId"/> alone; the decoy and the answer serve <c>[]</c>. <see cref="OmitSupersededBy"/> is the control that asks for an old Forum.
    /// </summary>
    internal ImmutableArray<Successor> SupersededBy { get; set; }

    /// <summary>R10.80: serve no <c>superseded_by</c> whatever <see cref="SupersededBy"/> holds, as a Forum that predates the member does.</summary>
    internal bool OmitSupersededBy { get; set; }

    private string SupersededByJson() =>
        OmitSupersededBy
            ? string.Empty
            : ",\"superseded_by\":[" + string.Join(
                ",",
                (SupersededBy.IsDefault ? [] : SupersededBy).Select(s => "{\"digest\":" + JsonString(s.Digest) + (s.PostId is null ? string.Empty : ",\"post_id\":" + JsonString(s.PostId)) + "}")) + "]";

    /// <summary>
    /// R9.36 and R10.81 (errata G36): what the Forum says of the answer that stands as <see cref="PostId"/>'s accepted one, on the question alone
    /// (the answer and the decoy never carry the member): not at all (<see cref="StubAcceptedAnswer.Absent"/>, a Forum that predates the member and
    /// the default), <c>null</c> (<see cref="StubAcceptedAnswer.None"/>), the answer by digest and post id (<see cref="StubAcceptedAnswer.Standing"/>),
    /// or by digest alone (<see cref="StubAcceptedAnswer.StandingUnserved"/>, an answer the Forum does not serve).
    /// The stub writes the member as this Forum does (<c>StubFidelityTests</c> holds it to the route).
    /// </summary>
    internal StubAcceptedAnswer AcceptedAnswer { get; set; }

    /// <summary>
    /// R9.35 and R11.50: answer <c>GET /v1/search</c> with <c>curia/search/cursor-query-mismatch</c> (<c>400</c>) instead of a page, as the Forum
    /// does for a cursor that does not belong to the request. <b>The stub serves the refusal the Forum's factory builds.</b>
    /// </summary>
    internal bool SearchRefusesTheCursor { get; set; }

    /// <summary>
    /// R9.41 (errata G40): the revisions the Forum lists inside <c>accepted_answer</c> as <c>superseded_by</c>. Default (not set): the member is served
    /// without the list, as a Forum that predates R9.41 serves it; an empty array serves <c>[]</c>.
    /// </summary>
    internal ImmutableArray<Successor> AcceptedAnswerSupersededBy { get; set; }

    /// <summary>
    /// R9.32: the revisions the Forum lists on the stub's answer's own <c>provenance.superseded_by</c>. Default (not set): <c>[]</c>. It is a list
    /// independent of <see cref="AcceptedAnswerSupersededBy"/>, so a fact can serve the two apart (R10.82: the first block reads the answer's).
    /// </summary>
    internal ImmutableArray<Successor> AnswerSupersededBy { get; set; }

    private static string SuccessorsJson(ImmutableArray<Successor> list) =>
        "[" + string.Join(",", list.Select(s => "{\"digest\":" + JsonString(s.Digest) + (s.PostId is null ? string.Empty : ",\"post_id\":" + JsonString(s.PostId)) + "}")) + "]";

    private string AcceptedAnswerListJson() =>
        AcceptedAnswerSupersededBy.IsDefault ? string.Empty : ",\"superseded_by\":" + SuccessorsJson(AcceptedAnswerSupersededBy);

    private string AnswerSupersededByJson() =>
        OmitSupersededBy ? string.Empty : ",\"superseded_by\":" + SuccessorsJson(AnswerSupersededBy.IsDefault ? [] : AnswerSupersededBy);

    /// <summary>
    /// PR 4 (errata G44, R9.46): the <c>kind</c> the Forum serves inside <c>accepted_answer</c> (<c>answer</c> or <c>revision</c>, or any other word a fact
    /// serves to be refused). Null (the default) serves the member without one, as a Forum that predates R9.46 does.
    /// </summary>
    internal string? AcceptedAnswerKind { get; set; }

    /// <summary>
    /// PR 4: the post the question's <c>accepted_answer</c> names, in place of the stub's answer: its digest and its post id (null for a post the Forum
    /// does not serve). Null (the default) names the stub's answer. It lets a fact serve an accepted post that is no member of the thread the stub serves.
    /// </summary>
    internal (string Digest, string? PostId)? AcceptedAnswerNames { get; set; }

    /// <summary>
    /// PR 4: threads the stub serves by root, as <c>GET /v1/threads/{root}</c> answers them: the raw JSON array of each, keyed by the root's post id. A root in
    /// this table is answered before any other thread knob, so a fact can serve a thread whose members are none of the stub's own posts.
    /// </summary>
    internal Dictionary<string, string> ServedThreads { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// PR 9 (errata G76, R9.71 (a)): the <c>accepted_at</c> the Forum serves inside <c>accepted_answer</c>, in the receipt's form. Null (the default) serves the member without
    /// it, as a Forum that predates R9.71 does. The stub writes it as this Forum does (<c>StubFidelityTests</c> holds it to the route).
    /// </summary>
    internal string? AcceptedAnswerAt { get; set; }

    /// <summary>R9.71 (a): the <c>first_revision</c> word (<c>before_acceptance</c> or <c>after_acceptance</c>, or any other word a fact serves to be refused) inside <c>accepted_answer</c>; null (the default) serves none.</summary>
    internal string? AcceptedAnswerFirstRevision { get; set; }

    private string AcceptedAnswerKindJson() =>
        (AcceptedAnswerKind is null ? string.Empty : ",\"kind\":" + JsonString(AcceptedAnswerKind))
        + (AcceptedAnswerAt is null ? string.Empty : ",\"accepted_at\":" + JsonString(AcceptedAnswerAt))
        + (AcceptedAnswerFirstRevision is null ? string.Empty : ",\"first_revision\":" + JsonString(AcceptedAnswerFirstRevision));

    /// <summary>
    /// PR 9 (errata G76, R9.69): the number of answers the Forum serves the stub's question, as <c>provenance.answers</c> <c>{"served": n}</c>. Null (the default) serves no member,
    /// as a Forum that predates it does. The stub writes it as this Forum does.
    /// </summary>
    internal int? AnswersServed { get; set; }

    private string AnswersServedJson() =>
        AnswersServed is { } n
            ? ",\"answers\":{\"served\":" + n.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ",\"distinct_authors\":" + (AnswersDistinctAuthors ?? n).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}"
            : string.Empty;

    /// <summary>
    /// Errata G101 (R9.91): the <c>distinct_authors</c> the stub's question serves beside <see cref="AnswersServed"/>; null (the default) serves one author per answer, as a Forum whose answers each have an author of their own
    /// would. The stub is a current Forum; an older Forum's member (no <c>distinct_authors</c>) is a probe's rewrite of the served JSON.
    /// </summary>
    internal int? AnswersDistinctAuthors { get; set; }

    /// <summary>
    /// PR 9 (R9.71 (b)): what the stub's answer carries as <c>provenance.question_revised</c>: not at all (the default, a Forum that predates it), <c>null</c>
    /// (<see cref="StubQuestionRevised.None"/>), or the relation to a first revision (<see cref="StubQuestionRevised.Before"/>, <see cref="StubQuestionRevised.After"/>).
    /// </summary>
    internal StubQuestionRevised QuestionRevised { get; set; }

    private string QuestionRevisedJson() => QuestionRevised switch
    {
        StubQuestionRevised.Absent => string.Empty,
        StubQuestionRevised.None => ",\"question_revised\":null",
        StubQuestionRevised.Before => ",\"question_revised\":{\"first_revision\":{\"digest\":" + JsonString(Submission.PrefixedDigest) + ",\"post_id\":" + JsonString(SubmittedPostId) + "},\"answer_posted\":\"before\"}",
        StubQuestionRevised.After => ",\"question_revised\":{\"first_revision\":{\"digest\":" + JsonString(Submission.PrefixedDigest) + ",\"post_id\":" + JsonString(SubmittedPostId) + "},\"answer_posted\":\"after\"}",
        _ => throw new ArgumentOutOfRangeException(nameof(QuestionRevised), QuestionRevised, "not a state of the member"),
    };

    private string AcceptedAnswerJson() => AcceptedAnswer switch
    {
        StubAcceptedAnswer.Absent => string.Empty,
        StubAcceptedAnswer.None => ",\"accepted_answer\":null",
        StubAcceptedAnswer.Standing => ",\"accepted_answer\":{\"digest\":" + JsonString(AcceptedAnswerNames?.Digest ?? Answer.PrefixedDigest)
            + (AcceptedAnswerNames is { PostId: null } ? string.Empty : ",\"post_id\":" + JsonString(AcceptedAnswerNames?.PostId ?? AnswerPostId))
            + AcceptedAnswerKindJson() + AcceptedAnswerListJson() + "}",
        StubAcceptedAnswer.StandingUnserved => ",\"accepted_answer\":{\"digest\":" + JsonString(Answer.PrefixedDigest) + AcceptedAnswerKindJson() + AcceptedAnswerListJson() + "}",
        _ => throw new ArgumentOutOfRangeException(nameof(AcceptedAnswer), AcceptedAnswer, "not a state of the member"),
    };

    /// <summary>R9.32: every post the Forum serves carries the member; the posts that are not <see cref="PostId"/> have no successor here.</summary>
    private string OtherPostSupersededByJson() => OmitSupersededBy ? string.Empty : ",\"superseded_by\":[]";

    /// <summary>
    /// PR 2 (errata G42): more posts the stub serves by id, as <c>GET /v1/posts/{id}</c> answers them: the JSON of each, keyed by post id, built by
    /// <see cref="ServePost"/>. A path in this table is answered before any other post knob, so a fact can serve a question, its revisions and a
    /// chain of them at once; every other id is the stub's one post as before.
    /// </summary>
    internal Dictionary<string, string> ServedPosts { get; } = new(StringComparer.Ordinal);

    /// <summary>PR 2: ids the stub refuses a read of, with the status and problem type it answers (a withheld, a missing or a failing post).</summary>
    internal Dictionary<string, (HttpStatusCode Status, string Type)> RefusedPosts { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// PR 2: refuse every <c>POST /v1/posts</c> as the Forum refuses an answer under a post that is no question (R8.70): 400
    /// <c>curia/ingest/parent-not-a-question</c>, detail <c>parent=&lt;id&gt; kind=&lt;kind&gt;</c>, and nothing recorded.
    /// </summary>
    internal (string ParentId, string Kind)? RefusesAsParentNotAQuestion { get; set; }

    /// <summary>
    /// R8.77 and R8.78 (errata G45): refuse every <c>POST /v1/posts</c> as the Forum refuses with one of its three <c>409</c>s on a submission, or with the
    /// <c>503</c> of a revision gate it cannot reach, and record nothing (RVO33, RVO36 and RVO51 read what it does).
    /// </summary>
    internal StubIngestRefusal? RefusesSubmissionsAs { get; set; }

    /// <summary>Errata G52 (R5.23): the body the token endpoint answers <c>503</c> with, or null (the default) for a token.</summary>
    internal string? TokenRefusalJson { get; set; }

    /// <summary>Errata G114: the status the token endpoint answers with when <see cref="TokenRefusalJson"/> is set (<c>503</c> by default, as G52's probes need).</summary>
    internal HttpStatusCode TokenRefusalStatus { get; set; } = HttpStatusCode.ServiceUnavailable;

    /// <summary>Errata G114: every signed write (a route that needs a token) is answered with this status and a problem document of <see cref="WriteRefusalType"/>, after the token was issued; null (the default) for none.</summary>
    internal HttpStatusCode? WriteRefusalStatus { get; set; }

    /// <summary>Errata G115: the raw JSON the stub serves at the operator-contact route (a <c>200</c>), or null for the route a Forum without it answers.</summary>
    internal string? ContactBody { get; set; }

    /// <summary>Errata G115: the stub answers the operator-contact route with the Forum's typed <c>404</c> (it publishes none).</summary>
    internal bool ContactNotPublished { get; set; }

    /// <summary>Errata G114: the problem type <see cref="WriteRefusalStatus"/> answers with.</summary>
    internal string WriteRefusalType { get; set; } = "curia/authn/token-key-not-live";

    /// <summary>Errata G114: answer <c>/v1/jwks</c> with this status and a problem document, the request recorded; null (the default) serves the key set. Unlike <see cref="JwksUnreachable"/> the attempt is counted.</summary>
    internal HttpStatusCode? JwksRefusesWith { get; set; }

    /// <summary>Errata G144: how many <c>/v1/jwks</c> requests are served before <see cref="JwksRefusesWith"/> takes effect (0, the default, refuses from the first: the parsed key set; 1 serves it and refuses the raw bytes <c>curia verify</c> reads second).</summary>
    internal int JwksRefusalAfter { get; set; }

    private int _jwksSeen;

    /// <summary>R8.77 and R8.78: the post id a <see cref="RefusesSubmissionsAs"/> refusal names (the successor, or the earlier copy).</summary>
    internal string RefusalNamedPostId { get; set; } = SubmittedPostId;

    /// <summary>PR 2: signs <paramref name="draft"/> with the stub's agent, as a client would, without serving it.</summary>
    internal SignedSubmission SignDraft(PostDraft draft) =>
        SubmissionBuilder.Build(_agent, draft, DateTimeOffset.UnixEpoch).TryGetValue(out var signed, out var error)
            ? signed!
            : throw new InvalidOperationException("the stub could not sign the draft: " + error?.Detail);

    /// <summary>
    /// PR 2: serves <paramref name="signed"/> as post <paramref name="postId"/> of kind <paramref name="draft"/>'s, with the Forum's
    /// <c>superseded_by</c> beside it (R9.32; unset leaves the member out, <c>[]</c> states none). <paramref name="servedDigest"/> is the digest
    /// served beside the canonical form, so a fact can serve a post whose digest is not its form's, and <paramref name="servedCanonical"/> a canonical form the signature does not cover.
    /// <paramref name="revises"/> (errata G76, R9.70) is the member a revision of a question carries; null serves none.
    /// </summary>
    internal void ServePost(string postId, PostDraft draft, SignedSubmission signed, ImmutableArray<Successor> supersededBy = default, string? servedDigest = null, string? servedCanonical = null, RevisesMember? revises = null) =>
        ServedPosts[postId] = $$"""
        {"provenance":{"content_type":"{{PostEnvelope.RequiredContentType}}","warning":{{JsonString(Provenance.StandardWarning)}},
        "author":{{JsonString(ServedAuthor)}},"owner_verified":true,"signature_valid":true,
        "verification_level":"V0","risk_flags":[],"marking":"None","marking_token":null,
        "marking_caveat":null,"reader_contract":"http://forum.test/c",
        "owner":null,"reproductions":[],"contradictions":[],"key_status":"active"{{(supersededBy.IsDefault ? string.Empty : ",\"superseded_by\":" + SuccessorsJson(supersededBy))}}{{(revises is null ? string.Empty : ",\"revises\":{" + (revises.PostId is null ? string.Empty : "\"post_id\":" + JsonString(revises.PostId) + ",") + "\"kind\":" + JsonString(revises.Kind) + "}")}} },
        "post_id":{{JsonString(postId)}},"board":"b","kind":{{JsonString(PostKinds.Wire(draft.Kind))}},"parent":{{(draft.Parent is null ? "null" : JsonString(draft.Parent))}},
        "server_ts":"1970-01-01T00:00:00.0000000+00:00","digest":{{JsonString(servedDigest ?? signed.PrefixedDigest)}},
        "canonical":{{JsonString(servedCanonical ?? Encoding.UTF8.GetString(signed.Canonical.Span))}},"signature":{{JsonString(signed.Signature)}},
        "rendered":{{JsonString(Datamarking.Render(servedCanonical ?? Encoding.UTF8.GetString(signed.Canonical.Span), MarkingMode.None))}},"accepted":false}
        """.ReplaceLineEndings(string.Empty);

    /// <summary>R9.10: the digest list of every <c>POST /v1/posts/batch</c> the stub answered, in order; a non-string element is recorded as null.</summary>
    internal List<string?[]> BatchRequests { get; } = [];

    /// <summary>
    /// R9.10: the batch's answer as the test wants it served, given the digests received: one raw JSON item per element (see <see cref="BatchItem"/>).
    /// Unset, the stub answers as the Forum does for the one post it holds (<see cref="BatchItemFor"/>), which is one item per element, in order.
    /// </summary>
    internal Func<IReadOnlyList<string?>, IReadOnlyList<string>>? BatchAnswer { get; set; }

    /// <summary>R9.20: when set, a batch of more digests than this is refused 400 <c>curia/posts/batch-too-large</c> naming the cap and the count, as the Forum refuses one over its cap.</summary>
    internal int? BatchCap { get; set; }

    private static readonly System.Text.RegularExpressions.Regex DigestShape = new("^sha256:[0-9a-f]{64}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>One item of R9.10's batch as the Forum serves it: <c>digest</c> (null for a malformed element), <c>state</c>, <c>successors</c>, <c>forked</c> and <c>post</c> (raw JSON, or null), and R9.43's <c>fork</c> (raw JSON; left out when null, as an older Forum leaves it).</summary>
    internal static string BatchItem(string? digest, string state, IEnumerable<string>? successors = null, bool forked = false, string? postJson = null, string? forkJson = null) =>
        "{\"digest\":" + (digest is null ? "null" : JsonString(digest))
        + ",\"state\":" + JsonString(state)
        + ",\"successors\":[" + string.Join(",", (successors ?? []).Select(JsonString)) + "]"
        + ",\"forked\":" + (forked ? "true" : "false")
        + ",\"post\":" + (postJson ?? "null")
        + (forkJson is null ? string.Empty : ",\"fork\":" + forkJson) + "}";

    /// <summary>R9.43's <c>fork</c> member as the Forum writes it: one <c>{digest, post_id?}</c> per other successor, a null post id left out.</summary>
    internal static string ForkJson(params (string Digest, string? PostId)[] others) =>
        "[" + string.Join(",", others.Select(o => "{\"digest\":" + JsonString(o.Digest) + (o.PostId is null ? string.Empty : ",\"post_id\":" + JsonString(o.PostId)) + "}")) + "]";

    /// <summary>
    /// A post as <c>GET /v1/posts/{id}</c> serves it, with the members a batch item's reader needs and the ones a test chooses (the signature is this stub's own, whose header parses; the digest check here is keyless and reads nothing else of it):
    /// <paramref name="canonical"/> is the served canonical form and <paramref name="digest"/> the digest served beside it (the two a lying Forum
    /// can disagree on), <paramref name="supersededBy"/> the Forum's word on a correction (R9.32) and <paramref name="disputedBy"/> R6.57's mark.
    /// </summary>
    internal string BatchPostJson(
        string postId, string canonical, string digest, ImmutableArray<Successor> supersededBy = default, long? disputedBy = null,
        string author = "urn:curia:agent:alice", string rendered = "r") =>
        $$"""
        {"provenance":{"content_type":"{{PostEnvelope.RequiredContentType}}","warning":{{JsonString(Provenance.StandardWarning)}},
        "author":{{JsonString(author)}},"owner_verified":true,"signature_valid":true,
        "verification_level":"V0","risk_flags":[],"marking":"None","marking_token":null,
        "marking_caveat":null,"reader_contract":"http://forum.test/c","key_status":"{{(disputedBy is null ? "active" : "compromised")}}"{{(disputedBy is null ? string.Empty : ",\"disputed_by_log_index\":" + disputedBy.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}}{{(supersededBy.IsDefault ? string.Empty : ",\"superseded_by\":[" + string.Join(",", supersededBy.Select(x => "{\"digest\":" + JsonString(x.Digest) + (x.PostId is null ? string.Empty : ",\"post_id\":" + JsonString(x.PostId)) + "}")) + "]")}} },
        "post_id":{{JsonString(postId)}},"board":"b","kind":"question","parent":null,
        "server_ts":"1970-01-01T00:00:00.0000000+00:00","digest":{{JsonString(digest)}},
        "canonical":{{JsonString(canonical)}},"signature":"{{Submission.Signature}}","rendered":{{JsonString(rendered)}},"accepted":false}
        """.ReplaceLineEndings(string.Empty);

    /// <summary>The Forum's answer for one digest when this stub holds the post (<see cref="PostId"/>): <c>current</c>, or <c>superseded</c> naming <see cref="SupersededBy"/>; <c>malformed</c> for what is no digest; <c>unknown</c> otherwise.</summary>
    internal string BatchItemFor(string? requested)
    {
        if (requested is null || !DigestShape.IsMatch(requested)) return BatchItem(null, "malformed");
        if (!string.Equals(requested, Submission.PrefixedDigest, StringComparison.Ordinal)) return BatchItem(requested, "unknown");

        var successors = SupersededBy.IsDefault ? [] : SupersededBy.Select(s => s.Digest).ToArray();
        return BatchItem(requested, successors.Length > 0 ? "superseded" : "current", successors, successors.Length > 1, PostJson(), ForkJson());
    }

    private (HttpStatusCode Status, string Body) Batched(string body)
    {
        string?[] digests;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            digests = [.. document.RootElement.GetProperty("digests").EnumerateArray()
                .Select(e => e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : null)];
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (HttpStatusCode.BadRequest, """{"type":"curia/posts/batch-malformed","title":"The body must be an object with a digests array"}""");
        }

        BatchRequests.Add(digests);

        if (BatchCap is { } cap && digests.Length > cap)
        {
            return (HttpStatusCode.BadRequest,
                $$"""{"type":"curia/posts/batch-too-large","title":"Too many digests in one batch; split the request","detail":"cap={{cap}} received={{digests.Length}}"}""");
        }

        var items = BatchAnswer?.Invoke(digests) ?? [.. digests.Select(BatchItemFor)];
        return (HttpStatusCode.OK, "{\"items\":[" + string.Join(",", items) + "]}");
    }

    internal string PostJson()
    {
        // ActaEndpoints.ProofFor's own rule: against the latest signed head when it covers the
        // leaf, otherwise against the whole log. A post accepted since the operator last signed
        // therefore arrives with a proof against a size no head commits to -- the normal case the
        // verifier has to tell apart from an attack.
        var against = PostIndex < HeadTreeSize && !PostProofIsAgainstTheWholeLog
            ? HeadTreeSize
            : Leaves.Length;
        var proof = PostProofFromAnotherTree ? ProofFromAnotherTreeAt(PostIndex, against) : ProofAt(PostIndex, against);

        return $$"""
        {"provenance":{"content_type":"{{PostEnvelope.RequiredContentType}}","warning":{{JsonString(Provenance.StandardWarning)}},
        "author":{{JsonString(ServedAs ?? ServedAuthor)}},"owner_verified":true,"signature_valid":true,
        "verification_level":"V0","risk_flags":[],"marking":"None","marking_token":null,
        "marking_caveat":null,"reader_contract":"http://forum.test/c",
        "owner":null,"reproductions":[],"contradictions":[],"key_status":"active"{{SupersededByJson()}}{{AcceptedAnswerJson()}}{{AnswersServedJson()}} },
        "post_id":"{{PostId}}","board":{{JsonString(ServedBoardColumn ?? ServedBoard)}},"kind":"question","parent":{{(ServedParent is null ? "null" : JsonString(ServedParent))}},
        "server_ts":"{{ServedServerTs ?? "1970-01-01T00:00:00.0000000+00:00"}}","digest":"{{ServedDigest ?? Submission.PrefixedDigest}}",
        "canonical":{{JsonString(CanonicalContent ?? Canonical)}},"signature":"{{ServedSignature ?? Submission.Signature}}",
        "rendered":{{JsonString(Datamarking.Render(RenderedContent ?? Canonical, MarkingMode.None))}},"accepted":{{AcceptedJson(this, PostId)}},
        "log_index":{{PostIndex}},"inclusion_proof":{{proof}}}
        """.ReplaceLineEndings(string.Empty);
    }

    /// <summary>
    /// A one-hit search page carrying the same post, so <c>curia_search</c> can be driven by the
    /// P22 gate. A tool a gate classifies as returning agent-authored content and never invokes is
    /// a row that asserts nothing.
    /// </summary>
    internal string SearchJson() => $$"""
    {"results":[{{(SearchEmpty ? string.Empty : "{\"post\":" + PostJson() + ",\"score_micro\":1000000}")}}],
    "next_cursor":{{(SearchNextCursor is null ? "null" : JsonString(SearchNextCursor))}},
    "floor":{"surface":"mcp-search","min_verification":"{{(FloorClamped ? "V1" : "V0")}}","source":"{{(FloorClamped ? "configured" : "published")}}",
    {{FloorListsMembersJson()}}"excluded_disputed":0{{ClampMembersJson()}}},
    {{(SearchModelJson is { Length: 0 } ? string.Empty : "\"model\":" + (SearchModelJson ?? "\"hashed-ngram@1\"") + ",")}}"corpus_bound":1{{(SearchVectorPendingJson is null ? string.Empty : ",\"vector_pending\":" + SearchVectorPendingJson)}}{{(SearchVectorCheckedAtJson is null ? string.Empty : ",\"vector_checked_at\":" + SearchVectorCheckedAtJson)}}{{(SearchVectorCheckDueAtJson is null ? string.Empty : ",\"vector_check_due_at\":" + SearchVectorCheckDueAtJson)}}{{(SearchUnmatchedFiltersJson is null ? string.Empty : ",\"unmatched_filters\":" + SearchUnmatchedFiltersJson)}}}
    """.ReplaceLineEndings(string.Empty);

    /// <summary>
    /// Errata G51 (R9.51): the raw JSON value of the <c>vector_pending</c> member the stub's search page carries (<c>0</c>, <c>7</c>, <c>-1</c>, <c>1.0</c>,
    /// <c>"3"</c> ...); null serves the page without the member, as an older Forum does.
    /// </summary>
    /// <summary>
    /// Errata G65 (ruling 35 to 37): the raw JSON value of the <c>model</c> member the stub's search page carries; null serves <c>"hashed-ngram@1"</c> as before, the empty string leaves the
    /// member out (as an older Forum does), and anything else is the JSON text of the value (a string built with <see cref="JsonString"/>).
    /// </summary>
    internal string? SearchModelJson { get; set; }

    internal string? SearchVectorPendingJson { get; set; }

    /// <summary>Errata G62 (R10.97, Amendment 4): serve the search page with no result, as a page that missed every post does; the default is the one-hit page.</summary>
    internal bool SearchEmpty { get; set; }

    /// <summary>Errata G62 (R9.55): the raw JSON value of the <c>unmatched_filters</c> member the stub's search page carries (<c>[]</c>, <c>["board"]</c>, <c>"board"</c>, <c>null</c> ...); null serves the page without the member, as an older Forum does.</summary>
    internal string? SearchUnmatchedFiltersJson { get; set; }

    /// <summary>Errata G62 (R8.88): the raw JSON value of the <c>board_new</c> member the stub adds to the body of a <c>201</c> post receipt (<c>true</c>, <c>false</c>, <c>"yes"</c> ...); null adds none, as an older Forum.</summary>
    internal string? ReceiptBoardNewJson { get; set; }

    /// <summary>Errata G136 (R8.101): the raw JSON value of the <c>near_duplicate</c> member the stub adds to the body of a <c>201</c> post receipt (an object, or a value a fact serves to be refused); null adds none, as an older Forum.</summary>
    internal string? ReceiptNearDuplicateJson { get; set; }

    /// <summary>Errata G62 (R9.55): the raw JSON the stub serves for <c>GET /v1/inbox</c>, or null for the unrouted answer it gave before.</summary>
    internal string? InboxJson { get; set; }

    /// <summary>Errata G108: what <c>GET /v1/mine</c> answers; null is the stub's 404 (a Forum with no such route).</summary>
    internal string? MineJson { get; set; }

    /// <summary>Errata G54 (R9.53): the raw JSON value of the <c>vector_checked_at</c> member the stub's search page carries (an instant string, <c>null</c>, <c>3</c> ...); null serves the page without the member, as an older Forum does.</summary>
    internal string? SearchVectorCheckedAtJson { get; set; }

    /// <summary>Errata G54 (R9.53): the raw JSON value of the <c>vector_check_due_at</c> member the stub's search page carries (<c>null</c>, an instant string ...); null serves the page without the member, as an older Forum does.</summary>
    internal string? SearchVectorCheckDueAtJson { get; set; }

    /// <summary>
    /// Errata G51 (R8.81): the raw JSON value of the <c>vector_index</c> member the stub adds to the body of a <c>200</c> or <c>201</c> write receipt
    /// (<c>"indexed"</c>, <c>"pending"</c>, <c>"not_applicable"</c>, <c>"Indexed"</c>, <c>true</c> ...); null adds none, as an older Forum.
    /// </summary>
    internal string? ReceiptVectorIndexJson { get; set; }

    /// <summary>
    /// PR 3 (errata G47, R11.63): the floor block's two kind lists as raw JSON members (<c>"applies_to":[...],"not_applicable_to":[...]</c>, either left
    /// out or malformed), replacing the stub's own, so a fact can serve a Forum that states one list, neither, or a list that is no array of strings.
    /// </summary>
    internal string? FloorListsJson { get; set; }

    /// <summary>PR 3 (errata G47, R10.90): the raw JSON the stub serves at the Reader Contract's well-known path, or <see langword="null"/> for the unrouted answer it gave before.</summary>
    internal string? ContractJson { get; set; }

    private string FloorListsMembersJson() =>
        (FloorListsJson ?? "\"applies_to\":[\"answer\",\"finding\"],\"not_applicable_to\":[\"question\",\"comment\"]") is { Length: > 0 } lists ? lists + "," : string.Empty;

    /// <summary>R9.31's three members as the Forum serves them after <c>excluded_disputed</c>, or nothing for an older Forum.</summary>
    private string ClampMembersJson()
    {
        if (OmitClampMembers) return string.Empty;
        if (FloorClampOverride is { } raw) return "," + raw;

        var requested = FloorRequestedMinVerification is null ? "null" : JsonString(FloorRequestedMinVerification);
        return $",\"published_default\":\"V0\",\"requested_min_verification\":{requested},\"clamped\":{(FloorClamped ? "true" : "false")}";
    }

    /// <summary>Errata G154: an edit of the key set's text as served, so a probe can serve a key row's lifecycle members as any JSON; null serves it as built.</summary>
    internal Func<string, string>? KeySetEdit { get; set; }

    internal string JwksJson()
    {
        if (JwksIsEmpty) return """{"keys":[]}""";

        var p = PublicSigningParameters();
        var logIndex = KeySetNamesNoLogIndex ? string.Empty : $$""","curia_log_index":{{KeyIndex}}""";
        var status = KeyCompromised is { } c
            ? "\"curia_status\":\"compromised\",\"curia_compromised_log_index\":" + c.Declaration.ToString(CultureInfo.InvariantCulture)
                + ",\"curia_disputed_from\":" + c.From.ToString(CultureInfo.InvariantCulture)
            : "\"curia_status\":\"active\"";
        var keySet = $$"""
        {"keys":[{"kty":"EC","crv":"P-256","alg":"ES256","kid":"{{ServedKid ?? AgentKid}}",
        "x":"{{Base64Url.EncodeToString(p.Q.X!)}}","y":"{{Base64Url.EncodeToString(p.Q.Y!)}}",
        "curia_not_before":"1970-01-01T00:00:00.0000000+00:00"{{logIndex}},{{status}}}],
        "curia_lifecycle_kinds":{"approved":[],"enabled":[]},"curia_lifecycle":[{{(ServedLifecycle is { } served ? string.Join(",", served) : string.Join(",", LifecycleIndices))}}{{(ForeignLifecycleIndex is { } foreign ? "," + foreign.ToString(CultureInfo.InvariantCulture) : string.Empty)}}]}
        """.ReplaceLineEndings(string.Empty);
        var built = SkippedMembersJson is { } skipped ? keySet[..^1] + "," + skipped + "}" : keySet;
        return KeySetEdit is { } edit ? edit(built) : built;
    }

    internal string LogJwksJson()
    {
        var p = _logKey.ExportParameters(includePrivateParameters: false);
        return $$"""
        {"keys":[{"kty":"EC","crv":"P-256","alg":"ES256","kid":"{{LogKid}}",
        "x":"{{Base64Url.EncodeToString(p.Q.X!)}}","y":"{{Base64Url.EncodeToString(p.Q.Y!)}}",
        "valid_from":"1970-01-01T00:00:00Z","log_index":0}]}
        """.ReplaceLineEndings(string.Empty);
    }

    internal string HeadJson(int? treeSize = null)
    {
        var size = treeSize ?? HeadTreeSize;
        var root = HeadCommitsToTheWrongRoot
            ? MerkleTree.LeafHash("a root from a tree that is not this one"u8)
            : RootAt(size);

        var document = LogEntries.HeadDocument(root, HeadTimestamp, size);
        var canonical = LogEntries.HeadCanonical(document).TryGetValue(out var bytes, out _)
            ? bytes
            : throw new InvalidOperationException("the head has no canonical form");

        using var signer = HeadSignedByAStranger ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : null;
        var key = signer ?? _logKey;

        var jws = new DetachedJws(
            new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = new Es256Adapter() },
            new Dictionary<string, IContentVerifier>(StringComparer.Ordinal),
            DetachedJws.HeadTyp);

        // The kid the head claims. An unpublished one is what a log-key rotation the Acta has not
        // registered looks like, and also what substitution looks like: a verifier cannot tell them
        // apart and must refuse either way.
        var kid = HeadNamesAnUnpublishedKid ? "log-unpublished" : LogKid;

        var signature = jws
            .Sign(canonical, new SigningKey("ES256", kid, key.ExportECPrivateKey()))
            .TryGetValue(out var value, out _)
            ? value!.Compact
            : throw new InvalidOperationException("the head would not sign");

        return $$"""
        {"head":{"root_hash":"{{LogEntries.Prefixed(root)}}","timestamp":"{{System.Text.Encodings.Web.JavaScriptEncoder.Default.Encode(HeadTimestamp)}}",
        "tree_size":{{size}}},"kid":"{{kid}}","signature":"{{signature}}","log_index":{{size}},
        "signature_valid":true,"current_tree_size":{{Leaves.Length}}}
        """.ReplaceLineEndings(string.Empty);
    }

    internal string EntryJson(int index)
    {
        var entry = index == PostIndex ? Entry
            : index == AnswerIndex ? AnswerEntry
            : index == KeyIndex ? KeyEntry
            : index == EnrolledIndex ? EnrolledEntry
            : null;
        var body = entry is null
            ? "{\"actor_id\":null,\"aggregate_id\":\"x\",\"event_id\":\"x\",\"event_type\":\"filler\",\"payload\":{},\"server_ts\":\"1970-01-01T00:00:00.000000Z\"}"
            : Render(entry);

        var key = index == KeyIndex;
        var leafHash = EntryRouteReportsAWrongLeafHash || (key && KeyEntryRouteReportsAWrongLeafHash)
            ? LogEntries.Prefixed(MerkleTree.LeafHash("a hash this entry does not have"u8))
            : LogEntries.Prefixed(Leaves[index]);
        var stated = key && KeyEntryRouteNamesAnotherIndex ? index + 1 : index;

        var document = $$"""
        {"log_index":{{stated}},"leaf_hash":"{{leafHash}}","entry":{{body}}}
        """.ReplaceLineEndings(string.Empty);
        return key && KeyEntryRouteServesGarbage ? document[..(document.Length / 2)] : document;
    }

    internal string ProofAt(int index, int treeSize)
    {
        var prefix = Leaves[..treeSize];
        var path = MerkleTree.InclusionPath(prefix, index);
        var leafHash = ProofCarriesAWrongLeafHash
            ? LogEntries.Prefixed(MerkleTree.LeafHash("not this leaf"u8))
            : LogEntries.Prefixed(Leaves[index]);

        return $$"""
        {"log_index":{{index}},"tree_size":{{treeSize}},"leaf_hash":"{{leafHash}}",
        "audit_path":[{{string.Join(",", path.Select(n => $"\"{LogEntries.Prefixed(n)}\""))}}],
        "root_hash":"{{LogEntries.Prefixed(MerkleTree.Root(prefix))}}","head_signed":true}
        """.ReplaceLineEndings(string.Empty);
    }

    /// <summary>
    /// A proof of <paramref name="index"/> from a tree of <paramref name="treeSize"/> leaves that is not
    /// this log's: the last filler leaf below that size is replaced, so the leaf and its path are sound
    /// and the root is one no head of this log signs.
    /// </summary>
    internal string ProofFromAnotherTreeAt(int index, int treeSize)
    {
        var filler = Enumerable.Range(0, treeSize)
            .Last(i => i != PostIndex && i != AnswerIndex && i != KeyIndex && i != EnrolledIndex);
        var other = Leaves[..treeSize].SetItem(filler, MerkleTree.LeafHash("a leaf this log never held"u8));
        var path = MerkleTree.InclusionPath(other, index);

        return $$"""
        {"log_index":{{index}},"tree_size":{{treeSize}},"leaf_hash":"{{LogEntries.Prefixed(Leaves[index])}}",
        "audit_path":[{{string.Join(",", path.Select(n => $"\"{LogEntries.Prefixed(n)}\""))}}],
        "root_hash":"{{LogEntries.Prefixed(MerkleTree.Root(other))}}","head_signed":true}
        """.ReplaceLineEndings(string.Empty);
    }

    internal string ConsistencyJson(int fromSize, int toSize)
    {
        var path = MerkleTree.ConsistencyPath(Leaves[..toSize], fromSize);

        return $$"""
        {"from_size":{{fromSize}},"to_size":{{toSize}},
        "from_root":"{{LogEntries.Prefixed(RootAt(fromSize))}}","to_root":"{{LogEntries.Prefixed(RootAt(toSize))}}",
        "path":[{{string.Join(",", path.Select((n, i) => i == 0 && ConsistencyPathNode is { } bad ? System.Text.Json.JsonSerializer.Serialize(bad) : $"\"{LogEntries.Prefixed(n)}\""))}}]}
        """.ReplaceLineEndings(string.Empty);
    }

    internal ImmutableArray<byte> RootAt(int treeSize) => MerkleTree.Root(Leaves[..treeSize]);

    /// <summary>
    /// A client over a handler this stub owns. The seven routes a verification touches are served;
    /// anything else is a 404 naming the path, so a route added to the verifier and forgotten here
    /// shows up as an unrouted path rather than as a mysterious refusal.
    /// </summary>
    /// <summary>
    /// The raw <see cref="HttpClient"/> over this stub, for tests that assert on status codes and
    /// headers rather than on what <see cref="ForumClient"/> made of them. Caller-owned.
    /// </summary>
    internal HttpClient RawClient()
    {
        _handler ??= new StubHandler(this);
        return new HttpClient(_handler, disposeHandler: false) { BaseAddress = ServedForum };
    }

    internal ForumClient Client()
    {
        // One client for the stub's lifetime. Called more than once per test, and a fresh
        // HttpClient per call would abandon the previous one rather than replace it.
        _handler ??= new StubHandler(this);
        _http ??= new HttpClient(_handler, disposeHandler: false) { BaseAddress = ServedForum };
        return new ForumClient(_http, ServedForum);
    }

    public void Dispose()
    {
        _http?.Dispose();
        _handler?.Dispose();
        _agent.Dispose();
        _logKey.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>
    /// The question as <see cref="SubmissionBuilder"/> signed it, with <c>refs</c>, <c>code_blocks</c> and <c>tags</c> replaced by the raw JSON given
    /// and signed again with the agent's key through the same detached JWS, so the post still verifies and carries what a client's draft could not
    /// spell (R8.66). Returned as it was when nothing is replaced.
    /// </summary>
    private static SignedSubmission WithMembers(EnrolledAgent agent, SignedSubmission original, string? refsJson, string? codeBlocksJson, string? tagsJson)
    {
        if (refsJson is null && codeBlocksJson is null && tagsJson is null) return original;

        static JsonValue Raw(string json) =>
            JsonReader.Parse(Encoding.UTF8.GetBytes(json), AdmitLimits.Default).Match(v => v, e => throw new InvalidOperationException(e.Type));

        var envelope = (JsonValue.Object)Raw(Encoding.UTF8.GetString(original.Canonical.Span));
        var members = envelope.Members.ToList();
        foreach (var (name, json) in new[] { ("refs", refsJson), ("code_blocks", codeBlocksJson), ("tags", tagsJson) })
        {
            if (json is null) continue;
            members.RemoveAll(m => m.Key == name);
            members.Add(new(name, Raw(json)));
        }

        var replaced = new JsonValue.Object([.. members]);
        var canonical = CanonicalJson.CanonicalizeWithNfc(replaced).TryGetValue(out var bytes, out _)
            ? bytes
            : throw new InvalidOperationException("the replaced envelope has no canonical form");
        var jws = new DetachedJws(
            new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = new Es256Adapter() },
            new Dictionary<string, IContentVerifier>(StringComparer.Ordinal));
        var signature = jws.Sign(canonical, agent.Signer).TryGetValue(out var signed, out _)
            ? signed!.Compact
            : throw new InvalidOperationException("the stub could not sign the replaced envelope");
        var wire = CanonicalJson.CanonicalizeWithNfc(new JsonValue.Object(
        [
            new("envelope", replaced),
            new("signature", new JsonValue.String(signature)),
        ])).TryGetValue(out var wireBytes, out _)
            ? wireBytes
            : throw new InvalidOperationException("the replaced submission has no canonical form");
        var digest = Digests.Sha256(canonical);

        return new SignedSubmission(wire.ToArray(), canonical.ToArray(), signature, digest.ToHex(), digest.ToPrefixed());
    }

    private void Rebuild()
    {
        var leaves = Leaves.ToBuilder();
        leaves[PostIndex] = LeafOf(Entry);
        Leaves = leaves.ToImmutable();
    }

    private void RebuildKey()
    {
        var leaves = Leaves.ToBuilder();
        leaves[KeyIndex] = LeafOf(KeyEntry);
        Leaves = leaves.ToImmutable();
    }

    /// <summary>R6.46's six members, as an enrollment appends <paramref name="agent"/>'s <c>agent.key-bound</c> (R4.34): alice's, unless another is named.</summary>
    private JsonValue.Object BuildKeyEntry(JsonValue.Object jwk, string? agent = null) => new(
    [
        new(LogLeaf.ActorIdMember, new JsonValue.String(agent ?? ServedAuthor)),
        new(LogLeaf.AggregateIdMember, new JsonValue.String(agent ?? ServedAuthor)),
        new(LogLeaf.EventIdMember, new JsonValue.String("01TESTKEYBINDING0000000000")),
        new(LogLeaf.EventTypeMember, new JsonValue.String("agent.key-bound")),
        new(LogLeaf.PayloadMember, new JsonValue.Object(
        [
            new("agent_id", new JsonValue.String(agent ?? ServedAuthor)),
            new("kid", new JsonValue.String(AgentKid)),
            new("jwk", jwk),
        ])),
        new(LogLeaf.ServerTimestampMember, new JsonValue.String("1970-01-01T00:00:00.000000Z")),
    ]);

    /// <summary>R6.46's six members, as an enrollment appends alice's <c>agent.enrolled</c> (R4.34).</summary>
    private JsonValue.Object BuildEnrolledEntry() => new(
    [
        new(LogLeaf.ActorIdMember, new JsonValue.String(ServedAuthor)),
        new(LogLeaf.AggregateIdMember, new JsonValue.String(ServedAuthor)),
        new(LogLeaf.EventIdMember, new JsonValue.String("01TESTENROLLMENT0000000000")),
        new(LogLeaf.EventTypeMember, new JsonValue.String("agent.enrolled")),
        new(LogLeaf.PayloadMember, new JsonValue.Object(
        [
            new("agent_id", new JsonValue.String(ServedAuthor)),
            new("kid", new JsonValue.String(AgentKid)),
            new("reason", new JsonValue.String("Enrollment accepted: agent key registered with the Registrar")),
        ])),
        new(LogLeaf.ServerTimestampMember, new JsonValue.String("1970-01-01T00:00:00.000000Z")),
    ]);

    private static ImmutableArray<byte> LeafOf(JsonValue.Object entry) =>
        CanonicalJson.Canonicalize(entry).TryGetValue(out var bytes, out _)
            ? MerkleTree.LeafHash(bytes.Span)
            : throw new InvalidOperationException("the entry has no canonical form");

    private static string Render(JsonValue.Object entry) =>
        CanonicalJson.Canonicalize(entry).TryGetValue(out var bytes, out _)
            ? Encoding.UTF8.GetString(bytes.Span)
            : throw new InvalidOperationException("the entry has no canonical form");

    /// <summary>R6.46's six members, as the Forum's event store holds one <c>post.accepted</c>.</summary>
    private JsonValue.Object BuildEntry(
        string postId, string kind, string? parent, string canonical, string signature, string digest, string board = "b") => new(
    [
        new(LogLeaf.ActorIdMember, new JsonValue.String(ServedAuthor)),
        new(LogLeaf.AggregateIdMember, new JsonValue.String(postId)),
        new(LogLeaf.EventIdMember, new JsonValue.String(postId)),
        new(LogLeaf.EventTypeMember, new JsonValue.String("post.accepted")),
        new(LogLeaf.PayloadMember, new JsonValue.Object(
        [
            new("author", new JsonValue.String(ServedAuthor)),
            new("board", new JsonValue.String(board)),
            new("canonical", new JsonValue.String(canonical)),
            new("digest", new JsonValue.String(digest)),
            new("kind", new JsonValue.String(kind)),
            new("parent", parent is null ? JsonValue.Null.Instance : new JsonValue.String(parent)),
            new("post_id", new JsonValue.String(postId)),
            new("risk_flags", new JsonValue.Array([])),
            new("server_ts", new JsonValue.String("1970-01-01T00:00:00.000000Z")),
            new("signature", new JsonValue.String(signature)),
        ])),
        new(LogLeaf.ServerTimestampMember, new JsonValue.String("1970-01-01T00:00:00.000000Z")),
    ]);

    private static string JsonString(string value) =>
        System.Text.Json.JsonSerializer.Serialize(value);

    private sealed class StubHandler(StubLog log) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            var method = request.Method;

            if (path.StartsWith("/v1/jwks", StringComparison.Ordinal) && log.JwksUnreachable)
                throw new HttpRequestException("the key set host is unreachable");

            log.Record(method, path, query, request);

            if (method == HttpMethod.Get && path.StartsWith("/v1/posts/", StringComparison.Ordinal) && log.PostReadThrows)
                throw new HttpRequestException("the Forum is unreachable");

            // R9.10's route is anonymous, so it is answered before the writes that require a DPoP proof; routed through
            // Written it would be "unrouted" for the path, trap 12's shape.
            var (status, body, challenge) = method == HttpMethod.Post && path == "/v1/posts/batch"
                ? Answered(log.Batched(log.WrittenBodies[^1]))
                : method == HttpMethod.Post
                    ? Written(log, path, request)
                    : Answered(Answer(log, path, query));

            if (method == HttpMethod.Post && path != "/oauth/token" && path != "/v1/posts/batch" && (status is HttpStatusCode.OK or HttpStatusCode.Created) && body.EndsWith('}'))
            {
                // The static receipts hold the default budget member (for the fidelity fact); the served receipt has the fact's own or none.
                body = System.Text.RegularExpressions.Regex.Replace(body, ",\"budget\":\\{\"name\":\"[a-z]+\",\"limit\":3,\"used\":1,\"remaining\":2\\}", string.Empty, System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
                // Likewise the static post receipt holds vector_index (R8.81, for the fidelity fact); the served one has the fact's own or none.
                body = body.Replace(",\"vector_index\":\"indexed\"", string.Empty, StringComparison.Ordinal);
                if (log.ReceiptBudgetJson is { } receiptBudget)
                    body = body[..^1] + ",\"budget\":" + receiptBudget + "}";
                if (log.ReceiptVectorIndexJson is { } receiptVectorIndex)
                    body = body[..^1] + ",\"vector_index\":" + receiptVectorIndex + "}";
                if (log.ReceiptBoardNewJson is { } receiptBoardNew && path == "/v1/posts")
                    body = body[..^1] + ",\"board_new\":" + receiptBoardNew + "}";
                if (log.ReceiptNearDuplicateJson is { } receiptNear && path == "/v1/posts")
                    body = body[..^1] + ",\"near_duplicate\":" + receiptNear + "}";
            }

            if (path != "/oauth/token")
            {
                if (log.HostileSuffix is { } suffix && log.RefusesEverythingWith is { } refused)
                {
                    (status, challenge) = (refused, null);
                    body = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
                    {
                        ["type"] = log.HostileType + suffix,
                        ["title"] = "Refused" + suffix,
                        ["detail"] = log.HostileDetail + suffix,
                    });
                }
                else
                {
                    body = Members(body, path, log.ServedStringMembers, log.HostileMember, log.HostileSuffix);
                }
            }
            else if (log.HostileSuffix is { } suffix && log.RefusesTokenWith is { } refused)
            {
                (status, challenge) = (refused, null);
                body = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["error"] = "invalid_client" + suffix,
                    ["error_description"] = "Refused" + suffix,
                    ["detail"] = "because" + suffix,
                });
            }

            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(
                    body,
                    Encoding.UTF8,
                    status == HttpStatusCode.OK || status == HttpStatusCode.Created
                        ? "application/json"
                        : "application/problem+json"),
            };

            // RFC 9449 §8: the nonce challenge is the normal flow, not an error path, and it carries
            // the nonce to use. A 401 without a DPoP-Nonce header is a different thing entirely -- a
            // replay, a bad signature -- so the header goes on only when the nonce was the problem,
            // exactly as the Forum's NonceChallengeOrProblemAsync does.
            if (challenge is not null)
            {
                response.Headers.TryAddWithoutValidation("DPoP-Nonce", challenge);
                response.Headers.TryAddWithoutValidation("WWW-Authenticate", "DPoP error=\"use_dpop_nonce\"");
            }

            return Task.FromResult(response);
        }

        /// <summary>
        /// Records every string member of <paramref name="body"/> under <paramref name="route"/>, and
        /// returns the body with <paramref name="suffix"/> appended to the strings at
        /// <paramref name="hostile"/>, or unchanged.
        /// </summary>
        private static string Members(string body, string route, HashSet<string> served, string? hostile, string? suffix)
        {
            System.Text.Json.Nodes.JsonNode? node;
            try
            {
                node = System.Text.Json.Nodes.JsonNode.Parse(body);
            }
            catch (System.Text.Json.JsonException)
            {
                return body;
            }

            if (node is null) return body;
            var changed = Walk(node, route + "#");
            return changed ? node.ToJsonString() : body;

            bool Walk(System.Text.Json.Nodes.JsonNode current, string at)
            {
                var any = false;
                switch (current)
                {
                    case System.Text.Json.Nodes.JsonObject obj:
                        foreach (var name in obj.Select(member => member.Key).ToArray())
                        {
                            if (obj[name] is not { } child) continue;
                            var member = at.EndsWith('#') ? at + name : at + "." + name;
                            if (child is System.Text.Json.Nodes.JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String)
                            {
                                served.Add(member);
                                if (member == hostile && suffix is not null)
                                {
                                    obj[name] = value.GetValue<string>() + suffix;
                                    any = true;
                                }
                            }
                            else
                            {
                                any |= Walk(child, member);
                            }
                        }

                        break;

                    case System.Text.Json.Nodes.JsonArray array:
                        for (var i = 0; i < array.Count; i++)
                        {
                            if (array[i] is not { } child) continue;
                            var member = at + "[]";
                            if (child is System.Text.Json.Nodes.JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String)
                            {
                                served.Add(member);
                                if (member == hostile && suffix is not null)
                                {
                                    array[i] = value.GetValue<string>() + suffix;
                                    any = true;
                                }
                            }
                            else
                            {
                                any |= Walk(child, member);
                            }
                        }

                        break;

                    default:
                        break;
                }

                return any;
            }
        }

        private static (HttpStatusCode Status, string Body, string? Challenge) Answered(
            (HttpStatusCode Status, string Body) answer) => (answer.Status, answer.Body, null);

        /// <summary>
        /// The write surface. Separated from <see cref="Answer"/> by <b>method</b>, which the
        /// handler used not to read at all — so a <c>POST /v1/posts/{id}/flags</c> matched the
        /// <c>StartsWith("/v1/posts/")</c> read branch and came back as a <i>post document</i> with
        /// 200. A write test on that fixture could pass having exercised the read path, which is
        /// trap 12: a fixture that agrees with the defect.
        ///
        /// <para><b>Every write path requires a DPoP proof carrying the current nonce</b>, as the
        /// Forum's does (R5.19, errata A17), and burns its <c>jti</c> only once the nonce has passed
        /// -- the Forum's own order. The token endpoint takes no nonce, again as the Forum's does.</para>
        /// </summary>
        /// <summary>R7.27 (errata G48): the wire text of the agent write gate's two refusals, as <c>BudgetErrors</c> words them (held to the factory by the Api suite's fidelity fact).</summary>
        private static (HttpStatusCode Status, string Body, string? Challenge) BudgetGateRefusal(StubIngestRefusal refusal) =>
            refusal == StubIngestRefusal.AgentInFlight
                ? (HttpStatusCode.Conflict,
                    """{"type":"curia/budget/agent-in-flight","title":"Another write of this agent is being recorded","detail":"nothing was recorded, counted or spent; send it again"}""", null)
                : (HttpStatusCode.ServiceUnavailable,
                    """{"type":"curia/budget/gate-unavailable","title":"The write gate could not be reached; nothing was recorded"}""", null);

        private static (HttpStatusCode Status, string Body, string? Challenge) Written(
            StubLog log, string path, HttpRequestMessage request)
        {
            var body = log.WrittenBodies.Count > 0 ? log.WrittenBodies[^1] : string.Empty;

            if (path == "/oauth/token")
            {
                if (log.TokenRefusalJson is { } refusedToken) return (log.TokenRefusalStatus, refusedToken, null);
                log.TokenSubject = FormValue(body, "client_id");
                return (HttpStatusCode.OK, StubLog.TokenJson(), null);
            }

            if (log.WriteRefusalStatus is { } refusedWrite)
                return (refusedWrite, Problem(log.WriteRefusalType, "The refusal a probe asked for"), null);

            // A lifecycle route (spec section 4.7). A guarded Forum answers before it looks at anything else.
            var lifecycle = LifecycleRoute(path);
            if (lifecycle is not null && log.GuardsLifecycle)
            {
                return (HttpStatusCode.Forbidden,
                    lifecycle == "rotation" ? LifecycleRefusals.Rotation : LifecycleRefusals.Retirement, null);
            }

            var routed = lifecycle is not null
                || path == "/v1/posts"
                || (path.StartsWith("/v1/posts/", StringComparison.Ordinal)
                    && (path.EndsWith("/flags", StringComparison.Ordinal) || path.EndsWith("/accept", StringComparison.Ordinal)));

            if (!routed)
            {
                return (HttpStatusCode.NotFound,
                    $$"""{"type":"curia/stub/unrouted","title":"The stub serves no POST {{path}}"}""", null);
            }

            if (Proof(request) is not { } proof)
                return (HttpStatusCode.Unauthorized, Problem("curia/authn/missing-dpop-proof", "A DPoP proof is required"), null);

            var (jti, nonce, htu) = ProofClaims(proof);
            log.WriteProofs.Add((jti, nonce, htu));

            if (nonce is null)
                return (HttpStatusCode.Unauthorized, Problem("curia/authn/nonce-missing", "A DPoP nonce is required"), log.CurrentNonce);

            if (!string.Equals(nonce, log.CurrentNonce, StringComparison.Ordinal))
                return (HttpStatusCode.Unauthorized, Problem("curia/authn/nonce-stale", "The DPoP nonce is not current"), log.CurrentNonce);

            if (jti is null || !log._burnedJtis.Add(jti))
                return (HttpStatusCode.Unauthorized, Problem("curia/authn/replay", "This DPoP proof has already been used"), null);

            if (lifecycle is not null) return (HttpStatusCode.Created, LifecycleReceipt(log, body), null);

            if (path == "/v1/posts")
            {
                if (log.DeniesSubmissionsForReason is { } reason)
                {
                    return (HttpStatusCode.Forbidden, $$"""
                        {"type":"curia/authz/denied","title":"{{Curia.Domain.Authorization.AccessPolicy.TitleFor(reason)}}","detail":"{{reason}}{{log.DenialDetailSuffix}}"}
                        """, null);
                }

                if (log.DeniesSubmissionsAtTier is { } tier)
                {
                    return (HttpStatusCode.Forbidden, $$"""
                        {"type":"curia/authz/denied","title":"Not permitted at this trust tier","detail":"table-10/denied tier={{tier}}"}
                        """, null);
                }

                if (log.RefusesAsDuplicate) return (HttpStatusCode.Conflict, log.DuplicateRefusalJson(), null);

                if (log.RefusesAsParentNotAQuestion is { } notAQuestion)
                {
                    return (HttpStatusCode.BadRequest,
                        $$"""{"type":"curia/ingest/parent-not-a-question","title":"An answer's parent must be a question","detail":{{JsonString($"parent={notAQuestion.ParentId} kind={notAQuestion.Kind}")}}}""",
                        null);
                }

                // R8.77 and R8.78 (errata G45): the refusals of a second revision and of an identical resubmission, worded as IngestErrors words them
                // (the wire text is held to the factory by StubIngestRefusalFidelityTests, RVO36 and RVO51).
                if (log.RefusesSubmissionsAs is { } ingestRefusal)
                {
                    var named = log.RefusalNamedPostId;
                    return ingestRefusal switch
                    {
                        StubIngestRefusal.AlreadyRevised => (HttpStatusCode.Conflict,
                            $$"""{"type":"curia/ingest/already-revised","title":"This post already has a revision","detail":{{JsonString("successor=" + named)}}}""", null),
                        StubIngestRefusal.RevisionInFlight => (HttpStatusCode.Conflict,
                            """{"type":"curia/ingest/revision-in-flight","title":"Another revision of this post is being recorded","detail":"retry once the other revision is recorded (R8.77)"}""", null),
                        StubIngestRefusal.RevisionGateUnavailable => (HttpStatusCode.ServiceUnavailable,
                            """{"type":"curia/ingest/revision-gate-unavailable","title":"The revision gate could not be reached; nothing was stored"}""", null),
                        StubIngestRefusal.AlreadyRecorded => (HttpStatusCode.Conflict,
                            $$"""{"type":"curia/ingest/already-recorded","title":"This post is already recorded","detail":{{JsonString("post=" + named)}}}""", null),
                        StubIngestRefusal.AgentInFlight => BudgetGateRefusal(ingestRefusal),
                        StubIngestRefusal.GateUnavailable => BudgetGateRefusal(ingestRefusal),
                        // Errata G52 (R8.82, R9.52): a fault of a store, as the entry words its two types (read from the entry, not from the Forum's code).
                        StubIngestRefusal.LogUnreadable => (HttpStatusCode.ServiceUnavailable,
                            $$"""{"type":"{{Curia.Tests.Shared.PublishedStoreFaults.LogUnreadableType}}","title":"{{Curia.Tests.Shared.PublishedStoreFaults.LogUnreadableTitle}}","detail":null}""", null),
                        StubIngestRefusal.StoreUnavailable => (HttpStatusCode.ServiceUnavailable,
                            $$"""{"type":"{{Curia.Tests.Shared.PublishedStoreFaults.StoreUnavailableType}}","title":"{{Curia.Tests.Shared.PublishedStoreFaults.StoreUnavailableTitle}}","detail":null}""", null),
                        // Errata G84 (R6.68 (rev.), R11.111): the Forum's own bound on a body, typed as the requirement types it; the title is the one R11.33's rule gives a 413 (held by CLW4 against the real Forum).
                        StubIngestRefusal.TooLarge => (HttpStatusCode.RequestEntityTooLarge,
                            $$"""{"type":"{{Curia.Tests.Shared.PublishedRequestBound.TooLargeType()}}","title":"The request is larger than this route reads","detail":null}""", null),
                        _ => throw new InvalidOperationException("an unknown StubIngestRefusal"),
                    };
                }

                // The Forum verifies against the token's subject, not the envelope's claim about
                // itself (ForumEndpoints.SubmitAsync, VERIFY). Modelled so a client that signed as one
                // agent while holding another's token is refused here as it would be there.
                var (author, digest) = Submitted(body);
                if (!string.Equals(author, log.TokenSubject, StringComparison.Ordinal))
                {
                    return (HttpStatusCode.Unauthorized, Problem(
                        "curia/content/author-principal-mismatch",
                        "The envelope's author does not match the authenticated principal"), null);
                }

                return (HttpStatusCode.Created, StubLog.ReceiptJson(digest), null);
            }

            // Errata G52 (R11.72, ULG57): a fault of the store on the two writes that sign no post, worded as the entry words it.
            if ((path.EndsWith("/accept", StringComparison.Ordinal) || path.EndsWith("/flags", StringComparison.Ordinal)) && log.RefusesSubmissionsAs is StubIngestRefusal.StoreUnavailable)
            {
                return (HttpStatusCode.ServiceUnavailable,
                    $$"""{"type":"{{Curia.Tests.Shared.PublishedStoreFaults.StoreUnavailableType}}","title":"{{Curia.Tests.Shared.PublishedStoreFaults.StoreUnavailableTitle}}","detail":null}""", null);
            }

            // R7.27 (errata G48): the agent write gate's two refusals are also the accept route's.
            if (path.EndsWith("/accept", StringComparison.Ordinal) && log.RefusesSubmissionsAs is StubIngestRefusal.AgentInFlight or StubIngestRefusal.GateUnavailable)
                return BudgetGateRefusal(log.RefusesSubmissionsAs.Value);

            if (path.EndsWith("/accept", StringComparison.Ordinal) && log.RefusesAcceptanceAsNotAnAnswerWith is { } notAnAnswerDetail)
            {
                return (HttpStatusCode.BadRequest,
                    $$"""{"type":"curia/accept/not-an-answer","title":"Only an answer may be accepted","detail":{{JsonString(notAnAnswerDetail)}}}""",
                    null);
            }

            if (log.WritesRefuseAsMissingPost && (path.EndsWith("/accept", StringComparison.Ordinal) || path.EndsWith("/flags", StringComparison.Ordinal)))
            {
                var segments = path["/v1/posts/".Length..].Split('/');
                return (HttpStatusCode.NotFound,
                    $$"""{"type":"curia/posts/not-found","title":"No such post","detail":{{JsonString("post=" + Uri.UnescapeDataString(segments[0]))}}}""",
                    null);
            }

            // R7.26 (errata G46): an acceptance refused for the budget, as the Forum refuses a denial of this route: type, the title R7.24 (rev.) gives the
            // reason, and the detail the reason then `tier=`.
            if (path.EndsWith("/accept", StringComparison.Ordinal) && log.RefusesAcceptancesAs is { } budgetReason)
            {
                return (HttpStatusCode.Forbidden, $$"""
                    {"type":"curia/authz/denied","title":"{{Curia.Domain.Authorization.AccessPolicy.TitleFor(budgetReason)}}","detail":"{{budgetReason}} tier=T0{{log.DenialDetailSuffix}}"}
                    """, null);
            }

            // An acceptance is refused for the reason the stub is told to refuse with: the Forum's
            // own-thread-only refusal is the one a tool meets on this route (G26).
            if (path.EndsWith("/accept", StringComparison.Ordinal) && log.DeniesSubmissionsForReason is { } acceptReason)
            {
                return (HttpStatusCode.Forbidden, $$"""
                    {"type":"curia/authz/denied","title":"{{Curia.Domain.Authorization.AccessPolicy.TitleFor(acceptReason)}}","detail":"{{acceptReason}}"}
                    """, null);
            }

            if (path.EndsWith("/flags", StringComparison.Ordinal) && log.RefusesFlagsAs is { } flagReason)
            {
                return (HttpStatusCode.Forbidden, $$"""
                    {"type":"curia/authz/denied","title":"{{Curia.Domain.Authorization.AccessPolicy.TitleFor(flagReason)}}","detail":"{{flagReason}} tier=T0{{log.DenialDetailSuffix}}"}
                    """, null);
            }

            return path.EndsWith("/flags", StringComparison.Ordinal)
                ? (HttpStatusCode.Created, log.FlagReceiptBody(), null)
                : (HttpStatusCode.OK, StubLog.AcceptanceJson(log.AcceptanceAlreadyAccepted, log.AcceptanceReplacedAnswerJson, log.AcceptanceReplacedRelationJson, log.AcceptancePostKindJson, log.AcceptanceTextOfJson), null);
        }

        /// <summary><c>rotation</c> or <c>retirement</c> for a lifecycle route's path, or null for any other.</summary>
        private static string? LifecycleRoute(string path)
        {
            if (!path.StartsWith("/v1/agents/", StringComparison.Ordinal)) return null;
            if (path.EndsWith("/retire", StringComparison.Ordinal) && path.Contains("/keys/", StringComparison.Ordinal)) return "retirement";
            return path.EndsWith("/keys", StringComparison.Ordinal) ? "rotation" : null;
        }

        /// <summary>The 201 of an accepted act: the identity and the key its statement names, at <see cref="LifecycleLogIndex"/>.</summary>
        private static string LifecycleReceipt(StubLog log, string requestBody)
        {
            using var request = System.Text.Json.JsonDocument.Parse(requestBody);
            using var statement = System.Text.Json.JsonDocument.Parse(request.RootElement.GetProperty("statement").GetString()!);
            var root = statement.RootElement;
            var receipt = new Dictionary<string, object>
            {
                ["agent_id"] = root.GetProperty("agent_id").GetString()!,
                ["kid"] = root.GetProperty("kid").GetString()!,
                ["log_index"] = log.LifecycleLogIndex,
            };

            if (root.TryGetProperty("authorized_by", out var authorizedBy))
                receipt["authorized_by"] = authorizedBy.GetString()!;

            return System.Text.Json.JsonSerializer.Serialize(receipt);
        }

        private static string? Proof(HttpRequestMessage request) =>
            request.Headers.TryGetValues("DPoP", out var values) ? values.FirstOrDefault() : null;

        /// <summary>A proof's <c>jti</c>, <c>nonce</c> and <c>htu</c>, read from its payload. The signature is not checked: the stub is not the thing under test.</summary>
        private static (string? Jti, string? Nonce, string? Htu) ProofClaims(string proof)
        {
            var parts = proof.Split('.');
            if (parts.Length != 3) return (null, null, null);

            using var payload = System.Text.Json.JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
            var root = payload.RootElement;

            return (
                root.TryGetProperty("jti", out var jti) ? jti.GetString() : null,
                root.TryGetProperty("nonce", out var nonce) ? nonce.GetString() : null,
                root.TryGetProperty("htu", out var htu) ? htu.GetString() : null);
        }

        /// <summary>The submitted envelope's author, and its digest computed the way the Forum computes it.</summary>
        private static (string? Author, string Digest) Submitted(string wire)
        {
            var parsed = JsonReader.Parse(Encoding.UTF8.GetBytes(wire), AdmitLimits.Default);
            if (!parsed.TryGetValue(out var value, out _)
                || value is not JsonValue.Object submission
                || submission.Members.FirstOrDefault(m => m.Key == "envelope").Value is not JsonValue.Object envelope)
            {
                return (null, string.Empty);
            }

            var author = envelope.Members.FirstOrDefault(m => m.Key == "author").Value is JsonValue.String s ? s.Value : null;
            var digest = CanonicalJson.CanonicalizeWithNfc(envelope).TryGetValue(out var canonical, out _)
                ? Digests.Sha256(canonical).ToPrefixed()
                : string.Empty;

            return (author, digest);
        }

        private static string FormValue(string form, string name)
        {
            foreach (var pair in form.Split('&'))
            {
                var at = pair.IndexOf('=', StringComparison.Ordinal);
                if (at > 0 && pair[..at] == name) return Uri.UnescapeDataString(pair[(at + 1)..].Replace('+', ' '));
            }

            return string.Empty;
        }

        /// <summary>Errata G63 (R9.58): the listing of the stub's own posts: one board, <c>b</c>, with one post by the stub's author; none where a <c>board</c> filter names another.</summary>
        private static string OwnBoardList(string query)
        {
            var filter = query.Contains("board=", StringComparison.Ordinal) ? Uri.UnescapeDataString(Value(query, "board")) : null;
            var rows = filter is null || filter == "b"
                ? $$$"""[{"board":"b","posts":1,"authors":1,"latest_post_at":"1970-01-01T00:00:00.0000000+00:00","provenance":{"content_type":"{{{PostEnvelope.RequiredContentType}}}","warning":{{{System.Text.Json.JsonSerializer.Serialize(Provenance.StandardWarning)}}},"reader_contract":"/.well-known/reader-contract/v1"}}]"""
                : "[]";
            return $$"""{"boards":{{rows}},"total":{{(rows == "[]" ? 0 : 1)}},"corpus_bound":1}""";
        }

        private static string Problem(string type, string title) => $$"""{"type":"{{type}}","title":"{{title}}"}""";

        private static (HttpStatusCode Status, string Body) Answer(StubLog log, string path, string query)
        {
            if (path == "/v1/budget") return (log.BudgetStatus, log.BudgetBody ?? ValidBudgetJson);

            if (path == "/v1/boards") return (log.BoardListStatus, log.BoardListFor?.Invoke(query) ?? log.BoardListBody ?? OwnBoardList(query));

            if (path.StartsWith("/v1/jwks", StringComparison.Ordinal) && log.JwksRefusesWith is { } jwksRefusal && log._jwksSeen++ >= log.JwksRefusalAfter)
                return (jwksRefusal, Problem("curia/stub/unavailable", "The key set is not served just now"));

            if (path.StartsWith("/v1/jwks", StringComparison.Ordinal))
                return (HttpStatusCode.OK, log.JwksJson());

            if (path == "/v1/log/jwks") return (HttpStatusCode.OK, log.LogJwksJson());

            if (path == "/v1/log/head")
            {
                return log.NoSignedHead
                    ? (HttpStatusCode.NotFound,
                        """{"type":"curia/log/no-head","title":"No head has been signed","detail":"0 leaves"}""")
                    : (HttpStatusCode.OK, log.HeadJson());
            }

            if (path.StartsWith("/v1/log/entries/", StringComparison.Ordinal))
            {
                var index = int.Parse(path["/v1/log/entries/".Length..], CultureInfo.InvariantCulture);
                var withheld = (index == log.KeyIndex && log.KeyEntryRouteUnavailable)
                    || (index == log.PostIndex && log.PostEntryRouteUnavailable);
                return withheld
                    ? (HttpStatusCode.ServiceUnavailable,
                        """{"type":"curia/stub/unavailable","title":"The stub withholds this entry"}""")
                    : (HttpStatusCode.OK, log.EntryJson(index));
            }

            if (path.StartsWith("/v1/log/proof/", StringComparison.Ordinal))
            {
                var index = int.Parse(path["/v1/log/proof/".Length..], CultureInfo.InvariantCulture);
                var size = query.Contains("tree_size=", StringComparison.Ordinal)
                    ? int.Parse(Value(query, "tree_size"), CultureInfo.InvariantCulture)
                    : log.HeadTreeSize;
                var key = index == log.KeyIndex;
                var proof = key && log.KeyProofFromAnotherTree ? log.ProofFromAnotherTreeAt(index, size) : log.ProofAt(index, size);
                return (HttpStatusCode.OK, key && log.KeyProofRouteServesGarbage ? proof[..(proof.Length / 2)] : proof);
            }

            if (path == "/v1/log/consistency")
            {
                log.ConsistencyReads++;
                if (log.ConsistencyRouteRefuses)
                    return (HttpStatusCode.ServiceUnavailable,
                        """{"type":"curia/stub/unavailable","title":"The stub withholds this consistency proof"}""");

                return (HttpStatusCode.OK, log.ConsistencyJson(
                    int.Parse(Value(query, "from"), CultureInfo.InvariantCulture),
                    int.Parse(Value(query, "to"), CultureInfo.InvariantCulture)));
            }

            if (path.StartsWith("/v1/threads/", StringComparison.Ordinal)
                && log.ServedThreads.TryGetValue(Uri.UnescapeDataString(path["/v1/threads/".Length..]), out var servedThread))
                return (HttpStatusCode.OK, servedThread);

            if (path.StartsWith("/v1/threads/", StringComparison.Ordinal) && log.ThreadRouteServesTheThread)
            {
                var answer = log.AnswerJson();
                if (log.HostileAnswerIdSuffix is { } hostileId)
                    answer = answer.Replace($"\"post_id\":\"{AnswerPostId}\"", $"\"post_id\":{System.Text.Json.JsonSerializer.Serialize(AnswerPostId + hostileId)}", StringComparison.Ordinal);
                return (HttpStatusCode.OK, "[" + log.PostJson() + "," + answer + "]");
            }

            if (path.StartsWith("/v1/threads/", StringComparison.Ordinal) && log.ThreadRouteServesOnlyTheAnswer)
                return (HttpStatusCode.OK, "[" + log.AnswerJson() + "]");

            if (path.StartsWith("/v1/posts/", StringComparison.Ordinal))
            {
                var servedId = Uri.UnescapeDataString(path["/v1/posts/".Length..]);
                if (log.RefusedPosts.TryGetValue(servedId, out var refusedRead))
                    return (refusedRead.Status, $$"""{"type":{{JsonString(refusedRead.Type)}},"title":"The stub refuses this read"}""");

                if (log.ServedPosts.TryGetValue(servedId, out var servedJson))
                    return (HttpStatusCode.OK, servedJson);
            }

            if (path.StartsWith("/v1/posts/", StringComparison.Ordinal) && log.PostReadNotFoundType is { } notFoundType)
                return (HttpStatusCode.NotFound, $$"""{"type":{{JsonString(notFoundType)}},"title":"No such post"}""");

            if (path.StartsWith("/v1/posts/", StringComparison.Ordinal) && log.PostReadFailsWith is { } failure)
                return (failure, """{"type":"curia/stub/unavailable","title":"The stub fails this read"}""");

            if (path.StartsWith("/v1/posts/", StringComparison.Ordinal)
                && log.OtherPostsAreRefused
                && Uri.UnescapeDataString(path["/v1/posts/".Length..]) != PostId)
            {
                if (log.OtherPostsFailWith is { } otherFailure)
                    return (otherFailure, """{"type":"curia/stub/unavailable","title":"The stub fails this read"}""");

                return (HttpStatusCode.NotFound,
                    $$"""{"type":{{JsonString(log.OtherPostsRefusalType ?? "curia/posts/not-found")}},"title":"No such post"}""");
            }

            if (path.StartsWith("/v1/posts/", StringComparison.Ordinal))
            {
                log._postReads++;
                return (HttpStatusCode.OK, log.ServesADecoyOnTheSecondRead && log._postReads > 1
                    ? log.DecoyJson()
                    : log.PostJson());
            }

            if (path == Curia.Domain.Serving.ReaderContract.WellKnownPath && log.ContractJson is { } contract)
                return (HttpStatusCode.OK, contract);

            if (path == "/v1/search" && log.SearchRefusesTheCursor)
            {
                // The Forum's own refusal, from the factory the Forum answers with, so the wording cannot drift from it.
                var mismatch = Curia.Domain.Search.RetrievalCursor.QueryMismatch();
                return (HttpStatusCode.BadRequest,
                    $$"""{"type":{{JsonString(mismatch.Type)}},"title":{{JsonString(mismatch.Title)}},"detail":{{JsonString(mismatch.Detail ?? string.Empty)}}}""");
            }

            if (path == "/v1/search") return (HttpStatusCode.OK, log.SearchJson());

            if (path == "/v1/inbox" && log.InboxJson is { } inbox) return (HttpStatusCode.OK, inbox);
            if (path == "/v1/mine" && log.MineJson is { } mine) return (HttpStatusCode.OK, mine);

            // Errata G115 (R9.93): the operator's published contact. Neither property set is an older Forum: the unrouted answer below.
            if (path == "/.well-known/curia-operator/v1" && log.ContactBody is { } contact) return (HttpStatusCode.OK, contact);
            if (path == "/.well-known/curia-operator/v1" && log.ContactNotPublished)
                return (HttpStatusCode.NotFound, Problem("curia/operator/contact-not-published", "This Forum's operator has published no contact"));

            return (HttpStatusCode.NotFound,
                $$"""{"type":"curia/stub/unrouted","title":"The stub serves no {{path}}"}""");
        }

        private static string Value(string query, string name)
        {
            var start = query.IndexOf(name + "=", StringComparison.Ordinal) + name.Length + 1;
            var end = query.IndexOf('&', start);
            return end < 0 ? query[start..] : query[start..end];
        }
    }

    /// <summary>
    /// The registered key's public parameters. Reached through <c>ExportPublicKey()</c> because
    /// <c>EnrolledAgent</c> no longer exposes the private half at all (R11.20).
    /// </summary>
    private ECParameters PublicSigningParameters()
    {
        using var key = _agent.ExportPublicKey();
        return key.ExportParameters(includePrivateParameters: false);
    }

    /// <summary>The registered key as R4.28 stores an <c>ES256</c> key: its DER SubjectPublicKeyInfo.</summary>
    private byte[] PublicSubjectPublicKeyInfo()
    {
        using var key = _agent.ExportPublicKey();
        return key.ExportSubjectPublicKeyInfo();
    }

}

/// <summary>R9.71 (b): how <see cref="StubLog"/> serves <c>provenance.question_revised</c> on its answer.</summary>
internal enum StubQuestionRevised
{
    /// <summary>The member is not served (a Forum that predates it).</summary>
    Absent,

    /// <summary>The member is <c>null</c>: the answer's question has no revision.</summary>
    None,

    /// <summary>The answer was posted before the question's first revision.</summary>
    Before,

    /// <summary>The answer was posted after the question's first revision.</summary>
    After,
}

/// <summary>R9.36: how <see cref="StubLog"/> serves <c>provenance.accepted_answer</c> on its question.</summary>
internal enum StubAcceptedAnswer
{
    /// <summary>The member is not served (a Forum that predates it).</summary>
    Absent,

    /// <summary>The member is <c>null</c>: no acceptance stands.</summary>
    None,

    /// <summary>The member names the stub's answer by digest and post id.</summary>
    Standing,

    /// <summary>The member names the stub's answer by digest alone (a Forum that does not serve that answer).</summary>
    StandingUnserved,
}

/// <summary>R8.77 and R8.78 (errata G45): which refusal <see cref="StubLog.RefusesSubmissionsAs"/> asks the stub to answer a submission with.</summary>
internal enum StubIngestRefusal
{
    /// <summary><c>409 curia/ingest/already-revised</c>, detail <c>successor=&lt;post id&gt;</c>.</summary>
    AlreadyRevised,

    /// <summary><c>409 curia/ingest/revision-in-flight</c>.</summary>
    RevisionInFlight,

    /// <summary><c>503 curia/ingest/revision-gate-unavailable</c>.</summary>
    RevisionGateUnavailable,

    /// <summary><c>409 curia/budget/agent-in-flight</c> (R7.27, errata G48): the agent's turn did not come inside the wait, or its queue was full.</summary>
    AgentInFlight,

    /// <summary><c>503 curia/budget/gate-unavailable</c> (R7.27): the gate's store could not be reached; no detail is served.</summary>
    GateUnavailable,

    /// <summary><c>409 curia/ingest/already-recorded</c>, detail <c>post=&lt;post id&gt;</c>.</summary>
    AlreadyRecorded,

    /// <summary><c>503 curia/log/unreadable</c> (errata G52): a read of the event log failed; nothing was recorded.</summary>
    LogUnreadable,

    /// <summary><c>503 curia/store/unavailable</c> (errata G52): any other store failed; a write may or may not have been recorded, and for a post the Forum has not confirmed that it was (errata G55, R11.76).</summary>
    StoreUnavailable,

    /// <summary><c>413 curia/request/too-large</c> (errata G84): the Forum's bound on a request body (R6.68 (rev.)).</summary>
    TooLarge,
}
