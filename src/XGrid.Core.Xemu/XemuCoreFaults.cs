using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Classifies core exit output that is an expected host/storage problem rather
/// than an emulator crash, so the shell can show a useful message without
/// submitting a bug report.
/// </summary>
public static class XemuCoreFaults
{
    /// <summary>User-facing message for a hard-disk image the core cannot open.</summary>
    public const string StorageOpenProblem =
        "The hard-disk image could not be opened. Close any other emulator or program using it and try again.";

    /// <summary>
    /// Returns true when the core failed because its hard-disk image is locked
    /// or otherwise cannot be opened by this process.
    /// </summary>
    /// <param name="message">The fault summary shown to the user.</param>
    /// <param name="logTail">The final lines of the core log.</param>
    /// <param name="hddPath">The active hard-disk image path, when known.</param>
    /// <returns>True for a storage-open failure.</returns>
    public static bool IsStorageConflict(string? message, string? logTail, string? hddPath = null)
    {
        string text = (message ?? string.Empty) + "\n" + (logTail ?? string.Empty);
        bool hasHddPath = !string.IsNullOrWhiteSpace(hddPath);
        foreach (string line in text.Split('\n'))
        {
            if (!line.Contains("Could not open", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.Contains("being used by another process", StringComparison.OrdinalIgnoreCase)
                || line.Contains("used by another process", StringComparison.OrdinalIgnoreCase)
                || line.Contains("sharing violation", StringComparison.OrdinalIgnoreCase)
                || line.Contains("lock violation", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (hasHddPath && line.Contains(hddPath!, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
