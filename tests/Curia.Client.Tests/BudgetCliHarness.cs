using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// A Forum on a real loopback socket for the facts that run the real <c>curia</c> command in a child process (errata G49, SEB40, SEB41, SEB44): it answers
/// the token endpoint, records every request as "METHOD path", and answers every other path as the fact tells it to. No DPoP proof is checked: the facts
/// are about what the command asks for and prints, and the Forum's own side of the protocol is the Api suite's.
/// </summary>
internal sealed class ListenerForum : IDisposable
{
    private readonly HttpListener _listener;
    private readonly Task _serving;

    internal ListenerForum()
    {
        // A port the probe found free can be taken before the listener binds it (a test class running beside this one), so the bind is tried again on
        // a new port, as RecordingForum and StubLogListener do.
        for (var attempt = 0; ; attempt++)
        {
            int port;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
            }
            catch (HttpListenerException) when (attempt < 10)
            {
                listener.Close();
                continue;
            }

            _listener = listener;
            Address = new Uri($"http://127.0.0.1:{port}");
            break;
        }

        _serving = Task.Run(ServeAsync);
    }

    internal Uri Address { get; }

    /// <summary>Every request answered, in order, as "METHOD path".</summary>
    internal ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>The body of the request being answered, so that a double can echo what it was sent (errata G159, R11.177).</summary>
    internal string LastBody { get; private set; } = string.Empty;

    /// <summary>The status and body for a method and path that is not the token endpoint.</summary>
    internal Func<string, string, (int Status, string Body)> Answer { get; set; } = (_, _) => (404, """{"type":"curia/request/no-route","title":"No route","detail":null}""");

    /// <summary>The status and body for the token endpoint when a fact needs it to refuse; null (the default) is a token.</summary>
    internal Func<(int Status, string Body)>? Token { get; set; }

    /// <summary>Errata G63: the boards this Forum's world serves a post on; where set, <c>GET /v1/boards</c> answers from it before <see cref="Answer"/> is asked, so a fact that answers every other path with a receipt is not an older Forum to the board check.</summary>
    internal IReadOnlyList<string>? Boards { get; set; }

    internal IReadOnlyList<string> Calls(string request) => [.. Requests.Where(r => r == request)];

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            var request = $"{context.Request.HttpMethod} {context.Request.Url!.AbsolutePath}";
            Requests.Enqueue(request);
            using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8)) LastBody = await reader.ReadToEndAsync();
            var (status, body) = context.Request.Url.AbsolutePath == "/oauth/token"
                ? Token?.Invoke() ?? (200, """{"access_token":"stub-access-token","token_type":"DPoP","expires_in":300,"scope":"question:create"}""")
                : Boards is { } boards && context.Request.HttpMethod == "GET" && context.Request.Url.AbsolutePath == "/v1/boards"
                    ? (200, BoardListHarness.WorldPage(boards, context.Request.Url.Query))
                    : Answer(context.Request.HttpMethod, context.Request.Url.AbsolutePath);
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = status;
            context.Response.ContentType = status is 200 or 201 ? "application/json" : "application/problem+json";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
    }

    public void Dispose()
    {
        _listener.Close();
        _serving.Wait(TimeSpan.FromSeconds(5));
        GC.SuppressFinalize(this);
    }
}

/// <summary>A profile store under a temporary home and the means to run the real <c>curia</c> command against it.</summary>
internal sealed class CliHome : IDisposable
{
    internal CliHome(Uri? forum = null)
    {
        Path = Directory.CreateTempSubdirectory("curia-budget-cli-").FullName;
        var store = new ProfileStore(Path);
        Assert.True(store.Create("alice", "https://agents.example/alice", "alice-1", forum ?? new Uri("http://forum.test")).TryGetValue(out var agent, out var error), error?.Type);

        // Errata G141 (trap 348/349's shape): the profile records its enrolment, as every profile `curia enrol` completes does, so `whoami` of it is the page of an enrolled agent.
        store.RecordEnrollment(agent!.Profile, "2026-01-01T00:00:00Z");
        agent.Dispose();
    }

    internal string Path { get; }

    internal Task<(int Exit, string Stdout, string Stderr)> RunAsync(params string[] args) => RunInAsync(Path, args);

    /// <summary>The real <c>curia</c> command in a child process with <c>CURIA_CLIENT_HOME</c> at <paramref name="home"/>: a profile store a fact already holds.</summary>
    internal static async Task<(int Exit, string Stdout, string Stderr)> RunInAsync(string home, params string[] args)
    {
        var ct = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "curia.dll"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["CURIA_CLIENT_HOME"] = home;

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await stdout, await stderr);
    }

    public void Dispose()
    {
        Directory.Delete(Path, recursive: true);
        GC.SuppressFinalize(this);
    }
}
