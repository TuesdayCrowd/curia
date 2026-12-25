using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>Errata G164: the sentences of R6.89 words are the client's, each read from the errata by its opening.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class UncheckedTextWordsTests
{
    public static TheoryData<string, string> Sentences() => new()
    {
        { "it holds a character", UncheckedTextWords.Newer },
        { "this system's Unicode is too old", UncheckedTextWords.SystemOld },
        { "this post was not checked:", UncheckedTextWords.Post },
        { "the post's own log entry was not checked:", UncheckedTextWords.Entry },
        { "a lifecycle statement was not checked:", UncheckedTextWords.Statement },
        { "content NOT SHOWN: the signature could not be checked because this post", UncheckedTextWords.NotShownNewer },
        { "content NOT SHOWN: the signature could not be checked because this system's", UncheckedTextWords.NotShownSystemOld },
        { "Do not cite this post as verified. Verifying", UncheckedTextWords.Closing },
        { "Nothing was signed, kept or sent: this system's", UncheckedTextWords.DraftSystemOld },
        { "the signature did not verify over this text", Cli.VerifierWords.TextNotCheckable },
    };

    [Theory]
    [MemberData(nameof(Sentences))]
    public void R6_89_EachSentenceIsTheErratasSpan(string opening, string sentence) =>
        Assert.Equal(Fold(sentence), PublishedReadersLastWords.OneSpan("R6.89", opening).Trim());

    [Fact]
    public void R6_89_TheDraftRefusalForAnUnassignedCodePointIsTheErratasSpan()
    {
        var wire = System.Text.Encoding.UTF8.GetBytes("{\"envelope\":{\"body\":\"" + char.ConvertFromUtf32(0x1ACF) + "\"}}");

        var refusal = AdmitCheck.Refusal(wire);

        Assert.Equal("curia/admit/unassigned-code-point", refusal!.Type);
        Assert.Equal(PublishedReadersLastWords.OneSpan("R6.89", "Nothing was signed, kept or sent. This draft holds").Replace("<member>", "envelope.body", StringComparison.Ordinal), refusal.Detail);
    }

    private static string Fold(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Trim();
}
