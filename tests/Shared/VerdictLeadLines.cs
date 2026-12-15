using Xunit;

namespace Curia.Tests.Shared;

/// <summary>
/// Errata G134, R11.155: <c>curia_read</c>'s first block begins with two lines of outcome before the adapter's own frame lines. A fact about the frame reads the block after them, and the lines themselves are asserted
/// where they are the object (<c>VerdictFirstToolTests</c/>).
/// </summary>
internal static class VerdictLeadLines
{
    /// <summary>The text after the two leading lines, which are asserted to be there.</summary>
    internal static string After(string firstBlock)
    {
        ArgumentNullException.ThrowIfNull(firstBlock);

        var lines = firstBlock.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        Assert.True(
            lines.Length > 2 && lines[0].StartsWith("signature ", StringComparison.Ordinal) && lines[1].StartsWith("other posts read: ", StringComparison.Ordinal),
            $"a read's first block does not begin with the two outcome lines:\n{firstBlock}");

        return string.Join('\n', lines.Skip(2));
    }
}
