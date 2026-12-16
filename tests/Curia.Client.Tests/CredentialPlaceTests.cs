using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CsCheck;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// R10.130 and R11.158 (errata G137), probes RCF1 to RCF8: a refused credential names its field and, in a member of several lines, the line. The expected place is what the test planted, never read back
/// from the code under test; the secret is built at run time (no credential literal is in this file); the oracle for "no echo" is the planted strings themselves. The words are read from the errata.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class CredentialPlaceTests : IDisposable
{
    private const string Author = "https://agents.example/alice";
    private static readonly DateTimeOffset When = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] PlantedWords = ["é", "😀", "日本", "qzxv", "wvkj", "plmh", "jrtq", "fghz", "kdsn", "bnvc", "xwrt"];

    // Pieces that stress the map: escapes, multi-byte text, a surrogate pair, a decomposed pair NFC folds, a backslash, a quote, a tab.
    private static readonly string[] Pieces = [" ", "\n", "\n", "\"", "\\", "\t", "é", "😀", "日本", "e\u0301", "qzxv", "wvkj", "plmh", "jrtq", "fghz", "kdsn", "bnvc", "xwrt"];

    private readonly RecordingForum _forum = new();
    private readonly string _home;

    public CredentialPlaceTests() => _home = CuriaCli.NewHome(_forum.Address);

    public void Dispose()
    {
        _forum.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Built at run time, as the existing screener tests do: no literal credential in a tracked file.
    private static string CloudKey() => "AKIA" + "IOSFODNN7" + "EXAMPLE";

    private static string Token() => "ghp_" + "A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8";

    private static string Fold(string text) => Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    private static PostDraft Question(string title = "qzxv wvkj", string body = "plmh jrtq", string[]? tags = null, Reference[]? refs = null, string? rationale = null) => new()
    {
        Kind = PostKind.Question,
        Board = "general",
        Title = title,
        Body = body,
        Tags = [.. tags ?? ["fghz"]],
        Refs = [.. refs ?? []],
        NotDuplicate = rationale is null ? null : true,
        DuplicateRationale = rationale,
    };

    private static (string Category, string Place, int HitCount) Refused(PostDraft draft)
    {
        var error = SubmissionBuilder.LocalRefusal(Author, draft, When);
        Assert.NotNull(error);
        Assert.True(ClientErrors.IsCredentialMaterial(error), $"expected a credential refusal, found {error.Type}: {error.Title}");

        // Nothing but the published words and the category, offset and place: one stray byte of the match anywhere in the title or the detail is red.
        Assert.Equal("Credential material detected in the content; nothing was sent. " + PublishedPr2Words.CredentialTitleInstruction(), error.Title);
        var detail = error.Detail ?? string.Empty;
        var hits = detail.Split(", ");
        var match = Regex.Match(hits[0], @"^(\w+)@\d+ \((.*)\)$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.True(match.Success, $"expected 'Category@offset (place)', found: {detail}");
        return (match.Groups[1].Value, match.Groups[2].Value, hits.Length);
    }

    // ---- RCF1: the planted field and line, by a generator ---------------------------------------------------------------

    private enum Field { Title, Body, Tag, Reference, Rationale }

    private static readonly Gen<string> Segment = Gen.Int[0, Pieces.Length - 1].Select(i => Pieces[i]);

    private static readonly Gen<string> Text = Segment.List[0, 25].Select(parts => string.Concat(parts));

    private static int LineOf(string prefix) => 1 + prefix.Count(c => c == '\n');

    /// <summary>RCF1: over every field, a synthetic credential planted at a random place in random text (escapes, multi-byte, a surrogate pair, NFC-changing characters) is placed in the field and on the line the test planted it, and the place is the only thing added.</summary>
    [Fact]
    public void R10_130_RCF1_TheFieldAndLineAreTheOnesThePlantedSecretWentTo()
    {
        var gen = Gen.Select(Gen.Int[0, 4], Gen.Int[0, 1], Text, Text, Gen.Int[0, 2], (f, which, prefix, suffix, extra) => (Field: (Field)f, Cloud: which == 0, Prefix: prefix, Suffix: suffix, Extra: extra));
        gen.Sample(
            c =>
            {
                var secret = c.Cloud ? CloudKey() : Token();
                string expectedField;
                int? expectedLine = null;
                PostDraft draft;
                switch (c.Field)
                {
                    case Field.Title:
                        var tprefix = c.Prefix.Replace("\n", " ", StringComparison.Ordinal).Replace("\t", " ", StringComparison.Ordinal);
                        draft = Question(title: "z" + tprefix + " " + secret + " " + c.Suffix.Replace("\n", " ", StringComparison.Ordinal).Replace("\t", " ", StringComparison.Ordinal) + "z");
                        expectedField = "title";
                        break;
                    case Field.Body:
                        draft = Question(body: "z" + c.Prefix + " " + secret + " " + c.Suffix + "z");
                        expectedField = "body";
                        expectedLine = LineOf("z" + c.Prefix + " ");
                        break;
                    case Field.Tag:
                        var before = Enumerable.Range(0, c.Extra).Select(i => "bnvc" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
                        draft = Question(tags: [.. before, "wvkj-" + secret + "-plmh"]);
                        expectedField = $"tags[{c.Extra}]";
                        break;
                    case Field.Reference:
                        var refs = Enumerable.Range(0, c.Extra).Select(i => new Reference("url", "https://h.example/n" + i.ToString(CultureInfo.InvariantCulture), null)).ToList();
                        refs.Add(new Reference("url", "https://h.example/?q=" + secret, null));
                        draft = Question(refs: [.. refs]);
                        expectedField = $"refs[{c.Extra}].target";
                        break;
                    default:
                        draft = Question(rationale: "z" + c.Prefix + " " + secret + " " + c.Suffix + "z");
                        expectedField = "duplicate_rationale";
                        expectedLine = LineOf("z" + c.Prefix + " ");
                        break;
                }

                var refused = Refused(draft);
                var error = SubmissionBuilder.LocalRefusal(Author, draft, When)!;
                Assert.Equal(1, refused.HitCount);
                Assert.Equal(PublishedCredentialPlaceWords.Of(expectedField, expectedLine), refused.Place);

                // No byte of the secret, no 4-gram of it, and none of the post's other words, in anything the refusal says.
                var said = error.Title + "\n" + error.Detail;
                Assert.DoesNotContain(secret, said, StringComparison.Ordinal);
                for (var i = 0; i + 4 <= secret.Length; i++)
                    Assert.DoesNotContain(secret.Substring(i, 4), said, StringComparison.Ordinal);
                foreach (var planted in PlantedWords)
                    Assert.DoesNotContain(planted, said, StringComparison.Ordinal);
            },
            iter: 400);
    }

    // ---- RCF2: the cases of Task 0 item 3, fixed -----------------------------------------------------------------------

    [Theory]
    [InlineData("see KEY now", "body", 1)]
    [InlineData("first\nsecond\nthird KEY", "body", 3)]
    [InlineData("set \"token\": \"KEY\" ok", "body", 1)]
    [InlineData("é😀 日本語 \n\"KEY\"", "body", 2)]
    [InlineData("e\u0301e\u0301\nline two\n\tKEY", "body", 3)]
    [InlineData("a\\nb\nKEY", "body", 2)]
    public void R10_130_RCF2_EachCaseOfTheMapIsPlacedWhereItWasPlanted(string body, string field, int line)
    {
        ArgumentNullException.ThrowIfNull(body);
        var refused = Refused(Question(body: body.Replace("KEY", CloudKey(), StringComparison.Ordinal)));
        Assert.Equal(PublishedCredentialPlaceWords.Of(field, line), refused.Place);
    }

    /// <summary>RCF3: two hits in two fields are two entries, each with its own place, in the order of their offsets.</summary>
    [Fact]
    public void R10_130_RCF3_TwoHitsInTwoFieldsAreTwoPlaces()
    {
        var error = SubmissionBuilder.LocalRefusal(Author, Question(title: "t " + CloudKey(), body: "a\nb " + Token()), When)!;
        var hits = (error.Detail ?? string.Empty).Split(", ");
        Assert.Equal(2, hits.Length);
        Assert.EndsWith($"({PublishedCredentialPlaceWords.Of("body", 2)})", hits[0], StringComparison.Ordinal);
        Assert.EndsWith($"({PublishedCredentialPlaceWords.Of("title", null)})", hits[1], StringComparison.Ordinal);
    }

    // ---- RCF4: what the map cannot place is NOT STATED, and is never guessed --------------------------------------------

    /// <summary>RCF4: an offset at no string value (0, which is the opening brace; past the end; in a member name) is not placed, and the refusal says NOT STATED for it.</summary>
    [Fact]
    public void R10_130_RCF4_AnOffsetThatIsNoValueIsNotStated()
    {
        var canonical = Encoding.UTF8.GetBytes("{\"body\":\"hello\\nworld\",\"title\":\"t\"}");
        Assert.Null(CredentialPlaces.Of(canonical, 0));
        Assert.Null(CredentialPlaces.Of(canonical, canonical.Length + 5));
        Assert.Null(CredentialPlaces.Of(canonical, 3));  // inside the name "body"
        Assert.Null(CredentialPlaces.Of(canonical, -1));
        Assert.Equal(new CredentialPlace("body", 2), CredentialPlaces.Of(canonical, "{\"body\":\"hello\\nw".Length - 1));
        Assert.Equal(new CredentialPlace("title", null), CredentialPlaces.Of(canonical, "{\"body\":\"hello\\nworld\",\"title\":\"".Length));
        Assert.Equal(PublishedCredentialPlaceWords.NotStated(), CredentialWording.PlaceText(null));
    }

    /// <summary>RCF5: a post with no credential is unaffected, and a refusal that is not a credential's carries no place.</summary>
    [Fact]
    public void R10_130_RCF5_ACleanPostAndAnotherRefusalCarryNoPlace()
    {
        Assert.Null(SubmissionBuilder.LocalRefusal(Author, Question(body: "nothing secret here\nat all"), When));
        var other = SubmissionBuilder.LocalRefusal(Author, Question(tags: ["a,b"]), When);
        Assert.NotNull(other);
        Assert.False(ClientErrors.IsCredentialMaterial(other));
        Assert.DoesNotContain(" (in ", other.Detail ?? string.Empty, StringComparison.Ordinal);
    }

    // ---- RCF6: the CLI prints the place and the note ---------------------------------------------------------------------

    /// <summary>RCF6: the command prints the place beside the hit and the published note once, before the offset note, and none of the secret; a post with no credential is sent.</summary>
    [Fact]
    public async Task R11_158_RCF6_TheCommandPrintsThePlaceAndTheNote()
    {
        var file = Path.Combine(_home, "body.txt");
        var key = CloudKey();
        await File.WriteAllTextAsync(file, "first\nsecond\nthird " + key, Ct);
        var (exit, stdout, stderr) = await CuriaCli.RunAsync(_home, Ct, "ask", "--agent", "alice", "--board", "general", "--title", "A title", "--body-file", file, "--forum", _forum.Address.ToString());
        var said = Fold(stdout + stderr);

        Assert.Equal(3, exit);
        Assert.Contains($"({PublishedCredentialPlaceWords.Of("body", 3)})", said, StringComparison.Ordinal);
        Assert.Equal(1, Count(said, Fold(PublishedCredentialPlaceWords.Note())));
        Assert.True(said.IndexOf(Fold(PublishedCredentialPlaceWords.Note()), StringComparison.Ordinal) < said.IndexOf(Fold(PublishedPr2Words.CredentialOffsetNote()), StringComparison.Ordinal), "the place note comes before the offset note, which stays the last sentence before the reference sentence");
        Assert.Contains("rotate", said, StringComparison.Ordinal);
        Assert.DoesNotContain(key, said, StringComparison.Ordinal);
        Assert.Empty(_forum.Requests);
    }

    private static int Count(string haystack, string needle)
    {
        var count = 0;
        for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = haystack.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            count++;

        return count;
    }
}
