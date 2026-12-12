using System;
using System.Globalization;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Snapshot names for the four quick slots. Legacy global names
/// (<c>xgrid-slot-1</c>) remain loadable; a save from a known title writes a
/// per-title name so two games never overwrite each other's slot.
/// </summary>
public static class SaveStateSlotNames
{
    /// <summary>The number of quick slots the shell offers.</summary>
    public const int SlotCount = 4;

    /// <summary>Gets the name of a legacy/global slot.</summary>
    /// <param name="slot">Slot number, 1 to <see cref="SlotCount"/>.</param>
    /// <returns>The stable snapshot name.</returns>
    public static string Global(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slot);
        return string.Create(CultureInfo.InvariantCulture, $"xgrid-slot-{slot}");
    }

    /// <summary>
    /// Gets the name of a slot inside a title's namespace. A zero title id
    /// keeps the legacy global name.
    /// </summary>
    /// <param name="titleId">XBE certificate title id, or 0 when unknown.</param>
    /// <param name="slot">Slot number, 1 to <see cref="SlotCount"/>.</param>
    /// <returns>The snapshot name for this title and slot.</returns>
    public static string ForTitle(uint titleId, int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slot);
        return titleId == 0
            ? Global(slot)
            : string.Create(CultureInfo.InvariantCulture, $"xgrid-slot-{titleId:X8}-{slot}");
    }

    /// <summary>Returns true when a slot number is one the shell offers.</summary>
    /// <param name="slot">Slot number.</param>
    public static bool IsValidSlot(int slot)
    {
        return slot >= 1 && slot <= SlotCount;
    }

    /// <summary>
    /// Parses a managed quick-slot name. Session snapshots and arbitrary names
    /// return false.
    /// </summary>
    /// <param name="name">Snapshot name.</param>
    /// <param name="titleId">Receives the title id, or 0 for a legacy slot.</param>
    /// <param name="slot">Receives the slot number when parsing succeeds.</param>
    /// <returns>True when the name is a legacy or per-title quick slot.</returns>
    public static bool TryParse(string? name, out uint titleId, out int slot)
    {
        titleId = 0;
        slot = 0;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string[] parts = name.Split('-');
        if (parts.Length == 3
            && string.Equals(parts[0], "xgrid", StringComparison.Ordinal)
            && string.Equals(parts[1], "slot", StringComparison.Ordinal)
            && TryParseSlot(parts[2], out slot))
        {
            return true;
        }

        if (parts.Length == 4
            && string.Equals(parts[0], "xgrid", StringComparison.Ordinal)
            && string.Equals(parts[1], "slot", StringComparison.Ordinal)
            && parts[2].Length == 8
            && uint.TryParse(
                parts[2],
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out titleId)
            && titleId != 0
            && TryParseSlot(parts[3], out slot))
        {
            return true;
        }

        titleId = 0;
        slot = 0;
        return false;
    }

    /// <summary>
    /// Returns the friendlier label used when no user label exists.
    /// </summary>
    /// <param name="name">Snapshot name.</param>
    /// <returns>A slot label, or the snapshot name.</returns>
    public static string Describe(string name)
    {
        return TryParse(name, out _, out int slot)
            ? string.Create(CultureInfo.InvariantCulture, $"Slot {slot}")
            : name;
    }

    private static bool TryParseSlot(string text, out int slot)
    {
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out slot)
               && IsValidSlot(slot);
    }
}
