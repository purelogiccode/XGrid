using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace XGrid.XboxFs;

/// <summary>
/// Options for importing saves or downloads into a folder-backed Xbox hard
/// disk such as Core2's <c>xemu/hdd</c> folder. The destination console's
/// identity is read from that folder's <c>eeprom.bin</c>, so no destination
/// EEPROM or BIOS path is needed here.
/// </summary>
public sealed class XboxHddFolderImportOptions
{
    /// <summary>Gets a value indicating whether existing destination files may be replaced.</summary>
    public bool OverwriteExisting { get; init; }

    /// <summary>Gets library folders scanned for the games' XBE signature keys.</summary>
    public IReadOnlyList<string> TitleSearchFolders { get; init; } = [];

    /// <summary>Gets extra game image or executable paths used for title keys.</summary>
    public IReadOnlyList<string> TitleSearchFiles { get; init; } = [];

    /// <summary>Gets an already-built title key catalog, overriding folder scanning.</summary>
    public XboxTitleKeyCatalog? TitleKeys { get; init; }

    /// <summary>Gets an explicit source EEPROM path for a folder import.</summary>
    [SuppressMessage(
        "ReSharper",
        "UnusedAutoPropertyAccessor.Global",
        Justification = "Public folder import option forwarded to the save importer.")]
    public string? SourceEepromPath { get; init; }

    /// <summary>Gets an explicit source BIOS path for a folder import.</summary>
    [SuppressMessage(
        "ReSharper",
        "UnusedAutoPropertyAccessor.Global",
        Justification = "Public folder import option forwarded to the save importer.")]
    public string? SourceBiosPath { get; init; }

    /// <summary>Gets an explicit source MCPX 1.0 boot ROM path for a folder import.</summary>
    [SuppressMessage(
        "ReSharper",
        "UnusedAutoPropertyAccessor.Global",
        Justification = "Public folder import option forwarded to the save importer.")]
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

    internal XboxSaveImportOptions ToSaveOptions()
    {
        return new XboxSaveImportOptions
        {
            OverwriteExisting = OverwriteExisting,
            TitleSearchFolders = TitleSearchFolders,
            TitleSearchFiles = TitleSearchFiles,
            TitleKeys = TitleKeys,
            SourceEepromPath = SourceEepromPath,
            SourceBiosPath = SourceBiosPath,
            SourceMcpxRomPath = SourceMcpxRomPath,
            FallbackXemuConfigPath = FallbackXemuConfigPath,
            Limits = Limits,
            ReencryptMacBoundSaves = ReencryptMacBoundSaves,
        };
    }
}

/// <summary>
/// Imports saves, downloads and title updates into a folder-backed Xbox hard
/// disk (the memfs layout used by Core2: <c>Partition1\UDATA</c> and
/// <c>Partition1\TDATA</c>). Saves are re-signed for the folder's console
/// identity: its <c>eeprom.bin</c> hard-disk key and MAC address when present,
/// otherwise the legacy hard-disk key and a MAC planned in <c>eeprom.mac</c>.
/// Downloads are signed with the hard-disk key and marked installed. Every
/// import is staged beside the destination, verified and applied with rollback
/// so a failed import leaves existing files and directories unchanged.
/// </summary>
public static class XboxHddFolderImporter
{
    private const string EepromFileName = "eeprom.bin";
    private const string PlannedMacFileName = "eeprom.mac";
    private const string ImportedDirectoryName = "imported";
    private const string NotesHeader =
        "# This game has saves of another console. The keys they were signed with there:";

    private static readonly byte[] LegacyHdKey =
    [
        (byte)'0', (byte)'0', (byte)'0', (byte)'0', (byte)'0', (byte)'0',
        (byte)'0', (byte)'0', (byte)'0', (byte)'1', 0x00, 0x50, 0xF2, 0x00,
        0x00, 0x01,
    ];

