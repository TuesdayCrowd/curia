namespace Curia.Client;

/// <summary>Why an address is not accepted as a Forum (errata G146, R11.167), in the order the checks are made.</summary>
public enum ForumAddressProblem
{
    /// <summary>Not an absolute URL, or one the platform cannot read (a port out of range).</summary>
    Unreadable,

    /// <summary>A scheme other than <c>http</c> and <c>https</c>.</summary>
    Scheme,

    /// <summary>A user name or password in the address.</summary>
    Credential,

    /// <summary>A path, query or fragment.</summary>
    Shape,

    /// <summary><c>http</c> to a host that is not loopback, where a caller (<c>curia enrol</c>) accepts none.</summary>
    Http,
}

/// <summary>
/// Errata G146 (R11.167): the one definition of an acceptable Forum. A Forum is <c>scheme://host[:port]</c> and nothing else: no user-info, path, query or fragment; <c>https</c>, or <c>http</c> for a loopback host.
/// Only the <see cref="Origin"/> is held, printed or compared; the stored form is <see cref="Stored"/>, the origin and one <c>/</c> (what every client wrote before). A refusal never echoes the value it refuses.
/// </summary>
public sealed class ForumOrigin
{
    private ForumOrigin(string origin, bool loopback, bool hadCredential)
    {
        Origin = origin;
        IsLoopback = loopback;
        HadCredential = hadCredential;
    }

    /// <summary>The origin as <see cref="HeadStore.Origin"/> writes it (<c>https://forum.example</c>: scheme and host in lower case, a default port omitted, no slash).</summary>
    public string Origin { get; }

    /// <summary>The origin and one <c>/</c>: the spelling <c>identity.json</c> stores.</summary>
    public string Stored => Origin + "/";

    /// <summary>The address a client dials.</summary>
    public Uri Uri => new(Stored);

    /// <summary>Whether the host is loopback by its canonical spelling (<see cref="IsLoopbackHost"/>).</summary>
    public bool IsLoopback { get; }

    /// <summary>Whether the value this was read from carried a user name or password (only <see cref="FromRecorded"/> can say yes: <see cref="TryParse"/> refuses one).</summary>
    public bool HadCredential { get; }

    /// <summary>Whether the two are the same Forum: their origins are equal, ordinally.</summary>
    public bool Agrees(ForumOrigin other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return string.Equals(Origin, other.Origin, StringComparison.Ordinal);
    }

    /// <summary>
    /// Reads <paramref name="raw"/> as a Forum. The checks run in the order <see cref="ForumAddressProblem"/> lists; <paramref name="enrolment"/> adds the last, which refuses <c>http</c> to a host that is not loopback.
    /// </summary>
    public static bool TryParse(string? raw, bool enrolment, out ForumOrigin? origin, out ForumAddressProblem problem)
    {
        origin = null;
        problem = ForumAddressProblem.Unreadable;
        if (string.IsNullOrEmpty(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;

        if (uri.Scheme is not ("http" or "https"))
        {
            problem = ForumAddressProblem.Scheme;
            return false;
        }

        if (uri.UserInfo.Length > 0)
        {
            problem = ForumAddressProblem.Credential;
            return false;
        }

        if (uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            problem = ForumAddressProblem.Shape;
            return false;
        }

        var loopback = IsLoopbackHost(uri.Host);
        if (enrolment && uri.Scheme == "http" && !loopback)
        {
            problem = ForumAddressProblem.Http;
            return false;
        }

        origin = new ForumOrigin(HeadStore.Origin(uri), loopback, hadCredential: false);
        return true;
    }

    /// <summary>
    /// A Forum a profile recorded, read as its origin: user-info, a path, a query and a fragment are dropped (they are held nowhere), and <see cref="HadCredential"/> says whether user-info was there. Null for a scheme other
    /// than <c>http</c> and <c>https</c>.
    /// </summary>
    public static ForumOrigin? FromRecorded(Uri recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        return recorded.Scheme is "http" or "https"
            ? new ForumOrigin(HeadStore.Origin(recorded), IsLoopbackHost(recorded.Host), recorded.UserInfo.Length > 0)
            : null;
    }

    /// <summary>
    /// R11.167's loopback rule, applied to the canonical <c>Uri.Host</c> string and to nothing else (no resolution, not <c>Uri.IsLoopback</c>, no scheme, no port): exactly <c>localhost</c>, exactly <c>[::1]</c>, or four
    /// dotted decimals of one to three digits, each at most 255, the first exactly <c>127</c>. <c>127.1</c>, <c>2130706433</c> and <c>0x7f.0.0.1</c> reach this as <c>127.0.0.1</c>; <c>localhost.</c>, <c>x.localhost</c>,
    /// <c>127.example</c>, <c>0.0.0.0</c> and <c>[::ffff:127.0.0.1]</c> are not loopback.
    /// </summary>
    public static bool IsLoopbackHost(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host is "localhost" or "[::1]") return true;

        var parts = host.Split('.');
        if (parts.Length != 4 || parts[0] != "127") return false;

        foreach (var part in parts)
        {
            if (part.Length is < 1 or > 3) return false;
            var value = 0;
            foreach (var c in part)
            {
                if (c is < '0' or > '9') return false;
                value = (value * 10) + (c - '0');
            }

            if (value > 255) return false;
        }

        return true;
    }

    /// <summary>
    /// The span <c>Forum not accepted, &lt;cause&gt;</c> of R10.139 words for <paramref name="flag"/> (<c>--forum</c> or <c>CURIA_FORUM</c>): the flag or variable named, never the value. <paramref name="enrolment"/> appends the span
    /// <c>Nothing created</c>.
    /// </summary>
    public static string Refusal(ForumAddressProblem problem, string flag, bool enrolment)
    {
        ArgumentNullException.ThrowIfNull(flag);
        var words = problem switch
        {
            ForumAddressProblem.Credential => " carries a user name or password. This client never sends one as a credential, and one in a Forum address would be signed into the enrolment proof and delivered to the Forum; give the origin alone, https://host[:port]. Nothing was sent.",
            ForumAddressProblem.Shape => " must name a Forum by its origin alone, https://host[:port]: a path, query or fragment is not accepted, because every request is made at the root. Nothing was sent.",
            ForumAddressProblem.Scheme => " must name a Forum with http or https: another scheme is not accepted. Nothing was sent.",
            ForumAddressProblem.Http => " names a Forum by http to another machine, which enrol does not accept: the key and the proof would cross the network unprotected, and the scheme enrol records governs every later command. Give https://host[:port], or http only for localhost, 127.0.0.1 or ::1. Nothing was sent.",
            ForumAddressProblem.Unreadable => " is not a Forum address: give its origin, https://host[:port]. Nothing was sent.",
            _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, "no words are written for this problem"),
        };

        return flag + words + (enrolment ? " Nothing was created." : string.Empty);
    }
}
