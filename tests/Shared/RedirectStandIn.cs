using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Curia.Tests.Shared;

/// <summary>One request as it was received.</summary>
internal sealed record ReceivedRequest(string Method, string Path, string Query, string Body, IReadOnlyDictionary<string, string> Headers)
{
    internal string Line => $"{Method} {Path}";
}

/// <summary>What the stand-in answers one request with: a status, a body, a <c>Location</c> written byte for byte or none, and further headers.</summary>
internal sealed record Answered(int Status, string Body = "", string? Location = null, string ContentType = "application/json", IReadOnlyDictionary<string, string>? Headers = null)
{
    internal static Answered Redirect(int status, string? location) => new(status, string.Empty, location, "text/plain");
}

/// <summary>
/// A server on a loopback socket for the redirect facts (errata G157, R11.174): raw TCP, so the status line and the <c>Location</c> are exactly the bytes a fact chose, and every
/// accepted connection is counted whether or not a request is read from it. A second instance is the witness: the host an answer names, which must receive nothing. It checks
/// nothing of the DPoP protocol and keeps no header's meaning; the facts are about where a client's requests go.
/// </summary>
internal sealed class RedirectStandIn : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private int _connections;
    private bool _disposed;

    internal RedirectStandIn()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        _loop = Task.Run(AcceptAsync);
    }

    internal Uri Address { get; }

    /// <summary>The address as a <c>Location</c> or an expected origin spells it: no trailing slash.</summary>
    internal string Origin => Address.GetLeftPart(UriPartial.Authority);

    /// <summary>How many connections were accepted.</summary>
    internal int Connections => Volatile.Read(ref _connections);

    internal ConcurrentQueue<ReceivedRequest> Requests { get; } = new();

    internal IReadOnlyList<ReceivedRequest> Calls(string line) => [.. Requests.Where(r => r.Line == line)];

    /// <summary>The answer to a request; the default is a 404 problem, which a client reads as an older Forum's missing route.</summary>
    internal Func<ReceivedRequest, Task<Answered>> Answer { get; set; } =
        _ => Task.FromResult(new Answered(404, """{"type":"curia/request/no-route","title":"No route","detail":null}""", ContentType: "application/problem+json"));

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            Interlocked.Increment(ref _connections);
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A stub connection that fails is the client's business; the stub only records what it read.")]
    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var request = await ReadAsync(stream).ConfigureAwait(false);
                Requests.Enqueue(request);
                var answer = await Answer(request).ConfigureAwait(false);
                var bytes = Encoding.UTF8.GetBytes(answer.Body);
                var head = new StringBuilder($"HTTP/1.1 {answer.Status} X\r\nContent-Type: {answer.ContentType}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n");
                if (answer.Location is { } location) head.Append("Location: ").Append(location).Append("\r\n");
                foreach (var (name, value) in answer.Headers ?? new Dictionary<string, string>()) head.Append(name).Append(": ").Append(value).Append("\r\n");
                head.Append("\r\n");

                // UTF-8, not ASCII: a hostile Location may hold what a header should not, and the client is what is tested with it.
                await stream.WriteAsync(Encoding.UTF8.GetBytes(head.ToString())).ConfigureAwait(false);
                await stream.WriteAsync(bytes).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The connection failed; what was read is recorded.
            }
        }
    }

    private static async Task<ReceivedRequest> ReadAsync(NetworkStream stream)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (buffer.Count < 4 || !(buffer[^4] == '\r' && buffer[^3] == '\n' && buffer[^2] == '\r' && buffer[^1] == '\n'))
        {
            if (await stream.ReadAsync(one).ConfigureAwait(false) == 0) throw new IOException("closed before the request head ended");
            buffer.Add(one[0]);
        }

        var lines = Encoding.ASCII.GetString([.. buffer]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var first = lines[0].Split(' ');
        var headers = lines.Skip(1).Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.OrdinalIgnoreCase);
        var length = headers.TryGetValue("Content-Length", out var declared) ? int.Parse(declared, System.Globalization.CultureInfo.InvariantCulture) : 0;
        var body = new byte[length];
        await stream.ReadExactlyAsync(body).ConfigureAwait(false);

        var queryAt = first[1].IndexOf('?', StringComparison.Ordinal);
        return new ReceivedRequest(
            first[0],
            queryAt < 0 ? first[1] : first[1][..queryAt],
            queryAt < 0 ? string.Empty : first[1][queryAt..],
            Encoding.UTF8.GetString(body),
            headers);
    }

    /// <summary>
    /// Passes a request to an in-memory Forum double and returns its answer: the stand-in in front of a Forum, which can hand a submission on and then answer it with a redirect.
    /// </summary>
    internal static async Task<Answered> ForwardAsync(HttpMessageInvoker backend, ReceivedRequest request, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), new Uri("http://forum.test" + request.Path + request.Query));
        if (request.Method != "GET") message.Content = new StringContent(request.Body, Encoding.UTF8, "application/json");
        foreach (var (name, value) in request.Headers)
        {
            if (!name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) && !name.Equals("Host", StringComparison.OrdinalIgnoreCase))
                message.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await backend.SendAsync(message, ct).ConfigureAwait(false);
        var headers = response.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        return new Answered(
            (int)response.StatusCode,
            await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false),
            ContentType: response.Content.Headers.ContentType?.ToString() ?? "application/json",
            Headers: headers);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _stop.Cancel();
        _listener.Stop();
        _listener.Dispose();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The loop ends by its token or its listener closing; either is how it stops.
        }

        _stop.Dispose();
        GC.SuppressFinalize(this);
    }
}
