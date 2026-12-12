using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Stores the small PNG previews shown by the save-state manager. The picture
/// itself is captured and encoded by the core's screenshot path; the shell
/// only copies the completed file into its documented preview folder and keeps
/// that folder bounded in count and total bytes.
/// </summary>
public sealed class SaveStatePreviewStore
{
    /// <summary>The preview folder name inside the shell's <c>xemu</c> folder.</summary>
    public const string FolderName = "save-state-previews";

    /// <summary>The largest number of previews kept on disk.</summary>
    public const int MaxPreviews = 64;

    /// <summary>The largest total preview size kept on disk.</summary>
    public const long MaxTotalBytes = 64L * 1024 * 1024;

    private readonly Lock _gate = new();
    private readonly string _directory;

    /// <summary>Creates the preview store under the per-user data folder.</summary>
    public SaveStatePreviewStore()
        : this(SettingsStore.ResolveDirectory())
    {
    }

    /// <summary>Creates the preview store under an explicit data folder (tests and tools).</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    internal SaveStatePreviewStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _directory = Path.Combine(dataDirectory, "xemu", FolderName);
    }

    /// <summary>Gets the preview folder path.</summary>
    public string DirectoryPath => _directory;

    /// <summary>Gets the deterministic preview path for a snapshot name.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <returns>An absolute path ending in <c>.png</c>.</returns>
    public string PreviewPath(string snapshotName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotName);

        var safe = new StringBuilder(snapshotName.Length);
        foreach (char character in snapshotName)
        {
            safe.Append(char.IsLetterOrDigit(character) || character is '-' or '_' or '.'
                ? character
                : '_');
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(snapshotName));
        string suffix = Convert.ToHexStringLower(hash)[..8];
        string stem = safe.Length <= 64 ? safe.ToString() : safe.ToString(0, 64);
        return Path.Combine(_directory, stem + "-" + suffix + ".png");
    }

    /// <summary>
    /// Copies a completed core screenshot into the preview folder under the
    /// snapshot name. The copy replaces any previous preview for that state.
    /// </summary>
    /// <param name="screenshotPath">Completed screenshot PNG.</param>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="previewPath">Receives the preview path on success.</param>
    /// <param name="problem">Receives the failure reason, or an empty string.</param>
    /// <returns>True when the preview was written.</returns>
    public bool TryCopy(
        string screenshotPath,
        string snapshotName,
        out string previewPath,
        out string problem)
    {
        previewPath = string.Empty;
        problem = string.Empty;
        if (string.IsNullOrWhiteSpace(screenshotPath) || !File.Exists(screenshotPath))
        {
            problem = "The core screenshot file is missing.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(snapshotName))
        {
            problem = "The save-state name is empty.";
            return false;
        }

        lock (_gate)
        {
            string destination = PreviewPath(snapshotName);
            string temporary = destination + ".tmp";
            try
            {
                Directory.CreateDirectory(_directory);
                File.Copy(screenshotPath, temporary, overwrite: true);
                File.Move(temporary, destination, overwrite: true);
                previewPath = destination;
                return true;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException
                                                  or ArgumentException)
            {
                problem = "The save-state preview could not be written: " + exception.Message;
                Log.Debug(exception, "Could not write the save-state preview");
                TryDelete(temporary);
                return false;
            }
        }
    }

    /// <summary>Deletes the preview for a snapshot name.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    public void Delete(string snapshotName)
    {
        if (string.IsNullOrWhiteSpace(snapshotName))
        {
            return;
        }

        lock (_gate)
        {
            TryDelete(PreviewPath(snapshotName));
        }
    }

    /// <summary>
    /// Removes previews that no entry references and then enforces the count
    /// and total-size bounds, deleting the oldest previews first.
    /// </summary>
    /// <param name="entries">Managed entries in the sidecar.</param>
    /// <returns>The preview paths that were removed.</returns>
    public IReadOnlyList<string> Prune(IReadOnlyList<SaveStateEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_gate)
        {
            var removed = new List<string>();
            if (!Directory.Exists(_directory))
            {
                return removed;
            }

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var savedAt = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < entries.Count; index++)
            {
                SaveStateEntry entry = entries[index];
                if (!string.IsNullOrWhiteSpace(entry.SnapshotName))
                {
                    string preview = PreviewPath(entry.SnapshotName);
                    referenced.Add(preview);
                    savedAt[preview] = entry.SavedAtUtc;
                }
            }

            try
            {
                foreach (string path in Directory.EnumerateFiles(_directory, "*.png"))
                {
                    if (!referenced.Contains(path))
                    {
                        TryDelete(path);
                        removed.Add(path);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException)
            {
                Log.Debug(exception, "The save-state preview folder could not be enumerated");
                return removed;
            }

            var remaining = new List<(string Path, long Bytes, DateTimeOffset SavedAt)>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(_directory, "*.png"))
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (!savedAt.TryGetValue(path, out DateTimeOffset saved))
                        {
                            saved = DateTimeOffset.MinValue;
                        }

                        remaining.Add((path, info.Length, saved));
                    }
                    catch (Exception exception) when (exception is IOException
                                                          or UnauthorizedAccessException)
                    {
                        Log.Debug(exception, "A save-state preview disappeared during cleanup");
                    }
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException)
            {
                Log.Debug(exception, "The save-state preview folder could not be enumerated");
                return removed;
            }

            int count = remaining.Count;
            long total = remaining.Sum(static item => item.Bytes);
            foreach ((string path, long bytes, _) in remaining
                         .OrderBy(static item => item.SavedAt)
                         .ThenBy(static item => item.Path, StringComparer.OrdinalIgnoreCase))
            {
                if (count <= MaxPreviews && total <= MaxTotalBytes)
                {
                    break;
                }

                TryDelete(path);
                removed.Add(path);
                count--;
                total -= bytes;
            }

            return removed;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not delete a save-state preview");
        }
    }
}
