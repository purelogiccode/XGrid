using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services.TexturePacks;

/// <summary>One pack folder discovered for a title.</summary>
internal sealed class TexturePackEntry
{
    /// <summary>Gets the folder name used in the selection file.</summary>
    public string FolderName { get; init; } = string.Empty;

    /// <summary>Gets the absolute pack folder path.</summary>
    public string DirectoryPath { get; init; } = string.Empty;

    /// <summary>Gets the display name from <c>pack.json</c>, or the folder name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets the optional author from <c>pack.json</c>.</summary>
    public string Author { get; init; } = string.Empty;

    /// <summary>Gets the optional version from <c>pack.json</c>.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Gets the optional description from <c>pack.json</c>.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>Gets the number of valid hash-named PNG/DDS replacement files.</summary>
    public int TextureCount { get; init; }

    /// <summary>Gets the number of image files ignored because their names were not hashes.</summary>
    public int IgnoredImageCount { get; init; }

    /// <summary>Gets readable problems found while reading this pack.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <summary>Result of scanning one title's texture pack folder.</summary>
internal sealed class TexturePackScanResult
{
    /// <summary>Gets the discovered pack folders in ordinal name order.</summary>
    public IReadOnlyList<TexturePackEntry> Packs { get; init; } = [];

    /// <summary>Gets the enabled pack folder names.</summary>
    public IReadOnlySet<string> EnabledFolders { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Gets a value indicating whether texture dumping is enabled for the title.</summary>
    public bool DumpTextures { get; init; }

    /// <summary>Gets readable selection or folder warnings.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <summary>The texture pack inputs selected for one core launch.</summary>
internal sealed class TexturePackLaunchSelection
{
    /// <summary>Gets an empty selection.</summary>
    public static TexturePackLaunchSelection Empty { get; } = new();

    /// <summary>Gets the enabled pack folders in launch priority order.</summary>
    public IReadOnlyList<string> PackDirectories { get; init; } = [];

    /// <summary>Gets the dump target folder when texture dumping is enabled, or empty.</summary>
    public string DumpDirectory { get; init; } = string.Empty;
}

/// <summary>
/// Discovers per-title texture packs under
/// <c>&lt;data&gt;/texture-packs/&lt;TITLEID&gt;/</c> and persists the enabled
/// packs and dump switch in <c>selected.json</c> beside them.
/// </summary>
internal sealed class TexturePackCatalog
{
    /// <summary>Largest number of enabled packs passed to one launch.</summary>
    internal const int MaxActivePacks = 32;

    private const int MaxSelectionFileBytes = 1024 * 1024;
    private const int MaxMetadataFileBytes = 64 * 1024;
    private const int MaxScanDepth = 4;
    private const int MaxProblems = 64;

    private readonly string _root;

    /// <summary>Creates a catalog rooted at <c>&lt;data&gt;/texture-packs</c>.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public TexturePackCatalog(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _root = Path.Combine(dataDirectory, "texture-packs");
    }

    /// <summary>Gets the texture packs root folder.</summary>
    public string RootDirectory => _root;

    /// <summary>Returns the title's texture pack folder.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>The path under the texture packs root.</returns>
    public string TitleDirectory(uint titleId)
    {
        return Path.Combine(
            _root,
            titleId.ToString("X8", CultureInfo.InvariantCulture));
    }

    /// <summary>Returns the title's selection file path.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>The path to <c>selected.json</c> inside the title folder.</returns>
    public string SelectionFile(uint titleId)
    {
        return Path.Combine(TitleDirectory(titleId), "selected.json");
    }

    /// <summary>Returns the title's texture dump folder.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>The path under <c>texture-dumps</c>.</returns>
    public string DumpDirectory(uint titleId)
    {
        string dataRoot = Path.GetDirectoryName(_root) ?? _root;
        return Path.Combine(
            dataRoot,
            "texture-dumps",
            titleId.ToString("X8", CultureInfo.InvariantCulture));
    }

    /// <summary>Scans one title's texture pack folder.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>Discovered packs, enabled names, dump switch and warnings.</returns>
    public TexturePackScanResult ScanTitle(uint titleId)
    {
        if (titleId == 0)
        {
            return new TexturePackScanResult();
        }

        string directory = TitleDirectory(titleId);
        if (!Directory.Exists(directory))
        {
            return new TexturePackScanResult();
        }

        var problems = new List<string>();
        (HashSet<string> enabled, bool dump) = LoadSelection(titleId, problems);
        var packs = new List<TexturePackEntry>();

        string[] directories;
        try
        {
            directories = [.. Directory.EnumerateDirectories(directory)
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddProblem(problems, "The texture pack folder could not be read: " + exception.Message);
            return new TexturePackScanResult { Problems = problems };
        }

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string packDirectory in directories)
        {
            string folderName = Path.GetFileName(packDirectory);
            if (string.IsNullOrWhiteSpace(folderName) || !IsPlainName(folderName))
            {
                AddProblem(problems, $"Ignored a pack folder with an unusable name: '{folderName}'.");
                continue;
            }

            existing.Add(folderName);
            packs.Add(ScanPack(folderName, packDirectory, problems));
        }

        foreach (string selected in enabled.OrderBy(static name => name, StringComparer.Ordinal))
        {
            if (!existing.Contains(selected))
            {
                AddProblem(problems, $"selected.json names a missing pack '{selected}'.");
            }
        }

        return new TexturePackScanResult
        {
            Packs = packs,
            EnabledFolders = new HashSet<string>(
                enabled.Where(existing.Contains),
                StringComparer.OrdinalIgnoreCase),
            DumpTextures = dump,
            Problems = problems,
        };
    }

    /// <summary>
    /// Saves the enabled packs and dump switch for one title. An empty
    /// selection with dumping off removes <c>selected.json</c>.
    /// </summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <param name="enabledFolders">Enabled pack folder names.</param>
    /// <param name="dumpTextures">Whether to dump guest textures for pack authoring.</param>
    /// <param name="problem">Receives a readable failure reason.</param>
    /// <returns>True when the selection file was replaced or removed.</returns>
    public bool SaveSelections(
        uint titleId,
        IEnumerable<string> enabledFolders,
        bool dumpTextures,
        out string problem)
    {
        problem = string.Empty;
        if (titleId == 0)
        {
            problem = "A title id is required before saving texture packs.";
            return false;
        }

        var enabled = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in enabledFolders)
        {
            string name = raw;
            if (string.IsNullOrWhiteSpace(name) || !IsPlainName(name))
            {
                problem = $"The pack folder name '{name}' is invalid.";
                return false;
            }

            enabled.Add(name);
            if (enabled.Count > MaxActivePacks)
            {
                problem = string.Create(
                    CultureInfo.InvariantCulture,
                    $"At most {MaxActivePacks} texture packs can be enabled for one title.");
                return false;
            }
        }

        string path = SelectionFile(titleId);
        if (enabled.Count == 0 && !dumpTextures)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problem = "Could not remove the texture pack selection: " + exception.Message;
                return false;
            }

