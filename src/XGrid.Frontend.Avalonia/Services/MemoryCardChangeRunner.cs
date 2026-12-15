using System;
using System.Diagnostics.CodeAnalysis;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Which memory-unit operation the shell queued.</summary>
public enum MemoryCardOperation
{
    /// <summary>No request was made.</summary>
    None = 0,

    /// <summary>Attaching a card image.</summary>
    Attach = 1,

    /// <summary>Detaching a card.</summary>
    Detach = 2,
}

/// <summary>The outcome of one memory-unit request the shell waited on.</summary>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
public sealed class MemoryCardChangeResult
{
    /// <summary>Creates a result.</summary>
    /// <param name="succeeded">True when the core finished the request.</param>
    /// <param name="operation">The queued operation.</param>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    /// <param name="path">The image that was attached (empty for a detach).</param>
    /// <param name="message">What to log and toast.</param>
    public MemoryCardChangeResult(
        bool succeeded,
        MemoryCardOperation operation,
        int player,
        int slot,
        string path,
        string message)
    {
        Succeeded = succeeded;
        Operation = operation;
        Player = player;
        Slot = slot;
        Path = path;
        Message = message;
    }

    /// <summary>Gets a value indicating whether the core finished the request.</summary>
    public bool Succeeded { get; }

    /// <summary>Gets the operation that was queued.</summary>
    public MemoryCardOperation Operation { get; }

    /// <summary>Gets the controller port.</summary>
    public int Player { get; }

    /// <summary>Gets the expansion slot.</summary>
    public int Slot { get; }

    /// <summary>Gets the attached image path, or an empty string.</summary>
    public string Path { get; }

    /// <summary>Gets the message that describes what happened.</summary>
    public string Message { get; }
}

/// <summary>
/// Turns the core's one-at-a-time memory-unit requests into a shell operation:
/// a single outstanding request and one completion message. The core changes
/// the USB device on its own main loop, so the shell queues the operation and
/// waits by polling.
/// </summary>
public sealed class MemoryCardChangeRunner
{
    private readonly ICoreMemoryCards? _cards;
    private readonly Func<long> _clock;
    private readonly long _timeoutMs;
    private bool _pending;
    private long _deadline;
    private MemoryCardOperation _operation;
    private int _player;
    private int _slot;
    private string _path = string.Empty;

    /// <summary>Creates a runner over one core's memory-unit controls.</summary>
    /// <param name="cards">Core service, or null when the core cannot provide it.</param>
    /// <param name="timeoutMs">How long one request may take before it is abandoned.</param>
    /// <param name="clock">Millisecond clock (tests pass their own).</param>
    public MemoryCardChangeRunner(
        ICoreMemoryCards? cards,
        long timeoutMs = 30_000,
        Func<long>? clock = null)
    {
        _cards = cards;
        _timeoutMs = timeoutMs;
        _clock = clock ?? (static () => Environment.TickCount64);
    }

    /// <summary>Gets a value indicating whether the core can manage cards.</summary>
    public bool IsSupported => _cards is not null;

    /// <summary>Gets a value indicating whether a request is still running.</summary>
    public bool IsBusy => _pending;

    /// <summary>Gets the operation of the running (or last) request.</summary>
    public MemoryCardOperation Operation => _operation;

    /// <summary>Gets the player of the running (or last) request.</summary>
    public int Player => _player;

    /// <summary>Gets the slot of the running (or last) request.</summary>
    public int Slot => _slot;

    /// <summary>Gets the image path of the running (or last) request.</summary>
    public string Path => _path;

    /// <summary>Queues attachment of one card image.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    /// <param name="path">Writable FATX image.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryAttach(int player, int slot, string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return TryStart(MemoryCardOperation.Attach, player, slot, path, out problem);
    }

    /// <summary>Queues detachment of one card.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryDetach(int player, int slot, out string problem)
    {
        return TryStart(MemoryCardOperation.Detach, player, slot, string.Empty, out problem);
    }

    /// <summary>
    /// Reports the finished request, or null while it is still running. A
    /// request reports once; later calls return null.
    /// </summary>
    public MemoryCardChangeResult? Poll()
    {
        if (!_pending || _cards is null)
        {
            return null;
        }

        XemuMemoryCardStatus status = _cards.Status;
        if (status == XemuMemoryCardStatus.Pending)
        {
            if (_clock() <= _deadline)
            {
                return null;
            }

            _pending = false;
            return new MemoryCardChangeResult(
                false,
                _operation,
                _player,
                _slot,
                _path,
                "The emulator did not answer the memory-card change.");
        }

        _pending = false;
        if (status is XemuMemoryCardStatus.Failed or XemuMemoryCardStatus.Idle)
        {
            string error = _cards.Error;
            return new MemoryCardChangeResult(
                false,
                _operation,
                _player,
                _slot,
                _path,
                string.IsNullOrWhiteSpace(error)
                    ? status == XemuMemoryCardStatus.Idle
                        ? "The emulator did not answer the memory-card change."
                        : "The emulator could not change the memory card."
                    : error);
        }

        string slotName = $"Player {_player + 1} slot {(char)('A' + _slot)}";
        return new MemoryCardChangeResult(
            true,
            _operation,
            _player,
            _slot,
            _path,
            _operation == MemoryCardOperation.Attach
                ? $"Memory card attached to {slotName}."
                : $"Memory card ejected from {slotName}.");
    }

    private bool TryStart(
        MemoryCardOperation operation,
        int player,
        int slot,
        string path,
        out string problem)
    {
        problem = string.Empty;
        if (_cards is null)
        {
            problem = "Memory-card control is not available for this core.";
            return false;
        }

        if (_pending)
        {
            problem = "A memory-card change is still in progress.";
            return false;
        }

        if (player is < 0 or > 3 || slot is < 0 or > 1)
        {
            problem = "That memory-card slot does not exist.";
            return false;
        }

        bool accepted = operation == MemoryCardOperation.Attach
            ? _cards.TryAttach(player, slot, path, out problem)
            : _cards.TryDetach(player, slot, out problem);
        if (!accepted)
        {
            return false;
        }

        _pending = true;
        _operation = operation;
        _player = player;
        _slot = slot;
        _path = path;
        _deadline = _clock() + _timeoutMs;
        return true;
    }
}
