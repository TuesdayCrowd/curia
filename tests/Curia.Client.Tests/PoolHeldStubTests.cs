using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using System.Text;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Item 449: a stub that answers a child <c>curia</c> must not wait for a thread-pool thread. The tests of this process share the pool, and the command gives up after ten
/// seconds (<see cref="BoardCheck.Bound"/>). Every pool thread is held, and more work is queued than the pool has threads, while each stub is asked one request by a
/// blocking call on the test's own thread; the hold is released as soon as the stubs have answered. The hold starves the whole process, so the collection runs alone.
/// </summary>
[Collection("pool-held")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the item they enforce.")]
public sealed class PoolHeldStubTests
{
    [Fact]
    public void ITEM449_EveryStubAnswersWhileNoPoolThreadIsFree()
    {
        using var recording = new RecordingForum();
        using var listener = new ListenerForum();
        using var log = new StubLog();
        using var forwarding = new StubLogListener(log);
        using var raw = new RawStubForum(UnheardBehaviour.Stall);
        using var redirect = new RedirectStandIn();
        (string Name, Uri Address)[] stubs =
            [("RecordingForum", recording.Address), ("ListenerForum", listener.Address), ("StubLogListener", forwarding.Address), ("RawStubForum", raw.Address), ("RedirectStandIn", redirect.Address)];

        var said = new List<string>();
        using var release = new ManualResetEventSlim();
        var held = ThreadPool.ThreadCount + 200;
        using var drained = new CountdownEvent(held);
        try
        {
            for (var i = held; i > 0; i--)
            {
                ThreadPool.UnsafeQueueUserWorkItem(
                    static state =>
                    {
                        state.Release.Wait(TimeSpan.FromSeconds(60));
                        state.Drained.Signal();
                    },
                    (Release: release, Drained: drained),
                    preferLocal: false);
            }

            foreach (var (name, address) in stubs) said.Add($"{name}: {FirstLine(address)}");
        }
        finally
        {
            release.Set();
        }

        // Every queued item has used the two events before they are disposed.
        Assert.True(drained.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken), $"{drained.CurrentCount} held item(s) never ran");

        Assert.Equal(string.Join("; ", stubs.Select(s => s.Name + ": answered")), string.Join("; ", said));
    }

    /// <summary>Every thread a stub started has ended when it is disposed, one that was still reading a half-sent request included.</summary>
    [Fact]
    public void ITEM449_NoStubThreadOutlivesItsStub()
    {
        using var plain = new LoopbackHttp(_ => LoopbackResponse.Text(200, "text/plain", "ok"));
        using var raw = new RawStubForum(UnheardBehaviour.Stall);
        using var redirect = new RedirectStandIn();
        (string Name, Uri Address, Func<int> Threads, Action Dispose)[] stubs =
            [("LoopbackHttp", plain.Address, () => plain.Threads, plain.Dispose), ("RawStubForum", raw.Address, () => raw.Threads, raw.Dispose), ("RedirectStandIn", redirect.Address, () => redirect.Threads, redirect.Dispose)];

        var said = new List<string>();
        foreach (var (name, address, threads, dispose) in stubs)
        {
            using var client = new TcpClient();
            client.Connect(address.Host, address.Port);
            client.GetStream().Write(Encoding.ASCII.GetBytes("GET /half HTTP/1.1\r\n"));
            var reading = SpinWait.SpinUntil(() => threads() == 2, TimeSpan.FromSeconds(5));
            dispose();
            said.Add($"{name}: {(reading ? "was reading" : "never read")}, {threads()} thread(s) after dispose");
        }

        Assert.Equal(string.Join("; ", stubs.Select(s => s.Name + ": was reading, 0 thread(s) after dispose")), string.Join("; ", said));
    }

    private static string FirstLine(Uri address)
    {
        using var client = new TcpClient();
        client.Connect(address.Host, address.Port);
        var stream = client.GetStream();
        stream.ReadTimeout = 5000;
        stream.Write(Encoding.ASCII.GetBytes($"GET /v1/nothing HTTP/1.1\r\nHost: {address.Authority}\r\nConnection: close\r\n\r\n"));
        try
        {
            return stream.ReadByte() == 'H' ? "answered" : "closed with no answer";
        }
        catch (IOException)
        {
            return "no answer within 5 seconds";
        }
    }
}

/// <summary>The collection of <see cref="PoolHeldStubTests"/>: no other test runs while it holds the process's thread pool.</summary>
[CollectionDefinition("pool-held", DisableParallelization = true)]
public sealed class PoolHeldSerial;
