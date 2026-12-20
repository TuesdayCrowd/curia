using System.Collections.Immutable;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// The rows of errata G143's case table as real passages: a post signed by a real key, served with a key set authored here. A "failed" row is a signature that does not verify
/// under a key the set names (never an absent key, trap 352); each row's set-up asserts its signature outcome before anything renders. States that an honest Forum does not
/// produce (rows 5 to 12 on a Forum that serves honestly) are built at the client's level here, which is what a hostile Forum or a keyless store writer could serve.
/// </summary>
internal static class UncheckedBodyRows
{
    internal const string Plant = "UB-PLANT-";

    internal sealed record Row(string Name, int Number, Passage Passage, CheckOutcome SignatureOutcome, bool Shown, string? Words, int Exit, string Marker);

    private static ProvenancePost WithRendering(ProvenancePost post, MarkingMode marking) =>
        post with { Rendered = Datamarking.Render(post.Canonical, marking), Provenance = post.Provenance with { Marking = marking, MarkingToken = marking == MarkingMode.Datamark ? Datamarking.DefaultControlToken : null } };

    internal static IReadOnlyList<Row> All(ScreenSigner signer, ScreenSigner donor, ScreenSigner other)
    {
        Row Make(int n, string name, Func<string, ProvenancePost> post, Func<ProvenancePost, Passage> passage, CheckOutcome outcome, bool shown, string? words, int exit)
        {
            var marker = Plant + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var p = post(marker);
            var rendered = passage(p);
            Assert.Contains(marker, p.Canonical, StringComparison.Ordinal);
            Assert.Contains(marker, p.Rendered, StringComparison.Ordinal);
            Assert.True(outcome == rendered.SignatureOutcome, $"row {n}: {rendered.SignatureOutcome}: {rendered.Verdict.Detail}");
            return new Row(name, n, rendered, outcome, shown, words, exit, marker);
        }

        ProvenancePost Honest(string marker, long? index = null) => signer.Question(marker, index);
        Passage Verify(ProvenancePost p, ImmutableArray<ForumJwk> jwks) => ScreenSigner.Passage(p, jwks);
        ProvenancePost Mismatched(ProvenancePost p) => p with { Rendered = Datamarking.Render(SpanCheckTests.Envelope("What the Forum would have a reader see."), MarkingMode.None) };
        ProvenancePost Tampered(string marker, long? index = null) => signer.Question(marker, index) with { Signature = signer.Question("another", 5, 1).Signature };

        var rows = new List<Row>
        {
            Make(1, "verified, honest span", m => Honest(m), p => Verify(p, signer.Jwks()), CheckOutcome.Verified, true, null, 0),
            Make(2, "verified, Forum span is not the rendering", m => Mismatched(Honest(m)) with { Rendered = Datamarking.Render(SpanCheckTests.Envelope("What the Forum would have a reader see. " + m), MarkingMode.None) }, p => Verify(p, signer.Jwks()), CheckOutcome.Verified, true, null, 6),
            Make(3, "disputed by the key set's window", m => Honest(m, 5), p => Verify(p, signer.Jwks("compromised", compromisedAt: 9, disputedFrom: 2)), CheckOutcome.Disputed, false, PublishedUnshownWords.Disputed, 9),
            Make(4, "disputed by the Forum's mark only", m => Honest(m, 5) with { Provenance = Honest(m, 5).Provenance with { DisputedByLogIndex = 3 } }, p => Verify(p, signer.Jwks()), CheckOutcome.Disputed, false, PublishedUnshownWords.Disputed, 9),
            Make(5, "failed: a signature that does not verify under a key the set names", m => Tampered(m), p => Verify(p, signer.Jwks()), CheckOutcome.Failed, false, PublishedUnshownWords.Failed, 6),
            Make(6, "failed: key out of window", m => Honest(m) with { ServerTs = "2026-08-16T12:00:00.0000000+00:00" }, p => Verify(p, [signer.Jwks()[0] with { NotAfter = "2026-01-01T00:00:00.0000000+00:00" }]), CheckOutcome.Failed, false, PublishedUnshownWords.Failed, 6),
            Make(7, "failed: key declared compromised at or before the post", m => Honest(m, 5), p => Verify(p, signer.Jwks("compromised", compromisedAt: 3, disputedFrom: 2)), CheckOutcome.Failed, false, PublishedUnshownWords.Failed, 6),
            Make(8, "failed: the signed envelope names another author", m => Honest(m) with { Provenance = Honest(m).Provenance with { Author = "https://agents.example/mallory" } }, p => Verify(p, signer.Jwks()), CheckOutcome.Failed, false, PublishedUnshownWords.Failed, 6),
            Make(9, "failed: the served form does not parse", m => Honest(m) with { Canonical = "not json " + m }, p => Verify(p, signer.Jwks()), CheckOutcome.Failed, false, PublishedUnshownWords.Failed, 6),
            Make(10, "could not be checked: the key set names no key with the kid", m => Honest(m), p => Verify(p, other.Jwks()), CheckOutcome.CouldNotCheck, false, PublishedUnshownWords.NoSuchKey, 8),
            Make(11, "could not be checked: the key set could not be fetched", m => Honest(m), p => new Passage(p, SignatureCheck.Unreachable(p, new Refusal(RefusalKind.Transport, 0, new Curia.Domain.Primitives.Error("curia/client/transport", "The Forum could not be reached", "connection refused")))), CheckOutcome.CouldNotCheck, false, PublishedUnshownWords.NotFetched, 8),
            Make(12, "could not be checked: the window cannot be evaluated", m => Honest(m) with { ServerTs = "not a time" }, p => Verify(p, [signer.Jwks()[0] with { NotBefore = "2026-01-01T00:00:00.0000000+00:00" }]), CheckOutcome.CouldNotCheck, false, PublishedUnshownWords.Window, 8),
        };
        return rows;
    }
}
