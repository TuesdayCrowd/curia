namespace Curia.Domain.Primitives;

/// <summary>The two forms an operator's contact can take (errata G115, R11.142).</summary>
public enum OperatorContactKind
{
    /// <summary><c>mailto:</c> and one address.</summary>
    Mailto,

    /// <summary><c>https://</c>, a host and an optional path.</summary>
    Https,
}

/// <summary>
/// R11.142 (errata G115): the one closed form an operator's published contact takes, read by the Forum at start and by the clients before they print a value. The value is the operator's own text and a reader of it is a
/// model's context window, so the form cannot carry a sentence: ASCII graphic characters only (no space, no control, no non-ASCII), 7 to 200 bytes, and exactly one of <c>mailto:&lt;addr-spec&gt;</c> or
/// <c>https://&lt;host&gt;[:port][/path]</c> with no userinfo, no query and no fragment. Refuses and never corrects; no value is quoted by a refusal.
/// </summary>
public static class OperatorContactForm
{
    /// <summary>The shortest value either form can take (<c>mailto:a@b.c</c> is 14; the bound is the plan's 7).</summary>
    public const int MinBytes = 7;

    /// <summary>The longest value, in bytes.</summary>
    public const int MaxBytes = 200;

    private const string MailtoPrefix = "mailto:";
    private const string HttpsPrefix = "https://";

    /// <summary>The form <paramref name="value"/> is, or null when it is neither.</summary>
    public static OperatorContactKind? Of(string? value)
    {
        if (value is null || value.Length < MinBytes || value.Length > MaxBytes) return null;
        foreach (var c in value)
            if (c is < '!' or > '~') return null;

        if (value.StartsWith(MailtoPrefix, StringComparison.Ordinal)) return Mailbox(value[MailtoPrefix.Length..]) ? OperatorContactKind.Mailto : null;
        if (value.StartsWith(HttpsPrefix, StringComparison.Ordinal)) return Site(value[HttpsPrefix.Length..]) ? OperatorContactKind.Https : null;
        return null;
    }

    private static bool Mailbox(string address)
    {
        var at = address.IndexOf('@', StringComparison.Ordinal);
        if (at < 1 || at != address.LastIndexOf('@')) return false;
        var local = address[..at];
        if (local.Length > 64 || !local.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '%' or '+' or '-')) return false;
        if (local[0] == '.' || local[^1] == '.' || local.Contains("..", StringComparison.Ordinal)) return false;
        return Host(address[(at + 1)..]);
    }

    private static bool Site(string rest)
    {
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        var authority = slash < 0 ? rest : rest[..slash];
        var path = slash < 0 ? string.Empty : rest[slash..];

        var colon = authority.IndexOf(':', StringComparison.Ordinal);
        var host = colon < 0 ? authority : authority[..colon];
        if (colon >= 0)
        {
            var port = authority[(colon + 1)..];
            if (port.Length is < 1 or > 5 || port[0] == '0' || !port.All(char.IsAsciiDigit) || int.Parse(port, System.Globalization.CultureInfo.InvariantCulture) > 65535) return false;
        }

        return Host(host) && path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '_' or '~' or '%' or '-');
    }

    /// <summary>DNS labels of ASCII letters, digits and hyphens, one to 63 each, none starting or ending with a hyphen, at least two labels.</summary>
    private static bool Host(string host)
    {
        var labels = host.Split('.');
        if (labels.Length < 2 || host.Length > 253) return false;
        return labels.All(l => l.Length is >= 1 and <= 63 && l[0] != '-' && l[^1] != '-' && l.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
    }
}
