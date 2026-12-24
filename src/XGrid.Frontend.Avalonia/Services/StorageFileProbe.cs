using System;
using System.IO;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Probes whether the core can open the hard-disk image before a launch. On
/// Windows the core opens the image for read/write with FILE_SHARE_READ; using
/// the same request here detects another emulator or process holding it and
/// turns the startup crash into an actionable message.
/// </summary>
internal static class StorageFileProbe
{
    /// <summary>
    /// Returns a user-facing problem when the storage image cannot be opened by
    /// the core, or null when it is free (or the host does not enforce sharing
    /// this way).
    /// </summary>
    /// <param name="path">Resolved hard-disk image path.</param>
    /// <returns>A problem message, or null.</returns>
    internal static string? DescribeProblem(string? path)
    {
        if (!OperatingSystem.IsWindows()
            || string.IsNullOrWhiteSpace(path)
            || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.Read,
                bufferSize: 1,
                FileOptions.None);
            return null;
        }
        catch (IOException exception) when (IsSharingViolation(exception))
        {
            return XemuCoreFaults.StorageOpenProblem;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return XemuCoreFaults.StorageOpenProblem;
        }
    }

    private static bool IsSharingViolation(IOException exception)
    {
        int code = exception.HResult & 0xFFFF;
        return code is 32 or 33;
    }
}
