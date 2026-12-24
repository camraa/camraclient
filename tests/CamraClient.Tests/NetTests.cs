using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace CamraClient.Tests;

/// <summary>Connections when the IPv6 of the internet box is down: IPv4 must answer long before the time limit of the update check.</summary>
public class NetTests
{
    static readonly IPAddress V6 = IPAddress.Parse("2001:db8::1"), V6b = IPAddress.Parse("2001:db8::2"), V4 = IPAddress.Parse("192.0.2.1");

    sealed class Conn(IPAddress a) : IDisposable { public IPAddress A = a; public bool Closed; public void Dispose() => Closed = true; }

    static async Task<Conn> Never(CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); throw new UnreachableException(); }

    [Fact]
    public async Task Silent_ipv6_does_not_delay_ipv4()
    {
        var t = Stopwatch.StartNew();
        var c = await Net.Race(Net.Order([V6, V6b, V4]), (a, ct) => a == V4 ? Task.FromResult(new Conn(a)) : Never(ct), TimeSpan.FromMilliseconds(250), default);
        Assert.Equal(V4, c.A);
        Assert.True(t.ElapsedMilliseconds < 2000, t.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public async Task Refused_address_goes_to_the_next_at_once()
    {
        var c = await Net.Race([V6, V4], (a, _) => a == V4 ? Task.FromResult(new Conn(a)) : Task.FromException<Conn>(new SocketException()), TimeSpan.FromMinutes(1), default);
        Assert.Equal(V4, c.A);
    }

    [Fact]
    public async Task First_address_is_kept_when_it_answers()
    {
        var tried = 0;
        var c = await Net.Race([V6, V4], (a, _) => { tried++; return Task.FromResult(new Conn(a)); }, TimeSpan.FromMinutes(1), default);
        Assert.Equal(V6, c.A);
        Assert.Equal(1, tried);
    }

    [Fact]
    public async Task Late_second_connection_is_closed()
    {
        var late = new TaskCompletionSource<Conn>();
        var c = await Net.Race([V6, V4], (a, _) => a == V4 ? Task.FromResult(new Conn(a)) : late.Task, TimeSpan.FromMilliseconds(20), default);
        var lost = new Conn(V6);
        late.SetResult(lost);
        for (var i = 0; i < 100 && !lost.Closed; i++) await Task.Delay(20);
        Assert.True(lost.Closed);
        Assert.False(c.Closed);
    }

    [Fact]
    public async Task All_failed_or_cancelled_ends_with_an_error()
    {
        await Assert.ThrowsAsync<SocketException>(() => Net.Race<Conn>([V6, V4], (_, _) => Task.FromException<Conn>(new SocketException()), TimeSpan.FromMilliseconds(10), default));
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Net.Race([V6, V4], (_, ct) => Never(ct), TimeSpan.FromMilliseconds(10), cts.Token));
    }

    [Fact]
    public async Task A_real_request_goes_through()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var server = Task.Run(async () =>
        {
            using var s = await l.AcceptSocketAsync();
            await s.ReceiveAsync(new byte[4096]);
            await s.SendAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray());
        });
        using var handler = Net.Handler();
        handler.UseProxy = false;
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        Assert.Equal("ok", await http.GetStringAsync($"http://localhost:{((IPEndPoint)l.LocalEndpoint).Port}/"));
        await server;
    }
}
