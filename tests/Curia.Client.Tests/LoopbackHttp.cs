using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Curia.Client.Tests;

/// <summary>A request a <see cref="LoopbackHttp"/> read: the target as sent, and its path and query as a URL reads them.</summary>
internal sealed record LoopbackRequest(string Method, string Target, string Path, string Query, IReadOnlyList<KeyValuePair<string, string>> Headers, byte[] Body);

/// <summary>What a <see cref="LoopbackHttp"/> answers one request with.</summary>
internal sealed record LoopbackResponse(int Status, string ContentType, byte[] Body, IReadOnlyList<KeyValuePair<string, string>>? Headers = null)
{
    internal static LoopbackResponse Text(int status, string contentType, string body) => new(status, contentType, Encoding.UTF8.GetBytes(body));
}

/// <summary>
/// The loopback HTTP server the test stubs that answer a child <c>curia</c> stand on. <b>Every accept, read and write is a blocking call on a thread of the server's own</b>, so an
/// answer never waits for a thread-pool thread. <c>HttpListener</c> completes its accepts and reads on the pool, which the tests of the same process share: with the pool busy a
/// stub answered after the command's ten-second bound (item 449). One request per connection; it checks nothing.
/// </summary>
internal sealed class LoopbackHttp : IDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<LoopbackRequest, LoopbackResponse> _answer;
    private readonly Thread _accepting;
    private volatile bool _stopped;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Thread, TcpClient> _open = new();

    /// <param name="answer">Runs on the connection's own thread.</param>
    /// <param name="held">A listener already started, whose port the server takes; null for a free port.</param>
    internal LoopbackHttp(Func<LoopbackRequest, LoopbackResponse> answer, TcpListener? held = null)
    {
        _answer = answer;
        _listener = held ?? new TcpListener(IPAddress.Loopback, 0);
        if (held is null) _listener.Start();
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        _accepting = new Thread(Accept) { IsBackground = true, Name = "loopback-accept" };
        _accepting.Start();
    }

    internal Uri Address { get; }

    /// <summary>How many of the server's threads are running: the accept thread and one for each connection not yet finished.</summary>
    internal int Threads => (_accepting.IsAlive ? 1 : 0) + _open.Keys.Count(t => t.IsAlive);

    private void Accept()
    {
        while (!_stopped)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            var serving = new Thread(() =>
            {
                Serve(client);
                _open.TryRemove(Thread.CurrentThread, out _);
            }) { IsBackground = true, Name = "loopback-serve" };
            _open[serving] = client;
            serving.Start();
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A thread of the stub's own must not end the test process; a connection that fails is the client's business.")]
    private void Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var response = _answer(Read(stream));
                var head = new StringBuilder($"HTTP/1.1 {response.Status} X\r\nContent-Type: {response.ContentType}\r\nContent-Length: {response.Body.Length}\r\nConnection: close\r\n");
                foreach (var (name, value) in response.Headers ?? []) head.Append(name).Append(": ").Append(value).Append("\r\n");
                head.Append("\r\n");
                stream.Write(Encoding.UTF8.GetBytes(head.ToString()));
                stream.Write(response.Body);
                stream.Flush();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"loopback stub: a connection was not answered: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private LoopbackRequest Read(NetworkStream stream)
    {
        var line = ReadLine(stream).Split(' ');
        var headers = new List<KeyValuePair<string, string>>();
        for (var header = ReadLine(stream); header.Length > 0; header = ReadLine(stream))
        {
            var parts = header.Split(':', 2);
            if (parts.Length == 2) headers.Add(new(parts[0].Trim(), parts[1].Trim()));
        }

        string? Header(string name) => headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

        using var body = new MemoryStream();
        if (Header("Transfer-Encoding")?.Contains("chunked", StringComparison.OrdinalIgnoreCase) == true)
        {
            for (var size = ChunkSize(stream); size > 0; size = ChunkSize(stream))
            {
                body.Write(ReadExactly(stream, size));
                _ = ReadLine(stream);
            }

            while (ReadLine(stream).Length > 0) { }
        }
        else if (Header("Content-Length") is { } length)
        {
            body.Write(ReadExactly(stream, int.Parse(length, System.Globalization.CultureInfo.InvariantCulture)));
        }

        var url = new Uri(Address.GetLeftPart(UriPartial.Authority) + line[1]);
        return new LoopbackRequest(line[0], line[1], url.AbsolutePath, url.Query, headers, body.ToArray());
    }

    private static int ChunkSize(NetworkStream stream) =>
        int.Parse(ReadLine(stream).Split(';')[0], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);

    private static byte[] ReadExactly(NetworkStream stream, int count)
    {
        var bytes = new byte[count];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static string ReadLine(NetworkStream stream)
    {
        var bytes = new List<byte>();
        for (var next = stream.ReadByte(); next != '\n'; next = stream.ReadByte())
        {
            if (next < 0) throw new IOException("closed before the line ended");
            if (next != '\r') bytes.Add((byte)next);
        }

        return Encoding.Latin1.GetString([.. bytes]);
    }

    public void Dispose()
    {
        _stopped = true;
        _listener.Stop();
        _listener.Dispose();
        _accepting.Join(TimeSpan.FromSeconds(5));

        // The accept thread has ended, so no connection is added from here. Closing a connection ends a read that waits on it.
        foreach (var (thread, client) in _open)
        {
            client.Close();
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }
}
