// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LPChat.Core;

/// <summary>What one end of a voice link has to tell the other before they can talk. It has no address in it.</summary>
/// <param name="Ufrag">The name for ICE, which finds the way.</param>
/// <param name="Pwd">The password for ICE.</param>
/// <param name="Print">The fingerprint of the certificate.</param>
public sealed partial record LinkToken(string Ufrag, string Pwd, string Print)
{
    [GeneratedRegex(@"^[A-Za-z0-9+/]{4,64}\z")]
    private static partial Regex UfragRule();

    [GeneratedRegex(@"^[A-Za-z0-9+/]{22,128}\z")]
    private static partial Regex PwdRule();

    [GeneratedRegex(@"^[0-9A-F]{2}(:[0-9A-F]{2}){31}\z")]
    private static partial Regex PrintRule();

    /// <summary>
    /// Whether all three have the right form. What a server leaves out is null here, whatever the types say.
    /// </summary>
    public bool Valid =>
        UfragRule().IsMatch(Ufrag ?? "") && PwdRule().IsMatch(Pwd ?? "") && PrintRule().IsMatch(Print ?? "");

    /// <summary>Our own end, from the description (SDP) that the library wrote of it.</summary>
    internal static LinkToken Read(string sdp)
    {
        string First(string name)
        {
            foreach (var line in sdp.AsSpan().EnumerateLines())
                if (line.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                    return line[name.Length..].ToString();
            return "";
        }

        return new(First("a=ice-ufrag:"), First("a=ice-pwd:"), First("a=fingerprint:sha-256 ").ToUpperInvariant());
    }

    /// <summary>
    /// The other end, described for the library (SDP). It is put together here from the three checked texts and the
    /// port, and from nothing else that a server sends.
    /// </summary>
    /// <param name="port">The port of the <see cref="Relay"/>.</param>
    internal string Describe(int port) =>
        string.Join(
            "\r\n",
            "v=0",
            "o=- 1 0 IN IP4 127.0.0.1",
            "s=-",
            "t=0 0",
            "a=group:BUNDLE 0",
            "m=application 9 UDP/DTLS/SCTP webrtc-datachannel",
            "c=IN IP4 0.0.0.0",
            "a=mid:0",
            "a=sendrecv",
            "a=setup:active",
            $"a=ice-ufrag:{Ufrag}",
            $"a=ice-pwd:{Pwd}",
            "a=ice-options:ice2 trickle",
            $"a=fingerprint:sha-256 {Print}",
            "a=sctp-port:5000",
            "a=max-message-size:4096",
            $"a=candidate:1 1 UDP 2130706431 127.0.0.1 {port} typ host",
            "a=end-of-candidates",
            ""
        );
}

/// <summary>
/// The encrypted voice link to the server for one place, by libdatachannel. Of what the server sends about it the
/// library only gets three checked texts, see <see cref="LinkToken.Describe"/>, and it talks to nobody but the <see
/// cref="Relay"/>.
/// </summary>
internal sealed unsafe class ServerLink : IDisposable
{
    private const int MaxPacket = 4096; // bytes, at both ends

    // The library cuts a longer message to this without saying so. It is far more than MaxPacket, so a message that was
    // cut is never taken for a whole one.
    private const int MaxMessage = 65536;
    private const int MaxWaiting = 16 * 1024; // bytes. What has to wait behind more comes too late

    // music lies ready for a while before it plays, so what is lost can still come in time
    private const int MusicMs = 400;

    // the state in rtc.h from which on the connection is over: failed and closed come after it
    private const int Disconnected = 3;

    private static readonly Lazy<nint> library = new(() =>
        NativeLibrary.Load(Path.Combine(NativeFiles.Folder, "datachannel.dll"))
    ); // with its whole path, so that Windows takes this file and no other of that name

    private static readonly ConcurrentDictionary<nint, ServerLink> links = new();
    private static long last;

