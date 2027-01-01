// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace LPChat.Core;

/// <summary>A limit: so much at once, and then so much a second.</summary>
internal sealed class Meter
{
    private readonly Lock sync = new();
    private readonly double burst;
    private readonly double rate;
    private double left;
    private long updatedAt = Environment.TickCount64;

    public Meter(double burst, double rate) => (this.burst, this.rate, left) = (burst, rate, burst);

    /// <summary>False if that is too much.</summary>
    public bool Take(double amount = 1)
    {
        lock (sync)
        {
            var now = Environment.TickCount64;
            left = Math.Min(burst, left + (now - updatedAt) * rate / 1000);
            updatedAt = now;
            if (left < amount)
                return false;
            left -= amount;
            return true;
        }
    }

    public void Give(double amount = 1)
    {
        lock (sync)
            left = Math.Min(burst, left + amount);
    }
}

/// <summary>For questions over HTTP, which have short answers.</summary>
internal sealed class WireClient(SocketsHttpHandler http) : HttpClient(Wire.Through(http, 1 << 20));

/// <summary>
/// The way to the server, for everything but voice. It goes to the address the player entered or to the second one of
/// the same server, see <see cref="Ways"/>, and nowhere else. It ends the connection when far too much comes in.
/// </summary>
internal sealed class Wire(NetworkStream network, int atOnce, Action? tooMuch) : Stream
{
    private readonly Meter bytes = new(atOnce, 1 << 20);
    private readonly Meter writes = new(1000, 50);

    /// <summary>Makes everything that is asked through this handler go over a Wire.</summary>
    /// <param name="http">The handler. It must not follow redirects.</param>
    /// <param name="atOnce">How many bytes may come at once. After that it is a megabyte a second.</param>
    /// <param name="arrived">Gets the host that was called, and the address it was reached at.</param>
    /// <param name="tooMuch">More came than that, and the connection was ended.</param>
    public static SocketsHttpHandler Through(
        SocketsHttpHandler http,
        int atOnce,
        Action<string, IPAddress>? arrived = null,
        Action? tooMuch = null
    )
    {
        // Nothing is fetched from an address in a certificate.
        http.SslOptions = new()
        {
            CertificateChainPolicy = new()
            {
                RevocationMode = X509RevocationMode.NoCheck,
                DisableCertificateDownloads = true,
            },
        };
        http.ConnectCallback = async (c, ct) => await ConnectAsync(c.DnsEndPoint, atOnce, arrived, tooMuch, ct);
        return http;
    }

    /// <summary>
    /// Version 4 first: voice takes the same way, and many servers have their voice port only there. Only the first few
    /// are tried.
    /// </summary>
    internal static IEnumerable<IPAddress> Order(IPAddress[] all) =>
        all.OrderBy(a => a.AddressFamily == AddressFamily.InterNetworkV6).Take(8);

    private static async Task<Stream> ConnectAsync(
        DnsEndPoint host,
        int atOnce,
        Action<string, IPAddress>? arrived,
        Action? tooMuch,
        CancellationToken ct
    )
    {
        var lastError = new SocketException((int)SocketError.HostNotFound);
        foreach (var address in Order(await Dns.GetHostAddressesAsync(host.Host, ct)))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, host.Port, ct);
                arrived?.Invoke(host.Host, address);
                return new Wire(new(socket, ownsSocket: true), atOnce, tooMuch);
            }
            catch (SocketException e)
            {
                socket.Dispose();
                lastError = e;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw lastError;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        var n = await network.ReadAsync(buffer, ct);
        return bytes.Take(n) ? n : throw TooMuch();
    }

    private IOException TooMuch()
    {
        tooMuch?.Invoke();
        return new("the server sent far too much");
    }

    /// <summary>
    /// The plugin writes little. The limit also counts the answers to pings, which the connection sends by itself.
    /// </summary>
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) =>
        writes.Take() ? network.WriteAsync(buffer, ct) : throw TooMuch();

    public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            network.Dispose();
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() { }

    // only read asynchronously
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    // only for the last message of a connection whose certificate was refused
    public override void Write(byte[] buffer, int offset, int count) => network.Write(buffer, offset, count);

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
