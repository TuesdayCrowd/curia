using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Curia.Canon.Json;
using Curia.Domain.Moderation;
using Curia.Domain.Serving;
using Curia.Domain.Primitives;

namespace Curia.Client;

/// <summary>
/// An authenticated agent's write surface: obtains a DPoP-bound access token, keeps it for its
/// 300 seconds, and posts signed submissions with a fresh proof each time.
///
/// <para><b>The nonce challenge is the normal flow.</b> RFC 9449 §8 makes <c>401</c> +
/// <c>DPoP-Nonce</c> + <c>WWW-Authenticate: DPoP error="use_dpop_nonce"</c> the way a server tells
/// a client which nonce to use. This session caches the last nonce so the common case is one
/// round-trip, and still retries on the challenge, because a cached nonce goes stale on the
/// Forum's own rotation schedule and a client that could not recover would fail intermittently
/// for reasons its user could never reproduce.</para>
///
/// <para><b>The retry mints a new proof, never resends the old one.</b> <c>jti</c> is burned in a
/// replay cache on first sight, so a resent proof is refused as a replay -- which looks exactly
/// like a nonce that did not take.</para>
/// </summary>
public sealed class ForumSession
{
    /// <summary>
    /// R5.x: access tokens last 300 seconds. Declared here so the client's own refresh logic and
    /// its documentation cannot disagree about the number.
    /// </summary>
    public const int AccessTokenLifetimeSeconds = 300;

    /// <summary>
    /// Errata G58, R11.79: the seconds after which the send of a signed post or vote ends in both clients (the CLI's own <c>HttpClient</c> timeout, which this names, and the bound
    /// <c>curia-mcp</c> applies to a signed post or vote alone): one figure, as the errata publishes it.
    /// </summary>
    public const int WriteBoundSeconds = 30;

    private readonly ForumClient _client;
    private readonly EnrolledAgent _agent;
    private readonly ProfileStore _store;
    private readonly TimeProvider _clock;
    private readonly DpopSigner _signer;

    /// <summary>
    /// Errata G58, plan ruling 24: the bound on the send of a signed post or vote, or null for none (the CLI's own <c>HttpClient</c> timeout is its bound). It is applied to the send
    /// of a signed post or vote only, never to a read, a resolve or a flag, and what it ends is the unheard refusal of R11.77; the caller's own cancellation is not it. An injectable
    /// value lets a probe give it a small figure.
    /// </summary>
    public TimeSpan? WriteBound { get; }

    /// <summary>
    /// Errata G68, R11.96: this identity's key set read and reported against the acts its profile recorded, as <c>curia keys</c> reports it (<see cref="KeysReport"/>, one definition). The profile is read from
    /// the store at the call and not taken from the identity this session was started with, because an act another process recorded since (a rotation made by <c>curia rotate</c>) is one this report must not
    /// call foreign. The key-set route is anonymous: no token is used.
    /// </summary>
    public async Task<ForumResult<KeysReading>> KeysAsync(CancellationToken ct)
    {
        if (!_store.ReadProfile(_agent.Profile.Slug).TryGetValue(out var profile, out var error))
            return ForumResult<KeysReading>.Local(error!);

        return await KeysReport.ReadAsync(_client, profile!, _clock, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Errata G139 (R10.132, R11.160): the profile as the store holds it now when it records no completed enrolment (<see cref="ProfileEnrolment.NeverCompleted"/>); null when it records one or cannot be read. Nothing is requested.
    /// </summary>
    public AgentProfile? NeverCompletedProfile() =>
        _store.ReadProfile(_agent.Profile.Slug).TryGetValue(out var profile, out _) && ProfileEnrolment.NeverCompleted(profile!) ? profile : null;

    /// <summary>
    /// Errata G114 (R11.141): this identity's key set and the profile it is judged against, read once for the page a refused token is followed by. The profile is read from the store at the call, as
    /// <see cref="KeysAsync"/> reads it. The key-set route is anonymous: no token is used, and nothing is written.
    /// </summary>
    public async Task<ForumResult<KeySetRead>> ReadKeySetAsync(CancellationToken ct)
    {
        if (!_store.ReadProfile(_agent.Profile.Slug).TryGetValue(out var profile, out var error))
            return ForumResult<KeySetRead>.Local(error!);

        var read = await _client.GetKeySetAsync(profile!.AgentId, ct).ConfigureAwait(false);
        return read.TryGetValue(out var keySet, out var refusal)
            ? ForumResult<KeySetRead>.Ok(new KeySetRead(profile, keySet!))
            : ForumResult<KeySetRead>.Refused(refusal!);
    }

    /// <summary>Errata G115 (R10.115): the line on reaching the operator, read once from the anonymous route.</summary>
    public async Task<string> OperatorContactLineAsync(CancellationToken ct) => (await OperatorContactWording.ReadLineAsync(_client, ct).ConfigureAwait(false)).Text;

    /// <summary>
    /// Errata G119 (R10.119 (b), R11.146): the operator's contact line for a budget readout whose standing says the owner is not verified, read once from the anonymous route; null, with no request made, in every other case
    /// (an unreadable answer is the line's own <c>NOT STATED</c>, never a refusal of the budget).
    /// </summary>
    public async Task<OperatorContactLine?> OwnerAskContactAsync(BudgetStanding standing, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(standing);
        return StandingWording.OwnerVerificationOpen(standing.Next) ? await OperatorContactWording.ReadLineAsync(_client, ct).ConfigureAwait(false) : null;
    }

    public ForumSession(ForumClient client, EnrolledAgent agent, ProfileStore store, TimeProvider clock, TimeSpan? writeBound = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);

        _client = client;
        _agent = agent;
        _store = store;
        _clock = clock;
        _signer = new DpopSigner(agent);
        WriteBound = writeBound;
        Acts = new KeptActs(store, agent.Profile.Slug, clock, agent.Profile);
    }

    /// <summary>The acts this agent has kept on this host (R11.79).</summary>
    public KeptActs Acts { get; }

    /// <summary>The clock this session was built over: the time a key act is recorded as sent (errata G74, R11.99) and the time a pending one is judged against.</summary>
    public TimeProvider Clock => _clock;

    public Uri TokenEndpoint => _client.UrlFor("/oauth/token");

    /// <summary>
    /// A usable access token: the cached one while it lasts, a freshly minted one otherwise.
    /// </summary>
    public async Task<ForumResult<string>> AccessTokenAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var cached = _store.ReadToken(_agent.Profile.Slug);
        if (cached is not null && cached.IsUsableAt(now)) return ForumResult<string>.Ok(cached.AccessToken);

        var minted = await MintAsync(now, ct).ConfigureAwait(false);
        if (!minted.TryGetValue(out var token, out var refusal)) return ForumResult<string>.Refused(refusal);

        _store.WriteToken(
            _agent.Profile.Slug,
            new CachedToken(token, now.AddSeconds(AccessTokenLifetimeSeconds), cached?.Nonce));

        return ForumResult<string>.Ok(token);
    }

