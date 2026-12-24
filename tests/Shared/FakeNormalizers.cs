namespace Curia.Tests.Shared;

/// <summary>Errata G164, T2: normalizers that behave as an older host's does, over the strings the host probe asks about.</summary>
internal static class FakeNormalizers
{
    /// <summary>Unicode 10.0 to 15.1: composes e and the acute accent and puts U+1DF9 before it; leaves the Kirat Rai pair of Unicode 16.0 as it is.</summary>
    internal static string Unicode15(string s) => BeforeUnicode10(s).Replace(Acute + Below, Below + Acute, StringComparison.Ordinal);

    /// <summary>Older than Unicode 10.0: composes e and the acute accent and does not know U+1DF9, so does not move it.</summary>
    internal static string BeforeUnicode10(string s) => s.Replace("e" + Acute, ((char)0x00E9).ToString(), StringComparison.Ordinal);

    private static string Acute => ((char)0x0301).ToString();

    private static string Below => ((char)0x1DF9).ToString();
}
