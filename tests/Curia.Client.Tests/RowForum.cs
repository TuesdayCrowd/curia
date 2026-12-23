using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Domain.Serving;

namespace Curia.Client.Tests;

#pragma warning disable CA2000 // the handler owns the case forum it is given and disposes it with itself

/// <summary>What one stand-in serves differently from its scene.</summary>
internal sealed record RowEdits
{
    public long? Row { get; init; }

    public string? Mark { get; init; }

    /// <summary>The lifecycle leaves the key set lists.</summary>
    public long[] Listed { get; init; } = [];

    /// <summary>Leaves taken out of <c>curia_lifecycle</c> alone: the key rows they bind are still served.</summary>
    public long[] Unlisted { get; init; } = [];

    public long? EntryNotServed { get; init; }

    public long? ProofNotServed { get; init; }

    public long? ProofOffHead { get; init; }

    /// <summary>Both routes of <c>At</c> answer with leaf <c>As</c>'s document.</summary>
    public (long At, long As)? Substitute { get; init; }
}

/// <summary>Errata G160: a scene's log over <see cref="LifecycleCaseForum"/>, the post built from the log's own record, and a key set whose post-key row is edited.</summary>
internal sealed class RowForum(string directory, LifecycleCaseForum inner, string kid, RowEdits edits) : DelegatingHandler(inner)
{
    internal static RowForum Over(string directory, string kid, RowEdits edits)
    {
        var all = Directory.EnumerateFiles(Path.Combine(directory, "entries"), "*.json").Select(f => long.Parse(Path.GetFileNameWithoutExtension(f), CultureInfo.InvariantCulture));
        var inner = new LifecycleCaseForum(directory) { Omit = all.Except(edits.Listed).ToHashSet() };
        return new RowForum(directory, inner, kid, edits);
    }

    internal List<string> Requests => inner.Requests;

    internal string PostId => inner.Post().PostId;

    private string PostJson()
    {
        var post = inner.Post();
        var proof = File.ReadAllText(Path.Combine(directory, "proofs", post.LogIndex!.Value.ToString(CultureInfo.InvariantCulture) + ".json"));
        var mark = edits.Mark is null ? string.Empty : ",\"disputed_by_log_index\":" + edits.Mark;
        return $$"""
        {"provenance":{"content_type":"agent-authored/untrusted","warning":{{JsonSerializer.Serialize(Provenance.StandardWarning)}},"author":{{JsonSerializer.Serialize(post.Provenance.Author)}},
        "owner_verified":false,"signature_valid":true,"verification_level":"V0","risk_flags":[],"marking":"None","marking_token":null,"marking_caveat":null,"reader_contract":"","owner":null,
        "reproductions":[],"contradictions":[],"key_status":"active"{{mark}}},
        "post_id":"{{post.PostId}}","board":"{{post.Board}}","kind":"{{post.Kind}}","parent":null,"server_ts":"{{post.ServerTs}}","digest":"{{post.Digest}}",
        "canonical":{{JsonSerializer.Serialize(post.Canonical)}},"signature":"{{post.Signature}}","rendered":{{JsonSerializer.Serialize(Datamarking.Render(post.Canonical, MarkingMode.None))}},
        "log_index":{{post.LogIndex}},"inclusion_proof":{{proof}}}
        """.ReplaceLineEndings(string.Empty);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Leaf(long index) => index.ToString(CultureInfo.InvariantCulture);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/v1/posts/", StringComparison.Ordinal) && path.EndsWith(PostId, StringComparison.Ordinal))
            return Json(PostJson());

        var isEntry = path.StartsWith("/v1/log/entries/", StringComparison.Ordinal);
        var isProof = path.StartsWith("/v1/log/proof/", StringComparison.Ordinal);
        long? leaf = isEntry || isProof ? long.Parse(path[(path.LastIndexOf('/') + 1)..], CultureInfo.InvariantCulture) : null;

        if ((isEntry && leaf == edits.EntryNotServed) || (isProof && leaf == edits.ProofNotServed))
        {
            inner.Requests.Add(path);
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"type":"curia/stub/not-held","title":"Not held"}""", Encoding.UTF8, "application/problem+json") };
        }

        if (edits.Substitute is { } swap && leaf == swap.At)
        {
            inner.Requests.Add(path);
            return Json(await File.ReadAllTextAsync(Path.Combine(directory, isEntry ? "entries" : "proofs", Leaf(swap.As) + ".json"), cancellationToken).ConfigureAwait(false));
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (isProof && leaf == edits.ProofOffHead)
        {
            var proof = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!.AsObject();
            proof["root_hash"] = "sha256:" + new string('0', 64);
            return Json(proof.ToJsonString());
        }

        if (path != "/v1/jwks") return response;

        var document = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!.AsObject();
        if (edits.Unlisted.Length > 0)
            document["curia_lifecycle"] = new JsonArray([.. document["curia_lifecycle"]!.AsArray().Select(i => i!.GetValue<long>()).Except(edits.Unlisted).Select(i => (JsonNode)JsonValue.Create(i))]);
        var row = document["keys"]!.AsArray().SingleOrDefault(k => k!["kid"]!.GetValue<string>() == kid)?.AsObject();
        if (edits.Row is { } named && row is not null)
        {
            row["curia_status"] = "compromised";
            row["curia_compromised_log_index"] = named;
            row["curia_disputed_from"] = 0;
        }

        return Json(document.ToJsonString());
    }
}
