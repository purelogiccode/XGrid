using System.Collections.Generic;

namespace XGrid.Core.Xemu;

/// <summary>One snapshot with the VM-state size reported by the core.</summary>
/// <param name="Name">Snapshot name.</param>
/// <param name="VmStateBytes">Size of the stored VM state in bytes, or 0 when unknown.</param>
public readonly record struct SaveStateSnapshot(string Name, long VmStateBytes);

/// <summary>
/// Optional save-state detail source. Older cores answer names but not sizes;
/// callers must treat this interface as an enhancement, not a requirement.
/// </summary>
public interface ISaveStateDetails
{
    /// <summary>Gets the snapshots and sizes from the last refresh, in core order.</summary>
    IReadOnlyList<SaveStateSnapshot> Snapshots { get; }
}