    private readonly nint number = (nint)Interlocked.Increment(ref last); // what the library knows this link by
    private readonly Lock making = new();
    private readonly Lock receiving = new();

    // far more than a full place needs, with music
    private readonly Meter messages = new(3000, 1000);
    private readonly Meter bytes = new(1 << 20, 512 * 1024);
    private readonly byte[] arrived = new byte[MaxMessage + 1]; // a text comes with a zero at its end

    // Whoever waits for one of these goes on on a thread of .NET, because the link can't be disposed on one of the
    // library's.
    private readonly TaskCompletionSource<LinkToken> mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Looked up once, because Windows can let that wait while something else in the game is being loaded.
    private readonly delegate* unmanaged<int, int> waiting;
    private readonly delegate* unmanaged<int, byte*, int, int> sending;
    private readonly delegate* unmanaged<int, byte*, int*, int> taking;

    // the library's own numbers, 0 for what isn't made
    private readonly int connection;
    private readonly int voice;
    private readonly int music;
    private Relay? relay;
    private bool disposed;
    private int end; // 1: it has ended, 2: through the other end's fault

    // for measuring in tests
    internal long BytesSent;
    internal long MessagesSent;
    internal long BytesReceived;
    internal long MessagesReceived;

    internal void ResetReceived()
    {
        lock (receiving)
            BytesReceived = MessagesReceived = 0;
    }

    /// <summary>What the server has to know about our end.</summary>
    public Task<LinkToken> Mine => mine.Task;
    public Task Opened => opened.Task;
    public Task Ended => ended.Task;

    /// <summary>It ended because the other end broke the rules of the link.</summary>
    public bool Foul => Volatile.Read(ref end) == 2;
    public delegate void PacketHandler(ReadOnlySpan<byte> packet);

    /// <summary>
    /// Gets everything that comes, on a thread of the library. An error in it costs that packet and nothing else.
    /// </summary>
    public PacketHandler? Packet;

    /// <summary>Makes our end. It isn't linked to anything until <see cref="Connect"/>.</summary>
    /// <exception cref="VoiceException">The library is missing, or can't do it.</exception>
    public ServerLink()
    {
        lock (making) // against a Shutdown at the same time
        {
            links[number] = this;
            try
            {
                waiting = (delegate* unmanaged<int, int>)Export("rtcGetBufferedAmount");
                sending = (delegate* unmanaged<int, byte*, int, int>)Export("rtcSendMessage");
                taking = (delegate* unmanaged<int, byte*, int*, int>)Export("rtcReceiveMessage");
                fixed (
                    byte* here = "127.0.0.1"u8,
                        offer = "offer"u8
                )
                {
                    // DisableFingerprintVerification stays 0: the library holds the certificate against the
                    // fingerprint.
                    var configuration = new Configuration
                    {
                        BindAddress = (nint)here,
                        DisableAutoNegotiation = 1,
                        MaxMessageSize = MaxMessage,
                    };
                    connection = Check(
                        ((delegate* unmanaged<Configuration*, int>)Export("rtcCreatePeerConnection"))(&configuration)
                    );
                    // its channels take it over from there
                    ((delegate* unmanaged<int, nint, void>)Export("rtcSetUserPointer"))(connection, number);
                    Listen("rtcSetLocalDescriptionCallback", connection, onDescription);
                    Listen("rtcSetStateChangeCallback", connection, onState);
                    Listen("rtcSetDataChannelCallback", connection, onChannel);
                    voice = Channel("voice"u8, 0, 0); // lost speech is never sent again
                    music = Channel("music"u8, 1, MusicMs);
                    Listen("rtcSetOpenCallback", voice, onOpen);
                    Listen("rtcSetClosedCallback", voice, onClosed);
                    Listen("rtcSetAvailableCallback", voice, onMessages);
                    Listen("rtcSetAvailableCallback", music, onMessages);
                    Check(Call("rtcSetLocalDescription", connection, (nint)offer));
                }
            }
            catch (Exception e)
            {
                Dispose();
                throw e as VoiceException ?? new VoiceException("voice-failed", e);
            }
        }
    }

