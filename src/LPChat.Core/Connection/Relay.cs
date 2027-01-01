// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Net;
using System.Net.Sockets;

namespace LPChat.Core;

/// <summary>
/// Carries voice between the library of the voice link, which talks to it on this PC, and the server. The outer socket
/// is tied to the one address of the server.
/// </summary>
internal sealed class Relay : IDisposable
{
    private readonly Socket outside;
    private readonly Socket inside = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly Meter packets = new(6000, 2000); // many times what a full server sends when everybody talks
    private readonly Action<bool> ended;

    /// <summary>The port on this PC that the library sends to.</summary>
    public int Port { get; }

    /// <param name="server">Where voice goes.</param>
    /// <param name="port">The server's voice port.</param>
    /// <param name="ended">Nothing goes through any more. True: because too much came.</param>
    public Relay(IPAddress server, int port, Action<bool> ended)
    {
        this.ended = ended;
        outside = new(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            inside.ReceiveBufferSize = outside.ReceiveBufferSize = 1 << 20;
            inside.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            outside.Connect(server, port);
            Port = ((IPEndPoint)inside.LocalEndPoint!).Port;
        }
        catch (SocketException)
        {
            Dispose();
            throw new VoiceException("voice-failed"); // without the socket's own text, which has the address in it
        }
        Start("voice out", Out);
    }

    /// <summary>Runs a loop on a thread of its own, so that voice doesn't wait for the work of other plugins.</summary>
    private void Start(string name, Action loop) =>
        new Thread(
            () =>
            {
                try
                {
                    loop();
                }
                catch (Exception)
                { /* closed, or broken. An error that leaves a thread would end the whole game */
                }
                ended(false);
            },
            256 * 1024
        )
        {
            IsBackground = true,
            Name = name,
            Priority = ThreadPriority.AboveNormal,
        }.Start();

    private void Out()
    {
        var buffer = new byte[65536];
        EndPoint library = new IPEndPoint(IPAddress.Any, 0);
        var size = inside.ReceiveFrom(buffer, ref library);
        inside.Connect(library); // from now on only the library
        Start("voice in", In);
        while (true)
        {
            // a packet that can't go out is lost like any other; the library notices when none get through
            outside.Send(buffer.AsSpan(0, size), SocketFlags.None, out _);
            size = Take(inside, buffer);
        }
    }

    private void In()
    {
        var buffer = new byte[65536];
        while (true)
        {
            var size = Take(outside, buffer);
            if (!packets.Take())
            {
                ended(true);
                return;
            }
            // packets of an end that shows no certificate aren't passed on, see there
            if (!ServerLink.LacksCertificate(buffer.AsSpan(0, size)))
                inside.Send(buffer.AsSpan(0, size), SocketFlags.None, out _);
        }
    }

    private static int Take(Socket from, byte[] buffer)
    {
        while (true)
        {
            var size = from.Receive(buffer, SocketFlags.None, out var error);
            if (error == SocketError.Success)
                return size;
            if (error is not (SocketError.ConnectionReset or SocketError.NetworkReset))
                throw new SocketException((int)error); // these two only say that an earlier packet of ours found nobody
        }
    }

    public void Dispose()
    {
        outside.Dispose();
        inside.Dispose();
    }
}
