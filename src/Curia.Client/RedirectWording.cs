using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>What a redirect named, as far as this client says (errata G157, R10.146).</summary>
public enum RedirectTarget
{
    /// <summary>An <c>http</c> or <c>https</c> origin other than the one dialled, short enough to write whole.</summary>
    Other,

    /// <summary>The origin that was dialled.</summary>
    SameOrigin,

    /// <summary>No <c>Location</c>, one that does not parse, another scheme, or an origin too long to write whole.</summary>
    Unreadable,
}

/// <summary>A redirect this client did not follow (errata G157).</summary>
/// <param name="Status">The 3xx.</param>
/// <param name="From">The origin the client dialled.</param>
/// <param name="Target">What the <c>Location</c> named.</param>
/// <param name="Location">The target's <c>scheme://host[:port]</c>, set only for <see cref="RedirectTarget.Other"/>; nothing else of the <c>Location</c> is kept.</param>
/// <param name="Https">The dialled scheme is <c>http</c> and the target is <c>https</c> on the same host.</param>
public sealed record Redirection(int Status, string From, RedirectTarget Target, string? Location, bool Https)
{
    /// <summary>The request carried an act, which may or may not have been recorded (R11.175): set only by the send that carried it.</summary>
    public bool Unknown { get; init; }

    /// <summary>The request was an enrollment's.</summary>
    public bool Enrolment { get; init; }
}

/// <summary>The words of errata G157 (R10.146), in one definition both clients print.</summary>
public static class RedirectWording
{
    /// <summary>The longest origin written; a longer one is not written at all, because a cut host hides the registrable domain.</summary>
    public const int OriginCap = 80;

    public const string Title = "The Forum's address answered with a redirect, and this client follows none";

    private const string Next = "Ask the Forum's operator which address serves this Forum, and do not take it from this answer.";

    private const string NextHttps =
        "This answer points at https on the host you reached by http. Give the https form of the address you already use, as --forum or CURIA_FORUM, on a command that acts as no agent. "
        + "An agent's profile keeps the address it was enrolled at, and this client does not change it.";

    private const string Unknown = "The request that drew this answer may or may not have been recorded.";

    private const string Enrolment = "The profile is kept and is not recorded as enrolled. Run enrol again when the address is right.";

    internal static Redirection Read(int status, Uri forum, Uri? requested, Uri? location)
    {
        var from = HeadStore.Origin(forum);
        var unreadable = new Redirection(status, from, RedirectTarget.Unreadable, null, false);

        // Resolved from the text as served: a rooted path read on its own is a file path on Unix, and resolved against the request it is a path at the same origin.
        if (location is null || !Uri.TryCreate(requested ?? forum, location.OriginalString, out var target)) return unreadable;
        if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) return unreadable;

        if (Uri.Compare(target, forum, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0)
            return unreadable with { Target = RedirectTarget.SameOrigin };

        string host;
        try
        {
            host = target.HostNameType == UriHostNameType.IPv6 ? target.Host : target.IdnHost;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            return unreadable;
        }

        var origin = target.IsDefaultPort
            ? $"{target.Scheme}://{host}"
            : string.Create(CultureInfo.InvariantCulture, $"{target.Scheme}://{host}:{target.Port}");
        if (host.Length == 0 || origin.Length > OriginCap || !origin.All(char.IsAscii)) return unreadable;

        var https = forum.Scheme == Uri.UriSchemeHttp && target.Scheme == Uri.UriSchemeHttps && string.Equals(target.Host, forum.Host, StringComparison.OrdinalIgnoreCase);
        return new Redirection(status, from, RedirectTarget.Other, origin, https);
    }

    internal static string Detail(Redirection redirect)
    {
        var target = redirect.Target == RedirectTarget.Other
            ? "the address " + DisplayLiteral.Of(redirect.Location!)
            : redirect.Target == RedirectTarget.SameOrigin ? "another path at the same origin" : "no address this client can read";

        return string.Create(CultureInfo.InvariantCulture, $"HTTP {redirect.Status} from {DisplayLiteral.Of(redirect.From)}, which names {target}. The client did not go there.");
    }

    /// <summary>The line a page prints: the title and detail, then what to do, then what is true of the request that drew the answer.</summary>
    internal static string Summary(Redirection redirect)
    {
        var line = $"{Title}: {Detail(redirect)} {(redirect.Https ? NextHttps : Next)}";
        if (redirect.Unknown) line += " " + Unknown;
        return redirect.Enrolment ? line + " " + Enrolment : line;
    }
}