    /// <summary>
    /// Imports the UDATA and TDATA trees from an xemu hard-disk image named by
    /// an <c>xemu.toml</c> file into a folder-backed hard disk and re-signs
    /// them for that folder's console identity.
    /// </summary>
    /// <param name="xemuConfigPath">Path to xemu's <c>xemu.toml</c>.</param>
    /// <param name="hddFolderPath">Folder-backed Xbox hard-disk root.</param>
    /// <param name="options">Source, title-key and overwrite options.</param>
    /// <returns>Counts and warnings for the import.</returns>
    public static XboxSaveImportResult ImportFromXemu(
        string xemuConfigPath,
        string hddFolderPath,
        XboxHddFolderImportOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xemuConfigPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(hddFolderPath);
        ArgumentNullException.ThrowIfNull(options);

        string folder = Path.GetFullPath(hddFolderPath);
        var warnings = new List<string>();
        using XboxSaveImporter.XemuSaveSource loaded = XboxSaveImporter.LoadXemuSaveSource(
            xemuConfigPath,
            destinationHddPath: null,
            warnings);
        XboxSaveImporter.DestinationKeySet destination = LoadDestinationIdentity(
            folder,
            planMac: true,
            out byte[]? pendingMac);
        return ImportSaveTitlesIntoFolder(
            folder,
            loaded.Titles,
            loaded.Source,
            destination,
            options.ToSaveOptions(),
            warnings,
            pendingMac);
    }

    /// <summary>
    /// Imports saves from a host folder containing UDATA/TDATA, title folders
    /// or one title folder into a folder-backed hard disk and re-signs them for
    /// that folder's console identity.
    /// </summary>
    /// <param name="sourceFolderPath">Folder holding the saves.</param>
    /// <param name="hddFolderPath">Folder-backed Xbox hard-disk root.</param>
    /// <param name="options">Source, title-key and overwrite options.</param>
    /// <returns>Counts and warnings for the import.</returns>
    public static XboxSaveImportResult ImportSavesFromFolder(
        string sourceFolderPath,
        string hddFolderPath,
        XboxHddFolderImportOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(hddFolderPath);
        ArgumentNullException.ThrowIfNull(options);
        if (!Directory.Exists(sourceFolderPath))
        {
            throw new DirectoryNotFoundException("The saves folder was not found.");
        }

        string source = Path.GetFullPath(sourceFolderPath);
        string folder = Path.GetFullPath(hddFolderPath);
        var warnings = new List<string>();
        XboxSaveImportOptions saveOptions = options.ToSaveOptions();
        XboxSaveImporter.SourceKeySet sourceKeys = XboxSaveImporter.LoadFolderSourceKeys(source, saveOptions, warnings);
        List<XboxSaveImporter.SaveTitleSource> titles = XboxSaveImporter.ResolveHostSaveTitles(source);
        if (titles.Count == 0)
        {
            throw new InvalidDataException(
                "No game saves were found in the folder (expected UDATA/TDATA, title-id folders or one title folder).");
        }

        XboxSaveImporter.DestinationKeySet destination = LoadDestinationIdentity(
            folder,
            planMac: true,
            out byte[]? pendingMac);
        return ImportSaveTitlesIntoFolder(
            folder,
            titles,
            sourceKeys,
            destination,
            saveOptions,
            warnings,
            pendingMac);
    }

