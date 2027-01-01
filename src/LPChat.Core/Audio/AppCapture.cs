// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LPChat.Core;

/// <summary>
/// Captures the sound of one running program (Windows "process loopback", Windows 10 2004 or later). The COM calls are
/// made by hand, because .NET's COM support doesn't work in an assembly that can be unloaded, as plugins are.
/// </summary>
internal sealed unsafe class AppCapture : IDisposable
{
    private readonly AutoResetEvent ready = new(false);
    private readonly Thread thread;
    private readonly Action<float[]> samples;
    private readonly Action ended;
    private readonly Process program;
    private nint client;
    private nint capture;
    private volatile bool stop;

    /// <param name="samples">Called with interleaved 48 kHz stereo, on a thread of its own.</param>
    /// <param name="ended">The program was closed.</param>
    public AppCapture(int processId, Action<float[]> samples, Action ended)
    {
        if (Processes.IsUs(processId))
            throw new VoiceException("music-source-is-game"); // our own output would come back as an echo
        (this.samples, this.ended) = (samples, ended);
        try
        {
            program = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            throw new VoiceException("music-source-closed");
        }
        client = Activate(processId);
        try
        {
            var format = new WaveFormat
            {
                Tag = 3,
                Channels = 2,
                Rate = AudioFormat.Rate,
                BytesPerSecond = AudioFormat.Rate * 8,
                Block = 8,
                Bits = 32,
            };
            const uint Loopback = 0x00020000;
            const uint EventCallback = 0x00040000;
            // Initialize
            Check(
                ((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, WaveFormat*, Guid*, int>)Method(client, 3))(
                    client,
                    0,
                    Loopback | EventCallback,
                    0,
                    0,
                    &format,
                    null
                )
            );
            // SetEventHandle
            Check(
                ((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(client, 13))(
                    client,
                    ready.SafeWaitHandle.DangerousGetHandle()
                )
            );
            var id = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"); // IAudioCaptureClient
            nint found;
            // GetService
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Method(client, 14))(client, &id, &found));
            capture = found;
            Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(client, 10))(client)); // Start
        }
        catch
        {
            Free();
            throw;
        }
        thread = new Thread(Run) { IsBackground = true, Name = "lpchat music capture" };
        thread.Start();
    }

    private bool Gone()
    {
        try
        {
            return program.HasExited;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return false; // a program with more rights than ours can't be asked
        }
    }

    private void Run()
    {
        for (long checkAt = 0; !stop; )
        {
            ready.WaitOne(200);
            if (Environment.TickCount64 is var now && now >= checkAt)
            {
                checkAt = now + 2000;
                if (Gone())
                {
                    ended();
                    return;
                }
            }
            while (!stop)
            {
                byte* data;
                uint frames;
                uint flags;
                // GetBuffer
                if (
                    ((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, ulong*, ulong*, int>)Method(capture, 3))(
                        capture,
                        &data,
                        &frames,
                        &flags,
                        null,
                        null
                    ) != 0
                    || frames == 0
                )
                    break;
                var stereo = new float[frames * 2];
                if ((flags & 2) == 0)
                    new ReadOnlySpan<float>(data, stereo.Length).CopyTo(stereo); // 2: silent, the buffer holds nothing
                // ReleaseBuffer
                _ = ((delegate* unmanaged[Stdcall]<nint, uint, int>)Method(capture, 4))(capture, frames);
                samples(stereo);
            }
        }
    }

    public void Dispose()
    {
        if (stop)
            return;
        stop = true;
        ready.Set();
        if (Thread.CurrentThread != thread)
            thread.Join(1000);
        Free();
        ready.Dispose();
        program.Dispose();
    }

    private void Free()
    {
        if (client != 0)
            _ = ((delegate* unmanaged[Stdcall]<nint, int>)Method(client, 11))(client); // Stop
        foreach (var pointer in new[] { capture, client })
            if (pointer != 0)
                Marshal.Release(pointer);
        (capture, client) = (0, 0);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat
    {
        public ushort Tag;
        public ushort Channels;
        public int Rate;
        public int BytesPerSecond;
        public ushort Block;
        public ushort Bits;
        public ushort Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LoopbackParams
    {
        public int Type;
        public int ProcessId;
        public int Mode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlobVariant
    {
        public ushort Type;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public uint Size;
        public nint Data;
    }

    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(
        string device,
        Guid* id,
        BlobVariant* parameters,
        nint handler,
        nint* operation
    );

    /// <summary>The method with this number of a COM object.</summary>
    private static nint Method(nint obj, int index) => (*(nint**)obj)[index];

    private static void Check(int result)
    {
        if (result < 0)
            throw new VoiceException("music-capture-failed", Marshal.GetExceptionForHR(result));
    }

    /// <summary>Activation is asynchronous in Windows; this waits until it is done.</summary>
    private static nint Activate(int processId)
    {
        using var handler = new Handler();
        var loopback = new LoopbackParams
        {
            Type = 1,
            ProcessId = processId,
            Mode = 0, // this process and all it started
        };
        var variant = new BlobVariant
        {
            Type = 0x41, // VT_BLOB
            Size = (uint)sizeof(LoopbackParams),
            Data = (nint)(&loopback),
        };
        var id = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"); // IAudioClient
        nint operation;
        Check(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", &id, &variant, handler.Pointer, &operation));
        try
        {
            if (!handler.Done.WaitOne(5000))
                throw new VoiceException("music-capture-failed");
            int result;
            nint made;
            // GetActivateResult
            Check(
                ((delegate* unmanaged[Stdcall]<nint, int*, nint*, int>)Method(operation, 3))(operation, &result, &made)
            );
            Check(result);
            return made;
        }
        finally
        {
            Marshal.Release(operation);
        }
    }

    /// <summary>
    /// The smallest COM object that Windows can tell "done": IUnknown plus one method, callable from any thread.
    /// </summary>
    private sealed class Handler : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Query(nint self, Guid* id, nint* found);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint Count(nint self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Completed(nint self, nint operation);

        private static readonly HashSet<Guid> interfaces =
        [
            new("00000000-0000-0000-C000-000000000046"), // IUnknown
            new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), // IAgileObject
            new("41D949AB-9862-444A-80F6-C261334DA5EB"), // IActivateAudioInterfaceCompletionHandler
        ];

        // what Windows still holds, or the garbage collector would take the methods away from it
        private static readonly List<Handler> held = [];

        private readonly Delegate[] methods;
        private int references = 1;

        public readonly ManualResetEvent Done = new(false);
        public readonly nint Pointer;

        public Handler()
        {
            methods =
            [
                (Query)(
                    (self, id, found) =>
                    {
                        var ok = interfaces.Contains(*id);
                        *found = ok ? self : 0;
                        if (ok)
                            Interlocked.Increment(ref references);
                        return ok ? 0 : unchecked((int)0x80004002); // E_NOINTERFACE
                    }
                ),
                (Count)(_ => (uint)Interlocked.Increment(ref references)),
                (Count)(_ => (uint)Interlocked.Decrement(ref references)),
                (Completed)(
                    (_, _) =>
                    {
                        Done.Set();
                        return 0;
                    }
                ),
            ];
            Pointer = Marshal.AllocHGlobal(nint.Size * 5);
            // a COM object begins with a pointer to its table of methods, which follows right behind it here
            var memory = (nint*)Pointer;
            memory[0] = Pointer + nint.Size;
            for (var i = 0; i < methods.Length; i++)
                memory[i + 1] = Marshal.GetFunctionPointerForDelegate(methods[i]);
        }

        public void Dispose()
        {
            // Windows lets go of it shortly after the call. If it doesn't, all of it stays.
            for (var i = 0; i < 200 && Volatile.Read(ref references) > 1; i++)
                Thread.Sleep(5);
            if (Volatile.Read(ref references) > 1)
            {
                lock (held)
                    held.Add(this);
                return;
            }
            Marshal.FreeHGlobal(Pointer);
            Done.Dispose();
            GC.KeepAlive(methods);
        }
    }
}

/// <summary>Which process started which.</summary>
internal static unsafe class Processes
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public uint Size;
        public uint Usage;
        public int Id;
        public nint Heap;
        public uint Module;
        public uint Threads;
        public int Parent;
        public int Priority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string File;
    }

    [DllImport("kernel32.dll")]
    private static extern nint CreateToolhelp32Snapshot(uint what, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    private static extern bool First(nint snapshot, ref Entry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    private static extern bool Next(nint snapshot, ref Entry entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    public static Dictionary<int, (int Parent, string File)> All()
    {
        var all = new Dictionary<int, (int, string)>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == -1)
            return all;
        var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
        for (var more = First(snapshot, ref entry); more; more = Next(snapshot, ref entry))
            all[entry.Id] = (entry.Parent, entry.File);
        CloseHandle(snapshot);
        return all;
    }

    /// <summary>
    /// This process or one that started it: capturing those would include the game and everything the plugin plays.
    /// </summary>
    public static bool IsUs(int id) => Line(Environment.ProcessId, All()).Contains(id);

    /// <summary>The same program as ours, started once more and still running.</summary>
    public static bool IsOtherGame(int id)
    {
        if (id == 0 || id == Environment.ProcessId)
            return false;
        var all = All();
        return all.TryGetValue(id, out var other)
            && all.TryGetValue(Environment.ProcessId, out var us)
            && other.File.Equals(us.File, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The process and its ancestors, nearest first.</summary>
    public static List<int> Line(int id, Dictionary<int, (int Parent, string File)> all)
    {
        var line = new List<int>();
        while (id != 0 && !line.Contains(id))
        {
            line.Add(id);
            if (!all.TryGetValue(id, out var process))
                break;
            id = process.Parent;
        }
        return line;
    }

    /// <summary>
    /// The topmost process of the same program, because a browser plays from helper processes that come and go.
    /// </summary>
    public static int Root(int id, Dictionary<int, (int Parent, string File)> all)
    {
        while (
            all.TryGetValue(id, out var process)
            && all.TryGetValue(process.Parent, out var parent)
            && parent.File.Equals(process.File, StringComparison.OrdinalIgnoreCase)
            && process.Parent != id
        )
            id = process.Parent;
        return id;
    }
}
