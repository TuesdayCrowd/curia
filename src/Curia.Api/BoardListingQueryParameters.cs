using System.Globalization;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;

namespace Curia.Api;

/// <summary>
/// R9.37 (rev.), R9.85, R9.86 (errata G92): the query parameters <c>GET /v1/boards/{board}/posts</c> reads, the refusal of any other name, and the page size.
/// Public, and a type of its own, so a fact reads the set without a new <c>InternalsVisibleTo</c> (CS-5).
/// </summary>
public static class BoardListingQueryParameters
{
    /// <summary>The problem type of an unknown name on this route.</summary>
    public const string UnknownParameterType = "curia/boards/unknown-parameter";

    /// <summary>The problem type of a present blank <c>cursor</c> (a blank cursor is not a first page: R9.54, R9.56).</summary>
    public const string BlankParameterType = "curia/boards/blank-parameter";

    /// <summary>The problem type of a present <c>limit</c> that is not an integer from 1 to <see cref="MaximumLimit"/>.</summary>
    public const string InvalidLimitType = "curia/boards/invalid-limit";

    /// <summary>The largest page the route serves.</summary>
    public const int MaximumLimit = 100;

    /// <summary>The page the route serves when no <c>limit</c> is given.</summary>
    public const int DefaultLimit = 25;

    /// <summary>What the refusal says the route is (R9.37 (rev.)): a board's posts one page at a time, oldest first, and where a caller who wanted to filter or search goes.</summary>
    internal const string RouteSentence =
        "this route lists a board's posts one page at a time, oldest first, and does not filter or search; /v1/search takes board, author, kind, tags, cursor and limit";

    /// <summary>The honoured names, compared without regard to case (R9.37 (rev.)).</summary>
    public static IReadOnlySet<string> Honoured { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "marking",
        "limit",
        "cursor",
    };

    /// <summary>The names in the order the route's published sentence lists them, which is the order a refusal lists them in.</summary>
    private static readonly string[] PublishedOrder = ["marking", "limit", "cursor"];

    /// <summary>Null when every name in the query is honoured; otherwise the refusal naming those that are not.</summary>
    public static Error? Check(IEnumerable<string> names)
    {
        return QueryParameterRefusal.Check(names, Honoured, UnknownParameterType, SearchQueryParameters.RefusalTitle, RouteSentence, PublishedOrder);
    }

    /// <summary>
    /// R9.85: the page size, validated and never clamped: a present <c>limit</c> that is not an integer from 1 to <see cref="MaximumLimit"/> in canonical numerals (no sign, no white space, no leading zero, an empty one included) is
    /// refused, naming what was received and the maximum.
    /// </summary>
    public static Result<int> ReadLimit(IQueryCollection query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!query.TryGetValue("limit", out var values)) return Result<int>.Ok(DefaultLimit);

        var raw = values.ToString();
        if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) && limit is >= 1 and <= MaximumLimit
            && string.Equals(raw, limit.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            return Result<int>.Ok(limit);

        return Result<int>.Fail(new Error(
            InvalidLimitType,
            "limit must be an integer between 1 and the published maximum",
            $"received={raw} maximum={MaximumLimit.ToString(CultureInfo.InvariantCulture)}"));
    }
}
