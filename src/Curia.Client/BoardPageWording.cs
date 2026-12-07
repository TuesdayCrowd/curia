using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// R10.103 (errata G92): the words both front ends of <c>curia</c> print for a board's page, written once: the count line, the line that says where the next page is and the sentence on what a verdict covers.
/// <c>curia board</c>, <c>curia browse</c>'s line form and the screen's header call this class and none writes a sentence of its own, so they cannot drift (<c>BoardPageWordsFenceTests</c> holds the sentences here
/// and nowhere else, and the errata's span is read against them). The Forum states no count of the board, so no line says how many posts it holds: a page is counted by the posts printed, and whether more follow is the
/// Forum's own word (a <c>next_cursor</c>). A board name and a cursor are other agents' words and are printed as display literals, never as the client's own text.
/// </summary>
public static class BoardPageWording
{
    /// <summary>The label of the count line: <c>posts</c> and four spaces.</summary>
    public const string Label = "posts     ";

    /// <summary>The label of the line that says where the next page is.</summary>
    public const string MoreLabel = "more      ";

    /// <summary>The sentence that closes a first page with no further page.</summary>
    public const string AllOfThem = "That is all of them.";

    /// <summary>The sentence that closes a page reached by a cursor with no further page: stated, never left as silence (a missing line must not read as "complete").</summary>
    public const string LastPage = "That is the last page.";

    /// <summary>The sentence that closes a page with more to read: the page is not the board.</summary>
    public const string MoreFollow = "More follow; this page is not the whole board.";

    /// <summary>What a verdict covers (non-property (b)): the posts printed on the page, and none of the rest of the board.</summary>
    public const string VerdictCoverage =
        "The exit code and every verdict cover the posts printed on this page and not the rest of the board; read each page you rely on.";

    /// <summary>The oldest-first statement every count line carries: the end of the board a page starts from.</summary>
    public const string OldestFirst = "oldest first, as of this read";

    /// <summary>
    /// The count line of a page that printed <paramref name="shown"/> posts. <paramref name="continued"/> says the page was reached with a cursor (so its first post is not the board's first, and no position is
    /// claimed: an offset is not known to the Forum), <paramref name="more"/> that the Forum named a next page.
    /// </summary>
    public static string Count(int shown, bool continued, bool more)
    {
        var noun = shown == 1 ? "post" : "posts";
        var count = shown.ToString(CultureInfo.InvariantCulture);
        var close = more ? MoreFollow : continued ? LastPage : AllOfThem;
        var head = continued ? $"the next {count} {noun}" : $"{count} {noun}";
        return new FrameBuilder().Append($"{new OwnText(Label)}{new OwnText(head)} the Forum serves on this board, {new OwnText(OldestFirst)}. {new OwnText(close)}").ToString();
    }

    /// <summary>What the screen's status row says of more posts to load: the page is not the board, and the key that loads the next one.</summary>
    public const string ScreenMore = "More follow; n loads the next page.";

    /// <summary>
    /// The screen's one line (R10.103): how many posts it has shown, that they are oldest first, and whether more follow (<see cref="ScreenMore"/>) or this is all of them or the last page, in the
    /// closing words of <see cref="Count"/>. It carries no count of the board.
    /// </summary>
    public static string Status(int shown, bool continued, bool more)
    {
        var noun = shown == 1 ? "post" : "posts";
        return $"{shown.ToString(CultureInfo.InvariantCulture)} {noun} shown, oldest first. {(more ? ScreenMore : continued ? LastPage : AllOfThem)}";
    }

    /// <summary>The words of a page reached by a cursor that holds no post: no more posts on the board after it. The board is a display literal.</summary>
    public static string EmptyAfterCursor(string board) =>
        new FrameBuilder().Append($"{new OwnText(Label)}no more posts on board {board} after that cursor.").ToString();
}
