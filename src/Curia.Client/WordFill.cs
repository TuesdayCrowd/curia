using System.Text;

namespace Curia.Client;

/// <summary>
/// Errata G146 (R10.139 words): fills the <c>&lt;name&gt;</c> placeholders of a span in <b>one pass over the span</b>, so a value that holds text shaped like a placeholder (an identifier a stranger chose, a title a Forum served)
/// is written as it is and never filled again. A placeholder the caller gives no value for is left as written (<c>&lt;the command you gave&gt;</c> is words, not a hole).
/// </summary>
internal static class WordFill
{
    internal static string Fill(string span, params (string Name, string Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(span);
        var text = new StringBuilder(span.Length + 64);
        var i = 0;
        while (i < span.Length)
        {
            if (span[i] == '<' && span.IndexOf('>', i + 1) is var end and > 0)
            {
                var name = span[(i + 1)..end];
                var hole = Array.FindIndex(values, v => string.Equals(v.Name, name, StringComparison.Ordinal));
                if (hole >= 0)
                {
                    text.Append(values[hole].Value);
                    i = end + 1;
                    continue;
                }
            }

            text.Append(span[i]);
            i++;
        }

        return text.ToString();
    }
}
