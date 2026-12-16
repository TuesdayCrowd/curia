using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Domain.Authorization;
using Curia.Domain.Primitives;
using Curia.Mcp;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G135 (R10.128 words, part a; register defect D136), the adapter's half: the sentences of the tier a first-send refusal names are the errata's published spans, byte for byte, and the same bytes the reference client's
/// own refusal prints (probe WAT2, whose other half is in <c>Curia.Client.Tests</c>). The oracle is the errata's span and Table 11's row, never the code a probe is about (RM9).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class TierCriteriaWordsTests
{
    private static Refusal Denied() => new(RefusalKind.Authorization, 403, new Error("curia/authz/denied", AccessPolicy.TitleFor("table-10/denied"), "table-10/denied tier=T0"));

    /// <summary>WAT2: for each tier the adapter's first-send refusal and the reference client's summary of the same refusal both hold the errata's one sentence, byte for byte.</summary>
    [Theory]
    [InlineData("T1", ResourceKind.Answer, ActionKind.Create)]
    [InlineData("T2", ResourceKind.Finding, ActionKind.Create)]
    public void WAT2_BothClientsPrintTheErratasSentenceForTheTierTheRefusalNames(string tier, ResourceKind resource, ActionKind action)
    {
        var sentence = PublishedWordsAfter15.TierSentence(tier);
        var refusal = Denied();

        Assert.Contains(sentence, ForumTools.WriteRefused(refusal, resource, action).Message, StringComparison.Ordinal);
        Assert.Contains(sentence, refusal.Summary, StringComparison.Ordinal);
    }

    /// <summary>WAT2b: the same sentence is what a tool's description says of the tier its row requires (the third place the sentence was written by hand).</summary>
    [Theory]
    [InlineData("T1", ResourceKind.Answer, ActionKind.Create)]
    [InlineData("T2", ResourceKind.Finding, ActionKind.Create)]
    public void WAT2b_TheTierSpanHoldsTheSameSentence(string tier, ResourceKind resource, ActionKind action) =>
        Assert.Contains(PublishedWordsAfter15.TierSentence(tier), TierSpan.For(resource, action), StringComparison.Ordinal);
}
