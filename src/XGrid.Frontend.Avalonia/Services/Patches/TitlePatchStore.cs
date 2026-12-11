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
    private const int MaxWriteBytes = 1024 * 1024;

    /// <summary>Largest total payload in one patch file.</summary>
    private const int MaxPatchBytes = 4 * 1024 * 1024;

    /// <summary>Largest JSON file the loader will read.</summary>
    private const long MaxDocumentBytes = 2 * 1024 * 1024;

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
                PatchDocument? document = JsonSerializer.Deserialize<PatchDocument>(json, JsonOptions);
                if (document is null)
                {
                    errors.Add(fileName + ": the patch file is empty.");
                    continue;
                }

                if (!TryParseTitleId(document.TitleId, out uint titleId))
                {
                    errors.Add(fileName + ": titleId must be an 8-digit XBE title id.");
                    continue;
                }

                if (!TryParseVersion(document.Version, out uint? version, out string versionError))
                {
                    errors.Add(fileName + ": " + versionError);
                    continue;
                }

                if (document.Writes is null || document.Writes.Count == 0)
                {
                    errors.Add(fileName + ": writes must contain at least one entry.");
                    continue;
                }

                var writes = new List<TitlePatchWrite>(document.Writes.Count);
                int totalBytes = 0;
                bool valid = true;
                for (int index = 0; index < document.Writes.Count; index++)
                {
                    PatchWriteDocument? entry = document.Writes[index];
                    if (entry is null
                        || !TryParseAddress(entry.Address, out uint address)
                        || !TryParseBytes(entry.Bytes, out byte[] bytes))
                    {
                        errors.Add(fileName + $": write {index + 1} needs a hexadecimal address and bytes.");
                        valid = false;
                        break;
                    }

                    if (bytes.Length > MaxWriteBytes)
                    {
                        errors.Add(fileName + $": write {index + 1} is larger than 1 MiB.");
                        valid = false;
                        break;
                    }

                    totalBytes += bytes.Length;
                    if (totalBytes > MaxPatchBytes)
                    {
                        errors.Add(fileName + ": the patch writes more than 4 MiB in total.");
                        valid = false;
                        break;
                    }

                    writes.Add(new TitlePatchWrite { Address = address, Bytes = bytes });
                }

                if (!valid)
                {
                    continue;
                }

                patches.Add(new TitlePatch
                {
                    FilePath = path,
                    Name = string.IsNullOrWhiteSpace(document.Name)
                        ? Path.GetFileNameWithoutExtension(path)
                        : document.Name.Trim(),
                    TitleId = titleId,
                    Version = version,
                    Author = CleanText(document.Author),
                    Description = CleanText(document.Description),
                    Notes = CleanText(document.Notes),
                    Enabled = document.Enabled ?? true,
                    Order = document.Order ?? 0,
                    Writes = writes,
                });
            }
            catch (JsonException exception)
            {
                errors.Add(fileName + ": invalid JSON: " + exception.Message);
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

    private static string CleanText(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
    }

    private static bool TryParseTitleId(string? text, out uint titleId)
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

    private static bool TryParseVersion(string? text, out uint? version, out string error)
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

    private static bool TryParseAddress(string? text, out uint address)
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

    private static bool TryParseBytes(string? text, out byte[] bytes)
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
