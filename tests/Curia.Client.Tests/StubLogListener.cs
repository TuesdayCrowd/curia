using System.Net;
using System.Net.Sockets;
using Curia.Tests.Shared;

namespace Curia.Client.Tests;

/// <summary>
/// A <see cref="StubLog"/> on a real loopback socket (errata G52, ULG55 and ULG57): every request the real <c>curia</c> command makes in a child process is handed
/// to the stub's own handler and its answer is sent back as it came, so a verb that reads a post, verifies it, signs and posts runs against the same Forum the
/// tool tests use. The stub holds the record of what it was sent (<see cref="StubLog.WrittenBodies"/>).
/// </summary>
internal sealed class StubLogListener : IDisposable
{
    private static readonly HashSet<string> NotForwarded = new(StringComparer.OrdinalIgnoreCase) { "Host", "Content-Length", "Connection", "Transfer-Encoding", "Expect", "Keep-Alive" };

    private readonly LoopbackHttp _server;
    private readonly HttpClient _upstream;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, TcpListener> Reserved = [];

    /// <summary>Errata G146 (R11.168): a loopback address held for a stub built before its listener, so the stub's profile records the Forum the test dials; the listener takes the port when it binds.</summary>
    internal static Uri Reserve()
    {
        var held = new TcpListener(IPAddress.Loopback, 0);
        held.Start();
        var port = ((IPEndPoint)held.LocalEndpoint).Port;
        Reserved[port] = held;
        return new Uri($"http://127.0.0.1:{port}");
    }

    internal StubLogListener(StubLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _upstream = log.RawClient();
        Reserved.TryRemove(log.ServedForum.Port, out var held);
        _server = new LoopbackHttp(Forward, held);
    }

    internal Uri Address => _server.Address;

    /// <summary>The stub's handler answers on the connection's own thread; it is in memory, so the wait is on work already done.</summary>
    private LoopbackResponse Forward(LoopbackRequest request)
    {
        using var forwarded = new HttpRequestMessage(new HttpMethod(request.Method), request.Path + request.Query);
        if (request.Method != "GET" && request.Method != "HEAD") forwarded.Content = new ByteArrayContent(request.Body);
        foreach (var (name, value) in request.Headers.Where(h => !NotForwarded.Contains(h.Key)))
        {
            if (!forwarded.Headers.TryAddWithoutValidation(name, value)) forwarded.Content?.Headers.TryAddWithoutValidation(name, value);
        }

#pragma warning disable CA2025 // the task is complete at GetResult, before either is disposed
        using var answer = _upstream.SendAsync(forwarded).GetAwaiter().GetResult();
        var bytes = answer.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
#pragma warning restore CA2025
        var headers = new List<KeyValuePair<string, string>>();
        var type = "application/octet-stream";
        foreach (var header in answer.Headers.Concat(answer.Content.Headers).Where(h => !NotForwarded.Contains(h.Key)))
        {
            if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) type = string.Join(", ", header.Value);
            else headers.Add(new(header.Key, string.Join(", ", header.Value)));
        }

        return new LoopbackResponse((int)answer.StatusCode, type, bytes, headers);
    }

    public void Dispose()
    {
        _server.Dispose();
        _upstream.Dispose();
    }
}
