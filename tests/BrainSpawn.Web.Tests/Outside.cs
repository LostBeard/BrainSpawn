using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BrainSpawn.Web.Tests;

/// <summary>
/// The way to the internet for one browser profile: a proxy that lets everything through and counts the bytes per server. The page's own list of
/// requests is no proof of anything here, because it does not show what a shared worker loads, and the models run in one.
/// </summary>
public sealed class Outside : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly ConcurrentDictionary<string, long> _received = new();
    /// <summary>Chromium asks these by itself on any page with a text field. By full name, so that a font or script from Google would still show.</summary>
    static readonly string[] BrowsersOwn = ["content-autofill.googleapis.com", "www.google.com"];

    public Outside()
    {
        _listener.Start();
        Address = $"http://{_listener.LocalEndpoint}";
        _ = AcceptAsync();
    }

    public string Address { get; }

    /// <summary>Bytes received so far, by server.</summary>
    public IReadOnlyDictionary<string, long> Received => _received.Where(r => !BrowsersOwn.Contains(r.Key)).ToDictionary();

    async Task AcceptAsync()
    {
        try { while (true) _ = CarryAsync(await _listener.AcceptTcpClientAsync()); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { } // the test is over
    }

    async Task CarryAsync(TcpClient browser)
    {
        using (browser)
        {
            try
            {
                var inside = browser.GetStream();
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await inside.ReadAsync(one) == 1) head.Append((char)one[0]);
                var target = head.ToString().Split(' ')[1]; // CONNECT host:port, or GET http://host/path
                var uri = new Uri(target.Contains("://") ? target : "https://" + target);
                _received.TryAdd(uri.Host, 0);
                if (!head.ToString().StartsWith("CONNECT", StringComparison.Ordinal)) return; // the app has no business with unencrypted servers
                using var server = new TcpClient();
                await server.ConnectAsync(uri.Host, uri.Port);
                var outside = server.GetStream();
                await inside.WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray());
                await Task.WhenAny(inside.CopyToAsync(outside), CountAsync(outside, inside, uri.Host));
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { } // one side hung up
        }
    }

    async Task CountAsync(Stream from, Stream to, string host)
    {
        var buffer = new byte[64 * 1024];
        while (await from.ReadAsync(buffer) is > 0 and var count)
        {
            _received.AddOrUpdate(host, count, (_, before) => before + count);
            await to.WriteAsync(buffer.AsMemory(0, count));
        }
    }

    public void Dispose() => _listener.Dispose();
}