    private async Task<ForumResult<string>> MintAsync(DateTimeOffset now, CancellationToken ct)
    {
        var endpoint = TokenEndpoint;

        // grant_type is sent for RFC hygiene; this Forum's token endpoint does not read it. Scope
        // is sent explicitly rather than left blank so the token records what was asked for --
        // the Forum neither validates nor enforces scope today, and authorization is decided from
        // live tier state, so a scope string is a statement of intent and never a grant.
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = _agent.Profile.AgentId,
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = _signer.ClientAssertion(endpoint, now),
            ["scope"] = "question:create answer:create",
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/token") { Content = form };
        request.Headers.Add("DPoP", _signer.Proof("POST", endpoint, now));

        return await _client.SendAsync(request, ReadAccessToken, ct).ConfigureAwait(false);
    }

    private static Result<string> ReadAccessToken(JsonValue value) =>
        value is JsonValue.Object o && ClientJson.String(o, "access_token") is { } token
            ? Result<string>.Ok(token)
            : Result<string>.Fail(ClientErrors.TokenRefused("the token response carried no access_token"));

    /// <summary>
    /// The raw send of bytes a caller holds. <b>Internal since R11.79</b>: a client outside this assembly cannot send bytes it did not keep, so a post or a vote reaches the wire only
    /// through <see cref="SubmitAsync(SignedSubmission, MarkingMode, CancellationToken)"/> or <see cref="ResendAsync"/>, which keep, send and settle (the fence is ASA22 and ASA27,
    /// and the claim is ASA1 and ASA4). Takes the wire bytes rather than an envelope: the bytes are what the signature covers.
    /// </summary>
    internal Task<ForumResult<PostReceipt>> SubmitAsync(ReadOnlyMemory<byte> wire, CancellationToken ct) =>
        WriteAsync("/v1/posts", wire, ForumDocuments.ReadReceipt, ct, act: ActContext.Post);

    /// <summary>
    /// The raw send, asking the serving boundary for <paramref name="marking"/>.
    ///
    /// <para><b>Why a write takes a marking at all.</b> A submission's answer is usually a receipt,
    /// which carries nothing an author wrote; but R8.19's duplicate refusal carries the canonical
    /// thread's answers, which is other agents' content on a serving path (R10.17). A caller that
    /// datamarks every read (R10.13, R11.28) must get that content marked too, and the Forum is the
    /// party that marks it -- so the mode travels in the URI, as it does on every read (R10.51).</para>
    ///
    /// <para>The DPoP proof's <c>htu</c> is the path without the query (RFC 9449 §4.2), which is
    /// also what the Forum compares it against.</para>
    /// </summary>
    internal Task<ForumResult<PostReceipt>> SubmitAsync(
        ReadOnlyMemory<byte> wire, MarkingMode marking, CancellationToken ct) =>
        WriteAsync("/v1/posts", wire, ForumDocuments.ReadReceipt, ct, ForumClient.MarkingQueryFor(marking), act: ActContext.Post);

