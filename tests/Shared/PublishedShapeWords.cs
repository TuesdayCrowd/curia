using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G155 (R4.52 words) and its numbers, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c>, never from the code a probe is about. A label that is missing or duplicated fails by name.
/// <c>&lt;name rule&gt;</c> and <c>&lt;kid rule&gt;</c> are filled from the same paragraph.
/// </summary>
internal static class PublishedShapeWords
{
    internal static string NameRule => Raw("Name rule");

    internal static string KidRule => Raw("Kid rule");

    internal static string ShapeRefused => Ruled("Next command, shape refused");

    internal static string ShapeRefusedSigner => Ruled("Next command, shape refused, signer");

    internal static string LocalIdentifierRefused => Ruled("Local identifier refused");

    internal static string LocalKidRefused => Ruled("Local kid refused");

    internal static string RotationKidRefused => Ruled("Rotation kid refused");

    internal static string HelpShape => Ruled("Help shape");

    internal static string ShapeTitle => Title("curia/enroll/identifier-shape");

    internal static string ReservedTitle => Title("curia/enroll/name-reserved");

    private static string Ruled(string label) => Raw(label).Replace("<name rule>", NameRule, StringComparison.Ordinal).Replace("<kid rule>", KidRule, StringComparison.Ordinal);

    private static string Raw(string label)
    {
        var lines = Lines();
        var start = lines.FindIndex(l => l.StartsWith("**R4.52 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R4.52 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R4.52 words.**");

        var text = string.Join(' ', lines.Skip(start).TakeWhile(l => l.Length > 0).Select(l => l.Trim()));
        return One(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", label);
    }

    private static string Title(string type) =>
        One(string.Join('\n', Lines()), "`" + Regex.Escape(type) + "` has the title `(?<span>[^`]+)`", "the title of " + type);

    private static string One(string text, string pattern, string what)
    {
        var matches = Regex.Matches(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(30));
        return matches.Count == 1 ? matches[0].Groups["span"].Value : throw new InvalidOperationException($"the errata yields {matches.Count} of {what}, expected one");
    }

    private static List<string> Lines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
