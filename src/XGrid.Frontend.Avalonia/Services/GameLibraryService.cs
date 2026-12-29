using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using Serilog;
using XGrid.Frontend.Avalonia.Models;
using XGrid.XboxFs;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// One incremental snapshot of a library scan. Entries are sorted and exclude
/// discs hidden by a playlist, matching the completed scan.
/// </summary>
/// <param name="Games">Games discovered so far.</param>
/// <param name="FilesScanned">Files inspected so far.</param>
/// <param name="FoldersCompleted">Library roots completed so far.</param>
/// <param name="FolderCount">Total configured roots.</param>
/// <param name="Completed">True for the final snapshot.</param>
public sealed record LibraryScanUpdate(
    IReadOnlyList<GameEntry> Games,
    int FilesScanned,
    int FoldersCompleted,
    int FolderCount,
    bool Completed);

/// <summary>Scans configured folders for Xbox disc images and executables.</summary>
public static class GameLibraryService
{
    private const int MaxEntries = 4096;
    private const int PublishBatchSize = 64;

    /// <summary>Scans the given folders recursively (missing folders are skipped).</summary>
    /// <param name="folders">Library roots.</param>
    /// <param name="coversDirectory">Shared covers folder, or null for sibling images only.</param>
    /// <param name="resolveTitleIds">
    /// True to open each image and read its XBE certificate. The library page
    /// passes false so adding a large folder is a directory scan; the title id
    /// is resolved when a game launches.
    /// </param>
    /// <param name="coverOptions">Cover matching options, or null for the defaults.</param>
    /// <param name="chihiroCoversDirectory">
    /// Chihiro cover folder, or null to reuse <paramref name="coversDirectory"/>.
    /// </param>
    /// <param name="progress">
    /// Optional receiver for progress and incremental snapshots. It is called
    /// on the scan thread; marshalling to the UI thread is the caller's job.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels enumeration between files, folders and batch publications.
    /// </param>
    public static List<GameEntry> Scan(
        IEnumerable<string> folders,
        string? coversDirectory = null,
        bool resolveTitleIds = true,
        CoverMatchOptions? coverOptions = null,
        string? chihiroCoversDirectory = null,
        IProgress<LibraryScanUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        cancellationToken.ThrowIfCancellationRequested();

        string[] roots = [.. folders];
        StringComparer pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var seen = new HashSet<string>(pathComparer);
        var playlistDiscs = new HashSet<string>(pathComparer);
        var entries = new List<GameEntry>();
        LocalCoverIndex covers = LocalCoverIndex.Create(
            coversDirectory,
            coverOptions?.StripAnnotations ?? true);
        LocalCoverIndex chihiroCovers =
            string.IsNullOrWhiteSpace(chihiroCoversDirectory)
            || pathComparer.Equals(chihiroCoversDirectory, coversDirectory)
                ? covers
                : LocalCoverIndex.Create(
                    chihiroCoversDirectory,
                    coverOptions?.StripAnnotations ?? true);
        int filesScanned = 0;
        int foldersCompleted = 0;
        int lastPublishedGames = 0;
        long lastPublishTicks = Stopwatch.GetTimestamp();

        List<GameEntry> Snapshot()
        {
            var snapshot = new List<GameEntry>(entries.Count);
            foreach (GameEntry entry in entries)
            {
                if (entry.Format != GameFormat.M3u && playlistDiscs.Contains(entry.Path))
                {
                    continue;
                }

                snapshot.Add(entry);
            }

            snapshot.Sort(static (left, right) =>
                string.Compare(left.Title, right.Title, StringComparison.CurrentCultureIgnoreCase));
            return snapshot;
        }

        void Publish(bool completed)
        {
            if (progress is null)
            {
                return;
            }

            progress.Report(new LibraryScanUpdate(
                Snapshot(),
                filesScanned,
                foldersCompleted,
                roots.Length,
                completed));
            lastPublishedGames = entries.Count;
            lastPublishTicks = Stopwatch.GetTimestamp();
        }

        for (int folderIndex = 0; folderIndex < roots.Length; folderIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= MaxEntries)
            {
                foldersCompleted = roots.Length;
                break;
            }

            string folder = roots[folderIndex];
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                foldersCompleted = folderIndex + 1;
                Publish(completed: false);
                continue;
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint,
            };

            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    filesScanned++;
                    if (entries.Count >= MaxEntries)
                    {
                        break;
                    }