    /// <summary>
    /// Imports downloads or title updates from a host folder into
    /// <c>Partition1\TDATA\&lt;title id&gt;</c> of a folder-backed hard disk,
    /// re-signing every ContentMeta.xbx under the affected titles for the
    /// folder's hard-disk key and marking downloads installed.
    /// </summary>
    /// <param name="sourceFolderPath">
    /// A TDATA folder, a folder holding TDATA, a title folder, a title's
    /// <c>$c</c>/<c>$u</c> folder, or one download folder with ContentMeta.xbx.
    /// </param>
    /// <param name="hddFolderPath">Folder-backed Xbox hard-disk root.</param>
    /// <param name="options">Overwrite and import-limit options.</param>
    /// <returns>Counts and warnings for the import.</returns>
    public static XboxContentImportResult ImportContentFromFolder(
        string sourceFolderPath,
        string hddFolderPath,
        XboxHddFolderImportOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(hddFolderPath);
        ArgumentNullException.ThrowIfNull(options);
        if (!Directory.Exists(sourceFolderPath))
        {
            throw new DirectoryNotFoundException("The downloads folder was not found.");
        }

        string source = Path.GetFullPath(sourceFolderPath);
        string folder = Path.GetFullPath(hddFolderPath);
        var warnings = new List<string>();
        List<XboxSaveImporter.ContentImportAction> actions = XboxSaveImporter.ResolveContentActions(source);
        if (actions.Count == 0)
        {
            throw new InvalidDataException(
                "No downloads or updates were found in the folder (expected TDATA, a title-id folder, "
                + "$c/$u, or a download folder with ContentMeta.xbx).");
        }

        XboxSaveImporter.DestinationKeySet destination = LoadDestinationIdentity(
            folder,
            planMac: false,
            out _);
        XboxHmacKey destinationHdKey = XboxHmacKey.FromKey(destination.HdKey);
        var touchedTitles = new Dictionary<uint, string>();
        var transaction = new FolderImportTransaction(
            folder,
            options.OverwriteExisting,
            options.Limits ?? XboxHddLimits.Default);
        try
        {
            XboxSaveImporter.CopyContentActions(transaction, actions, touchedTitles);
            foreach (string titlePath in touchedTitles.Values.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                transaction.ResignContentMetaTree(
                    destinationHdKey,
                    titlePath,
                    XboxSaveImporter.ContentMetaResignDepth,
                    XboxSaveImporter.MaxContentMetaBytes,
                    markInstalled: true);
            }

            transaction.Commit();
            warnings.AddRange(transaction.Warnings);
            return new XboxContentImportResult
            {
                FilesImported = transaction.FilesImported,
                TitlesImported = touchedTitles.Count,
                ContentMetaResigned = transaction.ContentMetaResigned,
                Warnings = warnings,
            };
        }
        finally
        {
            transaction.Dispose();
        }
    }

    private static XboxSaveImportResult ImportSaveTitlesIntoFolder(
        string hddFolder,
        List<XboxSaveImporter.SaveTitleSource> titles,
        XboxSaveImporter.SourceKeySet source,
        XboxSaveImporter.DestinationKeySet destination,
        XboxSaveImportOptions options,
        List<string> warnings,
        byte[]? pendingMac)
    {
        var missingTitles = new HashSet<uint>();
        var importedTitles = new HashSet<uint>();
        var sourceTitleKeys = new Dictionary<uint, byte[]>();
        var transaction = new FolderImportTransaction(
            hddFolder,
            options.OverwriteExisting,
            options.Limits ?? XboxHddLimits.Default);
        try
        {
            XboxSaveImporter.ImportSaveTitleSet(
                transaction,
                titles,
                source,
                destination,
                options,
                missingTitles,
                importedTitles,
                sourceTitleKeys);
            if (pendingMac is not null)
            {
                WritePlannedMac(hddFolder, pendingMac);
            }

            transaction.Commit();
            if (missingTitles.Count > 0)
            {
                warnings.Add(
                    $"{missingTitles.Count} title(s) had no game in the configured library folders; "
                    + "their saves were copied without re-signing.");
            }

            warnings.AddRange(transaction.Warnings);
            WriteImportNotes(hddFolder, importedTitles, source, sourceTitleKeys, warnings);
            return new XboxSaveImportResult
            {
                FilesImported = transaction.FilesImported,
                TitlesImported = importedTitles.Count,
                SignaturesResigned = transaction.SignaturesResigned,
                ContentMetaResigned = transaction.ContentMetaResigned,
                UnsignedFiles = transaction.UnsignedFiles,
                MissingTitleKeys = missingTitles.Count,
                ReencryptedFiles = transaction.ReencryptedFiles,
                Warnings = warnings,
            };
        }
        finally
        {
            transaction.Dispose();
        }
    }

