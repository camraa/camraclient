using System.Net;
using System.Net.Sockets;

namespace CamraClient.Tests;

/// <summary>A local server on a free port. Another test can take the port between the moment it is found and the moment it is used: another one is tried.
/// Close it with "using" alone: Stop() then Dispose() opens the port again for a moment on Mac and Linux, and fails if another test took it.</summary>
static class FreePort
{
    public static HttpListener Listen(out int port)
    {
        for (var tries = 1; ; tries++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var http = new HttpListener();
            http.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { http.Start(); return http; }
            catch (HttpListenerException) when (tries < 10) { http.Close(); }
        }
    }
}
