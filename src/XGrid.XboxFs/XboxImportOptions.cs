using System.Collections.Generic;
using System.Globalization;

namespace XGrid.XboxFs;

/// <summary>Options for importing saves into an Xbox hard-disk image and re-signing them.</summary>
public sealed class XboxSaveImportOptions
{
    /// <summary>Gets a value indicating whether existing destination files may be replaced.</summary>
    public bool OverwriteExisting { get; init; }

    /// <summary>
    /// Gets the EEPROM image of the destination console. Its hard-disk key and
    /// MAC address are the ones imported saves are re-signed for.
    /// </summary>
    public string DestinationEepromPath { get; init; } = string.Empty;

    /// <summary>Gets the destination BIOS image used to read its certificate key, if available.</summary>
    public string DestinationBiosPath { get; init; } = string.Empty;

    /// <summary>Gets the destination MCPX 1.0 boot ROM path, if available.</summary>
    public string DestinationMcpxRomPath { get; init; } = string.Empty;

    /// <summary>Gets library folders scanned for the games' XBE signature keys.</summary>
    public IReadOnlyList<string> TitleSearchFolders { get; init; } = [];

    /// <summary>Gets extra game image or executable paths used for title keys.</summary>
    public IReadOnlyList<string> TitleSearchFiles { get; init; } = [];

    /// <summary>Gets an already-built title key catalog, overriding folder scanning.</summary>
    public XboxTitleKeyCatalog? TitleKeys { get; init; }

    /// <summary>Gets an explicit source EEPROM path for a folder import.</summary>
    public string? SourceEepromPath { get; init; }

    /// <summary>Gets an explicit source BIOS path for a folder import.</summary>
    public string? SourceBiosPath { get; init; }

    /// <summary>Gets an explicit source MCPX 1.0 boot ROM path for a folder import.</summary>
    public string? SourceMcpxRomPath { get; init; }

    /// <summary>
    /// Gets an optional xemu.toml used as a fallback for the source console's
    /// EEPROM and certificate key during a folder import.
    /// </summary>
    public string? FallbackXemuConfigPath { get; init; }

    /// <summary>Gets optional import size and count guards.</summary>
    public XboxHddLimits? Limits { get; init; }

    /// <summary>
    /// Gets a value indicating whether saves encrypted under the source MAC
    /// address are re-encrypted for the destination MAC address.
    /// </summary>
    public bool ReencryptMacBoundSaves { get; init; } = true;
}

/// <summary>Options for importing downloads or title updates into TDATA.</summary>
public sealed class XboxContentImportOptions
{
    /// <summary>Gets a value indicating whether existing destination files may be replaced.</summary>
    public bool OverwriteExisting { get; init; }

    /// <summary>
    /// Gets the EEPROM image of the destination console whose hard-disk key
    /// signs the ContentMeta.xbx metadata.
    /// </summary>
    public string DestinationEepromPath { get; init; } = string.Empty;

    /// <summary>Gets optional import size and count guards.</summary>
    public XboxHddLimits? Limits { get; init; }
}

/// <summary>Summary of an imported save set.</summary>
public sealed class XboxSaveImportResult
{
    /// <summary>Gets the number of files copied into the hard-disk image.</summary>
    public int FilesImported { get; init; }

    /// <summary>Gets the number of title folders imported or updated.</summary>
    public int TitlesImported { get; init; }

    /// <summary>Gets the number of roaming or console-locked save signatures replaced.</summary>
    public int SignaturesResigned { get; init; }

    /// <summary>Gets the number of ContentMeta.xbx files re-signed.</summary>
    public int ContentMetaResigned { get; init; }

    /// <summary>Gets the number of files whose existing signature was not found.</summary>
    public int UnsignedFiles { get; init; }

    /// <summary>Gets the number of title ids without a matching game signature key.</summary>
    public int MissingTitleKeys { get; init; }

    /// <summary>Gets the number of MAC-bound saves re-encrypted for the destination console.</summary>
    public int ReencryptedFiles { get; init; }

    /// <summary>Gets non-fatal notices, such as a retail-key fallback reason.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Returns a one-line summary suitable for a status message.</summary>
    public string Describe()
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} file(s) from {1} title(s) imported; {2} signature(s) re-signed, {3} content metadata re-signed, {4} unsigned file(s).",
            FilesImported,
            TitlesImported,
            SignaturesResigned,
            ContentMetaResigned,
            UnsignedFiles);
    }
}

/// <summary>Summary of imported downloads or title updates.</summary>
public sealed class XboxContentImportResult
{
    /// <summary>Gets the number of files copied into TDATA.</summary>
    public int FilesImported { get; init; }

    /// <summary>Gets the number of title folders imported or updated.</summary>
    public int TitlesImported { get; init; }

    /// <summary>Gets the number of ContentMeta.xbx signatures replaced.</summary>
    public int ContentMetaResigned { get; init; }

    /// <summary>Gets non-fatal notices.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Returns a one-line summary suitable for a status message.</summary>
    public string Describe()
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} file(s) from {1} title(s) imported; {2} content metadata signature(s) re-signed.",
            FilesImported,
            TitlesImported,
            ContentMetaResigned);
    }
}
