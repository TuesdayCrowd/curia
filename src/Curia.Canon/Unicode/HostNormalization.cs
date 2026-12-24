using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Curia.Canon.Unicode;

/// <summary>
/// Errata G164, R11.182: what the host's normalizer does. .NET normalizes with the system's ICU library, and an older or absent one raises nothing, so it is judged by what it makes of three strings. The strings
/// are built from code points. The normalizer is a parameter so a test can stand in an older one.
/// </summary>
public static class HostNormalization
{
    /// <summary>The slug of the refusal, printed by every program that refuses.</summary>
    public const string Code = "curia/unicode/host-unsupported";

    /// <summary>What the Forum and <c>curia-operator</c> say (R11.182 words).</summary>
    public const string ForumRefusal = "This host's ICU library does not normalize text as Unicode 16.0 requires, so this program does not run. Run it on a host with ICU 76 or later, with .NET's globalization-invariant mode off.";

    /// <summary>What <c>curia</c> and <c>curia-mcp</c> say (R11.182 words).</summary>
    public const string ClientRefusal = "This host's ICU library is absent or too old to normalize text, so nothing is signed or verified here. Run it on a host with ICU 60 or later, with .NET's globalization-invariant mode off.";

    /// <summary>Whether the normalizer is present and of Unicode 10.0 or later: it composes e and the acute accent, and puts U+1DF9 (Unicode 10.0) before the acute accent on a q, which composes with neither.</summary>
    public static bool Normalizes(Func<string, string>? nfc = null) =>
        Gives(nfc, Of(0x0065, 0x0301), Of(0x00E9))
        && Gives(nfc, Of(0x0071, 0x0301, 0x1DF9), Of(0x0071, 0x1DF9, 0x0301));

    /// <summary>Whether it also composes as Unicode 16.0: the Kirat Rai pair U+16D67 U+16D67 is U+16D68.</summary>
    public static bool ComposesUnicode16(Func<string, string>? nfc = null) =>
        Normalizes(nfc) && Gives(nfc, Of(0x16D67, 0x16D67), Of(0x16D68));

    private static string Of(params int[] codePoints) => string.Concat(codePoints.Select(char.ConvertFromUtf32));

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "R11.182: a normalizer that throws for any reason is one the host does not have; the answer is the refusal.")]
    private static bool Gives(Func<string, string>? nfc, string input, string expected)
    {
        try
        {
            var made = nfc is null ? input.Normalize(NormalizationForm.FormC) : nfc(input);
            return string.Equals(made, expected, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
