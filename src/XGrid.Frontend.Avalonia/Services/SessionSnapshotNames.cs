using System;
using System.Collections.Generic;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Names used by the automatic session snapshot. The shell alternates between
/// two generations so a save never overwrites the snapshot it is replacing:
/// the new state is written to the inactive name and the session sidecar is
/// the commit point that selects it.
/// </summary>
public static class SessionSnapshotNames
{
    /// <summary>The primary session snapshot name and the pre-generation name.</summary>
    public const string Primary = "xgrid-session";

    /// <summary>The alternate session snapshot name.</summary>
    public const string Backup = "xgrid-session-backup";

    /// <summary>Returns a value indicating whether a name belongs to the session snapshot.</summary>
    /// <param name="name">Snapshot name to check.</param>
    /// <returns>True for either session generation.</returns>
    public static bool IsSession(string? name)
    {
        return string.Equals(name, Primary, StringComparison.Ordinal)
               || string.Equals(name, Backup, StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns the generation a save should write. The current snapshot is
    /// never the target, so an interrupted save leaves it intact.
    /// </summary>
    /// <param name="current">Current session snapshot name, or null when unknown.</param>
    /// <returns>The inactive session snapshot name.</returns>
    public static string Next(string? current)
    {
        return string.Equals(current, Backup, StringComparison.Ordinal) ? Primary : Backup;
    }

    /// <summary>
    /// Returns the session snapshots a successful resume consumes. Both
    /// generations are removed, because leaving the other one behind after
    /// deleting the sidecar would make a later launch resume the old state.
    /// </summary>
    /// <param name="loadedName">The generation that was just loaded.</param>
    /// <param name="names">Snapshot names reported by the core.</param>
    /// <returns>The loaded generation first, then the other one when present.</returns>
    public static IReadOnlyList<string> ResumeCleanupNames(
        string loadedName,
        IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (!IsSession(loadedName))
        {
            return [];
        }

        var cleanup = new List<string> { loadedName };
        string other = Next(loadedName);
        if (Contains(names, other))
        {
            cleanup.Add(other);
        }

        return cleanup;
    }

    /// <summary>
    /// Resolves the current session snapshot. A recorded name wins while that
    /// snapshot still exists; otherwise the snapshot list is used so a missing
    /// sidecar or a stale pointer cannot make a save target the only existing
    /// generation.
    /// </summary>
    /// <param name="names">Snapshot names reported by the core.</param>
    /// <param name="recordedName">Snapshot name recorded by the session sidecar, or null.</param>
    /// <returns>The name to treat as current.</returns>
    public static string ResolveCurrent(IReadOnlyList<string> names, string? recordedName)
    {
        ArgumentNullException.ThrowIfNull(names);

        // A recorded name only wins while that snapshot still exists. If it
        // was removed, the other generation is the only state left and must
        // stay the save target's opposite.
        if (IsSession(recordedName) && Contains(names, recordedName!))
        {
            return recordedName!;
        }

        if (Contains(names, Primary))
        {
            return Primary;
        }

        if (Contains(names, Backup))
        {
            return Backup;
        }

        return IsSession(recordedName) ? recordedName! : Primary;
    }

    private static bool Contains(IReadOnlyList<string> names, string name)
    {
        for (int i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
