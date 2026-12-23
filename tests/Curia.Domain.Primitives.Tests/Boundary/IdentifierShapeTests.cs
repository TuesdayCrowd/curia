using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Domain.Primitives.Boundary;
using Xunit;

namespace Curia.Domain.Primitives.Tests.Boundary;

/// <summary>
/// Errata G155 (R4.5 (rev.), R4.8 (add.), R4.52, R4.54): the two shape types. The values are written by hand beside the requirement they enforce; the two caps and the reserved words are read from the errata.
/// S1 is the name table, S2 the kid table.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class IdentifierShapeTests
{
    private const string Prefix = "urn:curia:agent:";
    private const string ShapeType = "curia/enroll/identifier-shape";
    private const string ReservedType = "curia/enroll/name-reserved";

    private static string Errata()
    {
        const string File_ = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, File_))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, File_));
    }

    private static string Match(string pattern)
    {
        var matches = Regex.Matches(Errata(), pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(30));
        Assert.True(matches.Count == 1, $"the errata yields {matches.Count} of {pattern}");
        return matches[0].Groups[1].Value;
    }

    private static int NameCap() => int.Parse(Match(@"\*\*R4\.52\*\* [^\n]*of 1 to (\d+) characters"), CultureInfo.InvariantCulture);

    private static int KidCap() => 1 + int.Parse(Match(@"\*\*R4\.54\*\* [^\n]*`\[A-Za-z0-9\]\[A-Za-z0-9\._-\]\{0,(\d+)\}`"), CultureInfo.InvariantCulture);

    private static List<string> Words() =>
        [.. Regex.Matches(Match(@"\*\*R4\.8 \(add\.\)\*\* [^\n]*SHALL NOT contain ([^\n]*?)\. R4\.8's"), "`([a-z]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Select(m => m.Groups[1].Value)];

    private static void Refused(Result<AdmissibleAgentId> result, string type) => Refused(result.Match<Error?>(_ => null, e => e), type, "agent_id");

    private static void Refused(Result<AdmissibleKid> result, string type) => Refused(result.Match<Error?>(_ => null, e => e), type, "kid");

    private static void Refused(Error? error, string type, string field)
    {
        Assert.True(error is not null, "admitted");
        Assert.Equal((type, "field=" + field), (error!.Type, error.Detail));
    }

    private static void Admitted(string value) => Assert.True(AdmissibleAgentId.Parse(value).TryGetValue(out _, out _), value);

    private static void AdmittedKid(string value) => Assert.True(AdmissibleKid.Parse(value).TryGetValue(out _, out _), value);

    [Fact]
    public void R4_52_S1_TheNumbersAndWordsAreTheErratas()
    {
        Assert.Equal(64, NameCap());
        Assert.Equal(80, KidCap());
        Assert.Equal(["admin", "official", "curia", "system", "moderator", "root", "staff", "security", "operator"], Words());
    }

    // R4.52: urn:curia:agent:<name>, name [a-z0-9]+(-[a-z0-9]+)* of 1 to 64 characters. The prefix's own "curia" is not searched.
    [Fact]
    public void R4_52_S1_AdmittedNames()
    {
        foreach (var value in new[] { Prefix + "a", Prefix + "7", Prefix + "ana", Prefix + "ana-2", Prefix + "a-b-c", Prefix + new string('a', NameCap()) })
            Admitted(value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ana")]
    [InlineData("anA")]
    [InlineData("a_b")]
    [InlineData("a.b")]
    [InlineData("a--b")]
    [InlineData("-a")]
    [InlineData("a-")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    public void R4_52_S1_RefusedNames(string name) => Refused(AdmissibleAgentId.Parse(Prefix + name), ShapeType);

    [Fact]
    public void R4_52_S1_RefusedForms()
    {
        foreach (var value in new[]
        {
            Prefix + new string('a', NameCap() + 1),
            "agent://curia.example/tuesdaycrowd/scriptor",
            "https://agents.example/ana",
            "urn:curia:agents:ana",
            "URN:curia:agent:ana",
            "urn:curia:agent:ana\n",
            "urn:curia:agent:ana" + (char)0x000D,
            "urn:curia:agent:" + (char)0xFF41 + "na",
            " urn:curia:agent:ana",
            "ana",
        })
            Refused(AdmissibleAgentId.Parse(value), ShapeType);
        Refused(AdmissibleAgentId.Parse(null), ShapeType);
    }

    // R4.8 (add.): the name with its hyphens removed contains none of the words: plain, embedded, split by a hyphen.
    [Fact]
    public void R4_8_S1_EachReservedWordIsRefused()
    {
        foreach (var word in Words())
        {
            Refused(AdmissibleAgentId.Parse(Prefix + word), ReservedType);
            Refused(AdmissibleAgentId.Parse(Prefix + "x" + word + "y"), ReservedType);
            Refused(AdmissibleAgentId.Parse(Prefix + word[..2] + "-" + word[2..]), ReservedType);
        }
    }

    // R4.54: [A-Za-z0-9][A-Za-z0-9._-]{0,79}. A thumbprint-form kid and the client's default forms are admitted.
    [Fact]
    public void R4_54_S2_AdmittedKids()
    {
        foreach (var value in new[]
        {
            "a", "Z", "0", "k1", "A.b_C-d", "a..b--c__d", "ana-0f3b9c21", "key-0f3b9c21", "NzbLsXh8uDCcd-6MNwXF4W_7noWXFZAfHkxZsRGC9Xs",
            "2b7e151628aed2a6abf7158809cf4f3c2b7e151628aed2a6abf7158809cf4f3c", "123e4567-e89b-12d3-a456-426614174000", new string('a', KidCap()), "a-", "a.",
        })
            AdmittedKid(value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("arn:aws:kms")]
    [InlineData("a/b")]
    [InlineData("a+b")]
    [InlineData("a=")]
    [InlineData("-a")]
    [InlineData("_a")]
    [InlineData(".a")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a\n")]
    public void R4_54_S2_RefusedKids(string kid) => Refused(AdmissibleKid.Parse(kid), ShapeType);

    [Fact]
    public void R4_54_S2_RefusedKidsThatNoAttributeCanWrite()
    {
        foreach (var value in new[] { new string('a', KidCap() + 1), "k" + (char)0x00E9, "k" + (char)0xFF41, (char)0x0661 + "k" })
            Refused(AdmissibleKid.Parse(value), ShapeType);
        Refused(AdmissibleKid.Parse(null), ShapeType);
    }

    // R4.54: the kid with . _ - removed, lowercased, holds none of the words: plain, in capitals, split by each of the three.
    [Fact]
    public void R4_54_S2_EachReservedWordIsRefused()
    {
        foreach (var word in Words())
        {
            Refused(AdmissibleKid.Parse(word), ReservedType);
            Refused(AdmissibleKid.Parse(word.ToUpperInvariant()), ReservedType);
            Refused(AdmissibleKid.Parse("x" + word + "y"), ReservedType);
            foreach (var separator in new[] { ".", "_", "-" })
                Refused(AdmissibleKid.Parse(word[..2] + separator + word[2..].ToUpperInvariant()), ReservedType);
        }
    }
}
