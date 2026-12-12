using System.Text;

namespace Curia.Client.Cli;

/// <summary>
/// The board layout's bytes (R10.73): one frame is the cursor address of each row, the row's cells with SGR colour sequences
/// from <see cref="BoardColors"/> between runs, and an erase to the end of the row. A cell that holds a control character is
/// a defect that throws, as in <see cref="ScreenWriter"/>. After a glyph a terminal may draw at a width other than the one
/// the grid assumed, the cursor is addressed again, so a misjudged width shifts nothing that follows.
/// </summary>
internal static class BoardWriter
{
    internal static ScreenBytes Serialize(CellGrid grid, ColorMode mode)
    {
        ArgumentNullException.ThrowIfNull(grid);

        var bytes = new StringBuilder();
        for (var y = 0; y < grid.Height; y++)
        {
            bytes.Append(Vt.Address(y + 1, 1)).Append(Vt.Plain);
            var last = CellStyle.Of(Tone.Plain);
            for (var x = 0; x < grid.Width; x++)
            {
                var cell = grid.At(x, y);
                if (cell.Glyph.Length == 0) continue;

                foreach (var character in cell.Glyph)
                {
                    if (char.IsControl(character))
                        throw new InvalidOperationException($"a cell holds a control character, U+{(int)character:X4}; a screen never writes one");
                }

                if (cell.Style != last)
                {
                    bytes.Append(Vt.Plain).Append(BoardColors.Sgr(cell.Style, mode));
                    last = cell.Style;
                }

                bytes.Append(cell.Glyph);
                if (cell.Risky && x + 1 < grid.Width)
                {
                    // The grid gave the glyph more cells than a narrow terminal draws it in: blank them (a cell left unwritten keeps what the
                    // last frame put there), then address the next cell, so a glyph drawn wider shifts nothing.
                    var cells = Width(grid, x, y);
                    bytes.Append(' ', cells - 1).Append(Vt.Address(y + 1, x + 1 + cells));
                }
            }

            bytes.Append(Vt.Plain).Append(Vt.EraseToEndOfRow);
        }

        return new ScreenBytes(bytes.ToString(), leaves: false);
    }

    /// <summary>The columns the glyph at <paramref name="x"/> was given: one, and one more for each empty cell after it.</summary>
    private static int Width(CellGrid grid, int x, int y)
    {
        var width = 1;
        while (x + width < grid.Width && grid.At(x + width, y).Glyph.Length == 0) width++;
        return width;
    }
}