    private static XboxSaveImporter.DestinationKeySet LoadDestinationIdentity(
        string hddFolder,
        bool planMac,
        out byte[]? pendingMac)
    {
        pendingMac = null;
        byte[] hdKey = LegacyHdKey;
        byte[]? mac = null;
        string eepromPath = Path.Combine(hddFolder, EepromFileName);
        if (File.Exists(eepromPath))
        {
            byte[] image = File.ReadAllBytes(eepromPath);
            if (image.Length >= XboxEeprom.MinimumSize)
            {
                if (XboxEeprom.TryRead(image, out XboxEepromData? data, out _))
                {
                    hdKey = data!.HdKey;
                    mac = data.MacAddress;
                }
                else
                {
                    hdKey = image.AsSpan(0x36, 16).ToArray();
                    mac = image.AsSpan(0x40, 6).ToArray();
                }
            }
        }

        if (mac is null && planMac)
        {
            string path = Path.Combine(hddFolder, PlannedMacFileName);
            if (File.Exists(path) && TryReadPlannedMac(path, out byte[] existing))
            {
                mac = existing;
            }
            else
            {
                byte[] random = RandomNumberGenerator.GetBytes(3);
                mac = [0x00, 0x50, 0xF2, random[0], random[1], random[2]];
                pendingMac = mac;
            }
        }

        return new XboxSaveImporter.DestinationKeySet(
            hdKey,
            mac ?? [],
            XboxKnownKeys.RetailCertificate);
    }

    private static void WritePlannedMac(string hddFolder, byte[] mac)
    {
        string path = Path.Combine(hddFolder, PlannedMacFileName);
        Directory.CreateDirectory(hddFolder);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, Convert.ToHexString(mac) + "\n");
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static bool TryReadPlannedMac(string path, out byte[] mac)
    {
        mac = [];
        byte[] buffer = new byte[12];
        int read;
        using (FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length < buffer.Length)
            {
                return false;
            }

            read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }

        if (read < buffer.Length)
        {
            return false;
        }

        byte[] parsed = new byte[6];
        for (int i = 0; i < parsed.Length; i++)
        {
            char high = (char)buffer[i * 2];
            char low = (char)buffer[(i * 2) + 1];
            if (!IsAsciiHex(high) || !IsAsciiHex(low))
            {
                return false;
            }

            parsed[i] = (byte)((HexValue(high) << 4) | HexValue(low));
        }

        if ((parsed[0] & 1) != 0)
        {
            return false;
        }

