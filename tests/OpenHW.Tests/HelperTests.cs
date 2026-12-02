using System.Net.Sockets;
using System.Text;
using OpenHW.Hardware;
using Xunit;

namespace OpenHW.Tests;

public sealed class HelperTests
{
    private const string Controller = "nvme0";
    private static readonly string Identity = new('a', 64);

    private sealed class FakeSmart(byte[]? data = null) : INvmeSmartReader
    {
        public int Reads { get; private set; }
        public (string Controller, string Identity)? Last { get; private set; }

        public byte[] Read(string controller, string identity)
        {
            Reads++;
            Last = (controller, identity);
            return data ?? throw new IOException("Cannot open NVMe controller (13)");
        }

        public void Dispose() { }
    }

    private static byte[] Log() => Enumerable.Range(0, 512).Select(i => (byte)(i % 251 + 1)).ToArray();

    [Fact]
    public void PingReportsVersion() =>
        Assert.Equal("ok " + HelperSession.Version, new HelperSession(new FakeSmart()).HandleLine("ping"));

    [Theory]
    [InlineData("nvmesmart /dev/sda aaaa")]
    [InlineData("nvmesmart nvme0 ../../etc/shadow")]
    [InlineData("nvmesmart nvme0; " + "rm")]
    public void RejectsAnythingButAnEnumeratedNvmeIdentity(string line)
    {
        var smart = new FakeSmart(Log());
        var reply = new HelperSession(smart).HandleLine(line);
        Assert.StartsWith("err", reply);
        Assert.Equal(0, smart.Reads);
    }

    [Theory]
    [InlineData("set nvml:GPU-1:fan:0 100")]
    [InlineData("power GPU-123456 600")]
    [InlineData("")]
    public void HasNoWriteCommands(string line) =>
        Assert.StartsWith("err", new HelperSession(new FakeSmart(Log())).HandleLine(line));

    [Fact]
    public void ReturnsSmartLogAsBase64()
    {
        var log = Log();
        var reply = new HelperSession(new FakeSmart(log)).HandleLine($"nvmesmart {Controller} {Identity}");
        Assert.Equal("ok " + Convert.ToBase64String(log), reply);
    }

    [Fact]
    public void ReportsReaderFailureAsError() =>
        Assert.Equal("err Cannot open NVMe controller (13)",
            new HelperSession(new FakeSmart()).HandleLine($"nvmesmart {Controller} {Identity}"));

    [Fact]
    public void CacheLimitsDriveReads()
    {
        var inner = new FakeSmart(Log());
        var cached = new CachedSmartReader(inner, TimeSpan.FromMinutes(1));
        for (var i = 0; i < 5; i++) cached.Read(Controller, Identity);
        Assert.Equal(1, inner.Reads);
    }

    [Fact]
    public async Task ClientReadsThroughServerSocket()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"openhw-test-{Guid.NewGuid():N}.sock");
        var log = Log();
        var smart = new FakeSmart(log);
        await using (var server = new HelperServer(smart, socket))
        {
            server.Start();
            var data = await Task.Run(() => new NvmeSmartClient(socket).Read(Controller, Identity));
            Assert.Equal(log, data);
            Assert.Equal((Controller, Identity), smart.Last);
        }
        Assert.False(File.Exists(socket)); // removed on shutdown
    }

    [Fact]
    public async Task OverlongLineDropsConnectionWithoutReply()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"openhw-test-{Guid.NewGuid():N}.sock");
        await using var server = new HelperServer(new FakeSmart(Log()), socket);
        server.Start();
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { ReceiveTimeout = 3000 };
        client.Connect(new UnixDomainSocketEndPoint(socket));
        client.Send(Encoding.ASCII.GetBytes(new string('x', 4096) + "\n"));
        // Closed without a reply: EOF, or a reset because the rest of our line was never read.
        var buffer = new byte[64];
        try { Assert.Equal(0, client.Receive(buffer)); }
        catch (SocketException ex) { Assert.Equal(SocketError.ConnectionReset, ex.SocketErrorCode); }
    }

    // SMART reads that hang until released: the helper's slow requests (BMC first scan, IPMI, Redfish) stand-in.
    private sealed class BlockingSmart : INvmeSmartReader
    {
        public readonly ManualResetEventSlim Release = new();
        public int Waiting;

        public byte[] Read(string controller, string identity)
        {
            Interlocked.Increment(ref Waiting);
            Release.Wait(TimeSpan.FromSeconds(30));
            return Log();
        }

        public void Dispose() => Release.Set();
    }

    private static string Ask(string socket, string line, int timeoutMs = 3000)
    {
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { ReceiveTimeout = timeoutMs };
        client.Connect(new UnixDomainSocketEndPoint(socket));
        client.Send(Encoding.ASCII.GetBytes(line + "\n"));
        var buffer = new byte[4096];
        var n = client.Receive(buffer);
        return Encoding.ASCII.GetString(buffer, 0, n).TrimEnd('\n');
    }

    [Fact]
    public async Task ManyBlockedRequestsDoNotStopNewConnectionsBeingServed()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"openhw-test-{Guid.NewGuid():N}.sock");
        var smart = new BlockingSmart();
        await using (var server = new HelperServer(smart, socket))
        {
            server.Start();
            // More blocked requests than the thread pool keeps ready on most machines.
            var blocked = Enumerable.Range(0, 150).Select(_ => new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)).ToList();
            foreach (var c in blocked)
            {
                c.Connect(new UnixDomainSocketEndPoint(socket));
                c.Send(Encoding.ASCII.GetBytes($"nvmesmart {Controller} {Identity}\n"));
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref smart.Waiting) < blocked.Count && clock.Elapsed < TimeSpan.FromSeconds(20)) Thread.Sleep(20);
            Assert.Equal(blocked.Count, Volatile.Read(ref smart.Waiting));

            clock.Restart();
            Assert.StartsWith("ok ", Ask(socket, "ping"));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"ping took {clock.Elapsed}");

            smart.Release.Set();
            foreach (var c in blocked)
            {
                c.ReceiveTimeout = 10000;
                Assert.True(c.Receive(new byte[16]) > 0);
                c.Dispose();
            }
        }
        Assert.False(File.Exists(socket));
    }

    [Fact]
    public async Task ASlowRequestIsLoggedByCommandNameOnly()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"openhw-test-{Guid.NewGuid():N}.sock");
        var smart = new BlockingSmart();
        var logged = new List<string>();
        await using (var server = new HelperServer(smart, socket) { SlowAfter = TimeSpan.FromMilliseconds(200), Log = l => { lock (logged) logged.Add(l); } })
        {
            server.Start();
            _ = Task.Run(() => { Thread.Sleep(400); smart.Release.Set(); });
            Assert.StartsWith("ok ", Ask(socket, $"nvmesmart {Controller} {Identity}", 5000));
            Assert.StartsWith("ok ", Ask(socket, "ping"));
        }
        var line = Assert.Single(logged);
        Assert.StartsWith("openhw-helper: slow request \"nvmesmart\" took ", line);
        Assert.DoesNotContain(Identity, line);
    }
}
