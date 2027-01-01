// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Collections.Concurrent;

namespace LPChat.Core;

/// <summary>
/// Test stand-in for a second person: joins next to the one who asked, by a one-time ticket, and repeats their voice
/// one second later. Opens no microphone and no speakers.
/// </summary>
public sealed class EchoPeer(Action<string> log) : IAsyncDisposable
{
    public const string Name = "Echo (test)";
    private const int DelayMs = 1000;
    private readonly ConcurrentQueue<(long Due, byte[] Packet)> queue = new();
    private readonly CancellationTokenSource stop = new();
    private VoiceSession? session;
    private Task loop = Task.CompletedTask;

    public async Task StartAsync(SignedIn owner, string ticket)
    {
        stop.Token.ThrowIfCancellationRequested();
        var current = session = new(owner, log) { MostPeople = 5 };
        current.Voice += (_, seq, opus) =>
        {
            if (queue.Count < 2 * DelayMs / 20)
                queue.Enqueue((Environment.TickCount64 + DelayMs, VoicePacket.Write(seq, opus)));
        }; // two seconds of one voice at most
        await current.ConnectAsync(Name, new { kind = "echo", ticket }, [], stop.Token);
        loop = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                while (queue.TryPeek(out var q) && q.Due <= Environment.TickCount64 && queue.TryDequeue(out q))
                    current.SendPacket(q.Packet);
                try
                {
                    await Task.Delay(10, stop.Token);
                }
                catch (OperationCanceledException) { }
            }
        });
    }

    /// <summary>Why its connection ended, unless we ended it.</summary>
    public Task<string> Lost => session!.Lost;

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await loop;
        if (session != null)
            await session.DisposeAsync();
    }
}
