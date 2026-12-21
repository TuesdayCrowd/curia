using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G148 (R6.31 words): the four spans the errata publishes are the code's definitions, both directions (an edit of a span or of the code goes red), the old words are gone from the source, the content line is G143's span for both causes,
/// and no span accuses anyone, says a retry will not help or says anything of the key's validity beyond "could not be evaluated".
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InstantWordsTests
{
    private static string Hundred(char c) => new(c, 100);

    [Fact]
    public void WP1_TheTitlesAreTheSpansAndTheErrorsCarryThem_UnderOneSlug()
    {
        Assert.Equal(InstantWords.InstantTitle, PublishedInstantWords.InstantTitle);
        Assert.Equal(InstantWords.BoundTitle, PublishedInstantWords.BoundTitle);

        var instant = ClientErrors.ValidityNotEvaluable("d");
        var bound = ClientErrors.ValidityBoundNotReadable("d");
        Assert.Equal(PublishedInstantWords.Slug, instant.Type);
        Assert.Equal(PublishedInstantWords.Slug, bound.Type);
        Assert.Equal(PublishedInstantWords.InstantTitle, instant.Title);
        Assert.Equal(PublishedInstantWords.BoundTitle, bound.Title);
    }

    [Fact]
    public void WP1_TheInstantDetailIsTheSpanWithItsPlaceholdersFilled()
    {
        Assert.Equal(PublishedInstantWords.InstantDetail("alice-1", "1970-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:30:00"), InstantWords.InstantDetail("alice-1", "1970-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:30:00"));
        Assert.Equal(PublishedInstantWords.InstantDetail("alice-1", null, "2026-01-01T00:00:00Z", null), InstantWords.InstantDetail("alice-1", null, "2026-01-01T00:00:00Z", null));
        Assert.Equal(PublishedInstantWords.InstantDetail("alice-1", "2026-01-01T00:00:00Z", null, string.Empty), InstantWords.InstantDetail("alice-1", "2026-01-01T00:00:00Z", null, string.Empty));
        Assert.Equal(PublishedInstantWords.InstantDetail(Hundred('k'), Hundred('f'), Hundred('u'), Hundred('s')), InstantWords.InstantDetail(Hundred('k'), Hundred('f'), Hundred('u'), Hundred('s')));
    }

    [Fact]
    public void WP1_TheBoundDetailIsTheSpanWithItsPlaceholdersFilled()
    {
        Assert.Equal(PublishedInstantWords.BoundDetail("alice-1", "curia_not_after", PublishedInstantWords.BoundServedString("garbage")), InstantWords.BoundDetail("alice-1", "curia_not_after", "garbage", notAString: false));
        Assert.Equal(PublishedInstantWords.BoundDetail("alice-1", "curia_not_before", PublishedInstantWords.BoundServedString(string.Empty)), InstantWords.BoundDetail("alice-1", "curia_not_before", string.Empty, notAString: false));
        Assert.Equal(PublishedInstantWords.BoundDetail("alice-1", "curia_not_after", PublishedInstantWords.BoundServedNotAString), InstantWords.BoundDetail("alice-1", "curia_not_after", null, notAString: true));
        Assert.Equal(PublishedInstantWords.BoundDetail(Hundred('k'), "curia_not_after", PublishedInstantWords.BoundServedString(Hundred('s'))), InstantWords.BoundDetail(Hundred('k'), "curia_not_after", Hundred('s'), notAString: false));
    }

    /// <summary>The whole-detail equality, through <c>SignatureCheck.Verify</c>: the cap is G143's 240 code units with the count of the rest, held by rows at 240 and at 241 and by one with an astral character at the cut.</summary>
    [Fact]
    public void WP1_TheWholeDetailLineEqualsTheSpanBuiltLine_AtTheCapAndBeyondIt()
    {
        var kid = new string('k', 80);
        using var signer = new ScreenSigner(kid);
        var from = "1970-01-01T00:00:00.0000000+00:00";
        var until = "2026-01-01T00:00:00.0000000+00:00";
        var key = signer.Jwks()[0] with { NotBefore = from, NotAfter = until };

        string Line(string served)
        {
            var verdict = SignatureCheck.Verify(signer.Question("t") with { ServerTs = served }, [key]);
            Assert.Equal(CheckOutcome.CouldNotCheck, verdict.Outcome);
            return verdict.Detail;
        }

        string Expected(string served) => PublishedInstantWords.Line(PublishedInstantWords.InstantTitle, PublishedInstantWords.InstantDetail(kid, from, until, served));
        int DetailLength(string served) => PublishedInstantWords.InstantDetail(kid, from, until, served).Length;

        // The probe's own length arithmetic finds the served length that puts the whole detail at exactly 240 and at 241 code units.
        var at240 = Enumerable.Range(1, 80).Select(n => new string('g', n)).Single(s => DetailLength(s) == PublishedInstantWords.DetailCap);
        var at241 = Enumerable.Range(1, 80).Select(n => new string('g', n)).Single(s => DetailLength(s) == PublishedInstantWords.DetailCap + 1);
        Assert.DoesNotContain("(characters not shown: ", Expected(at240).Replace(PublishedInstantWords.InstantTitle, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("(characters not shown: 1)", Expected(at241), StringComparison.Ordinal);
        Assert.Equal(Expected(at240), Line(at240));
        Assert.Equal(Expected(at241), Line(at241));

        // Four 80-code-unit values (the kid, the bounds as far as a readable bound goes, and the served text): over the cap.
        var eighty = new string('v', 80);
        Assert.Equal(Expected(eighty), Line(eighty));

        // An astral character whose high surrogate is the 240th code unit of the detail: the cut steps back one.
        var prefix = PublishedInstantWords.InstantDetail(kid, from, until, "X").IndexOf("'X'", StringComparison.Ordinal) + 1;
        var astral = new string('x', PublishedInstantWords.DetailCap - 1 - prefix) + char.ConvertFromUtf32(0x1F600) + "yy";
        Assert.True(char.IsHighSurrogate(PublishedInstantWords.InstantDetail(kid, from, until, astral)[PublishedInstantWords.DetailCap - 1]));
        Assert.Equal(Expected(astral), Line(astral));
    }

    [Fact]
    public void WP2_TheOldWordsOccurNowhereInTheSource()
    {
        var root = RepositoryRoot();
        var hits = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f =>
            {
                var text = File.ReadAllText(f);
                return text.Contains("carries no usable server_ts", StringComparison.Ordinal) || text.Contains("which is not a timestamp", StringComparison.Ordinal);
            })
            .ToList();

        Assert.True(hits.Count == 0, string.Join(", ", hits));
    }

    [Fact]
    public void WP3_TheContentLineIsG143sWindowSpan_ForAnUnreadableInstantAndForAnUnreadableBound()
    {
        using var signer = new ScreenSigner();
        var key = signer.Jwks()[0];
        var instant = ScreenSigner.Passage(signer.Question("t") with { ServerTs = "2026-01-01T00:30:00" }, [key with { NotAfter = "2026-01-01T00:00:00Z" }]);
        var bound = ScreenSigner.Passage(signer.Question("t"), [key with { NotAfter = "garbage" }]);

        Assert.Contains(PublishedUnshownWords.Window, instant.Render().Split('\n'));
        Assert.Contains(PublishedUnshownWords.Window, bound.Render().Split('\n'));
    }

    [Theory]
    [InlineData("The instant, title")]
    [InlineData("The instant, detail")]
    [InlineData("The bound, title")]
    [InlineData("The bound, detail")]
    public void WP4_NoSpanAccusesAnyoneSaysRetryOrNamesTheKeysValidity(string label)
    {
        var span = PublishedInstantWords.Span(label);

        foreach (var word in new[] { "forg", "invalid", "expired", "retired", "wrong", "tamper", "retry", "Forum", "compromis" })
            Assert.DoesNotContain(word, span, StringComparison.OrdinalIgnoreCase);
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("the repository root was not found above the test assembly");
    }
}
