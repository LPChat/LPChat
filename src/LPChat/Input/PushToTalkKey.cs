// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Runtime.InteropServices;

namespace LPChat;

/// <summary>
/// Asks Windows whether one key or mouse button is down, at the moment when somebody wants to know. The plugin never listens to the
/// keyboard and never presses a key.
/// </summary>
public static class PushToTalkKey
{
    /// <summary>For the tests, which have neither: the game in front, and a keyboard.</summary>
    internal static (Func<bool> Front, Func<int, bool> Down)? Stand = null;

    /// <summary>
    /// Whether the window in front belongs to this process, which is the game. If no window is in front there is no
    /// owner either.
    /// </summary>
    public static bool GameHasFocus() =>
        Stand is { } stand
            ? stand.Front()
            : GetWindowThreadProcessId(GetForegroundWindow(), out var owner) != 0 && owner == Environment.ProcessId;

    /// <summary>
    /// The highest bit, which makes the number negative, says that the key is down. The lowest one only says that it
    /// was pressed at some time since anybody asked last.
    /// </summary>
    public static bool IsDown(int key) => Stand is { } stand ? stand.Down(key) : GetAsyncKeyState(key) < 0;

    [DllImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(nint window, out int process);
}
