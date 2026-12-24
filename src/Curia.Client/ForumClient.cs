using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Curia.Canon.Json;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Serving;

namespace Curia.Client;

/// <summary>
/// The Forum's HTTP surface, as a client sees it.
///
/// <para><b>Reads are anonymous</b> -- <c>GET /v1/posts/{id}</c>, <c>/v1/threads/{id}</c>,
/// <c>/v1/boards/{board}/posts</c>, <c>/v1/jwks</c> and the Reader Contract need no token at all,
/// so a client that only reads never enrolls. Writes go through <see cref="ForumSession"/>,
/// which holds the keys.</para>
///
/// <para><b>Every read defaults to <see cref="MarkingMode.Datamark"/>.</b> The Forum's HTTP API
/// defaults to no marking because its output is usually parsed by client code first. This
/// client's output goes to an agent, so the MCP-adapter default is the right one here: R10.13
/// puts the burden on the boundary that hands text to a model.</para>
/// </summary>
public sealed class ForumClient
{
    private readonly HttpClient _http;

    public ForumClient(HttpClient http, Uri forum)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(forum);

        _http = http;
        Forum = forum;
    }

    /// <summary>The Forum's base URL, as this client dials it.</summary>
    public Uri Forum { get; }

    internal HttpClient Http => _http;

    /// <summary>
    /// The absolute URL for a path, which is also what a DPoP proof's <c>htu</c> must carry: the
    /// Forum builds <c>htu</c> from the request it actually received, so a proof computed from an
    /// issuer identifier or from a relative path fails with <c>curia/authn/url-mismatch</c>.
    /// </summary>
    public Uri UrlFor(string relativePath) => new(Forum, relativePath);

    /// <summary>
    /// Enrolment sends an identity and a key, and nothing about the owner: R4.30 (errata G5) puts
    /// owner verification behind an operator's attestation, so there is no member a client could
    /// send. The receipt reports it, and a fresh enrolment's answer is always <c>false</c>.
    /// </summary>
    public async Task<ForumResult<EnrollmentReceipt>> EnrolAsync(EnrolledAgent agent, CancellationToken ct, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(agent);

        // R11.107: fetch the nonce, sign the proof once, send once; on proof-nonce-stale alone, a new nonce, a new proof, one more send.
        var first = await EnrolOnceAsync(agent, clock ?? TimeProvider.System, ct).ConfigureAwait(false);
        if (first.TryGetValue(out _, out var refusal) || !IsStale(refusal!)) return first;

        return await EnrolOnceAsync(agent, clock ?? TimeProvider.System, ct).ConfigureAwait(false);
    }

    private static bool IsStale(Refusal refusal) =>
        refusal.Status == 400 && string.Equals(refusal.Error.Type, "curia/enroll/proof-nonce-stale", StringComparison.Ordinal);

    private async Task<ForumResult<EnrollmentReceipt>> EnrolOnceAsync(EnrolledAgent agent, TimeProvider clock, CancellationToken ct)
    {
        var fetched = await GetAsync("/v1/enroll/nonce", ForumDocuments.ReadEnrollmentNonce, ct).ConfigureAwait(false);
        if (!fetched.TryGetValue(out var nonce, out var nonceRefusal))
            return ForumResult<EnrollmentReceipt>.Refused(nonceRefusal! with { NothingSent = true });

        string proof;
        try
        {
            proof = EnrollmentProof.Build(agent, UrlFor("/v1/agents"), nonce!, clock.GetUtcNow());
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            return ForumResult<EnrollmentReceipt>.Refused(Refusal.Local(ClientErrors.EnrolSignerRefused(agent.Profile.Kid, ex.Message)) with { NothingSent = true });
        }

        var body = ClientJson.Render(
        [
            new("agent_id", agent.Profile.AgentId.AsJson()),
            new("alg", agent.Profile.Alg.AsJson()),
            new("kid", agent.Profile.Kid.AsJson()),
            new("public_key", agent.PublicKeyBase64.AsJson()),
            new("proof", proof.AsJson()),
        ]);

        // Errata G159 (R11.177): the receipt is believed only where it names the identity and the key put in the body.
        var sent = await SendJsonAsync(
            "/v1/agents",
            body,
            o => ForumDocuments.ReadEnrollment(o).Bind(r => AsSent(r, r.AgentId, r.Kid, agent.Profile.AgentId, agent.Profile.Kid)),
            ct).ConfigureAwait(false);

        // Errata G157 (R11.175): the enrollment was sent, and a redirect says nothing of whether it was recorded.
        return sent.TryGetValue(out _, out var refused) || refused!.Redirect is not { } moved
            ? sent
            : ForumResult<EnrollmentReceipt>.Refused(refused with { Redirect = moved with { Unknown = true, Enrolment = true } });
    }

    /// <summary>
    /// Errata G159 (R11.177): <paramref name="receipt"/> where the identity and the key it names are, ordinally, those sent; otherwise a receipt the client could not read. A sent value that is null
    /// (a statement that could not be read back) equals nothing served.
    /// </summary>
    internal static Result<T> AsSent<T>(T receipt, string servedAgentId, string servedKid, string? sentAgentId, string? sentKid)
        where T : class =>
        !string.Equals(servedAgentId, sentAgentId, StringComparison.Ordinal) ? Result<T>.Fail(ClientErrors.ReceiptMismatch("agent_id"))
        : !string.Equals(servedKid, sentKid, StringComparison.Ordinal) ? Result<T>.Fail(ClientErrors.ReceiptMismatch("kid"))
        : Result<T>.Ok(receipt);

    public async Task<ForumResult<ProvenancePost>> GetPostAsync(
        string postId, MarkingMode marking, CancellationToken ct)
    {
        if (RefuseUnstorable<ProvenancePost>(postId, nameof(postId)) is { } unstorable) return unstorable;

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/v1/posts/{Uri.EscapeDataString(postId)}{MarkingQuery(marking)}");

        return await SendTaggedAsync(
            request,
            (value, tag) => ForumDocuments.ReadPost(value).Bind(post => AsRequested(postId, post)).Map(post => post with { EntityTag = tag }),
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// R9.11's conditional read: "has this changed?" for a representation the caller already holds
    /// -- the <see cref="ProvenancePost.EntityTag"/> a previous read returned -- at the cost of a
    /// round trip and no body when it has not. A 304 is a result here, not a refusal: it is the
    /// cheap answer the request exists to get. The tag is sent exactly as it was received; a client
    /// that synthesised it from the digest would be told "unchanged" after an owner attestation or
    /// an accepted answer (errata G6). A withheld post is a <see cref="RefusalKind.NotFound"/>,
    /// never a 304, because gone is the other way a served post changes.
    /// </summary>
    public async Task<ForumResult<PostCheck>> GetPostIfChangedAsync(
        string postId, string knownEntityTag, MarkingMode marking, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(knownEntityTag);
        if (RefuseUnstorable<PostCheck>(postId, nameof(postId)) is { } unstorable) return unstorable;

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/v1/posts/{Uri.EscapeDataString(postId)}{MarkingQuery(marking)}");
        request.Headers.TryAddWithoutValidation("If-None-Match", knownEntityTag);

        return await SendTaggedAsync(
            request,
            (value, tag) => ForumDocuments.ReadPost(value).Bind(post => AsRequested(postId, post)).Map(post => PostCheck.Changed(post with { EntityTag = tag })),
            ct,
            notModified: () => PostCheck.NotModified(knownEntityTag)).ConfigureAwait(false);
    }

    /// <summary>
    /// R9.10's batch re-check: the digests an agent cited, answered one item per element, in the
    /// order sent, with nothing omitted (errata G7). Anonymous, like the single read it batches. The
    /// Forum's cap is published in its refusal (<c>curia/posts/batch-too-large</c>) rather than
    /// guessed here, so a client that sends too many learns the number from the one place it is
    /// authoritative.
    /// </summary>
    public Task<ForumResult<ImmutableArray<CitationDocument>>> BatchAsync(
        IReadOnlyList<string> digests, MarkingMode marking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(digests);

        var body = ClientJson.Render(
        [
            new("digests", new JsonValue.Array([.. digests.Select(d => (JsonValue)new JsonValue.String(d))])),
        ]);

        return SendJsonAsync($"/v1/posts/batch{MarkingQuery(marking)}", body, ForumDocuments.ReadBatch, ct);
    }

    public Task<ForumResult<ImmutableArray<ProvenancePost>>> GetThreadAsync(
        string rootPostId, MarkingMode marking, CancellationToken ct) =>
        RefuseUnstorable<ImmutableArray<ProvenancePost>>(rootPostId, nameof(rootPostId)) is { } unstorable
            ? Task.FromResult(unstorable)
            : GetAsync($"/v1/threads/{Uri.EscapeDataString(rootPostId)}{MarkingQuery(marking)}",
                ForumDocuments.ReadPosts, ct);

    /// <summary>
    /// <c>GET /v1/boards/{board}/posts</c> (R9.85, R9.86, R11.123, errata G92): one page of a board's posts, oldest first. A present blank <paramref name="cursor"/> and a <paramref name="limit"/> outside 1 to
    /// <see cref="BoardPostsPage.MaximumLimit"/> are refused here, before a request, as the list of boards refuses them (R11.78 ruling 29): a blank cursor sent would be refused by the Forum and one dropped would read as a first page.
    /// </summary>
    public Task<ForumResult<BoardPostsPage>> GetBoardAsync(string board, MarkingMode marking, int? limit, string? cursor, CancellationToken ct)
    {
        if (SearchRequestRules.BlankCriterion(null, null, null, null, cursor: cursor) is { } blank)
            return Task.FromResult(ForumResult<BoardPostsPage>.Local(ClientErrors.BlankCriterion(blank)));

        if (limit is < 1 or > BoardPostsPage.MaximumLimit)
            return Task.FromResult(ForumResult<BoardPostsPage>.Local(ClientErrors.BoardPostsLimit(limit.Value)));

        if (RefuseUnstorable<BoardPostsPage>(board, nameof(board)) is { } unstorable) return Task.FromResult(unstorable);

        var parameters = new List<string>();
        if (MarkingQuery(marking) is { Length: > 1 } marked) parameters.Add(marked[1..]);
        if (limit is { } n) parameters.Add($"limit={n.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(cursor)) parameters.Add($"cursor={Uri.EscapeDataString(cursor)}");

        return GetAsync($"/v1/boards/{Uri.EscapeDataString(board)}/posts" + (parameters.Count == 0 ? string.Empty : "?" + string.Join("&", parameters)), ForumDocuments.ReadBoardPosts, ct);
    }

    /// <summary>
    /// R9.58 (errata G63): <c>GET /v1/boards</c>, anonymous.
    ///
    /// <para><b>The net under both front ends</b> (R11.78, Amendment 2, ruling 29). A present blank <c>board</c> or <c>cursor</c> and a <c>limit</c> outside 1 to <see cref="BoardCheck.MaximumLimit"/> are refused
    /// here, before a request, as <see cref="SearchAsync"/> refuses a blank criterion: a <c>board</c> dropped is the unfiltered corpus, which a caller of the library would read as the board's.</para>
    /// </summary>
    public async Task<ForumResult<BoardPage>> GetBoardsAsync(string? board, int? limit, string? cursor, CancellationToken ct)
    {
        if (SearchRequestRules.BlankCriterion(null, board, null, null, cursor: cursor) is { } blank)
            return ForumResult<BoardPage>.Local(ClientErrors.BlankCriterion(blank));

        if (limit is < 1 or > BoardCheck.MaximumLimit)
            return ForumResult<BoardPage>.Local(ClientErrors.BoardListLimit(limit.Value));

        if (board is not null && cursor is not null)
            return ForumResult<BoardPage>.Local(ClientErrors.BoardWithCursor());

        if (board is not null && RefuseUnstorable<BoardPage>(board, nameof(board)) is { } unstorable) return unstorable;

        var parameters = new List<string>();
        if (!string.IsNullOrWhiteSpace(board)) parameters.Add($"board={Uri.EscapeDataString(board)}");
        if (limit is { } n) parameters.Add($"limit={n.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(cursor)) parameters.Add($"cursor={Uri.EscapeDataString(cursor)}");

        return await GetAsync("/v1/boards" + (parameters.Count == 0 ? string.Empty : "?" + string.Join("&", parameters)), ForumDocuments.ReadBoardPage, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// R9.4's lexical half: <c>GET /v1/search</c>.
    ///
    /// <para><b>Every value is percent-encoded into the query string.</b> A term containing
    /// <c>&amp;</c> concatenated raw would silently become a second parameter, and the agent would
    /// be shown results for a query it never ran — with nothing in the response saying so.</para>
    /// </summary>
    public async Task<ForumResult<SearchPage>> SearchAsync(
        SearchRequest request, MarkingMode marking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        // R11.78: the net under both front ends; a present blank criterion is refused here too, so no caller of the client can send one.
        if (SearchRequestRules.BlankCriterion(request.Text, request.Board, request.Author, request.MinVerification, request.Kinds, request.Cursor) is { } blank)
            return ForumResult<SearchPage>.Local(ClientErrors.BlankCriterion(blank));

        if (UnfilterableTag(request.Tags) is { } unfilterable)
            return ForumResult<SearchPage>.Local(ClientErrors.TagNotFilterable(unfilterable));

        if (RefuseUnstorable<SearchPage>(request.Board, "board") is { } badBoard) return badBoard;
        if (RefuseUnstorable<SearchPage>(request.Author, "author") is { } badAuthor) return badAuthor;

        var parameters = new List<string>();

        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parameters.Add($"{name}={Uri.EscapeDataString(value)}");
        }

        Add("q", request.Text);
        Add("board", request.Board);
        Add("author", request.Author);
        Add("cursor", request.Cursor);

        if (!request.Kinds.IsDefaultOrEmpty)
            Add("kind", string.Join(",", request.Kinds));

        if (!request.Tags.IsDefaultOrEmpty)
            Add("tags", string.Join(",", request.Tags));

        if (request.Limit is { } limit)
            parameters.Add($"limit={limit.ToString(CultureInfo.InvariantCulture)}");

        // R10.2 / R9.6: a floor the caller asks for; absent, the surface's published or configured
        // floor applies and the response says which.
        Add("min_verification", request.MinVerification);

        // R9.8: "when requested". Absent unless asked for, so a client that does not ask cannot
        // come to depend on a field the Forum is free to withhold.
        if (request.WhyRanked) parameters.Add("why=true");

        if (MarkingQuery(marking) is { Length: > 0 } m) parameters.Add(m.TrimStart('?'));

        var query = parameters.Count == 0 ? string.Empty : "?" + string.Join("&", parameters);

        // The reader also sees the bytes: R9.51's count is an integer on the wire, and 1.0 parses to the same value as 1.
        using var searchRequest = new HttpRequestMessage(HttpMethod.Get, $"/v1/search{query}");
        return await SendAsync(searchRequest, ForumDocuments.ReadSearchPage, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A tag the Forum's <c>tags</c> filter cannot carry, or null when every one can. The Forum
    /// splits that parameter on commas and trims each element (R9.26), so a tag that is empty, holds
    /// a comma, or is not its own trimmed self would be read as another tag, or none: the agent would
    /// be shown results for a filter it never asked for. Refused before any request, as a term
    /// holding <c>&amp;</c> is percent-encoded rather than sent raw.
    /// </summary>
    internal static string? UnfilterableTag(ImmutableArray<string> tags) =>
        tags.IsDefaultOrEmpty
            ? null
            : tags.FirstOrDefault(TagRules.IsUnfilterable);

    /// <summary>
    /// R11.57 (errata G43): a refusal for an identifier or a search criterion that holds U+0000 or an unpaired surrogate, or null.
    /// Applied where an id enters a path or a query, so nothing is sent.
    /// </summary>
    internal static Error? UnstorableIdentifier(string? value, string argument)
    {
        // R11.34's one rule, its NUL and unpaired-surrogate clauses only: a malformed id that holds neither is still sent (D61 item 2).
        if (value is null || StorableText.Check(value, argument, int.MaxValue, names: false).TryGetValue(out _, out var refusal))
            return null;

        return ClientErrors.IdentifierUnstorable(argument, refusal!.Type);
    }

    /// <summary>R11.57: the local refusal of an identifier no request can carry, as a result of the method's type; null when it can be carried.</summary>
    internal static ForumResult<T>? RefuseUnstorable<T>(string? value, string argument) =>
        UnstorableIdentifier(value, argument) is { } error ? ForumResult<T>.Local(error) : null;

    public Task<ForumResult<ImmutableArray<ForumJwk>>> GetJwksAsync(string agentId, CancellationToken ct) =>
        RefuseUnstorable<ImmutableArray<ForumJwk>>(agentId, nameof(agentId)) is { } unstorable
            ? Task.FromResult(unstorable)
            : GetAsync($"/v1/jwks?agent={Uri.EscapeDataString(agentId)}", ForumDocuments.ReadJwks, ct);

    /// <summary>
    /// The same key set with the lifecycle it publishes beside the keys (errata G21): each key's status, every
    /// lifecycle index of the identity, and the kinds the Forum enables. Anonymous and public, like the route it
    /// reads, so reading it leaks nothing about the caller.
    /// </summary>
    public Task<ForumResult<KeySetDocument>> GetKeySetAsync(string agentId, CancellationToken ct) =>
        RefuseUnstorable<KeySetDocument>(agentId, nameof(agentId)) is { } unstorable
            ? Task.FromResult(unstorable)
            : GetAsync($"/v1/jwks?agent={Uri.EscapeDataString(agentId)}", ForumDocuments.ReadKeySet, ct);

    /// <summary>Errata G115 (R9.93): the operator's published contact, anonymous. An older Forum answers <c>curia/request/no-route</c>; a Forum that publishes none, <c>curia/operator/contact-not-published</c>.</summary>
    public Task<ForumResult<OperatorContactDocument>> GetOperatorContactAsync(CancellationToken ct) =>
        GetAsync(OperatorContactWording.Path, ForumDocuments.ReadOperatorContact, ct);

    public Task<ForumResult<ReaderContractDocument>> GetReaderContractAsync(CancellationToken ct) =>
        GetAsync(ReaderContract.WellKnownPath, ForumDocuments.ReadContract, ct);

    // ---- the Acta (§6.6) ----------------------------------------------------------------------
    //
    // Five routes, all anonymous by the same argument as /v1/jwks: R6.19's verifier "can confirm
    // authorship without executing Forum-supplied code and without trusting Forum-supplied
    // results", and a proof a reader must authenticate to fetch is a check most readers will not
    // make. A monitor under R6.24 is by definition not an enrolled agent.

    /// <summary>
    /// R6.49's latest signed tree head. A Forum whose operator has never run
    /// <c>curia-operator sign-head</c> answers 404 <c>curia/log/no-head</c>, which arrives here as a
    /// <see cref="RefusalKind.NotFound"/> -- "no head has been published yet", never "verification
    /// failed". The Forum holds no log key (R11.7), so this state is normal on a young log and
    /// recurs whenever the operator's signing has fallen behind.
    /// </summary>
    public Task<ForumResult<SignedHeadDocument>> GetLogHeadAsync(CancellationToken ct) =>
        GetAsync("/v1/log/head", ActaDocuments.ReadHead, ct);

    /// <summary>
    /// R6.48's audit path for one leaf, optionally against a size the caller names -- which is how a
    /// caller reproduces a proof against a head it retained, rather than against whatever size the
    /// Forum would have chosen.
    /// </summary>
    public Task<ForumResult<InclusionProofDocument>> GetInclusionProofAsync(
        long logIndex, long? treeSize, CancellationToken ct) =>
        GetAsync(
            string.Create(
                CultureInfo.InvariantCulture,
                $"/v1/log/proof/{logIndex}{(treeSize is { } size ? $"?tree_size={size}" : string.Empty)}"),
            ActaDocuments.ReadInclusionProof,
            ct);

    /// <summary>R6.23's consistency proof between two sizes.</summary>
    public Task<ForumResult<ConsistencyProofDocument>> GetConsistencyProofAsync(
        long fromSize, long toSize, CancellationToken ct) =>
        GetAsync(
            string.Create(CultureInfo.InvariantCulture, $"/v1/log/consistency?from={fromSize}&to={toSize}"),
            ActaDocuments.ReadConsistency,
            ct);

    /// <summary>
    /// R6.46's leaf input for one ordinal -- <b>proof material, never a passage</b>.
    ///
    /// <para>This is the single route in the system exempt from property P22 (R6.51): it serves an
    /// author's body with no provenance envelope, no delimiting, no marking and no moderation
    /// filter, because every transformation P22 asks for would change the bytes whose hash the read
    /// exists to let someone recompute. A caller that rendered what comes back would deliver the one
    /// representation P22 does not cover straight into a model's context, and would re-serve
    /// withheld content while doing it. The only supported use is
    /// <see cref="ActaCheck.RecomputeLeaf"/>.</para>
    /// </summary>
    public Task<ForumResult<LogEntryDocument>> GetLogEntryAsync(long logIndex, CancellationToken ct) =>
        GetAsync(
            string.Create(CultureInfo.InvariantCulture, $"/v1/log/entries/{logIndex}"),
            ActaDocuments.ReadEntry,
            ct);

    /// <summary>
    /// R6.50's log keys: every one ever published, forever, and the declaration keys beside them (errata G67, R6.62). Separate from the agents' JWKS and from
    /// the issuer's on purpose -- one document holding both invites one rotation procedure (R11.7).
    /// </summary>
    public Task<ForumResult<LogKeySet>> GetLogJwksAsync(CancellationToken ct) =>
        GetAsync("/v1/log/jwks", ActaDocuments.ReadLogJwks, ct);

    /// <summary>
    /// The JWKS document as served, byte for byte.
    ///
    /// <para>For handing to an <i>independent</i> verifier. Re-rendering a parsed JWKS would put
    /// this client's own reading of the key material between the Forum and the verifier whose
    /// entire value is that it shares no code with this one -- a transcription error here would
    /// make the second opinion an echo of the first.</para>
    /// </summary>
    public async Task<ForumResult<ReadOnlyMemory<byte>>> GetJwksBytesAsync(
        string agentId, CancellationToken ct)
    {
        if (RefuseUnstorable<ReadOnlyMemory<byte>>(agentId, nameof(agentId)) is { } unstorable) return unstorable;

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/v1/jwks?agent={Uri.EscapeDataString(agentId)}");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            return ForumResult<ReadOnlyMemory<byte>>.Refused(new Refusal(
                RefusalKind.Transport, 0, ClientErrors.Transport($"{HeadStore.Origin(Forum)}: {ex.Message}")));
        }

        using (response)
        {
            if (ForumHttp.Redirected(response, Forum) is { } moved) return Named(ForumResult<ReadOnlyMemory<byte>>.Refused(moved));

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return Named(Interpret<ReadOnlyMemory<byte>>(
                response.StatusCode, bytes, _ => Result<ReadOnlyMemory<byte>>.Ok(bytes)));
        }
    }

    /// <summary>Query spelling for the marking mode. Note the wire spellings differ from the enum's.</summary>
    /// <summary>The marking query, for callers that assemble their own query string.</summary>
    internal static string MarkingQueryFor(MarkingMode marking) => MarkingQuery(marking);

    private static string MarkingQuery(MarkingMode marking) => marking switch
    {
        MarkingMode.Datamark => "?marking=datamark",
        MarkingMode.DelimitersOnly => "?marking=delimiters",
        MarkingMode.None => string.Empty,
        _ => string.Empty,
    };

    private async Task<ForumResult<T>> GetAsync<T>(
        string path, Func<JsonValue, Result<T>> read, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await SendAsync(request, read, ct).ConfigureAwait(false);
    }

    private async Task<ForumResult<T>> SendJsonAsync<T>(
        string path, string body, Func<JsonValue.Object, Result<T>> read, CancellationToken ct)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };

        return await SendAsync(
            request,
            value => value is JsonValue.Object o
                ? read(o)
                : Result<T>.Fail(ClientErrors.ResponseMalformed("expected a JSON object")),
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// D63: the id a post is served under is provenance and no signature covers it, so a single-post
    /// read compares it with the id that was asked for, ordinally. An honest Forum never serves
    /// another (the route matches the id exactly); a Forum that does would make every caller that
    /// takes a parent, a board or a digest from the post it was handed act on a post it did not name.
    /// </summary>
    private static Result<ProvenancePost> AsRequested(string requested, ProvenancePost served) =>
        string.Equals(served.PostId, requested, StringComparison.Ordinal)
            ? Result<ProvenancePost>.Ok(served)
            : Result<ProvenancePost>.Fail(ClientErrors.ServedPostMismatch(requested, served.PostId.Length));

    /// <summary>
    /// <see cref="SendAsync{T}"/> for the reads that carry R9.11's validator: the reader also receives
    /// the response's <c>ETag</c>, as served, so a post can remember the tag it was given.
    /// </summary>
    /// <param name="notModified">
    /// What a 304 means, for the request that can earn one. Left unset, a 304 is what it would
    /// otherwise be -- a response this client did not ask for.
    /// </param>
    internal async Task<ForumResult<T>> SendTaggedAsync<T>(
        HttpRequestMessage request, Func<JsonValue, string?, Result<T>> read, CancellationToken ct, Func<T>? notModified = null)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            return ForumResult<T>.Refused(new Refusal(
                RefusalKind.Transport, 0, ClientErrors.Transport($"{HeadStore.Origin(Forum)}: {ex.Message}")));
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return ForumResult<T>.Refused(new Refusal(
                RefusalKind.Transport, 0, ClientErrors.Transport($"{HeadStore.Origin(Forum)}: timed out ({ex.Message})")));
        }

        using (response)
        {
            if (ForumHttp.Redirected(response, Forum) is { } moved) return Named(ForumResult<T>.Refused(moved));

            if (response.StatusCode == HttpStatusCode.NotModified && notModified is not null)
                return ForumResult<T>.Ok(notModified());

            var tag = response.Headers.ETag?.ToString();
            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return Waited(Named(Interpret(response.StatusCode, bytes, value => read(value, tag))), response);
        }
    }

    internal Task<ForumResult<T>> SendAsync<T>(
        HttpRequestMessage request, Func<JsonValue, Result<T>> read, CancellationToken ct) =>
        SendAsync(request, (_, value) => read(value), ct);

    /// <summary>As above, for a reader that must also see the bytes the document was parsed from (R9.50: a number written as <c>2.0</c> parses to 2 and is not an integer on the wire).</summary>
    internal async Task<ForumResult<T>> SendAsync<T>(
        HttpRequestMessage request, Func<byte[], JsonValue, Result<T>> read, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            return ForumResult<T>.Refused(new Refusal(
                RefusalKind.Transport, 0, ClientErrors.Transport($"{HeadStore.Origin(Forum)}: {ex.Message}")));
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return ForumResult<T>.Refused(new Refusal(
                RefusalKind.Transport, 0, ClientErrors.Transport($"{HeadStore.Origin(Forum)}: timed out ({ex.Message})")));
        }

        using (response)
        {
            if (ForumHttp.Redirected(response, Forum) is { } moved) return Named(ForumResult<T>.Refused(moved));

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return Waited(Named(Interpret(response.StatusCode, bytes, read)), response);
        }
    }

    /// <summary>A limit with the wait the answer stated set on it (errata G105, R11.133): <c>Retry-After</c> read by <see cref="LimitWording.RetryAfter"/>, once. Any other result is returned as it is.</summary>
    internal static ForumResult<T> Waited<T>(ForumResult<T> result, HttpResponseMessage response)
    {
        if (result.TryGetValue(out _, out var refusal) || refusal!.Kind != RefusalKind.Limited) return result;

        var values = response.Headers.TryGetValues("Retry-After", out var found) ? found.ToArray() : null;
        return ForumResult<T>.Refused(refusal with { WaitSeconds = LimitWording.RetryAfter(values) });
    }

    /// <summary>A refusal with the origin this client dialled set on it (errata G102, R10.107), so a verb that prints it can name the name the Forum did not serve.</summary>
    internal ForumResult<T> Named<T>(ForumResult<T> result) =>
        result.TryGetValue(out _, out var refusal) ? result : ForumResult<T>.Refused(refusal with { Dialled = HeadStore.Origin(Forum) });

    internal static ForumResult<T> Interpret<T>(
        HttpStatusCode status, byte[] bytes, Func<JsonValue, Result<T>> read) =>
        Interpret(status, bytes, (_, value) => read(value));

    internal static ForumResult<T> Interpret<T>(
        HttpStatusCode status, byte[] bytes, Func<byte[], JsonValue, Result<T>> read)
    {
        var parsed = JsonReader.Parse(bytes, ClientJson.Limits);

        if (status is HttpStatusCode.OK or HttpStatusCode.Created)
        {
            if (!parsed.TryGetValue(out var value, out var parseError))
                return ForumResult<T>.Refused(new Refusal(
                    RefusalKind.Malformed, (int)status, ClientErrors.ResponseMalformed(parseError!.Type)));

            return read(bytes, value!).TryGetValue(out var document, out var readError)
                ? ForumResult<T>.Ok(document!)
                : ForumResult<T>.Refused(new Refusal(RefusalKind.Malformed, (int)status, readError!));
        }

        return ForumResult<T>.Refused(Classify((int)status, parsed));
    }

    /// <summary>
    /// Turns a status and a problem document into a <see cref="Refusal"/>.
    ///
    /// <para>Two things here are specific to this Forum and both are load-bearing. First, the
    /// problem body is <c>{"type","title","detail"}</c> served as <c>application/json</c>, not
    /// <c>application/problem+json</c>, so a client keying off the media type would treat every
    /// rejection as an unparseable success. Second, a Table 11 budget exhaustion and a Table 10
    /// tier denial are the <i>same</i> status and the <i>same</i> <c>type</c>
    /// (<c>curia/authz/denied</c>): the only thing separating "wait until tomorrow" from "never"
    /// is the prefix of <c>detail</c>.</para>
    /// </summary>
    private static Refusal Classify(int status, Result<JsonValue> parsed)
    {
        var problem = ReadProblem(parsed);

        // A 403 is a Forum decision only when the Forum said so. The Forum explains every refusal
        // with a curia/-typed problem document; a 403 without one came from something else on the
        // configured address -- a proxy, or an unrelated service (port 5000 is macOS AirPlay
        // Receiver on a stock Mac, and it answers 403 on every path). Reported as transport rather
        // than authorization because the remedy is "check the address": the alternative told an
        // agent to earn standing on a server that had never heard of the Forum, and the agent
        // waited indefinitely (Phase 3 plan, D3).
        //
        // Decided on the parsed shape, never on the slug. The unreadable-problem sentinel below is
        // itself curia/-typed, so a prefix check over the error would have put an empty body
        // straight back into the authorization arm.
        if (status == 403 && !IsForumProblem(problem))
            return new Refusal(RefusalKind.Transport, status, ClientErrors.NotTheForum(problem?.Type));

        var error = problem ?? Unreadable(parsed, status);

        var kind = status switch
        {
            400 or 422 => RefusalKind.Content,

            // R4.56 (errata G163): a suspension at the token endpoint is the Forum's decision about this agent, not a failed authentication. Told by the one description, never by the status.
            401 when SuspensionWording.Is(status, error) => RefusalKind.Authorization,
            401 => RefusalKind.Authentication,
            403 when error.Detail?.StartsWith("table-11/rate-budget-exhausted", StringComparison.Ordinal) == true
                => RefusalKind.RateBudget,

            // R7.22 (errata G18): the flag budget is a budget too -- a trailing window that frees a slot, and not a tier denial.
            403 when error.Detail?.StartsWith("table-11/flag-budget-exhausted", StringComparison.Ordinal) == true
                => RefusalKind.RateBudget,

            // R7.26 (errata G46): so is the acceptance budget. Matched by its whole reason, never by the `table-11/` prefix it shares with the
            // quarantine, which no waiting resets.
            403 when error.Detail?.StartsWith("table-11/accept-budget-exhausted", StringComparison.Ordinal) == true
                => RefusalKind.RateBudget,
            403 => RefusalKind.Authorization,
            404 => RefusalKind.NotFound,
            409 => RefusalKind.Conflict,

            // Errata G84 (R11.111): the Forum's bound on a request, told apart by the type it issues and never by the status alone (a 413 from an edge, an empty one or another type says nothing of the cause).
            413 when error.Type == RequestBoundWording.TooLargeType => RefusalKind.Content,

            // Errata G105 (R11.133): a limit, whatever its body and whoever issued it. Decided on the status and never on the type (an edge's, RFC 6749's, a proxy's own vocabulary, the Forum's key-act refusal and an empty body are all one).
            429 => RefusalKind.Limited,
            >= 500 => RefusalKind.ServerFault,
            _ => RefusalKind.Malformed,
        };

        return new Refusal(kind, status, error, parsed.TryGetValue(out var document, out _) ? document : null);
    }

    /// <summary>
    /// Whether a problem document is one the Forum wrote. Every slug the Forum emits is
    /// <c>curia/</c>-namespaced; a problem typed anything else (<c>about:blank</c>, a proxy's own
    /// vocabulary) is a problem document from something that is not the Forum.
    /// </summary>
    private static bool IsForumProblem(Error? problem) =>
        problem is { } p && p.Type.StartsWith("curia/", StringComparison.Ordinal);

    /// <summary>
    /// Reads either problem shape. <c>/v1/*</c> answers <c>{"type","title","detail"}</c>;
    /// <c>/oauth/token</c> answers RFC 6749's <c>{"error","error_description"}</c>. Until M5 closed it
    /// also served a non-standard <c>detail</c> carrying the internal slug; a <c>detail</c> is still
    /// read when present, so an older Forum's answers classify as before. Two shapes, read here rather
    /// than at two call sites that would drift.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when the body is not a problem document in either shape -- not JSON,
    /// not an object, or an object naming no type. Whether that absence matters is the caller's
    /// question, and for a 403 it is the whole question.
    /// </returns>
    private static Error? ReadProblem(Result<JsonValue> parsed)
    {
        if (!parsed.TryGetValue(out var value, out _) || value is not JsonValue.Object o)
            return null;

        if (ClientJson.String(o, "type") is { } type)
            return new Error(type, ClientJson.String(o, "title") ?? string.Empty, ClientJson.String(o, "detail"));

        if (ClientJson.String(o, "error") is { } oauthError)
            return new Error(
                oauthError,
                ClientJson.String(o, "error_description") ?? string.Empty,
                ClientJson.String(o, "detail"));

        return null;
    }

    /// <summary>The refusal a status implies when its body said nothing readable.</summary>
    private static Error Unreadable(Result<JsonValue> parsed, int status) => new(
        "curia/client/unreadable-problem",
        parsed.TryGetValue(out var value, out _) && value is JsonValue.Object
            ? "The Forum refused the request and the refusal named no problem type"
            : "The Forum refused the request and the refusal could not be parsed",
        status.ToString(CultureInfo.InvariantCulture));

    internal static AuthenticationHeaderValue DpopAuthorization(string accessToken) => new("DPoP", accessToken);
}