    /// <summary>
    /// A channel that each end makes by itself, so that nothing about it goes over the line. What comes through it may
    /// be out of order.
    /// </summary>
    /// <param name="name">Has to be a literal: only that has the zero behind it which the library looks for.</param>
    /// <param name="ms">How long something that was lost is sent again. 0: not at all.</param>
    private int Channel(ReadOnlySpan<byte> name, ushort stream, uint ms)
    {
        var options = new ChannelInit
        {
            Unordered = 1,
            Unreliable = 1,
            MaxPacketLifeTime = ms,
            Negotiated = 1,
            ManualStream = 1,
            Stream = stream,
        };
        fixed (byte* label = name)
            return Check(
                ((delegate* unmanaged<int, byte*, ChannelInit*, int>)Export("rtcCreateDataChannelEx"))(
                    connection,
                    label,
                    &options
                )
            );
    }

    /// <summary>
    /// Starts the link. Whether it comes to anything, <see cref="Opened"/> and <see cref="Ended"/> tell. Does nothing
    /// if the link has ended, was disposed, or was started before.
    /// </summary>
    /// <param name="theirs">What the server told us about its end.</param>
    /// <param name="server">Where voice goes, see VoiceSession.</param>
    /// <param name="port">The server's voice port.</param>
    /// <exception cref="VoiceException">What the server told us can't be right, or the library can't do it.</exception>
    public void Connect(LinkToken theirs, IPAddress server, int port)
    {
        lock (making)
        {
            if (Volatile.Read(ref end) != 0 || relay != null)
                return;
            if (theirs is not { Valid: true } || port is < 1 or > 65535)
                throw new VoiceException("voice-failed");
            if (SpoilNext)
            {
                SpoilNext = false;
                Finish(false);
                return;
            }
            relay = new(server, port, Finish);
            fixed (
                byte* description = Encoding.UTF8.GetBytes(theirs.Describe(relay.Port) + '\0'),
                    answer = "answer"u8
            )
                Check(
                    ((delegate* unmanaged<int, byte*, byte*, int>)Export("rtcSetRemoteDescription"))(
                        connection,
                        description,
                        answer
                    )
                );
        }
    }

    public bool IsOpen => opened.Task.IsCompletedSuccessfully && Volatile.Read(ref end) == 0;

    /// <summary>False when the line is not open or can't keep up; the packet is dropped then.</summary>
    public bool Send(ReadOnlySpan<byte> packet, bool asMusic = false)
    {
        var channel = asMusic ? music : voice;
        if (!IsOpen || waiting(channel) is < 0 or > MaxWaiting)
            return false;
        fixed (byte* data = packet)
            if (sending(channel, data, packet.Length) < 0)
                return false;
        Interlocked.Add(ref BytesSent, packet.Length);
        Interlocked.Increment(ref MessagesSent);
        return true;
    }

    /// <summary>
    /// Takes out what has come through a channel, right when it is read from the line, so everything comes one after
    /// the other. The library's own callback for messages isn't used: it only begins once the channel is open, and
    /// until then a full channel would stop the thread that reads the line.
    /// </summary>
    private void Receive(int channel)
    {
        lock (receiving)
            fixed (byte* buffer = arrived)
                for (var size = arrived.Length; taking(channel, buffer, &size) == 0; size = arrived.Length)
                {
                    if (disposed || Foul)
                        continue; // taken out all the same, so that the channel doesn't fill up
                    if (!messages.Take() || !bytes.Take(Math.Abs(size)))
                        Finish(true); // the size of a text is below 0
                    else if (size is > 0 and <= MaxPacket)
                    {
                        BytesReceived += size;
                        MessagesReceived++;
                        Packet?.Invoke(new(buffer, size));
                    }
                }
    }

