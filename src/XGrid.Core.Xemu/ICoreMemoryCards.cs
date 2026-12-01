namespace XGrid.Core.Xemu;

/// <summary>The state of the core's memory-unit request slot.</summary>
public enum XemuMemoryCardStatus
{
    /// <summary>Nothing was requested yet.</summary>
    Idle = 0,

    /// <summary>The core accepted a request and has not finished it.</summary>
    Pending = 1,

    /// <summary>The last request finished successfully.</summary>
    Completed = 2,

    /// <summary>The last request failed; see the error text.</summary>
    Failed = 3,
}

/// <summary>
/// Xbox memory units as the core exposes them. Attach and detach create or
/// remove a USB storage device on a controller expansion slot, so the request
/// runs on the core's main loop and the shell polls the status.
/// </summary>
public interface ICoreMemoryCards
{
    /// <summary>Gets the last request's state.</summary>
    XemuMemoryCardStatus Status { get; }

    /// <summary>Gets the last request's error text, or an empty string.</summary>
    string Error { get; }

    /// <summary>Reports whether a slot currently holds a card.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    bool IsAttached(int player, int slot);

    /// <summary>Gets the attached card's image path, or an empty string.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    string GetPath(int player, int slot);

    /// <summary>Queues attachment of a memory-unit image.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    /// <param name="path">Writable FATX image.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core accepted the request.</returns>
    bool TryAttach(int player, int slot, string path, out string problem);

    /// <summary>Queues detachment of a memory unit.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core accepted the request.</returns>
    bool TryDetach(int player, int slot, out string problem);
}
