using System.Buffers.Text;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// An agent that signs real questions, and the key set that verifies them with whatever status and indices a fact needs
/// (R6.57): the screen's header facts need posts whose <see cref="SignatureVerdict"/> is <see cref="SignatureCheck.Verify"/>'s,
/// served at log indices of the fact's choosing.
/// </summary>
internal sealed class ScreenSigner : IDisposable
{
    internal const string AgentId = "https://agents.example/alice";
    internal const string Kid = "alice-1";

    private readonly string _root = Directory.CreateTempSubdirectory("curia-screen-").FullName;
    private readonly EnrolledAgent _agent;
    private readonly string _kid;
    private readonly string _agentId;

    /// <param name="kid">The signing key's id; a fact about the header's height may need one as long as an agent's usually is.</param>
    /// <param name="agentId">
    /// The identity the envelope's <c>author</c> names and the Forum is served as (R6.81: the two must agree for a post to verify, so a fixture that wants
    /// another author's width or spelling signs as that author, never serves one it did not sign).
    /// </param>
    internal ScreenSigner(string kid = Kid, string agentId = AgentId)
    {
        _kid = kid;
        _agentId = agentId;
        Assert.True(new ProfileStore(_root)
            .Create("alice", agentId, kid, new Uri("http://forum.test"))
            .TryGetValue(out var agent, out _));
        _agent = agent!;
    }

    /// <summary>
    /// A signed question titled <paramref name="title"/>, served honestly (no marking) at <paramref name="logIndex"/>. Errata G145: a post served as another kind, on another board or under a parent
    /// is signed as that kind, on that board, under that parent (a fixture serves what it signs, so a verified card is verified because its members agree and not in spite of them); the envelope is signed
    /// again with the named members, which a draft would refuse for a question that names a parent and is no matter to the client's verification, which reads it under ADMIT only.
    /// </summary>
    internal ProvenancePost Question(string title, long? logIndex = null, int index = 0, string kind = "question", string board = "b", string? parent = null)
    {
        // A kind that has a draft (every kind but a hostile one) is signed as a draft of it, under the board and parent served, so the envelope is one the client reads (a card is drawn from it); a question
        // that names a parent, or any member a draft would refuse, is signed again over the question's own envelope with the members replaced.
        SignedSubmission? signed = null;
        if (PostKinds.TryParse(kind, out var parsed))
        {
            var needsParent = PostKinds.RequiresParent(parsed);
            var served = parent ?? (needsParent ? DefaultParent : null);
            foreach (var candidate in new[] { title, null })
            {
                var draft = new PostDraft { Kind = parsed, Board = board, Parent = served, Title = candidate, Body = "A body that is not the title.\nIts second line." };
                if (SubmissionBuilder.Build(_agent, draft, DateTimeOffset.UnixEpoch).TryGetValue(out var built, out _)) { signed = built; parent = served; break; }
            }
        }

        if (signed is null)
        {
            var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = title, Body = "A body that is not the title.\nIts second line." };
            Assert.True(SubmissionBuilder.Build(_agent, draft, DateTimeOffset.UnixEpoch).TryGetValue(out var question, out var error), error?.Type);

            var replacements = new List<(string, Curia.Canon.Json.JsonValue?)>();
            if (!string.Equals(kind, "question", StringComparison.Ordinal)) replacements.Add(("kind", Curia.Tests.Shared.Resigner.Text(kind)));
            if (!string.Equals(board, "b", StringComparison.Ordinal)) replacements.Add(("board", Curia.Tests.Shared.Resigner.Text(board)));
            if (parent is not null) replacements.Add(("parent", Curia.Tests.Shared.Resigner.Text(parent)));
            signed = Curia.Tests.Shared.Resigner.Replace(_agent, question!, [.. replacements]);
        }

        var canonical = Encoding.UTF8.GetString(signed.Canonical.Span);
        var basis = SpanCheckTests.Post(canonical, Datamarking.Render(canonical, MarkingMode.None), MarkingMode.None);
        return basis with
        {
            Provenance = basis.Provenance with { Author = _agentId },
            PostId = string.Create(CultureInfo.InvariantCulture, $"01J0SCREEN000000000000{index:D4}"),
            Kind = kind,
            Board = board,
            Parent = parent,
            Signature = signed.Signature,
            Digest = signed.PrefixedDigest,
            LogIndex = logIndex,
        };
    }

    /// <summary>The parent a post of a kind that needs one is signed under and served with when the fixture names none.</summary>
    internal const string DefaultParent = "01J0SCREENPARENT0000000000";

    /// <summary>A question of this title, built and signed or refused as <see cref="SubmissionBuilder.Build"/> does it.</summary>
    internal Curia.Domain.Primitives.Result<SignedSubmission> Build(string title) =>
        SubmissionBuilder.Build(_agent, new PostDraft { Kind = PostKind.Question, Board = "b", Title = title, Body = "A body." }, DateTimeOffset.UnixEpoch);

    internal Curia.Canon.Jws.IAgentSigner Signer => _agent.Signer;

    /// <summary>The key set, with the status words a fact names; none for the default, which is a key set that states none.</summary>
    internal ImmutableArray<ForumJwk> Jwks(
        string? status = null, long? retiredAt = null, long? compromisedAt = null, long? disputedFrom = null)
    {
        using var key = _agent.ExportPublicKey();
        var p = key.ExportParameters(includePrivateParameters: false);
        return
        [
            new ForumJwk(
                "EC", "P-256", "ES256", _kid, Base64Url.EncodeToString(p.Q.X!), Base64Url.EncodeToString(p.Q.Y!), null, null,
                Status: status, RetiredLogIndex: retiredAt, CompromisedLogIndex: compromisedAt, DisputedFrom: disputedFrom),
        ];
    }

    internal static Passage Passage(ProvenancePost post, ImmutableArray<ForumJwk> jwks) => new(post, SignatureCheck.Verify(post, jwks));

    public void Dispose()
    {
        _agent.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