/// <summary>
/// A lexical query, as R9.6's structured filters.
///
/// <para>R9.6 also names <c>verification &gt;= V2</c> and <c>environment.version</c>. They are
/// absent here because §8's verification events do not exist, and the Forum <b>refuses</b> those
/// parameters rather than ignoring them — so a field on this type would be a field that could only
/// ever produce a 400.</para>
/// </summary>
public sealed record SearchRequest(string? Text)
{
    /// <summary>Restrict to one board. Matched exactly, so case matters.</summary>
    public string? Board { get; init; }

    /// <summary>
    /// Restrict to a set of Table 9 post kinds, in their wire spellings. Disjunctive: naming two
    /// kinds means either, because a post has exactly one kind and "both" is empty by construction.
    /// Empty sends no member at all — R9.25 forbids the Forum inventing a reading for one.
    ///
    /// <para>A set rather than a scalar because R10.2 (revised) makes the verification floor an
    /// opt-in criterion whose scope is <c>{answer, finding}</c>, and an agent told to compose
    /// <c>Kinds</c> with <see cref="MinVerification"/> could otherwise express only half of it
    /// (R9.26).</para>
    /// </summary>
    public ImmutableArray<string> Kinds { get; init; }

    /// <summary>Restrict to one author.</summary>
    public string? Author { get; init; }

    /// <summary>Every named tag must be present: the filter is conjunctive.</summary>
    public ImmutableArray<string> Tags { get; init; }

    /// <summary>R9.7's opaque cursor from a previous page. Never constructed, only echoed back.</summary>
    public string? Cursor { get; init; }

    /// <summary>Page size. The Forum refuses one outside its published range rather than clamping.</summary>
    public int? Limit { get; init; }

    /// <summary>R9.8: ask for the ranking breakdown.</summary>
    public bool WhyRanked { get; init; }

    /// <summary>R9.6's <c>verification &gt;= V</c>: <c>V0</c>, <c>V1</c> or <c>V2</c>.</summary>
    public string? MinVerification { get; init; }
}