    /// <summary>Ends the link. Only the first reason counts.</summary>
    private void Finish(bool foul)
    {
        if (Interlocked.CompareExchange(ref end, foul ? 2 : 1, 0) == 0)
            ended.TrySetResult();
    }

    /// <summary>Stops sending. Whoever waits for <see cref="Ended"/> disposes the link.</summary>
    public void End() => Finish(false);

    /// <summary>
    /// <see cref="Packet"/> isn't called any more once this has returned. For that it waits for a call that is under
    /// way. So never do this on a thread of the library, and never while holding a lock that <see cref="Packet"/>
    /// needs.
    /// </summary>
    public void Dispose()
    {
        lock (making)
        {
            if (disposed)
                return;
            lock (receiving)
                disposed = true;
            Finish(false);
            mine.TrySetCanceled();
            // Deleting waits for the library's calls, and some of them come only now. So neither they nor what they do
            // may need the lock that is held here.
            if (voice != 0)
                _ = Call("rtcDeleteDataChannel", voice);
            if (music != 0)
                _ = Call("rtcDeleteDataChannel", music);
            if (connection != 0)
                _ = Call("rtcDeletePeerConnection", connection);
            relay?.Dispose();
            links.TryRemove(number, out _); // last, because Receive has to find the link until its channels are gone
        }
    }

    /// <summary>
    /// Ends the library's threads, so that nothing of ours is called after the plugin is unloaded. A later link starts
    /// them again.
    /// </summary>
    public static void Shutdown()
    {
        foreach (var link in links.Values)
            link.Dispose(); // or rtcCleanup and a call for a link that is left would wait for each other
        if (library.IsValueCreated)
            ((delegate* unmanaged<void>)Export("rtcCleanup"))();
    }

    /// <summary>For tests: the next line ends in the middle of the handshake.</summary>
    internal static volatile bool SpoilNext;

    /// <summary>For tests: the line drops, as when the network goes away.</summary>
    internal void Break()
    {
        lock (making)
            relay?.Dispose();
    }

    /// <summary>
    /// Whether the other end says in this packet that it shows no certificate. The library checks the certificate by
    /// itself, and the <see cref="Relay"/> leaves out such a packet before that. A certificate can have any bytes in
    /// it, so only the beginning of a message counts.
    /// </summary>
    internal static bool LacksCertificate(ReadOnlySpan<byte> packet)
    {
        // One packet can hold several records (RFC 6347, 4.1): the type, at 3 the epoch, at 11 the length, and from 13
        // on what is in it. What has another type than 20 to 23 isn't DTLS 1.2, and neither this nor the library reads
        // any further there.
        while (packet.Length > 13 && packet[0] is >= 20 and <= 23)
        {
            var content = packet[13..];
            content = content[..Math.Min(content.Length, BinaryPrimitives.ReadUInt16BigEndian(packet[11..]))];
            // 22 is the handshake, and from epoch 1 on it is encrypted
            var readable = packet[0] == 22 && BinaryPrimitives.ReadUInt16BigEndian(packet[3..]) == 0;
            if (readable && (EmptyCertificateIn(content, whole: false) || EmptyCertificateIn(content, whole: true)))
                return true;
            packet = packet[(13 + content.Length)..];
        }
        return false;
    }

    /// <summary>
    /// The same for what is in one record, message after message. The head of each has 12 bytes (RFC 6347, 4.2.2): the
    /// type, at 1 the length of the whole message, and at 9 that of the piece of it that is here.
    /// </summary>
    /// <param name="whole">
    /// Which of the two lengths leads to the next message. By the standard it is that of the piece, and the library
    /// goes by that of the whole message.
    /// </param>
    private static bool EmptyCertificateIn(ReadOnlySpan<byte> messages, bool whole)
    {
        while (messages.Length >= 4)
        {
            // 11 is a certificate message. If it is 3 bytes long, they are the length of an empty list (RFC 5246,
            // 7.4.6).
            if (messages[0] == 11 && Length(messages[1..]) == 3)
                return true;
            if (messages.Length < 12)
                return false;
            messages = messages[Math.Min(messages.Length, 12 + Length(messages[(whole ? 1 : 9)..]))..];
        }
        return false;
    }