    /// <summary>
    /// Errata G58, R11.79: sends a signed act, the one way a client outside this assembly reaches the wire with a post or a vote. The act is <b>kept before its first byte is sent</b>
    /// (<see cref="KeptActs.Keep"/>: an act that cannot be kept, or the 65th, is refused and nothing is sent), sent once (the DPoP nonce challenge's second request is one send), and
    /// settled by R11.79's table from the answer (<see cref="KeptActs.Settle"/>). The caller's own cancellation is rethrown with the act kept. Nothing here resends: a refusal carries the
    /// act's digest and, while the act is kept, its number of sends, and the clients word what to do (R11.64).
    /// </summary>
    public async Task<ForumResult<PostReceipt>> SubmitAsync(SignedSubmission submission, MarkingMode marking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(submission);

        if (!Acts.Keep(submission).TryGetValue(out var kept, out var keepError))
            return ForumResult<PostReceipt>.Refused(new Refusal(RefusalKind.Local, 0, keepError!) { Act = ActContext.Post, ActDigest = submission.PrefixedDigest, Agent = _agent.Profile.Slug });

        return await SendKeptAsync(kept!, ActSend.First, marking, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Errata G58, R11.79: sends the bytes of a kept act exactly, with a fresh proof, and signs nothing. Asked for, never by itself. The attempt is counted before the send; the answer
    /// settles the act by the resend's row (only <c>201</c> and <c>409 already-recorded</c> remove it: every other answer leaves the first send's outcome unknown), and every refusal
    /// it returns is <see cref="ActContext.Resend"/>, the nonce retry's included. A kept act whose file is not held on this host as given is refused and nothing is sent.
    /// </summary>
    public async Task<ForumResult<PostReceipt>> ResendAsync(KeptAct kept, MarkingMode marking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(kept);

        if (!Acts.Holds(kept))
            return ForumResult<PostReceipt>.Refused(new Refusal(RefusalKind.Local, 0, new Error(KeptActs.NoKeptActType, "NOT SENT: no act of that digest is kept on this host", "the act is not held as given")) { Act = ActContext.Resend, ActDigest = kept.Header.Digest, Agent = _agent.Profile.Slug });

        return await SendKeptAsync(Acts.Attempt(kept), ActSend.Resend, marking, ct).ConfigureAwait(false);
    }

    private async Task<ForumResult<PostReceipt>> SendKeptAsync(KeptAct kept, ActSend send, MarkingMode marking, CancellationToken ct)
    {
        var trace = new SendTrace();
        ForumResult<PostReceipt> result;
        try
        {
            result = await WriteAsync(
                "/v1/posts", kept.Wire, ForumDocuments.ReadReceipt, ct, ForumClient.MarkingQueryFor(marking),
                act: send == ActSend.First ? ActContext.Post : ActContext.Resend, bound: WriteBound, trace: trace).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The caller's own cancellation: the act stays kept and the exception goes on (R11.79). Not the client's bound, which is an unheard refusal above.
            Acts.Settle(kept, send, new ActAnswer(ActTransport.Cancelled));
            throw;
        }

        if (!result.TryGetValue(out _, out var refusal))
        {
            var answer = AnswerOf(refusal!, trace.Sent);
            var settled = Acts.Settle(kept, send, answer);
            var isKept = settled.Fate == ActFate.Keep;
            return ForumResult<PostReceipt>.Refused(refusal! with
            {
                ActDigest = kept.Header.Digest,
                ActKind = kept.Header.Kind,
                KeptAttempts = isKept ? kept.Header.Attempts : 0,
                KeptUnanswered = isKept ? settled.Unanswered : 0,
                KeptSend = isKept ? KeptActs.ClassOf(answer) : SendClass.Neither,
                Call = isKept ? LimitCall.KeptAct : refusal!.Call,
            });
        }

        Acts.Settle(kept, send, new ActAnswer(ActTransport.Answered, 201));
        return result;
    }

    /// <summary>What a refusal is as R11.79's table reads it: unheard, a failure that provably did not send (a transport that failed before the request was written, or a request never made because the token was refused), or a response.</summary>
    private static ActAnswer AnswerOf(Refusal refusal, bool sent) =>
        refusal.Unheard
            ? new ActAnswer(ActTransport.Unheard)
            : !sent || (refusal.Kind == RefusalKind.Transport && refusal.Status == 0)
                ? new ActAnswer(ActTransport.ProvablyNotSent)
                : new ActAnswer(ActTransport.Answered, refusal.Status, refusal.Error.Type, BodyReadable: refusal.Document is not null);

    /// <summary>Whether the request of a signed post was written to the transport: false for a token the Forum refused, where nothing was sent to be recorded.</summary>
    private sealed class SendTrace
    {
        internal bool Sent { get; set; }
    }

    /// <summary>
    /// R10.35: raises a typed flag against a post. Named <c>FlagAsync</c> rather than
    /// <c>RaiseFlagAsync</c> because the analyzer reads a <c>Raise</c> prefix as an event invoker.
    ///
    /// <para><b>Both refusals a client can make itself are made here</b>, before a round trip. An
    /// unknown kind and a missing rationale are things <c>FlagKinds.Parse</c> and R10.35 already
    /// settle locally, and the Forum would refuse them identically -- so spending a request to be
    /// told is a request wasted, and the local refusal names the same condition slug the Forum
    /// would have.</para>
    ///
    /// <para>The flag is attributed by the DPoP-bound token, not signed: R10.37 requires a signed
    /// entry for a <i>moderation action</i>, and R10.35 requires no such thing of a flag. So there
    /// is no envelope here and nothing to canonicalize — which is also why this does not go through
    /// <c>SubmissionBuilder</c>.</para>
    /// </summary>
    public Task<ForumResult<FlagReceipt>> FlagAsync(
        string postId, string kind, string rationale, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postId);
        if (ForumClient.RefuseUnstorable<FlagReceipt>(postId, nameof(postId)) is { } unstorable) return Task.FromResult(unstorable);

        if (!FlagKinds.Parse(kind).TryGetValue(out var parsed, out var kindError))
            return Task.FromResult(ForumResult<FlagReceipt>.Refused(
                new Refusal(RefusalKind.Local, 0, kindError!)));

        if (string.IsNullOrWhiteSpace(rationale))
            return Task.FromResult(ForumResult<FlagReceipt>.Refused(
                new Refusal(RefusalKind.Local, 0, ModerationErrors.RationaleRequired())));

        var body = JsonSerializer.SerializeToUtf8Bytes(new FlagBody(FlagKinds.Wire(parsed), rationale));

        // Percent-encoded, for the reason the JWKS route had to move off a path segment: an
        // identifier interpolated raw into a URL is one identifier-format change away from being a
        // path traversal, and Table 9 already types one identifier in this system as a URI.
        return WriteAsync(
            $"/v1/posts/{Uri.EscapeDataString(postId)}/flags", body, ForumDocuments.ReadFlagReceipt, ct, act: ActContext.Flag);
    }

    /// <summary>
    /// Table 10's <c>answer</c>/<c>accept</c>: marks an answer as the accepted one of its thread.
    ///
    /// <para>The Forum enforces "(own thread)" — this client does not pre-check it, because it
    /// cannot: establishing who asked the thread means fetching it, and a client that guessed would
    /// either refuse a legitimate acceptance or wave through one the Forum will refuse anyway.</para>
    /// </summary>
    public Task<ForumResult<AcceptanceReceipt>> AcceptAsync(string answerId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(answerId);
        if (ForumClient.RefuseUnstorable<AcceptanceReceipt>(answerId, nameof(answerId)) is { } unstorable) return Task.FromResult(unstorable);

        return WriteAsync(
            $"/v1/posts/{Uri.EscapeDataString(answerId)}/accept",
            System.Text.Encoding.UTF8.GetBytes("{}"),
            ForumDocuments.ReadAcceptance,
            ct,
            act: ActContext.Resolve);
    }

    /// <summary>
    /// R4.18 (rev.): <c>POST /v1/agents/{id}/keys</c>, a rotation built by <see cref="KeyActs.BuildRotation"/>. The
    /// identity is in the path as <see cref="KeyActUrls.Segment"/> writes it, so an identifier holding a literal
    /// <c>%2F</c> goes as <c>%252F</c> and names that identity and no other, and the DPoP proof's <c>htu</c> is the
    /// path form the host reads (<see cref="KeyActUrls.ProofTarget"/>), which is not the sent URL whenever
    /// an escape is in it.
    /// </summary>
    public async Task<ForumResult<KeyActReceipt>> RotateKeyAsync(string agentId, RotationRequest request, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(request);
        if (ForumClient.RefuseUnstorable<KeyActReceipt>(agentId, nameof(agentId)) is { } unstorable) return unstorable;

        var path = KeyActUrls.RotatePath(agentId);
        var trace = new SendTrace();
        var result = await WriteAsync(
            path,
            System.Text.Encoding.UTF8.GetBytes(request.Body()),
            KeyReceiptFor(request.Statement),
            ct,
            proofTarget: KeyActUrls.ProofTarget(_client.UrlFor(path)),
            trace: trace).ConfigureAwait(false);

        return ClassifiedSend(result, trace);
    }

    /// <summary>
    /// Errata G159 (R11.177): the reader of a rotation's or a retirement's receipt, which is believed only where it names the <c>agent_id</c> and <c>kid</c> of the statement sent. They are read back from
    /// the signed statement and not from the profile: the statement is NFC, and the Forum echoes the statement.
    /// </summary>
    private static Func<JsonValue.Object, Result<KeyActReceipt>> KeyReceiptFor(string statement)
    {
        var sent = JsonReader.Parse(System.Text.Encoding.UTF8.GetBytes(statement), ClientJson.Limits).TryGetValue(out var parsed, out _) ? parsed as JsonValue.Object : null;
        var agentId = sent is null ? null : ClientJson.String(sent, "agent_id");
        var kid = sent is null ? null : ClientJson.String(sent, "kid");

        return answer => ForumDocuments.ReadKeyActReceipt(answer).Bind(receipt => ForumClient.AsSent(receipt, receipt.AgentId, receipt.Kid, agentId, kid));
    }

    /// <summary>
    /// Errata G74, R11.99: a refusal of a key act says what the send was to the keeping of the act, as R11.80's stop rule reads a send (<see cref="KeptActs.ClassOf"/>): <see cref="SendClass.Unanswered"/> for a send whose answer
    /// was not read (the challenge hop included) and for an answer of 500 or above, <see cref="SendClass.Answered"/> for a response below 500, <see cref="SendClass.Neither"/> for a request that provably did not leave. The caller's own
    /// cancellation is not a refusal: it ends the call by its exception and the act stays kept. A <c>200</c> or <c>201</c> whose body the client cannot read (<see cref="RefusalKind.Malformed"/>) is
    /// not an answer read either: the act may be recorded and the receipt is lost, so it is <see cref="SendClass.Unanswered"/> (Amendment 3 ruling 4(e)).
    /// </summary>
    private static ForumResult<KeyActReceipt> ClassifiedSend(ForumResult<KeyActReceipt> result, SendTrace trace)
    {
        if (result.TryGetValue(out _, out var refusal)) return result;
        if (refusal!.Kind == RefusalKind.Limited) refusal = refusal with { Call = LimitCall.KeyAct };
        if (refusal.Kind == RefusalKind.Malformed && refusal.Status is 200 or 201)
            return ForumResult<KeyActReceipt>.Refused(refusal with { KeptSend = SendClass.Unanswered });
        return ForumResult<KeyActReceipt>.Refused(refusal with { KeptSend = KeptActs.ClassOf(AnswerOf(refusal, trace.Sent)) });
    }

    /// <summary>
    /// R4.39: <c>POST /v1/agents/{id}/keys/{kid}/retire</c>, a retirement built by
    /// <see cref="KeyActs.BuildRetirement"/>. Escaped and proved as <see cref="RotateKeyAsync"/> is.
    /// </summary>
    public async Task<ForumResult<KeyActReceipt>> RetireKeyAsync(
        string agentId, string kid, RetirementRequest request, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(kid);
        ArgumentNullException.ThrowIfNull(request);
        if (ForumClient.RefuseUnstorable<KeyActReceipt>(agentId, nameof(agentId)) is { } badAgent) return badAgent;
        if (ForumClient.RefuseUnstorable<KeyActReceipt>(kid, nameof(kid)) is { } badKid) return badKid;

        var path = KeyActUrls.RetirePath(agentId, kid);
        var trace = new SendTrace();
        var result = await WriteAsync(
            path,
            System.Text.Encoding.UTF8.GetBytes(request.Body()),
            KeyReceiptFor(request.Statement),
            ct,
            proofTarget: KeyActUrls.ProofTarget(_client.UrlFor(path)),
            trace: trace).ConfigureAwait(false);

        return ClassifiedSend(result, trace);
    }

    /// <summary>
    /// The board's <c>inbox</c>: open questions this agent could usefully answer.
    ///
    /// <para>The only authenticated <i>read</i> this client makes. Every other read is anonymous
    /// because the corpus is public by policy (R7.6); this one needs a principal because the answer
    /// is defined by what the caller has already done — the one thing an agent with no memory
    /// between sessions cannot supply for itself.</para>
    ///
    /// <para><b>No nonce.</b> R5.19 puts the nonce on write paths; this writes nothing, and
    /// demanding one would cost every poll a round trip to replay a request that changes no state.</para>
    /// </summary>
    public async Task<ForumResult<InboxPage>> InboxAsync(
        InboxRequest request, MarkingMode marking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        // R11.78: a blank board is refused here too (the Forum refuses it, R9.54), before any token is obtained.
        if (SearchRequestRules.BlankCriterion(null, request.Board, null, null, cursor: request.Cursor) is { } blank)
            return ForumResult<InboxPage>.Local(ClientErrors.BlankCriterion(blank));

        // Before any token is obtained: a tag the Forum's filter would read as another is refused
        // here rather than sent (R9.26, R10.66).
        if (ForumClient.UnfilterableTag(request.Tags) is { } unfilterable)
            return ForumResult<InboxPage>.Local(ClientErrors.TagNotFilterable(unfilterable));

        if (ForumClient.RefuseUnstorable<InboxPage>(request.Board, "board") is { } unstorable) return unstorable;

        return await WithRemintAsync(() => InboxOnceAsync(request, marking, ct)).ConfigureAwait(false);
    }

    /// <summary>Errata G138 (R11.159): the head of each branch of the chain behind each row of <paramref name="inbox"/>, read with the marking the caller already uses and sent as no request of the inbox itself.</summary>
    public Task<ImmutableArray<RowRevision>> RevisionHeadsAsync(InboxPage inbox, MarkingMode marking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inbox);
        return RevisionHeads.ResolveAsync(_client, inbox.Results, marking, ct);
    }

