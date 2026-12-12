using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Serilog;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Persists the last completed library scan so the game list can be shown
/// before the folders are enumerated again. The cache is only a starting
/// point: the normal scan still runs and replaces it when anything changed.
/// </summary>
internal sealed class LibraryCache
{
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;

    /// <summary>Creates a cache under the shell's data directory.</summary>
    internal LibraryCache()
        : this(SettingsStore.ResolveDirectory())
    {
    }

    /// <summary>Creates a cache under an explicit directory (tests).</summary>
    internal LibraryCache(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        _filePath = Path.Combine(directoryPath, "library-cache.json");
    }

    /// <summary>Loads cached entries when the folders and cover options still match.</summary>
    internal bool TryLoad(
        IReadOnlyList<string> folders,
        string coverDirectory,
        string chihiroCoverDirectory,
        CoverMatchOptions options,
        out List<GameEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(options);
        entries = [];
        if (!File.Exists(_filePath))
        {
            return false;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            CacheDocument? document = JsonSerializer.Deserialize<CacheDocument>(json, JsonOptions);
            if (document is null
                || document.Version != FormatVersion
                || document.Folders is null
                || !SameFolders(document.Folders, folders)
                || !string.Equals(document.CoverDirectory, coverDirectory, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(
                    document.ChihiroCoverDirectory,
                    chihiroCoverDirectory,
                    StringComparison.OrdinalIgnoreCase)
                || document.Fuzzy != options.Fuzzy
                || document.StripAnnotations != options.StripAnnotations
                || Math.Abs(document.Threshold - options.Threshold) > 0.0001)
            {
                return false;
            }

            entries = (document.Games ?? [])
                .OfType<CacheEntry>()
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Path))
                .Select(entry => GameEntry.FromCache(
                    entry.Path,
                    entry.Title,
                    Enum.TryParse(entry.Format, ignoreCase: true, out GameFormat format) ? format : GameFormat.Iso,
                    entry.SizeBytes,
                    entry.CoverPath,
                    entry.TitleId))
                .ToList();
            return entries.Count > 0;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not read the library cache");
            return false;
        }
    }

    /// <summary>Writes the completed scan, replacing the previous cache.</summary>
    internal void Save(
        IReadOnlyList<string> folders,
        string coverDirectory,
        string chihiroCoverDirectory,
        CoverMatchOptions options,
        IReadOnlyList<GameEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(entries);

        try
        {
            var document = new CacheDocument
            {
                Version = FormatVersion,
                Folders = [.. folders],
                CoverDirectory = coverDirectory,
                ChihiroCoverDirectory = chihiroCoverDirectory,
                Fuzzy = options.Fuzzy,
                StripAnnotations = options.StripAnnotations,
                Threshold = options.Threshold,
                Games = [.. entries.Select(entry => new CacheEntry
                {
                    Path = entry.Path,
                    Title = entry.Title,
                    Format = entry.Format.ToString(),
                    SizeBytes = entry.SizeBytesValue,
                    CoverPath = entry.CoverPath,
                    TitleId = entry.TitleId,
                })],
            };

            string json = JsonSerializer.Serialize(document, JsonOptions);
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                string temporary = _filePath + ".tmp";
                File.WriteAllText(temporary, json);
                File.Move(temporary, _filePath, overwrite: true);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not save the library cache");
        }
    }

    private static bool SameFolders(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        string[] normalizedLeft = left
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => Path.GetFullPath(folder))
            .Distinct(comparer)
            .OrderBy(folder => folder, comparer)
            .ToArray();
        string[] normalizedRight = right
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => Path.GetFullPath(folder))
            .Distinct(comparer)
            .OrderBy(folder => folder, comparer)
            .ToArray();
        return normalizedLeft.SequenceEqual(normalizedRight, comparer);
    }

    private sealed class CacheDocument
    {
        public int Version { get; set; }

        public List<string>? Folders { get; set; } = [];

        public string CoverDirectory { get; set; } = string.Empty;

        public string ChihiroCoverDirectory { get; set; } = string.Empty;

        public bool Fuzzy { get; set; }

        public bool StripAnnotations { get; set; }

        public double Threshold { get; set; }

        public List<CacheEntry?>? Games { get; set; } = [];
    }

    private sealed class CacheEntry
    {
        public string Path { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Format { get; set; } = string.Empty;

        public long SizeBytes { get; set; }

        public string? CoverPath { get; set; }

        public uint TitleId { get; set; }
    }
}
