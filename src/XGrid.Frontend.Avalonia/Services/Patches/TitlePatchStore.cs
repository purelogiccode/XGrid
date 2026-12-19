using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>
/// Loads user-supplied per-title patch files from the shell's
/// <c>patches</c> folder. One JSON file describes one patch.
/// </summary>
internal static class TitlePatchStore
{
    /// <summary>Largest single write the core accepts.</summary>
    internal const int MaxWriteBytes = 1024 * 1024;

    /// <summary>Largest total payload in one patch file.</summary>
    private const int MaxPatchBytes = 4 * 1024 * 1024;

    /// <summary>Largest JSON file the loader will read.</summary>
    internal const long MaxDocumentBytes = 2 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Returns the patch folder for a shell data folder.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public static string Directory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(dataDirectory, "patches");
    }

    /// <summary>Loads every <c>*.json</c> patch in a folder.</summary>
    /// <param name="directory">Patch folder; a missing folder is empty.</param>
    /// <returns>Valid patches and one message per skipped file.</returns>
    public static TitlePatchLoadResult Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var patches = new List<TitlePatch>();
        var errors = new List<string>();

        if (!System.IO.Directory.Exists(directory))
        {
            return new TitlePatchLoadResult { Patches = patches, Errors = errors };
        }

        IEnumerable<string> files;
        try
        {
            files = System.IO.Directory
                .EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.Add("The patches folder could not be read: " + exception.Message);
            return new TitlePatchLoadResult { Patches = patches, Errors = errors };
        }

        foreach (string path in files)
        {
            string fileName = Path.GetFileName(path);
            try
            {
                if (new FileInfo(path).Length > MaxDocumentBytes)
                {
                    errors.Add(fileName + ": the patch file is too large.");
                    continue;
                }

                string json = File.ReadAllText(path);
                if (TryParseText(
                        path,
                        json,
                        fileName,
                        string.Empty,
                        string.Empty,
                        out TitlePatch? patch,
                        out string parseError)
                    && patch is not null)
                {
                    patches.Add(patch);
                }
                else
                {
                    errors.Add(fileName + ": " + parseError);
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException
                                                  or ArgumentException)
            {
                errors.Add(fileName + ": " + exception.Message);
            }
        }

        return new TitlePatchLoadResult { Patches = patches, Errors = errors };
    }

    /// <summary>Parses one verified patch document without reading or writing files.</summary>
    /// <param name="filePath">Source path stored on the patch.</param>
    /// <param name="json">Patch JSON text.</param>
    /// <param name="settingsKey">Toggle key for the patch.</param>
    /// <param name="catalogEntryKey">Owning catalog entry key, or empty for a user patch.</param>
    /// <param name="catalogEntryId">Owning catalog entry id, or empty for a user patch.</param>
    /// <param name="patch">Receives the parsed patch.</param>
    /// <param name="error">Receives the failure reason.</param>
    /// <returns>True when the document is a valid patch.</returns>
    internal static bool TryParseText(
        string filePath,
        string json,
        string settingsKey,
        string catalogEntryKey,
        string catalogEntryId,
        out TitlePatch? patch,
        out string error)
    {
        patch = null;
        error = string.Empty;
        try
        {
            PatchDocument? document = JsonSerializer.Deserialize<PatchDocument>(json, JsonOptions);
            if (document is null)
            {
                error = "the patch file is empty.";
                return false;
            }

            if (!TryParseTitleId(document.TitleId, out uint titleId))
            {
                error = "titleId must be an 8-digit XBE title id.";
                return false;
            }

            if (!TryParseVersion(document.Version, out uint? version, out string versionError))
            {
                error = versionError;
                return false;
            }

            if (document.Writes is null || document.Writes.Count == 0)
            {
                error = "writes must contain at least one entry.";
                return false;
            }

            var writes = new List<TitlePatchWrite>(document.Writes.Count);
            int totalBytes = 0;
            for (int index = 0; index < document.Writes.Count; index++)
            {
                PatchWriteDocument? entry = document.Writes[index];
                if (entry is null
                    || !TryParseAddress(entry.Address, out uint address)
                    || !TryParseBytes(entry.Bytes, out byte[] bytes))
                {
                    error = $"write {index + 1} needs a hexadecimal address and bytes.";
                    return false;
                }

                if (bytes.Length > MaxWriteBytes)
                {
                    error = $"write {index + 1} is larger than 1 MiB.";
                    return false;
                }

                totalBytes += bytes.Length;
                if (totalBytes > MaxPatchBytes)
                {
                    error = "the patch writes more than 4 MiB in total.";
                    return false;
                }

                writes.Add(new TitlePatchWrite { Address = address, Bytes = bytes });
            }

            patch = new TitlePatch
            {
                FilePath = filePath,
                SettingsKey = settingsKey,
                CatalogEntryKey = catalogEntryKey,
                CatalogEntryId = catalogEntryId,
                Name = string.IsNullOrWhiteSpace(document.Name)
                    ? Path.GetFileNameWithoutExtension(filePath)
                    : document.Name.Trim(),
                TitleId = titleId,
                Version = version,
                Author = CleanText(document.Author),
                Description = CleanText(document.Description),
                Notes = CleanText(document.Notes),
                Enabled = document.Enabled ?? true,
                Order = document.Order ?? 0,
                Writes = writes,
            };
            return true;
        }
        catch (JsonException exception)
        {
            error = "invalid JSON: " + exception.Message;
            return false;
        }
    }

    private static string CleanText(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
    }

    internal static bool TryParseTitleId(string? text, out uint titleId)
    {
        titleId = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim();
        if (value.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
        {
            value = value["title:".Length..];
        }

        value = StripHexPrefix(value);
        return value.Length is >= 1 and <= 8
               && uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out titleId)
               && titleId != 0;
    }

    internal static bool TryParseVersion(string? text, out uint? version, out string error)
    {
        version = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        string value = text.Trim();
        if (string.Equals(value, "any", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "*", StringComparison.Ordinal))
        {
            return true;
        }

        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            string hex = value[2..];
            if (hex.Length is >= 1 and <= 8
                && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint raw))
            {
                version = raw;
                return true;
            }

            error = "version must be a 32-bit hexadecimal value or dotted quad.";
            return false;
        }

        string[] parts = value.Split('.');
        if (parts.Length is < 1 or > 4)
        {
            error = "version must be 'any', a hexadecimal value or 1 to 4 dot-separated bytes.";
            return false;
        }

        uint parsed = 0;
        for (int index = 0; index < parts.Length; index++)
        {
            if (!byte.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out byte part))
            {
                error = "version parts must be 0 to 255.";
                return false;
            }

            parsed |= (uint)part << (24 - index * 8);
        }

        version = parsed;
        return true;
    }

    internal static bool TryParseAddress(string? text, out uint address)
    {
        address = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = StripHexPrefix(text.Trim());
        return value.Length is >= 1 and <= 8
               && uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
    }

    internal static bool TryParseBytes(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var hex = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (Uri.IsHexDigit(character))
            {
                hex.Append(character);
            }
            else if (!char.IsWhiteSpace(character) && character is not (',' or '-' or ':'))
            {
                return false;
            }
        }

        if (hex.Length == 0 || (hex.Length & 1) != 0)
        {
            return false;
        }

        try
        {
            bytes = Convert.FromHexString(hex.ToString());
            return bytes.Length != 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string StripHexPrefix(string value)
    {
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
    }

    private sealed class PatchDocument
    {
        public string? TitleId { get; set; }

        public string? Version { get; set; }

        public string? Name { get; set; }

        public string? Author { get; set; }

        public string? Description { get; set; }

        public string? Notes { get; set; }

        public bool? Enabled { get; set; }

        public int? Order { get; set; }

        public List<PatchWriteDocument?>? Writes { get; set; }
    }

    private sealed record PatchWriteDocument(string? Address, string? Bytes);
}