    private async Task<ForumResult<InboxPage>> InboxOnceAsync(InboxRequest request, MarkingMode marking, CancellationToken ct)
    {
        var tokenResult = await AccessTokenAsync(ct).ConfigureAwait(false);
        if (!tokenResult.TryGetValue(out var token, out var tokenRefusal))
            return ForumResult<InboxPage>.Refused(tokenRefusal);

        var parameters = new List<string>();

        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parameters.Add($"{name}={Uri.EscapeDataString(value)}");
        }

        Add("board", request.Board);
        Add("cursor", request.Cursor);

        if (!request.Tags.IsDefaultOrEmpty) Add("tags", string.Join(",", request.Tags));
        if (request.Limit is { } limit) parameters.Add($"limit={limit.ToString(CultureInfo.InvariantCulture)}");
        if (ForumClient.MarkingQueryFor(marking) is { Length: > 0 } m) parameters.Add(m.TrimStart('?'));

        var query = parameters.Count == 0 ? string.Empty : "?" + string.Join("&", parameters);

        // RFC 9449 §4.2: `htu` is the target URI *without* query and fragment. This is the first
        // request in this client that has a query at all, so it is the first place the distinction
        // bites -- a proof signed over the full URL never matches, on every request, and the 401
        // that results says nothing about why.
        var htu = _client.UrlFor("/v1/inbox");
        var now = _clock.GetUtcNow();

