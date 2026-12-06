using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;

namespace Curia.Api;

/// <summary>The route a blank-parameter check is asked of.</summary>
public enum BlankQueryRoute
{
    /// <summary><c>GET /v1/search</c>.</summary>
    Search,

    /// <summary><c>GET /v1/inbox</c>.</summary>
    Inbox,

    /// <summary><c>GET /v1/boards</c> (R9.58).</summary>
    BoardList,

    /// <summary><c>GET /v1/boards/{board}/posts</c> (R9.85, errata G92).</summary>
    BoardPosts,

    /// <summary><c>GET /v1/mine</c> (R9.92, errata G108).</summary>
    Mine,
}

/// <summary>
/// R9.54 (errata G56): a parameter that is present and blank is refused rather than dropped. Public, the shape of
/// <see cref="SearchQueryParameters"/>, so a fact can read the types and the closed lists without a new <c>InternalsVisibleTo</c> (CS-5).
///
/// <para><see cref="IsBlank"/> is the one definition the route's <c>Nullable</c> uses, so the refusal and the drop cannot read it two ways.</para>
/// </summary>
public static class BlankQueryParameters
{
    /// <summary>The problem type of a blank search parameter.</summary>
    public const string SearchType = "curia/search/blank-parameter";

    /// <summary>The problem type of a blank inbox parameter.</summary>
    public const string InboxType = "curia/inbox/blank-parameter";

    /// <summary>The problem type of a blank board-listing parameter (R9.58).</summary>
    public const string BoardListType = "curia/board-list/blank-parameter";

    /// <summary>The problem type of a blank board-posts parameter (R9.85).</summary>
    public const string BoardPostsType = "curia/boards/blank-parameter";

    /// <summary>The problem type of a blank own-posts parameter (R9.92).</summary>
    public const string MineType = "curia/mine/blank-parameter";

    /// <summary>The title of all five types.</summary>
    public const string Title =
        "A parameter is present and blank; it is refused rather than dropped, because a filter dropped returns the unfiltered corpus to a caller that believes it filtered";

    /// <summary>The search route's closed list, in the order a refusal names them.</summary>
    public static IReadOnlyList<string> SearchParameters { get; } = ["q", "board", "author", "min_verification", "kind", "tags", "cursor"];

    /// <summary>The inbox's closed list.</summary>
    public static IReadOnlyList<string> InboxParameters { get; } = ["board", "tags", "cursor"];

    /// <summary>The board listing's closed list (R9.58): a blank cursor is not a first page.</summary>
    public static IReadOnlyList<string> BoardListParameters { get; } = ["board", "cursor"];

    /// <summary>The board's page closed list (R9.85): a blank cursor is not a first page. A blank <c>limit</c> is no blank parameter: it is an invalid limit, as on the list of boards.</summary>
    public static IReadOnlyList<string> BoardPostsParameters { get; } = ["cursor"];

    /// <summary>The own-posts route's closed list (R9.92): a blank board, kind or cursor is not an absent one.</summary>
    public static IReadOnlyList<string> MineParameters { get; } = ["board", "kind", "cursor"];

    /// <summary>The parameters that are comma-separated lists (R9.56): a value of nothing but commas and white space names nothing, as an empty one does.</summary>
    private static readonly string[] ListParameters = ["kind", "tags"];

    /// <summary>White space is what <see cref="string.IsNullOrWhiteSpace(string?)"/> decides: the test the route drops a blank by.</summary>
    public static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// R9.56: whether a present value names nothing. A scalar names nothing when it is blank; a list when, with its commas removed, it is
    /// (<c>kind=,</c> and <c>tags=,%20,</c> name nothing, <c>tags=a,,b</c> and <c>kind=question,</c> name something). One definition for the refusal and the drop.
    /// </summary>
    public static bool NamesNothing(string? value, bool isList) => QueryValue.NamesNothing(value, isList);

    /// <summary>
    /// Null when no parameter of <paramref name="route"/>'s closed list is present and blank; otherwise the refusal naming each one, in the
    /// published order and spelled as published whatever the case of the request's spelling (the query reads names without regard to case).
    /// A parameter given twice is read as the route reads it, joined with a comma. The value is never echoed.
    /// </summary>
    public static Error? Check(IQueryCollection query, BlankQueryRoute route)
    {
        ArgumentNullException.ThrowIfNull(query);

        var names = route switch
        {
            BlankQueryRoute.Inbox => InboxParameters,
            BlankQueryRoute.BoardList => BoardListParameters,
            BlankQueryRoute.BoardPosts => BoardPostsParameters,
            BlankQueryRoute.Search => SearchParameters,
            BlankQueryRoute.Mine => MineParameters,
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        var blank = names.Where(n => query.ContainsKey(n) && NamesNothing(query[n].ToString(), ListParameters.Contains(n))).ToArray();
        if (blank.Length == 0) return null;

        var type = route switch
        {
            BlankQueryRoute.Inbox => InboxType,
            BlankQueryRoute.BoardList => BoardListType,
            BlankQueryRoute.BoardPosts => BoardPostsType,
            BlankQueryRoute.Search => SearchType,
            BlankQueryRoute.Mine => MineType,
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        return new Error(type, Title, "parameter=" + string.Join(", ", blank));
    }
}