    private static int Length(ReadOnlySpan<byte> three) => three[0] << 16 | three[1] << 8 | three[2];

    // ---- what the library calls: on its own threads and at any time, also while something is being closed ----

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Event(int id, nint number);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Change(int id, int what, nint number);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Text(int id, nint text, nint type, nint number);

    // These stay for as long as the program: the library has only their addresses, so .NET can't know that they are in
    // use.
    private static readonly Event onOpen = (_, number) => Safely(() => Find(number)?.opened.TrySetResult());
    private static readonly Event onClosed = (_, number) => Safely(() => Find(number)?.Finish(false));
    private static readonly Event onMessages = (id, number) => Safely(() => Find(number)?.Receive(id));

    private static readonly Change onState = (_, state, number) =>
        Safely(() =>
        {
            if (state >= Disconnected)
                Find(number)?.Finish(false);
        });

    private static readonly Text onDescription = (_, text, _, number) =>
        Safely(() =>
        {
            if (LinkToken.Read(Marshal.PtrToStringUTF8(text) ?? "") is { Valid: true } token)
                Find(number)?.mine.TrySetResult(token);
        });

    /// <summary>
    /// The other end has opened a channel, which ends the link. The channel goes at once, also when its link is gone,
    /// because the library keeps everything that comes through it.
    /// </summary>
    private static readonly Change onChannel = (_, extra, number) =>
        Safely(() =>
        {
            _ = Call("rtcDeleteDataChannel", extra);
            Find(number)?.Finish(true);
        });

    /// <summary>
    /// The library has a number and not the link itself, because .NET moves its objects. Null for one that isn't there
    /// any more.
    /// </summary>
    private static ServerLink? Find(nint number) => links.GetValueOrDefault(number);

    private static void Safely(Action what)
    {
        try
        {
            what();
        }
        catch (Exception)
        { /* an error that gets back into the library would end the whole game */
        }
    }

    // ---- what is called in the library ----

    // rtcInitLogger is never called, so the library logs nothing. There would be addresses in it.

    /// <summary>The address of one function of the library.</summary>
    internal static nint Export(string name) => NativeLibrary.GetExport(library.Value, name);

    private static int Call(string name, int id) => ((delegate* unmanaged<int, int>)Export(name))(id);

    private static int Call(string name, int id, nint with) =>
        ((delegate* unmanaged<int, nint, int>)Export(name))(id, with);

    private static void Listen(string name, int id, Delegate what) =>
        Check(Call(name, id, Marshal.GetFunctionPointerForDelegate(what)));

    private static int Check(int result) => result < 0 ? throw new VoiceException("voice-failed") : result;

    // As rtc.h of the library has them (rtcConfiguration, rtcDataChannelInit). The tests use them too, for the other
    // end.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Configuration
    {
        public nint IceServers;
        public int IceServersCount;
        public nint ProxyServer;
        public nint BindAddress;
        public int CertificateType;
        public nint CertificateFile;
        public nint KeyFile;
        public nint KeyPassword;
        public int TransportPolicy;
        public byte IceTcp;
        public byte IceUdpMux;
        public byte DisableAutoNegotiation;
        public byte ForceMediaTransport;
        public ushort PortBegin;
        public ushort PortEnd;
        public int Mtu;
        public int MaxMessageSize;
        public byte DisableFingerprintVerification;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ChannelInit
    {
        public byte Unordered;
        public byte Unreliable;
        public uint MaxPacketLifeTime;
        public uint MaxRetransmits;
        public nint Protocol;
        public byte Negotiated;
        public byte ManualStream;
        public ushort Stream;
    }
}