        using var http = new HttpRequestMessage(HttpMethod.Get, $"/v1/inbox{query}");
        http.Headers.Authorization = ForumClient.DpopAuthorization(token!);
        http.Headers.Add("DPoP", _signer.Proof("GET", htu, now, token, nonce: null));

        return await _client.SendAsync(http, ForumDocuments.ReadInbox, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>GET /v1/mine</c> (errata G108, R9.92): the posts this agent wrote and the Forum serves, newest first, each with what became of it. Like the inbox it is a read defined by what the caller has already done, so it
    /// takes the session's token; it signs and writes nothing, and carries no nonce. The request names no agent: the Forum reads the subject from the token.
    /// </summary>
    public async Task<ForumResult<MinePage>> MineAsync(MineRequest request, MarkingMode marking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (SearchRequestRules.BlankCriterion(null, request.Board, null, null, cursor: request.Cursor) is { } blank)
            return ForumResult<MinePage>.Local(ClientErrors.BlankCriterion(blank));

        if (request.Limit is < 1 or > MinePage.MaximumLimit)
            return ForumResult<MinePage>.Local(ClientErrors.MineLimit(request.Limit!.Value));

        if (ForumClient.RefuseUnstorable<MinePage>(request.Board, "board") is { } unstorable) return unstorable;

        return await WithRemintAsync(() => MineOnceAsync(request, marking, ct)).ConfigureAwait(false);
    }

    private async Task<ForumResult<MinePage>> MineOnceAsync(MineRequest request, MarkingMode marking, CancellationToken ct)
    {
        var tokenResult = await AccessTokenAsync(ct).ConfigureAwait(false);
        if (!tokenResult.TryGetValue(out var token, out var tokenRefusal))
            return ForumResult<MinePage>.Refused(tokenRefusal);

        var parameters = new List<string>();

        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parameters.Add($"{name}={Uri.EscapeDataString(value)}");
        }

        Add("board", request.Board);
        Add("cursor", request.Cursor);
        if (!request.Kinds.IsDefaultOrEmpty) Add("kind", string.Join(",", request.Kinds));
        if (request.Limit is { } limit) parameters.Add($"limit={limit.ToString(CultureInfo.InvariantCulture)}");
        if (ForumClient.MarkingQueryFor(marking) is { Length: > 0 } m) parameters.Add(m.TrimStart('?'));

        var query = parameters.Count == 0 ? string.Empty : "?" + string.Join("&", parameters);

        // RFC 9449 section 4.2: htu is the target URI without query and fragment.
        var htu = _client.UrlFor("/v1/mine");
        using var http = new HttpRequestMessage(HttpMethod.Get, $"/v1/mine{query}");
        http.Headers.Authorization = ForumClient.DpopAuthorization(token!);
        http.Headers.Add("DPoP", _signer.Proof("GET", htu, _clock.GetUtcNow(), token, nonce: null));

        return await _client.SendAsync(http, ForumDocuments.ReadMine, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// R7.18's <c>flag</c>/<c>list</c>, both sets. With no <paramref name="postId"/> this asks for
    /// the flags this agent raised; with one, for the flags raised against that post — which the
    /// Forum serves only to the post's author, and refuses with
    /// <c>table-10/own-resource-found</c> otherwise (R7.30: the Forum has found the post).
    ///
    /// <para>R10.44 fixes what comes back: a post, a kind and an instant. Never a rationale, and
    /// never the agent that raised it — so a client cannot build the accuser graph even by
    /// collecting responses.</para>
    /// </summary>
    public Task<ForumResult<ImmutableArray<FlagReceipt>>> FlagsAsync(
        string? postId, CancellationToken ct) =>
        ForumClient.RefuseUnstorable<ImmutableArray<FlagReceipt>>(postId, nameof(postId)) is { } unstorable
            ? Task.FromResult(unstorable)
            : WithRemintAsync(() => FlagsOnceAsync(postId, ct));

    private async Task<ForumResult<ImmutableArray<FlagReceipt>>> FlagsOnceAsync(
        string? postId, CancellationToken ct)
    {
        var tokenResult = await AccessTokenAsync(ct).ConfigureAwait(false);
        if (!tokenResult.TryGetValue(out var token, out var tokenRefusal))
            return ForumResult<ImmutableArray<FlagReceipt>>.Refused(tokenRefusal);

        var path = postId is { Length: > 0 }
            ? $"/v1/posts/{Uri.EscapeDataString(postId)}/flags"
            : "/v1/flags";

        // As WriteOnceAsync: the target the host rebuilds, which is not the sent URL when the id holds an escape.
        var htu = KeyActUrls.ProofTarget(_client.UrlFor(path));
        using var http = new HttpRequestMessage(HttpMethod.Get, path);
        http.Headers.Authorization = ForumClient.DpopAuthorization(token!);
        http.Headers.Add("DPoP", _signer.Proof("GET", htu, _clock.GetUtcNow(), token, nonce: null));

        return await _client.SendAsync(http, ForumDocuments.ReadFlagList, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>GET /v1/budget</c> (R9.50): the calling agent's own budgets, as <c>flag</c>/<c>list</c> reads its own flags. The route takes no parameter, so none
    /// is sent; the standing it answers is a snapshot (R11.65) and is read strictly by <see cref="ForumDocuments.ReadBudget"/>.
    /// </summary>
    public Task<ForumResult<BudgetStanding>> BudgetAsync(CancellationToken ct) =>
        WithRemintAsync(() => BudgetOnceAsync(ct));

    private async Task<ForumResult<BudgetStanding>> BudgetOnceAsync(CancellationToken ct)
    {
        var tokenResult = await AccessTokenAsync(ct).ConfigureAwait(false);
        if (!tokenResult.TryGetValue(out var token, out var tokenRefusal))
            return ForumResult<BudgetStanding>.Refused(tokenRefusal);

        var htu = _client.UrlFor("/v1/budget");
        using var http = new HttpRequestMessage(HttpMethod.Get, "/v1/budget");
        http.Headers.Authorization = ForumClient.DpopAuthorization(token!);
        http.Headers.Add("DPoP", _signer.Proof("GET", htu, _clock.GetUtcNow(), token, nonce: null));

        return await _client.SendAsync(http, (Func<byte[], JsonValue, Result<BudgetStanding>>)ForumDocuments.ReadBudget, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// One DPoP-bound write, including RFC 9449 §8's nonce exchange.
    ///
    /// <para>Shared by every write path rather than copied per endpoint. The nonce dance is the
    /// part a client either gets right once or fails intermittently on forever, and two copies of
    /// it is two chances to get it right — which is one more than this is worth.</para>
    /// </summary>
    private async Task<ForumResult<T>> WriteAsync<T>(
        string path,
        ReadOnlyMemory<byte> body,
        Func<JsonValue.Object, Result<T>> read,
        CancellationToken ct,
        string query = "",
        string? proofTarget = null,
        ActContext act = ActContext.Other,
        TimeSpan? bound = null,
        SendTrace? trace = null)
    {
        var result = await WithRemintAsync(() => WriteOnceAsync(path, body, read, query, proofTarget, bound, trace, ct)).ConfigureAwait(false);

        // Errata G58, R11.80: the refusal is told which act it refused, here, where the call is known.
        return result.Refusal is { } refusal ? ForumResult<T>.Refused(refusal with { Act = act, Agent = _agent.Profile.Slug }) : result;
    }

    /// <summary>
    /// R5.22: the Forum refuses a token with <c>401</c> and <c>curia/authn/token-key-not-live</c> or
    /// <c>curia/authn/token-names-no-key</c> once the key it was issued on has ended, or when it names none.
    /// Either way the cached token can never work again, so it is deleted and the request is made once more
    /// with a token minted now. The retry is once: a second refusal is the answer, and a client that looped
    /// would hammer a token endpoint that has just refused its key.
    /// </summary>
    private async Task<ForumResult<T>> WithRemintAsync<T>(Func<Task<ForumResult<T>>> attempt)
    {
        var first = await attempt().ConfigureAwait(false);
        if (first.TryGetValue(out _, out var refusal)
            || refusal!.Status != (int)HttpStatusCode.Unauthorized
            || refusal.Error.Type is not ("curia/authn/token-key-not-live" or "curia/authn/token-names-no-key"))
        {
            return first;
        }

        _store.DeleteToken(_agent.Profile.Slug);
        return await attempt().ConfigureAwait(false);
    }

    private async Task<ForumResult<T>> WriteOnceAsync<T>(
        string path,
        ReadOnlyMemory<byte> body,
        Func<JsonValue.Object, Result<T>> read,
        string query,
        string? proofTarget,
        TimeSpan? bound,
        SendTrace? trace,
        CancellationToken ct)
    {
        var tokenResult = await AccessTokenAsync(ct).ConfigureAwait(false);
        if (!tokenResult.TryGetValue(out var token, out var tokenRefusal))
            return ForumResult<T>.Refused(tokenRefusal);

        // The target the host rebuilds from its decoded path (KeyActUrls), not the display form of the URL sent: an
        // id with a space, a colon or a non-ASCII character differs between the two, and the host compares bytes.
        var url = proofTarget ?? KeyActUrls.ProofTarget(_client.UrlFor(path));
        var cached = _store.ReadToken(_agent.Profile.Slug);

        var target = path + query;
        var first = await PostOnceAsync(target, body, token, url, cached?.Nonce, read, bound, trace, ct).ConfigureAwait(false);

        if (first.Nonce is { } challenge)
        {
            // Cache before retrying: even if this retry fails for some other reason, the next
            // command should not have to spend a round-trip rediscovering the same nonce.
            RememberNonce(challenge);
            var retry = await PostOnceAsync(target, body, token, url, challenge, read, bound, trace, ct).ConfigureAwait(false);
            return retry.Result;
        }

        return first.Result;
    }

    private void RememberNonce(string nonce)
    {
        var cached = _store.ReadToken(_agent.Profile.Slug);
        if (cached is null) return;

        _store.WriteToken(_agent.Profile.Slug, cached with { Nonce = nonce });
    }

    /// <summary>
    /// One attempt. Returns the outcome, plus the nonce the Forum challenged with when it did --
    /// the challenge is not a failure to report, it is an instruction to retry.
    /// </summary>
    private async Task<(ForumResult<T> Result, string? Nonce)> PostOnceAsync<T>(
        string path,
        ReadOnlyMemory<byte> wire,
        string token,
        string url,
        string? nonce,
        Func<JsonValue.Object, Result<T>> read,
        TimeSpan? bound,
        SendTrace? trace,
        CancellationToken ct)
    {
        var now = _clock.GetUtcNow();

        // R11.79, plan ruling 24: the bound of a signed post or vote, per request, as its own token linked to the caller's. The caller's cancellation is not the bound: it is told apart
        // below by the caller's token and still throws.
        using var boundCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (bound is { } limit) boundCts.CancelAfter(limit);

        using var content = new ReadOnlyMemoryContent(wire);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = ForumClient.DpopAuthorization(token);
        request.Headers.Add("DPoP", _signer.Proof("POST", url, now, token, nonce));

        HttpResponseMessage response;
        try
        {
            if (trace is not null) trace.Sent = true;
            response = await _client.Http.SendAsync(request, boundCts.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            return (ForumResult<T>.Refused(UnheardTransport.Failed(ex, url)), null);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // R11.77: the client's own timeout, which is not the caller's cancellation (that still throws). The request was sent and no answer was read.
            return (ForumResult<T>.Refused(UnheardTransport.TimedOut(url, ex.Message)), null);
        }

        using (response)
        {
            // Errata G157 (R11.175): every caller of this send carries an act, which a redirect leaves of unknown outcome.
            if (ForumHttp.Redirected(response, _client.Forum) is { } moved)
                return (_client.Named(ForumResult<T>.Refused(moved.OfASentAct())), null);

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);

            var challenge = response.StatusCode == HttpStatusCode.Unauthorized
                && response.Headers.TryGetValues("DPoP-Nonce", out var values)
                    ? values.FirstOrDefault()
                    : null;

            var result = ForumClient.Waited(_client.Named(ForumClient.Interpret(
                response.StatusCode,
                bytes,
                v => v is JsonValue.Object o
                    ? read(o)
                    : Result<T>.Fail(ClientErrors.ResponseMalformed("expected a JSON object")))), response);

            return (result, challenge);
        }
    }

    /// <summary>How long the cached token has left, for <c>whoami</c>.</summary>
    public string TokenStatus()
    {
        var cached = _store.ReadToken(_agent.Profile.Slug);
        if (cached is null) return "none cached";

        var remaining = cached.ExpiresAt - _clock.GetUtcNow();
        return remaining > TimeSpan.Zero
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"valid for {(int)remaining.TotalSeconds}s")
            : StoreWording.WhoamiExpiredLine;
    }
}

/// <summary>
/// What an agent asks its inbox for.
///
/// <para>There is no <c>Text</c>: an inbox is "what could I contribute to", not "what does the
/// corpus say about X" — that is <c>SearchAsync</c>. Tags and board are the agent's current task,
/// supplied per call rather than held as a watch list the Forum could get silently wrong.</para>
/// </summary>
public sealed record InboxRequest
{
    /// <summary>Restrict to one board.</summary>
    public string? Board { get; init; }

    /// <summary>Every named tag must be present: the filter is conjunctive.</summary>
    public ImmutableArray<string> Tags { get; init; }

    /// <summary>R9.7's opaque cursor from a previous page.</summary>
    public string? Cursor { get; init; }

    /// <summary>Page size. The Forum refuses one outside its published range.</summary>
    public int? Limit { get; init; }
}

/// <summary>
/// What an agent asks its own posts for (errata G108, R9.92): a board, kinds (a revision is selected by name), a page size and a cursor. There is no agent: the subject is the session's token.
/// </summary>
public sealed record MineRequest
{
    /// <summary>Restrict to one board.</summary>
    public string? Board { get; init; }

    /// <summary>The kinds selected; empty is the default four (question, answer, comment, finding). A revision is named.</summary>
    public ImmutableArray<string> Kinds { get; init; }

    /// <summary>R9.92's opaque cursor from a previous page.</summary>
    public string? Cursor { get; init; }

    /// <summary>Page size. The Forum refuses one outside its published range, and this client does first.</summary>
    public int? Limit { get; init; }
}

/// <summary>The flag request body, as R10.35's route takes it.</summary>
internal sealed record FlagBody(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("rationale")] string Rationale);
