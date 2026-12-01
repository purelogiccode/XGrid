using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Memory units for the in-process core. The core runs the USB and block
/// operations on its own main loop; this type only maps the status codes into
/// the shell's vocabulary.
/// </summary>
public sealed class InProcessMemoryCards : ICoreMemoryCards
{
    private readonly XemuInProcessCore _core;

    /// <summary>Creates the service for one loaded core.</summary>
    /// <param name="core">In-process core.</param>
    public InProcessMemoryCards(XemuInProcessCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _core = core;
    }

    /// <inheritdoc />
    public XemuMemoryCardStatus Status
    {
        get
        {
            int status = _core.XmuStatus;
            return Enum.IsDefined(typeof(XemuMemoryCardStatus), status)
                ? (XemuMemoryCardStatus)status
                : XemuMemoryCardStatus.Failed;
        }
    }

    /// <inheritdoc />
    public string Error => _core.XmuError;

    /// <inheritdoc />
    public bool IsAttached(int player, int slot)
    {
        return _core.XmuAttached(player, slot) == 1;
    }

    /// <inheritdoc />
    public string GetPath(int player, int slot)
    {
        return _core.XmuPath(player, slot);
    }

    /// <inheritdoc />
    public bool TryAttach(int player, int slot, string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Describe(_core.XmuAttach(player, slot, path), out problem);
    }

    /// <inheritdoc />
    public bool TryDetach(int player, int slot, out string problem)
    {
        return Describe(_core.XmuDetach(player, slot), out problem);
    }

    private static bool Describe(int status, out string problem)
    {
        problem = status switch
        {
            0 => string.Empty,
            -1 => "The emulator is not running.",
            -2 => "That memory-card image cannot be used.",
            -3 => "A memory-card change is still in progress.",
            _ => $"The emulator refused the memory-card change (status {status}).",
        };
        return status == 0;
    }
}
