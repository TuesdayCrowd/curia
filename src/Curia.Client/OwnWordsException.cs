using System.Diagnostics.CodeAnalysis;

namespace Curia.Client;

/// <summary>
/// Errata G146: a refusal made before anything is sent whose page is the client's own words (a span of R10.139 words) and the exit it gives. Thrown where a Forum address is read (<c>ForumUri</c>, <c>enrol</c>), which several verbs share, and
/// caught at the top of <c>RunAsync</c>, which prints the words as they are (an exception's message would be written as a display literal).
/// </summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Thrown at two places and caught at one; it carries the words and the exit, and has no use without them.")]
public sealed class OwnWordsException(string words, int exit) : Exception(words)
{
    public string Words { get; } = words;

    public int Exit { get; } = exit;
}
