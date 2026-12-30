using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Identifies the snapshot store a save state belongs to. The qcow2 file's
/// content changes whenever any snapshot is written, so the fingerprint is a
/// hash of the normalized store path rather than its bytes. That stays stable
/// across saves while still detecting a different HDD or snapshot-store file.
/// </summary>
public static class SaveStateStoreFingerprint
{
    /// <summary>Computes the fingerprint for a store path.</summary>
    /// <param name="storePath">Absolute or relative store path, or an empty string.</param>
    /// <returns>A short stable fingerprint, or an empty string when there is no store.</returns>
    public static string Compute(string? storePath)
    {
        if (string.IsNullOrWhiteSpace(storePath))
        {
            return string.Empty;
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(storePath);
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException)
        {
            normalized = storePath;
        }

        if (OperatingSystem.IsWindows())
        {
            normalized = normalized.ToUpperInvariant();
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(hash)[..16];
    }

    /// <summary>
    /// Resolves the file that owns snapshots for a launch. An Xbox qcow2 HDD
    /// holds them itself; a raw HDD (or no HDD) uses the dedicated store.
    /// Chihiro always uses its own store.
    /// </summary>
    /// <param name="launch">Core launch settings.</param>
    /// <returns>The snapshot store path, or an empty string when none is known.</returns>
    public static string ResolveStorePath(XemuLaunchSettings launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        if (launch.IsXBased)
        {
            return launch.Core2StateDirectory;
        }

        if (launch.IsChihiro)
        {
            return launch.ChihiroSnapshotStorePath;
        }

        bool dedicatedStore = string.IsNullOrWhiteSpace(launch.HddPath)
                              || string.Equals(
                                  launch.HddFormat,
                                  "raw",
                                  StringComparison.OrdinalIgnoreCase);
        return dedicatedStore ? launch.SnapshotStorePath : launch.HddPath;
    }
}
