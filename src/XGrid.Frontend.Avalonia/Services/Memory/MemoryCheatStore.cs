using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using XGrid.Frontend.Avalonia.Services.Patches;

namespace XGrid.Frontend.Avalonia.Services.Memory;

/// <summary>One watched or frozen value persisted in a per-title cheat file.</summary>
internal sealed class MemoryCheatEntry
{
    /// <summary>Gets the guest physical address.</summary>
    public required uint Address { get; init; }

    /// <summary>Gets the little-endian value bytes.</summary>
    public required byte[] Bytes { get; init; }

    /// <summary>Gets the optional user label.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether the value is frozen on load.</summary>
    public bool Frozen { get; init; }

    /// <summary>Gets the value width in bytes.</summary>
    public int Width => Bytes.Length;
}

/// <summary>The parsed contents of one per-title cheat file or imported patch file.</summary>
internal sealed class MemoryCheatDocument
{
    /// <summary>Gets the XBE certificate title id.</summary>
    public uint TitleId { get; init; }

    /// <summary>Gets the optional XBE certificate version.</summary>
    public uint? Version { get; init; }

    /// <summary>Gets the title or cheat-set name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets the watched entries in file order.</summary>
    public IReadOnlyList<MemoryCheatEntry> Entries { get; init; } = [];
}