                    if (!IsGameCandidate(file))
                    {
                        if (progress is not null
                            && (filesScanned & 63) == 0
                            && Stopwatch.GetTimestamp() - lastPublishTicks
                                >= Stopwatch.Frequency / 5)
                        {
                            Publish(completed: false);
                        }

                        continue;
                    }

                    // A folder game is one entry for the folder holding
                    // default.xbe; the scanner encounters that file inside it.
                    string candidatePath = file;
                    if (string.Equals(
                            Path.GetFileName(file),
                            XboxGameFolder.DefaultExecutableName,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        string? parent = Path.GetDirectoryName(file);
                        if (parent is not null)
                        {
                            candidatePath = Path.GetFullPath(parent);
                        }
                    }

                    if (!seen.Add(Path.GetFullPath(candidatePath)))
                    {
                        if (progress is not null
                            && (filesScanned & 63) == 0
                            && Stopwatch.GetTimestamp() - lastPublishTicks
                                >= Stopwatch.Frequency / 5)
                        {
                            Publish(completed: false);
                        }

                        continue;
                    }

                    LocalCoverIndex fileCovers =
                        Path.GetExtension(file).Equals(".bin", StringComparison.OrdinalIgnoreCase)
                            ? chihiroCovers
                            : covers;
                    GameEntry? entry = GameEntry.FromFile(
                        candidatePath,
                        fileCovers,
                        resolveTitleIds,
                        coverOptions);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                        if (entry.Format == GameFormat.M3u)
                        {
                            foreach (string disc in entry.Discs)
                            {
                                playlistDiscs.Add(disc);
                            }
                        }

                        if (entries.Count - lastPublishedGames >= PublishBatchSize
                            || Stopwatch.GetTimestamp() - lastPublishTicks
                                >= Stopwatch.Frequency / 5)
                        {
                            Publish(completed: false);
                        }
                    }
                }
            }
            catch (IOException exception)
            {
                Log.Debug(exception, "A library folder disappeared during the scan: {Folder}", folder);
            }
            catch (UnauthorizedAccessException exception)
            {
                Log.Debug(exception, "A library folder is not readable: {Folder}", folder);
            }

            foldersCompleted = folderIndex + 1;
            Publish(completed: false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        List<GameEntry> finished = Snapshot();
        progress?.Report(new LibraryScanUpdate(
            finished,
            filesScanned,
            foldersCompleted,
            roots.Length,
            Completed: true));
        return finished;
    }

    /// <summary>
    /// Returns true when a path is a supported library entry: a known image
    /// extension, a loose executable, or an extracted game folder with
    /// default.xbe.
    /// </summary>
    public static bool IsGameCandidate(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string extension = Path.GetExtension(path);
        if (extension.Equals(".cci", StringComparison.OrdinalIgnoreCase))
        {
            // A split set is one game: list the first part and let the core
            // discover the rest from it.
            return IsPrimaryCciPart(path);
        }

        if (extension.Equals(".iso", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xiso", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".chd", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".zar", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bin", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xbe", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".m3u", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return XboxGameFolder.TryResolve(path, out _, out _);
    }

    private static bool IsPrimaryCciPart(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        int separator = name.LastIndexOf('.');
        if (separator <= 0 || separator == name.Length - 1)
        {
            return true;
        }

        return !int.TryParse(
                   name.AsSpan(separator + 1),
                   NumberStyles.None,
                   CultureInfo.InvariantCulture,
                   out int part)
               || part == 1;
    }
}
