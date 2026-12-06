using System.Globalization;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;

namespace Curia.Api;

/// <summary>
/// R9.92 (errata G108): the query parameters <c>GET /v1/mine</c> reads, the refusal of any other name (an <c>author</c>, <c>agent</c> or <c>sub</c> included: the subject is the token's and never the query's), the page
/// size and the kinds. Public, as <see cref="InboxQueryParameters"/> is, so a fact reads the set without a new <c>InternalsVisibleTo</c> (CS-5).
/// </summary>
public static class MineQueryParameters
{
    /// <summary>The problem type of an unknown name on this route.</summary>
    public const string UnknownParameterType = "curia/mine/unknown-parameter";

    /// <summary>The problem type of a present <c>limit</c> that is not an integer from 1 to <see cref="MaximumLimit"/>.</summary>
    public const string InvalidLimitType = "curia/mine/invalid-limit";

    /// <summary>The problem type of a <c>kind</c> that names no kind this listing selects.</summary>
    public const string InvalidKindType = "curia/mine/invalid-kind";

    /// <summary>The largest page the route serves.</summary>
    public const int MaximumLimit = 100;

    /// <summary>The page the route serves when no <c>limit</c> is given.</summary>
    public const int DefaultLimit = 25;

    /// <summary>What the refusal says the route is: the caller's own posts, the subject taken from the token.</summary>
    internal const string RouteSentence = "this route lists the posts of the identity whose token it is, newest first, and takes no agent, author or sub";

    /// <summary>The honoured names, compared without regard to case.</summary>
    public static IReadOnlySet<string> Honoured { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "board", "kind", "limit", "cursor", "marking" };

    private static readonly string[] PublishedOrder = ["board", "kind", "limit", "cursor", "marking"];

    /// <summary>The kinds a listing can select, in the order a refusal names them: the four it holds by default and the revision.</summary>
    public static IReadOnlyList<string> SelectableKinds { get; } =
        [PostKinds.Wire(PostKind.Question), PostKinds.Wire(PostKind.Answer), PostKinds.Wire(PostKind.Comment), PostKinds.Wire(PostKind.Finding), PostKinds.Wire(PostKind.Revision)];

    /// <summary>Null when every name in the query is honoured; otherwise the refusal naming those that are not.</summary>
    public static Error? Check(IEnumerable<string> names) =>
        QueryParameterRefusal.Check(names, Honoured, UnknownParameterType, SearchQueryParameters.RefusalTitle, RouteSentence, PublishedOrder);

    /// <summary>The page size, validated and never clamped: an integer from 1 to <see cref="MaximumLimit"/> in canonical numerals.</summary>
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

    /// <summary>
    /// The kinds the request selects: the default four when <c>kind</c> is absent, otherwise the named kinds (a comma-separated list, each one of <see cref="SelectableKinds"/>). A name that is none of them is refused; the value is not echoed.
    /// </summary>
    public static Result<IReadOnlyList<string>> ReadKinds(IQueryCollection query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!query.TryGetValue("kind", out var values)) return Result<IReadOnlyList<string>>.Ok(Curia.Application.Reads.MineRead.DefaultKinds);

        var named = values.ToString().Split(',').Select(k => k.Trim()).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (named.Length > 0 && named.All(k => SelectableKinds.Contains(k, StringComparer.Ordinal)))
            return Result<IReadOnlyList<string>>.Ok(named);

        return Result<IReadOnlyList<string>>.Fail(new Error(
            InvalidKindType,
            "kind must name kinds this listing selects",
            "this route reads exactly these kinds: " + string.Join(", ", SelectableKinds)));
    }
}