        mac = parsed;
        return true;
    }

    private static bool IsAsciiHex(char value)
    {
        return value is >= '0' and <= '9'
            or >= 'a' and <= 'f'
            or >= 'A' and <= 'F';
    }

    private static int HexValue(char value)
    {
        return value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'a' and <= 'f' => value - 'a' + 10,
            _ => value - 'A' + 10,
        };
    }

    private static void WriteImportNotes(
        string hddFolder,
        HashSet<uint> importedTitles,
        XboxSaveImporter.SourceKeySet source,
        Dictionary<uint, byte[]> sourceTitleKeys,
        List<string> warnings)
    {
        string notesDirectory = Path.Combine(hddFolder, ImportedDirectoryName);
        foreach (uint titleId in importedTitles.OrderBy(static id => id))
        {
            var additions = new List<string>();
            if (source.CertificateFromBios && sourceTitleKeys.TryGetValue(titleId, out byte[]? titleKey))
            {
                additions.Add("title " + Convert.ToHexString(titleKey).ToLowerInvariant());
            }

            if (source.HdKey is { Length: 16 } hdKey)
            {
                additions.Add("console " + Convert.ToHexString(hdKey).ToLowerInvariant());
            }

            if (additions.Count == 0)
            {
                continue;
            }

            string path = Path.Combine(
                notesDirectory,
                titleId.ToString("x8", CultureInfo.InvariantCulture) + ".txt");
            try
            {
                WriteImportNote(path, additions);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add(
                    $"The import note for title {titleId:x8} could not be written: {exception.Message}");
            }
        }
    }

    private static void WriteImportNote(string path, List<string> additions)
    {
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
        bool any = lines.Count > 0;
        var missing = new List<string>();
        foreach (string addition in additions)
        {
            if (!lines.Any(line => line.Trim().Equals(addition, StringComparison.OrdinalIgnoreCase)))
            {
                missing.Add(addition);
            }
        }

        if (missing.Count == 0)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!any)
        {
            lines.Add(NotesHeader);
        }

        lines.AddRange(missing);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, lines);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private sealed class FolderImportTransaction : IXboxSaveImportTransaction, IDisposable
    {
        private const int BufferSize = 64 * 1024;

        private readonly string _stagingRoot;
        private readonly bool _overwrite;
        private readonly XboxHddLimits _limits;
        private readonly Dictionary<string, DirNode> _directories = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FileEntry> _files = new(StringComparer.OrdinalIgnoreCase);
        private long _totalBytes;
        private int _totalFiles;
        private bool _committed;

        public FolderImportTransaction(string hddFolder, bool overwrite, XboxHddLimits limits)
        {
            string hddRoot = Path.GetFullPath(hddFolder);
            _stagingRoot = Path.Combine(hddRoot, ".xgrid-import-" + Guid.NewGuid().ToString("N"));
            _overwrite = overwrite;
            _limits = limits;
            string partitionRoot = Path.Combine(hddRoot, "Partition1");
            _directories["\\"] = new DirNode(
                "\\",
                string.Empty,
                Path.Combine(_stagingRoot, "Partition1"),
                partitionRoot,
                Directory.Exists(partitionRoot));
        }

        public List<string> Warnings { get; } = [];

        public int FilesImported { get; set; }

        public int SignaturesResigned { get; set; }

        public int ContentMetaResigned { get; set; }

        public int UnsignedFiles { get; set; }

        public int ReencryptedFiles { get; set; }

        public string EnsureDirectory(string parentPath, string desiredName)
        {
            string validated = MemoryCardWriter.ValidateName(desiredName);
            if (!_directories.TryGetValue(parentPath, out DirNode? parent))
            {
                throw new IOException($"The folder '{parentPath}' is not part of the import.");
            }

            if (parent.Children.TryGetValue(validated, out DirNode? existingChild))
            {
                return existingChild.Name;
            }

            if (parent.StagedFiles.ContainsKey(validated) || parent.ExistingFiles.ContainsKey(validated))
            {
                throw new IOException($"A file named '{validated}' already exists in that folder.");
            }

            _ = parent.ExistingDirectories.TryGetValue(validated, out string? existingName);
            string actualName = existingName ?? validated;
            string logicalPath = XboxSaveImporter.CombinePath(parent.LogicalPath, actualName);
            if (_directories.TryGetValue(logicalPath, out DirNode? mapped))
            {
                parent.Children[actualName] = mapped;
                return mapped.Name;
            }

            var child = new DirNode(
                logicalPath,
                actualName,
                Path.Combine(parent.StagePath, actualName),
                Path.Combine(parent.DestPath, actualName),
                existingName is not null);
            parent.Children[actualName] = child;
            _directories[logicalPath] = child;
            return actualName;
        }

        public void WriteBytes(string directoryPath, string name, byte[] data)
        {
            ValidateIncomingFile(name, data.Length);
            (DirNode dir, string targetName) = ResolveTargetFile(directoryPath, name);
            Directory.CreateDirectory(dir.StagePath);
            File.WriteAllBytes(Path.Combine(dir.StagePath, targetName), data);
            FileEntry entry = GetOrCreateStagedEntry(dir, targetName);
            entry.Size = data.Length;
            entry.Hash = SHA256.HashData(data);
            FilesImported++;
        }

        public void WriteStream(string directoryPath, string name, Stream source, long size)
        {
            ValidateIncomingFile(name, size);
            (DirNode dir, string targetName) = ResolveTargetFile(directoryPath, name);
            Directory.CreateDirectory(dir.StagePath);
            string stagePath = Path.Combine(dir.StagePath, targetName);
            long total = 0;
            using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var output = new FileStream(
                       stagePath,
                       FileMode.Create,
                       FileAccess.Write,
                       FileShare.None,
                       BufferSize))
            {
                byte[] buffer = new byte[BufferSize];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > size)
                    {
                        throw new IOException($"The file '{targetName}' changed while it was being imported.");
                    }

                    output.Write(buffer, 0, read);
                    hasher.AppendData(buffer, 0, read);
                }
            }

            if (total != size)
            {
                throw new IOException($"The file '{targetName}' changed while it was being imported.");
            }

            FileEntry entry = GetOrCreateStagedEntry(dir, targetName);
            entry.Size = size;
            entry.Hash = hasher.GetHashAndReset();
            FilesImported++;
        }

        public void RewriteBytes(string directoryPath, string name, byte[] data)
        {
            string validated = MemoryCardWriter.ValidateName(name);
            if (!_directories.TryGetValue(directoryPath, out DirNode? dir))
            {
                throw new IOException($"The folder '{directoryPath}' is not part of the import.");
            }

            string targetName;
            if (dir.StagedFiles.TryGetValue(validated, out FileEntry? staged))
            {
                targetName = staged.Name;
            }
            else if (dir.ExistingFiles.TryGetValue(validated, out string? existingName))
            {
                targetName = existingName;
            }
            else
            {
                throw new IOException($"The file '{validated}' was not found in that folder.");
            }

            Directory.CreateDirectory(dir.StagePath);
            File.WriteAllBytes(Path.Combine(dir.StagePath, targetName), data);
            FileEntry entry = GetOrCreateStagedEntry(dir, targetName);
            entry.Size = data.Length;
            entry.Hash = SHA256.HashData(data);
            entry.RewritesExisting = true;
        }

        public void ResignContentMetaTree(
            XboxHmacKey destinationHdKey,
            string titlePath,
            int maxDepth,
            int maxBytes,
            bool markInstalled)
        {
            if (!_directories.TryGetValue(titlePath, out DirNode? start))
            {
                return;
            }

            Walk(start, 0);

            void Walk(DirNode dir, int depth)
            {
                var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in dir.ExistingFiles.Keys)
                {
                    fileNames.Add(name);
                }

                foreach (string name in dir.StagedFiles.Keys)
                {
                    fileNames.Add(name);
                }

                foreach (string name in fileNames)
                {
                    if (!name.Equals("ContentMeta.xbx", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string path = dir.StagedFiles.TryGetValue(name, out FileEntry? staged)
                        ? Path.Combine(dir.StagePath, staged.Name)
                        : Path.Combine(dir.DestPath, dir.ExistingFiles[name]);
                    byte[] data = File.ReadAllBytes(path);
                    if (data.Length > maxBytes)
                    {
                        Warnings.Add(
                            $"The file '{XboxSaveImporter.CombinePath(dir.LogicalPath, name)}' "
                            + "is too large to be content metadata and was not re-signed.");
                        continue;
                    }

                    if (!SaveSignatureResigner.ResignContentMetaFile(data, destinationHdKey, markInstalled))
                    {
                        continue;
                    }

                    RewriteBytes(dir.LogicalPath, name, data);
                    ContentMetaResigned++;
                }

                if (depth >= maxDepth)
                {
                    return;
                }

                var childNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in dir.ExistingDirectories.Keys)
                {
                    childNames.Add(name);
                }

                foreach (string name in dir.Children.Keys)
                {
                    childNames.Add(name);
                }

                foreach (string childName in childNames
                             .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
                             .ToList())
                {
                    try
                    {
                        _ = MemoryCardWriter.ValidateName(childName);
                    }
                    catch (IOException)
                    {
                        continue;
                    }

                    string actualName = EnsureDirectory(dir.LogicalPath, childName);
                    if (_directories.TryGetValue(
                            XboxSaveImporter.CombinePath(dir.LogicalPath, actualName),
                            out DirNode? child))
                    {
                        Walk(child, depth + 1);
                    }
                }
            }
        }

        public void Commit()
        {
            if (_committed)
            {
                return;
            }

            var appliedFiles = new List<string>();
            var backups = new List<(string Backup, string Destination)>();
            var createdDirectories = new List<string>();
            string backupRoot = Path.Combine(_stagingRoot, "backups");
            try
            {
                var newDirectories = _directories.Values
                    .Where(static directory => !directory.ExistsOnDisk)
                    .OrderBy(static directory => directory.LogicalPath.Count(static value => value == '\\'))
                    .ThenBy(static directory => directory.LogicalPath, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                foreach (DirNode directory in newDirectories)
                {
                    if (!Directory.Exists(directory.DestPath))
                    {
                        Directory.CreateDirectory(directory.DestPath);
                        createdDirectories.Add(directory.DestPath);
                    }
                }

                foreach (FileEntry entry in _files.Values
                             .OrderBy(static file => file.LogicalPath, StringComparer.OrdinalIgnoreCase))
                {
                    if (!Directory.Exists(entry.Directory.DestPath))
                    {
                        throw new IOException(
                            $"The folder '{entry.Directory.LogicalPath}' is missing on the hard disk.");
                    }

                    if (File.Exists(entry.DestPath))
                    {
                        if (!_overwrite && !entry.RewritesExisting)
                        {
                            throw new IOException(
                                $"The file '{entry.Name}' already exists in that folder.");
                        }

                        Directory.CreateDirectory(backupRoot);
                        string backupPath = Path.Combine(
                            backupRoot,
                            backups.Count.ToString(CultureInfo.InvariantCulture) + "-" + entry.Name);
                        File.Move(entry.DestPath, backupPath);
                        backups.Add((backupPath, entry.DestPath));
                    }
                    else if (Directory.Exists(entry.DestPath))
                    {
                        throw new IOException(
                            $"A folder named '{entry.Name}' already exists in that folder.");
                    }

                    File.Move(entry.StagePath, entry.DestPath);
                    appliedFiles.Add(entry.DestPath);
                    VerifyFile(entry);
                }

                _committed = true;
                CleanupStaging();
            }
            catch
            {
                Rollback(appliedFiles, backups, createdDirectories);
                throw;
            }
        }

        public void Dispose()
        {
            if (!_committed)
            {
                CleanupStaging();
            }
        }

        private (DirNode Directory, string Name) ResolveTargetFile(string directoryPath, string name)
        {
            string validated = MemoryCardWriter.ValidateName(name);
            if (!_directories.TryGetValue(directoryPath, out DirNode? directory))
            {
                throw new IOException($"The folder '{directoryPath}' is not part of the import.");
            }

            if (directory.StagedFiles.TryGetValue(validated, out FileEntry? staged))
            {
                if (!_overwrite)
                {
                    throw new IOException($"The file '{staged.Name}' already exists in that folder.");
                }

                return (directory, staged.Name);
            }

            if (directory.ExistingFiles.TryGetValue(validated, out string? existingName))
            {
                if (!_overwrite)
                {
                    throw new IOException($"The file '{existingName}' already exists in that folder.");
                }

                return (directory, existingName);
            }

            if (directory.Children.ContainsKey(validated)
                || directory.ExistingDirectories.ContainsKey(validated))
            {
                throw new IOException($"A folder named '{validated}' already exists in that folder.");
            }

            return (directory, validated);
        }

        private FileEntry GetOrCreateStagedEntry(DirNode directory, string name)
        {
            if (directory.StagedFiles.TryGetValue(name, out FileEntry? existing))
            {
                return existing;
            }

            var entry = new FileEntry(directory, name);
            directory.StagedFiles[name] = entry;
            _files[entry.LogicalPath] = entry;
            return entry;
        }

        private void ValidateIncomingFile(string name, long size)
        {
            _ = MemoryCardWriter.ValidateName(name);
            if (size < 0 || size > _limits.MaxFileBytes || size > uint.MaxValue)
            {
                throw new IOException(
                    $"The file '{name}' is larger than the {FormatBytes(_limits.MaxFileBytes)} import limit.");
            }

            _totalFiles++;
            if (_totalFiles > _limits.MaxFolderFiles)
            {
                throw new IOException(
                    $"The import has more than {_limits.MaxFolderFiles:N0} files.");
            }

            _totalBytes += size;
            if (_totalBytes > _limits.MaxFolderBytes)
            {
                throw new IOException(
                    $"The import is larger than the {FormatBytes(_limits.MaxFolderBytes)} import limit.");
            }
        }

        private static void VerifyFile(FileEntry entry)
        {
            var info = new FileInfo(entry.DestPath);
            if (!info.Exists || info.Length != entry.Size)
            {
                throw new InvalidDataException(
                    $"The imported file '{entry.LogicalPath}' did not verify on the hard disk.");
            }

            using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var stream = new FileStream(
                       entry.DestPath,
                       FileMode.Open,
                       FileAccess.Read,
                       FileShare.Read,
                       BufferSize,
                       FileOptions.SequentialScan))
            {
                byte[] buffer = new byte[BufferSize];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    hasher.AppendData(buffer, 0, read);
                }
            }

            if (!hasher.GetHashAndReset().AsSpan().SequenceEqual(entry.Hash))
            {
                throw new InvalidDataException(
                    $"The imported file '{entry.LogicalPath}' did not read back correctly.");
            }
        }

        private void Rollback(
            List<string> appliedFiles,
            List<(string Backup, string Destination)> backups,
            List<string> createdDirectories)
        {
            for (int i = appliedFiles.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (File.Exists(appliedFiles[i]))
                    {
                        File.Delete(appliedFiles[i]);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Keep rolling back the remaining files.
                }
            }

            for (int i = backups.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (File.Exists(backups[i].Destination))
                    {
                        File.Delete(backups[i].Destination);
                    }

                    if (File.Exists(backups[i].Backup))
                    {
                        File.Move(backups[i].Backup, backups[i].Destination);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Keep rolling back the remaining files.
                }
            }

            for (int i = createdDirectories.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (Directory.Exists(createdDirectories[i])
                        && !Directory.EnumerateFileSystemEntries(createdDirectories[i]).Any())
                    {
                        Directory.Delete(createdDirectories[i], recursive: false);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Keep rolling back the remaining directories.
                }
            }

            CleanupStaging();
        }

        private void CleanupStaging()
        {
            try
            {
                if (Directory.Exists(_stagingRoot))
                {
                    Directory.Delete(_stagingRoot, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover staging folder must not hide the import result.
            }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024)
            {
                return (bytes / (1024.0 * 1024 * 1024)).ToString("0.#", CultureInfo.InvariantCulture) + " GB";
            }

            if (bytes >= 1024L * 1024)
            {
                return (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.InvariantCulture) + " MB";
            }

            if (bytes >= 1024)
            {
                return (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            }

            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }

        private sealed class DirNode
        {
            private Dictionary<string, string>? _existingFiles;
            private Dictionary<string, string>? _existingDirectories;

            public DirNode(
                string logicalPath,
                string name,
                string stagePath,
                string destPath,
                bool existsOnDisk)
            {
                LogicalPath = logicalPath;
                Name = name;
                StagePath = stagePath;
                DestPath = destPath;
                ExistsOnDisk = existsOnDisk;
            }

            public string LogicalPath { get; }

            public string Name { get; }

            public string StagePath { get; }

            public string DestPath { get; }

            public bool ExistsOnDisk { get; }

            public Dictionary<string, DirNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, FileEntry> StagedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

            public IReadOnlyDictionary<string, string> ExistingFiles =>
                _existingFiles ??= ReadNames(DestPath, directories: false);

            public IReadOnlyDictionary<string, string> ExistingDirectories =>
                _existingDirectories ??= ReadNames(DestPath, directories: true);

            private Dictionary<string, string> ReadNames(string path, bool directories)
            {
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!ExistsOnDisk || !Directory.Exists(path))
                {
                    return names;
                }

                IEnumerable<string> entries = directories
                    ? Directory.EnumerateDirectories(path)
                    : Directory.EnumerateFiles(path);
                foreach (string entry in entries)
                {
                    string name = Path.GetFileName(entry);
                    names[name] = name;
                }

                return names;
            }
        }

        private sealed class FileEntry
        {
            public FileEntry(DirNode directory, string name)
            {
                Directory = directory;
                Name = name;
                DestPath = Path.Combine(directory.DestPath, name);
                StagePath = Path.Combine(directory.StagePath, name);
                LogicalPath = XboxSaveImporter.CombinePath(directory.LogicalPath, name);
            }

            public DirNode Directory { get; }

            public string Name { get; }

            public string DestPath { get; }

            public string StagePath { get; }

            public string LogicalPath { get; }

            public long Size { get; set; }

            public byte[] Hash { get; set; } = [];

            public bool RewritesExisting { get; set; }
        }
    }
}