/// <summary>
/// Loads and saves per-title cheat files under <c>cheats/</c>. The document
/// reuses the patch engine's JSON shape (<c>titleId</c>, optional
/// <c>version</c>/<c>name</c>, and <c>writes</c> with <c>address</c>/<c>bytes</c>)
/// plus optional per-write <c>label</c> and <c>frozen</c> fields. A file written
/// here remains valid input for the per-title patch store, and patch-file
/// imports are readable by this store.
/// </summary>
internal sealed class MemoryCheatStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private readonly string _directory;

    /// <summary>Creates a store rooted at a shell data folder.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public MemoryCheatStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _directory = Directory(dataDirectory);
    }

    /// <summary>Gets the folder that holds per-title cheat files.</summary>
    public string DirectoryPath => _directory;

    /// <summary>Returns the cheat folder for a shell data folder.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <returns>The <c>cheats</c> folder path.</returns>
    public static string Directory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(dataDirectory, "cheats");
    }

    /// <summary>Returns the cheat file path for one title id.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>The path under the cheat folder.</returns>
    public string PathForTitle(uint titleId)
    {
        return Path.Combine(
            _directory,
            titleId.ToString("X8", CultureInfo.InvariantCulture) + ".json");
    }

    /// <summary>Loads the cheat file for one title; a missing file is empty.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <param name="document">Receives the document.</param>
    /// <param name="problem">Receives a readable warning, or an empty string.</param>
    /// <returns>True when the file was absent or valid.</returns>
    public bool TryLoadTitle(
        uint titleId,
        out MemoryCheatDocument document,
        out string problem)
    {
        string path = PathForTitle(titleId);
        document = Empty(titleId);
        if (!File.Exists(path))
        {
            problem = string.Empty;
            return true;
        }

        if (!TryLoadFile(path, out MemoryCheatDocument loaded, out problem))
        {
            return false;
        }

        if (loaded.TitleId != titleId)
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"The cheat file targets title 0x{loaded.TitleId:X8}, not 0x{titleId:X8}.");
            return false;
        }

        document = loaded;
        return true;
    }

    /// <summary>Loads and validates a cheat or patch file.</summary>
    /// <param name="path">File path.</param>
    /// <param name="document">Receives the document.</param>
    /// <param name="problem">Receives the validation or I/O error.</param>
    /// <returns>True when the file is valid.</returns>
    public static bool TryLoadFile(
        string path,
        out MemoryCheatDocument document,
        out string problem)
    {
        document = Empty(0);
        problem = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            problem = "The cheat file path is empty.";
            return false;
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                problem = "The cheat file does not exist.";
                return false;
            }

            if (info.Length > TitlePatchStore.MaxDocumentBytes)
            {
                problem = "The cheat file is larger than 2 MiB.";
                return false;
            }

            string json = File.ReadAllText(path);
            CheatDocumentDto? parsed = JsonSerializer.Deserialize<CheatDocumentDto>(json, JsonOptions);
            if (parsed is null)
            {
                problem = "The cheat file is empty.";
                return false;
            }

            if (!TitlePatchStore.TryParseTitleId(parsed.TitleId, out uint titleId))
            {
                problem = "titleId must be an 8-digit XBE title id.";
                return false;
            }

            if (!TitlePatchStore.TryParseVersion(parsed.Version, out uint? version, out string versionError))
            {
                problem = versionError;
                return false;
            }

            if (parsed.Writes is null || parsed.Writes.Count == 0)
            {
                problem = "writes must contain at least one entry.";
                return false;
            }

            if (parsed.Writes.Count > MemoryAccess.MaxWatchEntries)
            {
                problem = string.Create(
                    CultureInfo.InvariantCulture,
                    $"The cheat file has more than {MemoryAccess.MaxWatchEntries} entries.");
                return false;
            }

            var entries = new List<MemoryCheatEntry>(parsed.Writes.Count);
            var seen = new HashSet<(uint Address, int Width)>();
            for (int index = 0; index < parsed.Writes.Count; index++)
            {
                CheatWriteDto? write = parsed.Writes[index];
                if (write is null
                    || !TitlePatchStore.TryParseAddress(write.Address, out uint address)
                    || !TitlePatchStore.TryParseBytes(write.Bytes, out byte[] bytes))
                {
                    problem = $"write {index + 1} needs a hexadecimal address and bytes.";
                    return false;
                }

                if (!MemoryValue.IsSupportedWidth(bytes.Length))
                {
                    problem = string.Create(
                        CultureInfo.InvariantCulture,
                        $"write {index + 1} must be 1, 2 or 4 bytes wide.");
                    return false;
                }

                if ((ulong)address + (uint)bytes.Length > uint.MaxValue)
                {
                    problem = $"write {index + 1} wraps the 32-bit guest address space.";
                    return false;
                }

                if (!seen.Add((address, bytes.Length)))
                {
                    problem = string.Create(
                        CultureInfo.InvariantCulture,
                        $"write {index + 1} repeats address 0x{address:X8} at the same width.");
                    return false;
                }

                entries.Add(new MemoryCheatEntry
                {
                    Address = address,
                    Bytes = bytes,
                    Label = CleanText(write.Label),
                    Frozen = write.Frozen ?? false,
                });
            }

            document = new MemoryCheatDocument
            {
                TitleId = titleId,
                Version = version,
                Name = CleanText(parsed.Name),
                Entries = entries,
            };
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or JsonException
                                              or InvalidOperationException)
        {
            problem = "The cheat file could not be read: " + exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Saves a per-title cheat file. Removing the last entry deletes the file so
    /// an empty placeholder never looks like a valid patch.
    /// </summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <param name="version">Optional certificate version.</param>
    /// <param name="name">Display title.</param>
    /// <param name="entries">Entries to persist.</param>
    /// <param name="problem">Receives the failure reason.</param>
    /// <returns>True when the file was replaced or removed.</returns>
    public bool SaveTitle(
        uint titleId,
        uint? version,
        string name,
        IReadOnlyList<MemoryCheatEntry> entries,
        out string problem)
    {
        problem = string.Empty;
        if (titleId == 0)
        {
            problem = "A title id is required before saving a per-title cheat file.";
            return false;
        }

        if (!ValidateEntries(entries, out problem))
        {
            return false;
        }

        string path = PathForTitle(titleId);
        if (entries.Count == 0)
        {
            return DeleteIfExists(path, out problem);
        }

        string json = BuildJson(titleId, version, name, entries, includeEntryMetadata: true);
        return WriteAtomic(path, json, out problem);
    }

    /// <summary>
    /// Exports entries as a standard per-title patch file. The output uses
    /// only the patch engine's fields (<c>titleId</c>, optional
    /// <c>version</c>/<c>name</c>, and <c>writes</c>).
    /// </summary>
    /// <param name="path">Destination file path.</param>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <param name="version">Optional certificate version.</param>
    /// <param name="name">Display name.</param>
    /// <param name="entries">Entries to write.</param>
    /// <param name="problem">Receives the failure reason.</param>
    /// <returns>True when the patch file was written.</returns>
    public static bool ExportPatch(
        string path,
        uint titleId,
        uint? version,
        string name,
        IReadOnlyList<MemoryCheatEntry> entries,
        out string problem)
    {
        problem = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            problem = "Choose a patch file to export.";
            return false;
        }

        if (titleId == 0)
        {
            problem = "A title id is required before exporting a patch.";
            return false;
        }

        if (entries.Count == 0)
        {
            problem = "No entries were selected for export.";
            return false;
        }

        if (!ValidateEntries(entries, out problem))
        {
            return false;
        }

        string json = BuildJson(titleId, version, name, entries, includeEntryMetadata: false);
        return WriteAtomic(path, json, out problem);
    }

    private static bool ValidateEntries(
        IReadOnlyList<MemoryCheatEntry> entries,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > MemoryAccess.MaxWatchEntries)
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"A cheat list can hold at most {MemoryAccess.MaxWatchEntries} entries.");
            return false;
        }

        for (int index = 0; index < entries.Count; index++)
        {
            MemoryCheatEntry entry = entries[index];
            if (!MemoryValue.IsSupportedWidth(entry.Bytes.Length))
            {
                problem = $"Entry {index + 1} must be 1, 2 or 4 bytes wide.";
                return false;
            }

            if ((ulong)entry.Address + (uint)entry.Bytes.Length > uint.MaxValue)
            {
                problem = $"Entry {index + 1} wraps the 32-bit guest address space.";
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }

    private static string BuildJson(
        uint titleId,
        uint? version,
        string name,
        IReadOnlyList<MemoryCheatEntry> entries,
        bool includeEntryMetadata)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString(
                "titleId",
                titleId.ToString("X8", CultureInfo.InvariantCulture));
            if (version is { } parsedVersion)
            {
                writer.WriteString(
                    "version",
                    "0x" + parsedVersion.ToString("X8", CultureInfo.InvariantCulture));
            }

            string cleanName = CleanText(name);
            if (cleanName.Length > 0)
            {
                writer.WriteString("name", cleanName);
            }

            writer.WriteStartArray("writes");
            foreach (MemoryCheatEntry entry in entries)
            {
                writer.WriteStartObject();
                writer.WriteString(
                    "address",
                    "0x" + entry.Address.ToString("X8", CultureInfo.InvariantCulture));
                writer.WriteString("bytes", MemoryValue.FormatBytes(entry.Bytes));
                if (includeEntryMetadata)
                {
                    if (entry.Label.Length > 0)
                    {
                        writer.WriteString("label", entry.Label);
                    }

                    writer.WriteBoolean("frozen", entry.Frozen);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + Environment.NewLine;
    }

    private static bool WriteAtomic(string path, string json, out string problem)
    {
        problem = string.Empty;
        string? directory = Path.GetDirectoryName(path);
        if (directory is null)
        {
            problem = "The destination path has no directory.";
            return false;
        }

        string temporary = path + ".tmp";
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            problem = "The cheat file could not be written: " + exception.Message;
            TryDelete(temporary);
            return false;
        }
    }

    private static bool DeleteIfExists(string path, out string problem)
    {
        problem = string.Empty;
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            problem = "The empty cheat file could not be removed: " + exception.Message;
            return false;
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
            // A failed cleanup must not hide the original write error.
        }
    }

    private static string CleanText(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
    }

    private static MemoryCheatDocument Empty(uint titleId)
    {
        return new MemoryCheatDocument
        {
            TitleId = titleId,
            Entries = [],
        };
    }

    [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local", Justification = "DTO members populated by JSON deserialization.")]
    private sealed class CheatDocumentDto
    {
        public string? TitleId { get; set; }

        public string? Version { get; set; }

        public string? Name { get; set; }

        public string? Author { get; set; }

        public string? Description { get; set; }

        public string? Notes { get; set; }

        public bool? Enabled { get; set; }

        public int? Order { get; set; }

        public List<CheatWriteDto?>? Writes { get; set; }
    }

    [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local", Justification = "DTO members populated by JSON deserialization.")]
    private sealed class CheatWriteDto
    {
        public string? Address { get; set; }

        public string? Bytes { get; set; }

        public string? Label { get; set; }

        public bool? Frozen { get; set; }
    }
}
