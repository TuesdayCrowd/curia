using System.Diagnostics.CodeAnalysis;
using System.Net.Http;

namespace Curia.Client;

/// <summary>
/// The one place a reference client builds an HTTP handler (errata G157, R11.174): automatic redirection is off, so no request and nothing it carries goes to a host the user never named.
/// A fence over the compiled <c>src</c> assemblies holds that no other type constructs a handler, derives from one or sets the switch.
/// </summary>
public static class ForumHttp
{
    /// <summary>A client dialling <paramref name="forum"/> and only it. The caller disposes it; it owns its handler.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The handler is handed to the returned HttpClient, which disposes it (disposeHandler: true).")]
    public static HttpClient Create(Uri forum, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(forum);

        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        return new HttpClient(handler, disposeHandler: true) { BaseAddress = forum, Timeout = timeout };
    }

    /// <summary>
    /// The refusal a redirect is, or null for any other response. Every status from 300 to 399 is one except 304, which answers a conditional read and names no other place. Each place a response is
    /// received asks this before it reads the response.
    /// </summary>
    internal static Refusal? Redirected(HttpResponseMessage response, Uri forum)
    {
        var status = (int)response.StatusCode;
        if (status is < 300 or > 399 or 304) return null;

        var redirection = RedirectWording.Read(status, forum, response.RequestMessage?.RequestUri, response.Headers.Location);
        return new Refusal(RefusalKind.Transport, status, ClientErrors.Redirected(RedirectWording.Detail(redirection))) { Redirect = redirection };
    }
}