            return true;
        }

        string json;
        using (var stream = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString(
                    "titleId",
                    titleId.ToString("X8", CultureInfo.InvariantCulture));
                writer.WriteStartArray("packs");
                foreach (string name in enabled)
                {
                    writer.WriteStringValue(name);
                }

                writer.WriteEndArray();
                writer.WriteBoolean("dump", dumpTextures);
                writer.WriteEndObject();
            }

            json = Encoding.UTF8.GetString(stream.ToArray()) + Environment.NewLine;
        }

        try
        {
            _ = Directory.CreateDirectory(TitleDirectory(titleId));
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = "Could not save the texture pack selection: " + exception.Message;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Loads the enabled pack folders and dump folder for a launch. Scan
    /// warnings are logged; enabled folders that do not exist are skipped.
    /// </summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <param name="titleId">Running or launching title id.</param>
    /// <returns>The pack directories in enabled-name order and optional dump folder.</returns>
    internal static TexturePackLaunchSelection LoadSelectionsForLaunch(
        string dataDirectory,
        uint titleId)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || titleId == 0)
        {
            return TexturePackLaunchSelection.Empty;
        }

        var catalog = new TexturePackCatalog(dataDirectory);
        TexturePackScanResult scan = catalog.ScanTitle(titleId);
        foreach (string problem in scan.Problems)
        {
            Log.Warning("Texture packs: {Problem}", problem);
        }

        var directories = new List<string>(Math.Min(scan.Packs.Count, MaxActivePacks));
        foreach (TexturePackEntry pack in scan.Packs)
        {
            if (directories.Count >= MaxActivePacks)
            {
                break;
            }

            if (!scan.EnabledFolders.Contains(pack.FolderName))
            {
                continue;
            }

            if (pack.DirectoryPath.Contains('\n')
                || pack.DirectoryPath.Contains('\r'))
            {
                Log.Warning(
                    "Texture pack '{Pack}' has a path the cores cannot list line by line.",
                    pack.FolderName);
                continue;
            }

            directories.Add(pack.DirectoryPath);
        }

        return new TexturePackLaunchSelection
        {
            PackDirectories = directories,
            DumpDirectory = scan.DumpTextures ? catalog.DumpDirectory(titleId) : string.Empty,
        };
    }

    private static TexturePackEntry ScanPack(
        string folderName,
        string directory,
        List<string> problems)
    {
        string name = folderName;
        string author = string.Empty;
        string version = string.Empty;
        string description = string.Empty;
        var packProblems = new List<string>();
        string metadataPath = Path.Combine(directory, "pack.json");
        if (File.Exists(metadataPath))
        {
            ReadMetadata(
                metadataPath,
                ref name,
                ref author,
                ref version,
                ref description,
                packProblems);
            foreach (string issue in packProblems)
            {
                AddProblem(problems, $"{folderName}/pack.json: {issue}");
            }
        }

        int textures = 0;
        int ignored = 0;
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((directory, 0));
        while (pending.Count > 0)
        {
            (string current, int depth) = pending.Pop();
            if (depth > MaxScanDepth)
            {
                AddProblem(problems, $"{folderName}: folders are nested deeper than {MaxScanDepth} levels.");
                continue;
            }

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(current);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AddProblem(problems, $"{folderName}: a folder could not be read: {exception.Message}");
                continue;
            }

            foreach (string entry in entries)
            {
                if (Directory.Exists(entry))
                {
                    pending.Push((entry, depth + 1));
                    continue;
                }

                if (!File.Exists(entry))
                {
                    continue;
                }

                if (string.Equals(
                        Path.GetFileName(entry),
                        "pack.json",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (IsImageExtension(entry))
                {
                    if (IsHashImageName(Path.GetFileName(entry)))
                    {
                        textures++;
                    }
                    else
                    {
                        ignored++;
                    }
                }
            }
        }

        if (ignored > 0)
        {
            packProblems.Add(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ignored {ignored} image file(s) whose names are not 16 hex-digit texture hashes."));
        }

        return new TexturePackEntry
        {
            FolderName = folderName,
            DirectoryPath = directory,
            Name = name,
            Author = author,
            Version = version,
            Description = description,
            TextureCount = textures,
            IgnoredImageCount = ignored,
            Problems = packProblems,
        };
    }

    private static void ReadMetadata(
        string path,
        ref string name,
        ref string author,
        ref string version,
        ref string description,
        List<string> problems)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxMetadataFileBytes)
            {
                problems.Add("metadata is larger than 64 KiB; using the folder name.");
                return;
            }

            string json = File.ReadAllText(path);
            using JsonDocument document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add("metadata is not a JSON object; using the folder name.");
                return;
            }

            string? ReadString(string key)
            {
                if (!root.TryGetProperty(key, out JsonElement value)
                    || value.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                return value.GetString()?.Trim();
            }

            string? parsedName = ReadString("name");
            if (!string.IsNullOrWhiteSpace(parsedName))
            {
                name = Truncate(parsedName, 120);
            }

            author = Truncate(ReadString("author") ?? string.Empty, 120);
            version = Truncate(ReadString("version") ?? string.Empty, 40);
            description = Truncate(ReadString("description") ?? string.Empty, 600);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException)
        {
            problems.Add("metadata could not be read: " + exception.Message);
        }
    }

    private (HashSet<string> Enabled, bool Dump) LoadSelection(
        uint titleId,
        List<string> problems)
    {
        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool dump = false;
        string path = SelectionFile(titleId);
        if (!File.Exists(path))
        {
            return (enabled, false);
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxSelectionFileBytes)
            {
                AddProblem(problems, "selected.json is larger than 1 MiB.");
                return (enabled, false);
            }

            string json = File.ReadAllText(path);
            using JsonDocument document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("titleId", out JsonElement titleElement)
                || titleElement.ValueKind != JsonValueKind.String)
            {
                AddProblem(problems, "selected.json is missing its title id.");
                return (enabled, false);
            }

            string? parsedTitleText = titleElement.GetString();
            if (!uint.TryParse(
                    parsedTitleText,
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,
                    out uint parsedTitle)
                || parsedTitle != titleId)
            {
                AddProblem(problems, "selected.json targets another title id.");
                return (enabled, false);
            }

            if (root.TryGetProperty("dump", out JsonElement dumpElement))
            {
                if (dumpElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    dump = dumpElement.GetBoolean();
                }
                else
                {
                    AddProblem(problems, "selected.json has a non-boolean dump setting.");
                }
            }

            if (root.TryGetProperty("packs", out JsonElement packsElement))
            {
                if (packsElement.ValueKind != JsonValueKind.Array)
                {
                    AddProblem(problems, "selected.json has a non-array packs setting.");
                    return (enabled, dump);
                }

                foreach (JsonElement entry in packsElement.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.String)
                    {
                        AddProblem(problems, "selected.json has a non-string pack entry.");
                        continue;
                    }

                    string? packName = entry.GetString();
                    if (string.IsNullOrWhiteSpace(packName) || !IsPlainName(packName))
                    {
                        AddProblem(problems, "selected.json has an invalid pack name.");
                        continue;
                    }

                    enabled.Add(packName);
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException)
        {
            AddProblem(problems, "selected.json could not be read: " + exception.Message);
        }

        return (enabled, dump);
    }

    private static bool IsPlainName(string name)
    {
        return !string.IsNullOrWhiteSpace(name)
               && name.IndexOfAny(['/', '\\', ':', '\r', '\n']) < 0
               && !string.Equals(name, ".", StringComparison.Ordinal)
               && !string.Equals(name, "..", StringComparison.Ordinal);
    }

    private static bool IsImageExtension(string path)
    {
        return path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHashImageName(string fileName)
    {
        if (fileName.Length < 5 || !IsImageExtension(fileName))
        {
            return false;
        }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.Length != 16)
        {
            return false;
        }

        foreach (char c in stem)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string Truncate(string value, int length)
    {
        return value.Length <= length ? value : value[..length];
    }

    private static void AddProblem(List<string> problems, string message)
    {
        if (problems.Count < MaxProblems)
        {
            problems.Add(message);
        }
    }
}
