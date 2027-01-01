// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// A line of Windows' volume mixer. A program can have several there, and has others for each output.
/// </summary>
public interface IMixerLine
{
    /// <summary>This one, for as long as it is open.</summary>
    string Id { get; }

    /// <summary>
    /// The same again when the program was closed and opened once more: Windows remembers the volume for it.
    /// </summary>
    string Name { get; }

    /// <summary>Whether it belongs to this process, or to one that it has started.</summary>
    bool IsFrom(int process);

    /// <summary>Its volume, 0 to 1, and whether it is playing. Null: it is gone.</summary>
    (float Volume, bool Playing)? Now { get; }

    void Set(float volume);
}

/// <summary>Windows' volume mixer.</summary>
public interface IVolumeMixer : IDisposable
{
    /// <summary>All of its lines. That takes a few milliseconds.</summary>
    IReadOnlyList<IMixerLine> Lines();

    /// <summary>A program has opened another one and will play in a moment. Comes from a thread of its own.</summary>
    event Action<IMixerLine>? Opened;
}
