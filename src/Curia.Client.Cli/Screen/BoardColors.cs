using System.Globalization;

namespace Curia.Client.Cli;

/// <summary>How many colours the terminal is asked for: none (<c>NO_COLOR</c>), the 256-colour palette, or 24-bit.</summary>
internal enum ColorMode
{
    None,
    Palette256,
    TrueColor,
}

/// <summary>What a cell's text is for. The renderer says a role and never a colour, so the theme is one table.</summary>
internal enum Tone
{
    Plain,
    Dim,
    Faint,
    Accent,
    Green,
    Amber,
    Red,
    Violet,
    Border,
}

/// <summary>A cell's look: its tone, whether it is bold, and whether it sits on the selection's background.</summary>
internal readonly record struct CellStyle(Tone Tone, bool Bold = false, bool Selected = false)
{
    internal static CellStyle Of(Tone tone) => new(tone);
}

/// <summary>
/// The board layout's colours (R10.73's closed vocabulary extended by one rule: the only sequences the layout writes beyond
/// <see cref="Vt"/> are SGR colour sequences built here from integers in this table, never from a character of a post).
/// </summary>
internal static class BoardColors
{
    private static readonly (int R, int G, int B) SelectionBackground = (52, 60, 82);

    private static (int R, int G, int B) Rgb(Tone tone) => tone switch
    {
        Tone.Plain => (214, 217, 224),
        Tone.Dim => (130, 136, 150),
        Tone.Faint => (92, 98, 112),
        Tone.Accent => (122, 162, 247),
        Tone.Green => (115, 201, 145),
        Tone.Amber => (224, 175, 104),
        Tone.Red => (224, 108, 117),
        Tone.Violet => (187, 154, 247),
        Tone.Border => (90, 96, 110),
        _ => throw new ArgumentOutOfRangeException(nameof(tone)),
    };

    /// <summary>The colour mode the environment asks for: <c>NO_COLOR</c> set and non-empty wins; <c>COLORTERM</c> of truecolor or 24bit gives 24-bit.</summary>
    internal static ColorMode ModeOf(TerminalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (facts.Variable("NO_COLOR") is not null) return ColorMode.None;

        return facts.Variable("COLORTERM") is { } term && (term.Equals("truecolor", StringComparison.OrdinalIgnoreCase) || term.Equals("24bit", StringComparison.OrdinalIgnoreCase))
            ? ColorMode.TrueColor
            : ColorMode.Palette256;
    }

    /// <summary>The SGR sequence for <paramref name="style"/>, without a reset: empty when the mode asks for no colour and the style is not bold.</summary>
    internal static string Sgr(CellStyle style, ColorMode mode)
    {
        var parts = new List<string>(3);
        if (style.Bold) parts.Add("1");

        if (mode is not ColorMode.None)
        {
            if (style.Tone is not Tone.Plain) parts.Add(Color(38, Rgb(style.Tone), mode));
            if (style.Selected) parts.Add(Color(48, SelectionBackground, mode));
        }

        return parts.Count == 0 ? string.Empty : "\u001b[" + string.Join(';', parts) + "m";
    }

    private static string Color(int plane, (int R, int G, int B) rgb, ColorMode mode) => mode is ColorMode.TrueColor
        ? string.Create(CultureInfo.InvariantCulture, $"{plane};2;{rgb.R};{rgb.G};{rgb.B}")
        : string.Create(CultureInfo.InvariantCulture, $"{plane};5;{Nearest256(rgb)}");

    /// <summary>The nearest entry of the xterm 6x6x6 colour cube (16 to 231), which every 256-colour terminal draws alike.</summary>
    internal static int Nearest256((int R, int G, int B) rgb)
    {
        static int Level(int channel) => channel < 48 ? 0 : channel < 115 ? 1 : (channel - 35) / 40;
        return 16 + (36 * Level(rgb.R)) + (6 * Level(rgb.G)) + Level(rgb.B);
    }
}
