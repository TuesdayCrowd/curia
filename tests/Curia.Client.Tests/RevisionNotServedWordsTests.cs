using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G135 (R10.128 words, argument 4; the residual of ruling X15-21): a supersession statement over revisions the Forum lists by digest and does not serve must not tell the reader to read one. Probes WAT10 (the two states
/// the base capture used: a revision served, and one withheld) and WAT11 (the control: the sentence that is right is byte for byte as it was). The oracle for the not-served words is the errata's span; for the served state, the
/// sentence as it stood before this entry, written out whole.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class RevisionNotServedWordsTests
{
    private const string Digest = "sha256:68ece416e3d18d2a8bf1b2412825cfaef8e3e2cca464c94ad905a981f2f41e3b";
    private const string Id = "01M9YNBF0GDCPWE90EYSGD99S9";

    private static ImmutableArray<Successor> NotServed => [new Successor(Digest, null)];

    private static ImmutableArray<Successor> Served => [new Successor(Digest, Id)];

    /// <summary>WAT10: where the Forum serves no revision, the statement, the one-row form and the accepted answer's statement say none can be read from here and name recheck, and do not say to read one.</summary>
    [Fact]
    public void WAT10_ANotServedRevisionIsNotToBeRead()
    {
        var clause = PublishedWordsAfter15.RevisionNotServed();
        var texts = new[]
        {
            Supersession.Statement(NotServed).Text,
            Supersession.Row(NotServed)!.Value.Text,
            AnswerStanding.RevisionStatement("post \"x\"", NotServed).Text,
        };

        foreach (var text in texts)
        {
            Assert.Contains(clause, text, StringComparison.Ordinal);
            Assert.DoesNotContain("read the revision", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>WAT11: the control. Where a revision is served the sentence is byte for byte the one it was, the statement written out whole and the instruction to read intact; a mixed list counts as served.</summary>
    [Fact]
    public void WAT11_AServedRevisionKeepsTheSentenceByteForByte()
    {
        const string basis = "(the Forum's word: no signature covers this relation. The original is still served and its signature is checked above; read the revision before citing this post)";
        Assert.Equal(
            $"SUPERSEDED by 1 revision(s) of this post's author: \"{Digest}\" (post \"{Id}\") -- {basis}",
            Supersession.Statement(Served).Text);
        Assert.Equal($"superseded by \"{Digest}\" (post \"{Id}\") {basis}", Supersession.Row(Served)!.Value.Text);
        Assert.Equal(basis, Supersession.Basis);

        var mixed = Supersession.Statement([.. Served, new Successor("sha256:" + new string('b', 64), null)]).Text;
        Assert.Contains("read the revision before citing this post", mixed, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedWordsAfter15.RevisionNotServed(), mixed, StringComparison.Ordinal);
        Assert.Contains("read the revision before relying on it; the thread's asker can accept the revision with curia resolve <revision post id>", AnswerStanding.RevisionStatement("post \"x\"", Served).Text, StringComparison.Ordinal);
    }
}
