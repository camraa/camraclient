using System.Net;
using System.Net.Sockets;

namespace CamraClient;

/// <summary>
/// Opens the connections of every HttpClient of the app. By default .NET tries the addresses of a site one after the other,
/// IPv6 first: when the IPv6 of the internet box is down, each request waits for about 20 s before IPv4 is tried, longer than
/// most of our time limits. Here the next address starts 250 ms after the previous one and the first to answer wins (RFC 8305).
/// </summary>
internal static class Net
{
    static readonly TimeSpan Next = TimeSpan.FromMilliseconds(250);
    /// <summary>A download that receives nothing for this long is dead, even if nobody closed it.</summary>
    internal static TimeSpan Idle = TimeSpan.FromSeconds(30);

    public static SocketsHttpHandler Handler() => new() { ConnectCallback = Connect };

    /// <summary>Writes the body of a response to a file. HttpClient.Timeout stops at the headers: a server that goes silent after them would hold us for ever.</summary>
    /// <param name="progress">Bytes received so far.</param>
    public static async Task Save(HttpResponseMessage res, string file, Action<long>? progress, CancellationToken ct)
    {
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(ct);
        alive.CancelAfter(Idle);
        try
        {
            await using var src = await res.Content.ReadAsStreamAsync(alive.Token);
            await using var dst = File.Create(file);
            var buf = new byte[1 << 16];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf, alive.Token)) > 0)
            {
                alive.CancelAfter(Idle);
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                progress?.Invoke(done += n);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException(L.T("Téléchargement interrompu : plus rien reçu depuis {0} secondes.", (int)Idle.TotalSeconds));
        }
    }

    public static async ValueTask<Stream> Connect(SocketsHttpConnectionContext c, CancellationToken ct)
    {
        var host = c.DnsEndPoint.Host;
        var all = IPAddress.TryParse(host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(host, ct);
        return new NetworkStream(await Race(Order(all), (a, t) => Open(a, c.DnsEndPoint.Port, t), Next, ct), ownsSocket: true);
    }

    /// <summary>The system's order, but alternating the two families so that the second try is of the other one.</summary>
    internal static List<IPAddress> Order(IPAddress[] all)
    {
        if (all.Length == 0) return [];
        var first = all.Where(a => a.AddressFamily == all[0].AddressFamily).ToList();
        var other = all.Where(a => a.AddressFamily != all[0].AddressFamily).ToList();
        var list = new List<IPAddress>();
        for (var i = 0; i < Math.Max(first.Count, other.Count); i++)
        {
            if (i < first.Count) list.Add(first[i]);
            if (i < other.Count) list.Add(other[i]);
        }
        return list;
    }

    static async Task<Socket> Open(IPAddress a, int port, CancellationToken ct)
    {
        var s = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await s.ConnectAsync(new IPEndPoint(a, port), ct); return s; }
        catch { s.Dispose(); throw; }
    }

    /// <summary>First success wins, the others are cancelled (and closed if they had just succeeded). All failed: the first error.</summary>
    internal static async Task<T> Race<T>(List<IPAddress> addresses, Func<IPAddress, CancellationToken, Task<T>> open, TimeSpan next, CancellationToken ct) where T : IDisposable
    {
        if (addresses.Count == 0) throw new SocketException((int)SocketError.HostNotFound);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = new List<Task<T>>();
        Exception? error = null;
        var i = 0;
        try
        {
            while (true)
            {
                if (i < addresses.Count) running.Add(open(addresses[i++], stop.Token));
                var wait = i < addresses.Count ? Task.Delay(next, stop.Token) : null;
                while (running.Count > 0)
                {
                    var done = await Task.WhenAny(wait == null ? running : running.Cast<Task>().Append(wait));
                    if (done == wait) break; // slow: start the next one too
                    var t = (Task<T>)done;
                    running.Remove(t);
                    if (t.IsCompletedSuccessfully) return t.Result;
                    try { await t; } catch (Exception ex) { error ??= ex; }
                    if (wait != null) break; // refused: the next one now
                }
                ct.ThrowIfCancellationRequested();
                if (running.Count == 0 && i >= addresses.Count) throw error!;
            }
        }
        finally
        {
            stop.Cancel();
            foreach (var t in running) _ = t.ContinueWith(x => { if (x.IsCompletedSuccessfully) x.Result.Dispose(); else _ = x.Exception; }, TaskScheduler.Default);
        }
    }
}
