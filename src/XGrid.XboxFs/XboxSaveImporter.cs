using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using XGrid.Storage;

namespace XGrid.XboxFs;

/// <summary>
/// Imports saves, downloads and title updates into an Xbox hard-disk image,
/// re-signing save data for the configured destination console's EEPROM and
/// BIOS identity. Every import runs through the same transactional
/// temporary-copy, verify and backup path as the hard-disk manager's other
/// edits.
/// </summary>
public static class XboxSaveImporter
{
    internal const int MaxDepth = 28;
    internal const int MaxContentMetaBytes = 1024 * 1024;
    internal const int ContentMetaResignDepth = 4;

    /// <summary>
    /// Imports the UDATA and TDATA trees from an xemu hard-disk image named by
    /// an <c>xemu.toml</c> file and re-signs them for the destination console.
    /// </summary>
    /// <param name="xemuConfigPath">Path to xemu's <c>xemu.toml</c>.</param>
    /// <param name="destinationHddPath">XGrid hard-disk image to update.</param>
    /// <param name="options">Destination identity, title-key search and overwrite options.</param>
    /// <returns>Counts and warnings for the import.</returns>
    public static XboxSaveImportResult ImportFromXemu(
        string xemuConfigPath,
        string destinationHddPath,
        XboxSaveImportOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xemuConfigPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationHddPath);
        ArgumentNullException.ThrowIfNull(options);

        var warnings = new List<string>();
        DestinationKeySet destination = LoadDestinationKeys(options, warnings, requireCertificateKey: true);
        using XemuSaveSource source = LoadXemuSaveSource(xemuConfigPath, destinationHddPath, warnings);

        return ImportSaveTitles(
            destinationHddPath,
            source.Titles,
            source.Source,
            destination,
            options,
            warnings);
    }

    internal static XemuSaveSource LoadXemuSaveSource(
        string xemuConfigPath,
        string? destinationHddPath,
        List<string> warnings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xemuConfigPath);
        ArgumentNullException.ThrowIfNull(warnings);

        XemuConfiguration config = XemuConfiguration.Read(xemuConfigPath);
        if (string.IsNullOrWhiteSpace(config.HddPath))
        {
            throw new InvalidDataException("xemu's configuration names no hard-disk image (hdd_path).");
        }

        if (!string.IsNullOrWhiteSpace(destinationHddPath) && SamePath(config.HddPath, destinationHddPath))
        {
            throw new InvalidOperationException(
                "The source and destination hard-disk images must be different files.");
        }

        if (string.IsNullOrWhiteSpace(config.EepromPath) || !File.Exists(config.EepromPath))
        {
            throw new FileNotFoundException(
                "xemu's EEPROM image was not found.",
                string.IsNullOrWhiteSpace(config.EepromPath) ? "eeprom.bin" : config.EepromPath);
        }

        XboxEepromData sourceEeprom = XboxEeprom.ReadFile(config.EepromPath);
        XboxHmacKey sourceCertificate = ResolveBiosCertificateKey(
            config.BootRomPath,
            config.FlashRomPath,
            "xemu's BIOS",
            warnings,
            out bool fromBios);
        SourceKeySet source = new(
            sourceEeprom.HdKey,
            sourceEeprom.MacAddress,
            sourceCertificate,
            HasEeprom: true,
            CertificateFromBios: fromBios);

        XboxHddImage sourceHdd = XboxHddImage.Open(config.HddPath);
        try
        {
            XboxHddPartition sourcePartition = sourceHdd.FindPartition("E")
                ?? throw new InvalidDataException("xemu's hard-disk image has no E: partition.");
            FatxFileSystem sourceVolume = sourceHdd.OpenVolume(sourcePartition);
            List<SaveTitleSource> titles = ResolveFatxSaveTitles(sourceVolume);
            if (titles.Count == 0)
            {
                throw new InvalidDataException(
                    "No UDATA or TDATA title folders were found in xemu's hard-disk image.");
            }

            return new XemuSaveSource(titles, source, sourceHdd);
        }
        catch
        {
            sourceHdd.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Imports saves from a host folder containing UDATA/TDATA, title folders
    /// or one title folder, re-signing them for the destination console.
    /// Source keys come from an <c>eeprom.bin</c>, MCPX 1.0 boot ROM and BIOS
    /// in the folder when present, then the retail fallbacks.
    /// </summary>
    /// <param name="sourceFolderPath">Folder holding the saves.</param>
    /// <param name="destinationHddPath">XGrid hard-disk image to update.</param>
    /// <param name="options">Destination identity, title-key search and overwrite options.</param>
    /// <returns>Counts and warnings for the import.</returns>
    public static XboxSaveImportResult ImportSavesFromFolder(
        string sourceFolderPath,
        string destinationHddPath,
        XboxSaveImportOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationHddPath);
        ArgumentNullException.ThrowIfNull(options);
        if (!Directory.Exists(sourceFolderPath))
        {
            throw new DirectoryNotFoundException("The saves folder was not found.");
        }

        string folder = Path.GetFullPath(sourceFolderPath);
        var warnings = new List<string>();
        DestinationKeySet destination = LoadDestinationKeys(options, warnings, requireCertificateKey: true);
        SourceKeySet source = LoadFolderSourceKeys(folder, options, warnings);
        List<SaveTitleSource> titles = ResolveHostSaveTitles(folder);
        if (titles.Count == 0)
        {
            throw new InvalidDataException(
                "No game saves were found in the folder (expected UDATA/TDATA, title-id folders or one title folder).");
        }

        return ImportSaveTitles(
            destinationHddPath,
            titles,
            source,
            destination,
            options,
            warnings);
    }

    /// <summary>
    /// Imports downloads or title updates from a host folder into
    /// <c>TDATA\&lt;title id&gt;</c> and re-signs every ContentMeta.xbx under
    /// the affected titles for the destination console's hard-disk key.
    /// </summary>
    /// <param name="sourceFolderPath">
    /// A TDATA folder, a folder holding TDATA, a title folder, a title's
    /// <c>$c</c>/<c>$u</c> folder, or one download folder with ContentMeta.xbx.
    /// </param>
    /// <param name="destinationHddPath">XGrid hard-disk image to update.</param>
    /// <param name="options">Destination EEPROM and overwrite options.</param>
    /// <returns>Counts and warnings for the import.</returns>
    public static XboxContentImportResult ImportContentFromFolder(
        string sourceFolderPath,
        string destinationHddPath,
        XboxContentImportOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationHddPath);
        ArgumentNullException.ThrowIfNull(options);
        if (!Directory.Exists(sourceFolderPath))
        {
            throw new DirectoryNotFoundException("The downloads folder was not found.");
        }

        string folder = Path.GetFullPath(sourceFolderPath);
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(options.DestinationEepromPath))
        {
            throw new InvalidDataException(
                "The destination EEPROM image is required to re-sign downloaded content.");
        }

        XboxEepromData destinationEeprom = XboxEeprom.ReadFile(options.DestinationEepromPath);
        XboxHmacKey destinationHdKey = XboxHmacKey.FromKey(destinationEeprom.HdKey);
        List<ContentImportAction> actions = ResolveContentActions(folder);
        if (actions.Count == 0)
        {
            throw new InvalidDataException(
                "No downloads or updates were found in the folder (expected TDATA, a title-id folder, "
                + "$c/$u, or a download folder with ContentMeta.xbx).");
        }

        var transaction = new FatxImportTransaction(
            options.OverwriteExisting,
            options.Limits ?? XboxHddLimits.Default);
        var touchedTitles = new Dictionary<uint, string>();

        XboxHddWriter.Mutate(
            destinationHddPath,
            "E",
            (image, partition) =>
            {
                FatxFileSystem volume = image.OpenVolume(partition);
                transaction.Begin(image.Disk, volume);
                CopyContentActions(transaction, actions, touchedTitles);
                transaction.Commit();
                foreach (string titlePath in touchedTitles.Values.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    transaction.ResignContentMetaTree(
                        destinationHdKey,
                        titlePath,
                        ContentMetaResignDepth,
                        MaxContentMetaBytes,
                        markInstalled: false);
                }

                transaction.Commit();
            },
            (image, partition) =>
            {
                VerifyExpectedFiles(image.OpenVolume(partition), transaction.ExpectedFiles);
            });

        warnings.AddRange(transaction.Warnings);
        return new XboxContentImportResult
        {
            FilesImported = transaction.FilesImported,
            TitlesImported = touchedTitles.Count,
            ContentMetaResigned = transaction.ContentMetaResigned,
            Warnings = warnings,
        };
    }

    private static XboxSaveImportResult ImportSaveTitles(
        string destinationHddPath,
        List<SaveTitleSource> titles,
        SourceKeySet source,
        DestinationKeySet destination,
        XboxSaveImportOptions options,
        List<string> warnings)
    {
        var transaction = new FatxImportTransaction(
            options.OverwriteExisting,
            options.Limits ?? XboxHddLimits.Default);
        var missingTitles = new HashSet<uint>();
        var importedTitles = new HashSet<uint>();

        XboxHddWriter.Mutate(
            destinationHddPath,
            "E",
            (image, partition) =>
            {
                FatxFileSystem volume = image.OpenVolume(partition);
                transaction.Begin(image.Disk, volume);
                ImportSaveTitleSet(
                    transaction,
                    titles,
                    source,
                    destination,
                    options,
                    missingTitles,
                    importedTitles,
                    sourceTitleKeys: null);
                transaction.Commit();
            },
            (image, partition) =>
            {
                VerifyExpectedFiles(image.OpenVolume(partition), transaction.ExpectedFiles);
            });

        if (missingTitles.Count > 0)
        {
            warnings.Add(
                $"{missingTitles.Count} title(s) had no game in the configured library folders; "
                + "their saves were copied without re-signing.");
        }

        warnings.AddRange(transaction.Warnings);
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

    internal static void ImportSaveTitleSet(
        IXboxSaveImportTransaction transaction,
        List<SaveTitleSource> titles,
        SourceKeySet source,
        DestinationKeySet destination,
        XboxSaveImportOptions options,
        HashSet<uint> missingTitles,
        HashSet<uint> importedTitles,
        Dictionary<uint, byte[]>? sourceTitleKeys)
    {
        XboxTitleKeyCatalog catalog = options.TitleKeys
            ?? XboxTitleKeyCatalog.Scan(options.TitleSearchFolders, options.TitleSearchFiles);
        XboxHmacKey? sourceHmac = source.HdKey is { Length: 16 }
            ? XboxHmacKey.FromKey(source.HdKey)
            : null;
        XboxHmacKey destinationHmac = XboxHmacKey.FromKey(destination.HdKey);

        foreach (SaveTitleSource title in titles)
        {
            string areaName = transaction.EnsureDirectory("\\", title.Area);
            string areaPath = CombinePath("\\", areaName);
            string titleName = transaction.EnsureDirectory(
                areaPath,
                title.TitleId.ToString("x8", CultureInfo.InvariantCulture));
            string titlePath = CombinePath(areaPath, titleName);

            XboxHmacKey? sourceTitleKey = null;
            XboxHmacKey? destinationTitleKey = null;
            bool hasTitleKey = false;
            if (catalog.TryGetSignatureKey(title.TitleId, out byte[] signatureKey))
            {
                byte[] sourceTitleKeyBytes = DeriveTitleKeyBytes(source.CertificateKey, signatureKey);
                sourceTitleKey = XboxHmacKey.FromKey(sourceTitleKeyBytes);
                destinationTitleKey = DeriveTitleKey(destination.CertificateKey, signatureKey);
                hasTitleKey = true;
                if (sourceTitleKeys is not null)
                {
                    sourceTitleKeys[title.TitleId] = sourceTitleKeyBytes;
                }
            }

            bool needsTitleKey = false;
            ImportSaveDirectory(
                transaction,
                title.Directory,
                titlePath,
                title.TitleId,
                sourceTitleKey,
                destinationTitleKey,
                sourceHmac,
                destinationHmac,
                source,
                destination,
                options.ReencryptMacBoundSaves,
                ref needsTitleKey);
            if (!hasTitleKey && needsTitleKey)
            {
                missingTitles.Add(title.TitleId);
            }

            importedTitles.Add(title.TitleId);
        }
    }

    private static void ImportSaveDirectory(
        IXboxSaveImportTransaction transaction,
        XboxImportNode sourceDirectory,
        string destinationPath,
        uint titleId,
        XboxHmacKey? sourceTitleKey,
        XboxHmacKey? destinationTitleKey,
        XboxHmacKey? sourceHdKey,
        XboxHmacKey destinationHdKey,
        SourceKeySet source,
        DestinationKeySet destination,
        bool reencryptMacBoundSave,
        ref bool needsTitleKey)
    {
        var pending = new Stack<(XboxImportNode Directory, string DestinationPath, int Depth)>();
        pending.Push((sourceDirectory, destinationPath, 0));
        while (pending.Count > 0)
        {
            (XboxImportNode current, string currentDestination, int depth) = pending.Pop();
            if (depth > MaxDepth)
            {
                throw new IOException("The folder is nested too deeply for FATX.");
            }

            var directories = new List<XboxImportNode>();
            var signedFiles = new List<SaveSigningFile>();
            var largeFiles = new List<XboxImportNode>();
            foreach (XboxImportNode child in current.GetChildren())
            {
                if (child.IsDirectory)
                {
                    directories.Add(child);
                    continue;
                }

                if (sourceTitleKey is null
                    && child.Size > 20
                    && !IsSigningMetadata(child.Name))
                {
                    needsTitleKey = true;
                }

                if (child.Size > SaveSignatureResigner.MaxSignedFileBytes)
                {
                    largeFiles.Add(child);
                    continue;
                }

                byte[] bytes = ReadNodeBytes(child);
                signedFiles.Add(new SaveSigningFile(child.Name, bytes));
            }

            if (signedFiles.Count > 0)
            {
                SaveSigningOutcome outcome = SaveSignatureResigner.ResignDirectory(
                    signedFiles,
                    titleId,
                    sourceTitleKey,
                    destinationTitleKey,
                    sourceHdKey,
                    destinationHdKey,
                    reencryptMacBoundSave && source.HasEeprom && destination.HasMac,
                    source.MacAddress,
                    destination.MacAddress);
                transaction.SignaturesResigned += outcome.Resigned;
                transaction.ContentMetaResigned += outcome.ContentMetaResigned;
                transaction.UnsignedFiles += outcome.UnsignedFiles;
                transaction.ReencryptedFiles += outcome.ReencryptedFiles;
                foreach (SaveSigningFile file in signedFiles)
                {
                    transaction.WriteBytes(currentDestination, file.Name, file.Data);
                }
            }

            foreach (XboxImportNode large in largeFiles)
            {
                using Stream stream = large.OpenRead();
                transaction.WriteStream(currentDestination, large.Name, stream, large.Size);
                transaction.UnsignedFiles++;
                transaction.Warnings.Add(
                    $"The file '{large.Name}' is larger than 128 MiB and was copied without re-signing.");
            }

            foreach (XboxImportNode directory in directories)
            {
                string directoryName = transaction.EnsureDirectory(currentDestination, directory.Name);
                pending.Push((
                    directory,
                    CombinePath(currentDestination, directoryName),
                    depth + 1));
            }
        }
    }

    private static bool IsSigningMetadata(string name)
    {
        return name.Equals("ContentMeta.xbx", StringComparison.OrdinalIgnoreCase)
               || name.Equals("TitleMeta.xbx", StringComparison.OrdinalIgnoreCase)
               || name.Equals("TitleImage.xbx", StringComparison.OrdinalIgnoreCase)
               || name.Equals("SaveMeta.xbx", StringComparison.OrdinalIgnoreCase)
               || name.Equals("SaveImage.xbx", StringComparison.OrdinalIgnoreCase);
    }

    internal static void CopyContentActions(
        IXboxSaveImportTransaction transaction,
        List<ContentImportAction> actions,
        Dictionary<uint, string> touchedTitles)
    {
        string tdataName = transaction.EnsureDirectory("\\", "TDATA");
        string tdataPath = CombinePath("\\", tdataName);
        foreach (ContentImportAction action in actions)
        {
            string titleName = transaction.EnsureDirectory(
                tdataPath,
                action.TitleId.ToString("x8", CultureInfo.InvariantCulture));
            string titlePath = CombinePath(tdataPath, titleName);
            string destinationPath = titlePath;
            if (!string.IsNullOrEmpty(action.Subfolder))
            {
                destinationPath = CombinePath(
                    titlePath,
                    transaction.EnsureDirectory(titlePath, action.Subfolder));
            }
            else if (!string.IsNullOrEmpty(action.SingleDownloadFolder))
            {
                string contentPath = CombinePath(
                    titlePath,
                    transaction.EnsureDirectory(titlePath, "$c"));
                destinationPath = CombinePath(
                    contentPath,
                    transaction.EnsureDirectory(contentPath, action.SingleDownloadFolder));
            }

            CopyContentDirectory(transaction, action.Source, destinationPath);
            touchedTitles[action.TitleId] = titlePath;
        }

        if (transaction.FilesImported == 0)
        {
            throw new InvalidDataException(
                "No downloads or updates were found in the folder.");
        }
    }

    private static void CopyContentDirectory(
        IXboxSaveImportTransaction transaction,
        XboxImportNode sourceDirectory,
        string destinationPath)
    {
        var pending = new Stack<(XboxImportNode Directory, string DestinationPath, int Depth)>();
        pending.Push((sourceDirectory, destinationPath, 0));
        while (pending.Count > 0)
        {
            (XboxImportNode current, string currentDestination, int depth) = pending.Pop();
            if (depth > MaxDepth)
            {
                throw new IOException("The folder is nested too deeply for FATX.");
            }

            foreach (XboxImportNode child in current.GetChildren())
            {
                if (child.IsDirectory)
                {
                    string directoryName = transaction.EnsureDirectory(currentDestination, child.Name);
                    pending.Push((
                        child,
                        CombinePath(currentDestination, directoryName),
                        depth + 1));
                    continue;
                }

                using Stream stream = child.OpenRead();
                transaction.WriteStream(currentDestination, child.Name, stream, child.Size);
            }
        }
    }

    private static void VerifyExpectedFiles(
        FatxFileSystem volume,
        IReadOnlyDictionary<string, ExpectedFile> expectedFiles)
    {
        foreach (KeyValuePair<string, ExpectedFile> pair in expectedFiles)
        {
            FatxFileSystem.Entry entry = volume.GetFileEntry(pair.Key);
            if (entry.IsDirectory || entry.Size != pair.Value.Size)
            {
                throw new InvalidDataException(
                    $"The imported file '{pair.Key}' did not verify on the hard disk.");
            }

            using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using Stream stream = volume.OpenFile(entry);
            byte[] buffer = new byte[64 * 1024];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
            }

            if (!hasher.GetHashAndReset().AsSpan().SequenceEqual(pair.Value.Hash))
            {
                throw new InvalidDataException(
                    $"The imported file '{pair.Key}' did not read back correctly.");
            }
        }
    }

    internal static List<SaveTitleSource> ResolveFatxSaveTitles(FatxFileSystem volume)
    {
        var titles = new List<SaveTitleSource>();
        IReadOnlyList<FatxFileSystem.Entry> root = volume.ListDirectory("\\");
        foreach (string areaName in new[] { "UDATA", "TDATA" })
        {
            FatxFileSystem.Entry? area = root.FirstOrDefault(entry =>
                entry.IsDirectory && entry.Name.Equals(areaName, StringComparison.OrdinalIgnoreCase));
            if (area is not { } areaEntry)
            {
                continue;
            }

            string areaPath = CombinePath("\\", areaEntry.Name);
            foreach (FatxFileSystem.Entry titleEntry in volume.ListDirectory(areaPath))
            {
                if (!titleEntry.IsDirectory || !TryParseTitleId(titleEntry.Name, out uint titleId))
                {
                    continue;
                }

                string titlePath = CombinePath(areaPath, titleEntry.Name);
                titles.Add(new SaveTitleSource(
                    areaName,
                    titleId,
                    new XboxFatxDirectoryNode(volume, titlePath, titleEntry.Name)));
            }
        }

        return titles;
    }

    internal static List<SaveTitleSource> ResolveHostSaveTitles(string folder)
    {
        var titles = new List<SaveTitleSource>();
        string? udata = FindSubdirectory(folder, "UDATA");
        string? tdata = FindSubdirectory(folder, "TDATA");
        if (udata is not null || tdata is not null)
        {
            if (udata is not null)
            {
                AddHostTitleDirectories(titles, udata, "UDATA");
            }

            if (tdata is not null)
            {
                AddHostTitleDirectories(titles, tdata, "TDATA");
            }

            return titles;
        }

        string baseName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (baseName.Equals("UDATA", StringComparison.OrdinalIgnoreCase)
            || baseName.Equals("TDATA", StringComparison.OrdinalIgnoreCase))
        {
            AddHostTitleDirectories(titles, folder, baseName.ToUpperInvariant());
            return titles;
        }

        if (TryParseTitleId(baseName, out uint singleTitleId))
        {
            titles.Add(new SaveTitleSource(
                "UDATA",
                singleTitleId,
                new XboxHostDirectoryNode(folder, baseName)));
            return titles;
        }

        AddHostTitleDirectories(titles, folder, "UDATA");
        return titles;
    }

    private static void AddHostTitleDirectories(
        List<SaveTitleSource> titles,
        string directory,
        string area)
    {
        foreach (string child in Directory.EnumerateDirectories(directory)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(child.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!TryParseTitleId(name, out uint titleId))
            {
                continue;
            }

            titles.Add(new SaveTitleSource(area, titleId, new XboxHostDirectoryNode(child, name)));
        }
    }

    internal static List<ContentImportAction> ResolveContentActions(string folder)
    {
        var actions = new List<ContentImportAction>();
        string? tdata = FindSubdirectory(folder, "TDATA");
        if (tdata is not null)
        {
            AddContentTitleDirectories(actions, tdata);
            return actions;
        }

        string baseName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (baseName.Equals("TDATA", StringComparison.OrdinalIgnoreCase))
        {
            AddContentTitleDirectories(actions, folder);
            return actions;
        }

        if (TryParseTitleId(baseName, out uint titleId))
        {
            actions.Add(new ContentImportAction(
                titleId,
                Subfolder: null,
                SingleDownloadFolder: null,
                new XboxHostDirectoryNode(folder, baseName)));
            return actions;
        }

        string parent = Path.GetDirectoryName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                        ?? string.Empty;
        string parentName = Path.GetFileName(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if ((baseName.Equals("$c", StringComparison.OrdinalIgnoreCase)
             || baseName.Equals("$u", StringComparison.OrdinalIgnoreCase))
            && TryParseTitleId(parentName, out uint parentTitleId))
        {
            actions.Add(new ContentImportAction(
                parentTitleId,
                baseName.Equals("$u", StringComparison.OrdinalIgnoreCase) ? "$u" : "$c",
                SingleDownloadFolder: null,
                new XboxHostDirectoryNode(folder, baseName)));
            return actions;
        }

        string contentMetaPath = Path.Combine(folder, "ContentMeta.xbx");
        if (File.Exists(contentMetaPath))
        {
            try
            {
                byte[] meta = File.ReadAllBytes(contentMetaPath);
                if (meta.Length >= 0x28)
                {
                    uint metaTitleId = BinaryPrimitives.ReadUInt32LittleEndian(meta.AsSpan(0x24, 4));
                    if (metaTitleId != 0)
                    {
                        actions.Add(new ContentImportAction(
                            metaTitleId,
                            Subfolder: null,
                            SingleDownloadFolder: baseName,
                            new XboxHostDirectoryNode(folder, baseName)));
                        return actions;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Fall through to treating the folder as a title container.
            }
        }

        AddContentTitleDirectories(actions, folder);
        return actions;
    }

    private static void AddContentTitleDirectories(List<ContentImportAction> actions, string directory)
    {
        foreach (string child in Directory.EnumerateDirectories(directory)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(child.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!TryParseTitleId(name, out uint titleId))
            {
                continue;
            }

            actions.Add(new ContentImportAction(
                titleId,
                Subfolder: null,
                SingleDownloadFolder: null,
                new XboxHostDirectoryNode(child, name)));
        }
    }

    internal static DestinationKeySet LoadDestinationKeys(
        XboxSaveImportOptions options,
        List<string> warnings,
        bool requireCertificateKey)
    {
        if (string.IsNullOrWhiteSpace(options.DestinationEepromPath))
        {
            throw new InvalidDataException(
                "The destination EEPROM image is required to re-sign saves for this console.");
        }

        XboxEepromData eeprom = XboxEeprom.ReadFile(options.DestinationEepromPath);
        XboxHmacKey certificate = requireCertificateKey
            ? ResolveBiosCertificateKey(
                options.DestinationMcpxRomPath,
                options.DestinationBiosPath,
                "the destination BIOS",
                warnings,
                out _)
            : XboxKnownKeys.RetailCertificate;
        return new DestinationKeySet(eeprom.HdKey, eeprom.MacAddress, certificate);
    }

    internal static XboxHmacKey ResolveBiosCertificateKey(
        string? mcpxPath,
        string? biosPath,
        string label,
        List<string> warnings,
        out bool fromBios)
    {
        if (XboxBiosKeys.TryExtractCertificateKey(mcpxPath, biosPath, out byte[] rawKey, out string reason))
        {
            fromBios = true;
            return XboxHmacKey.FromKey(rawKey);
        }

        warnings.Add($"{label}: the retail certificate key is used ({reason}).");
        fromBios = false;
        return XboxKnownKeys.RetailCertificate;
    }

    internal static SourceKeySet LoadFolderSourceKeys(
        string folder,
        XboxSaveImportOptions options,
        List<string> warnings)
    {
        byte[]? sourceHdKey = null;
        byte[]? sourceMac = null;
        bool hasEeprom = false;
        string[] keyDirectories = FolderKeySearchDirectories(folder);
        string? eepromPath = options.SourceEepromPath;
        if (!string.IsNullOrWhiteSpace(eepromPath))
        {
            if (!File.Exists(eepromPath))
            {
                throw new FileNotFoundException("The source EEPROM image was not found.", eepromPath);
            }
        }
        else
        {
            foreach (string keyDirectory in keyDirectories)
            {
                eepromPath = FindFileIgnoreCase(keyDirectory, "eeprom.bin");
                if (!string.IsNullOrWhiteSpace(eepromPath))
                {
                    break;
                }
            }
        }

        XemuConfiguration? fallbackConfig = null;
        if (string.IsNullOrWhiteSpace(eepromPath)
            && !string.IsNullOrWhiteSpace(options.FallbackXemuConfigPath)
            && File.Exists(options.FallbackXemuConfigPath))
        {
            try
            {
                fallbackConfig = XemuConfiguration.Read(options.FallbackXemuConfigPath);
                if (!string.IsNullOrWhiteSpace(fallbackConfig.EepromPath)
                    && File.Exists(fallbackConfig.EepromPath))
                {
                    eepromPath = fallbackConfig.EepromPath;
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                warnings.Add($"The fallback xemu configuration could not be read: {exception.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(eepromPath))
        {
            XboxEepromData eeprom = XboxEeprom.ReadFile(eepromPath);
            sourceHdKey = eeprom.HdKey;
            sourceMac = eeprom.MacAddress;
            hasEeprom = true;
        }
        else
        {
            warnings.Add(
                "No source eeprom.bin was found; console-locked save signatures cannot be matched "
                + "and will be left unchanged.");
        }

        XboxHmacKey certificate;
        bool certificateFromBios;
        string? explicitMcpx = options.SourceMcpxRomPath;
        string? explicitBios = options.SourceBiosPath;
        if (!string.IsNullOrWhiteSpace(explicitMcpx) || !string.IsNullOrWhiteSpace(explicitBios))
        {
            certificate = ResolveBiosCertificateKey(
                explicitMcpx,
                explicitBios,
                "the source BIOS",
                warnings,
                out certificateFromBios);
        }
        else
        {
            byte[]? rawKey = null;
            string folderReason = string.Empty;
            foreach (string keyDirectory in keyDirectories)
            {
                if (XboxBiosKeys.TryExtractCertificateKeyFromFolder(
                        keyDirectory,
                        out byte[] foundKey,
                        out string reason,
                        out _,
                        out _))
                {
                    rawKey = foundKey;
                    break;
                }

                if (folderReason.Length == 0)
                {
                    folderReason = reason;
                }
            }

            if (rawKey is not null)
            {
                certificate = XboxHmacKey.FromKey(rawKey);
                return new SourceKeySet(
                    sourceHdKey,
                    sourceMac,
                    certificate,
                    hasEeprom,
                    CertificateFromBios: true);
            }

            bool fromFallback = false;
            if (fallbackConfig is null
                && !string.IsNullOrWhiteSpace(options.FallbackXemuConfigPath)
                && File.Exists(options.FallbackXemuConfigPath))
            {
                try
                {
                    fallbackConfig = XemuConfiguration.Read(options.FallbackXemuConfigPath);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException)
                {
                    warnings.Add($"The fallback xemu configuration could not be read: {exception.Message}");
                }
            }

            if (fallbackConfig is not null
                && XboxBiosKeys.TryExtractCertificateKey(
                    fallbackConfig.BootRomPath,
                    fallbackConfig.FlashRomPath,
                    out rawKey,
                    out _))
            {
                certificate = XboxHmacKey.FromKey(rawKey);
                fromFallback = true;
            }
            else
            {
                certificate = XboxKnownKeys.RetailCertificate;
            }

            if (!fromFallback)
            {
                warnings.Add(
                    $"The source BIOS certificate key was not read ({folderReason}); "
                    + "the retail certificate key is used.");
            }

            certificateFromBios = fromFallback;
        }

        return new SourceKeySet(
            sourceHdKey,
            sourceMac,
            certificate,
            hasEeprom,
            certificateFromBios);
    }

    private static string[] FolderKeySearchDirectories(string folder)
    {
        var directories = new List<string> { folder };
        foreach (string area in new[] { "UDATA", "TDATA" })
        {
            string? subdirectory = FindSubdirectory(folder, area);
            if (subdirectory is not null)
            {
                directories.Add(subdirectory);
            }
        }

        return [.. directories];
    }

    internal static XboxHmacKey DeriveTitleKey(XboxHmacKey certificateKey, ReadOnlySpan<byte> signatureKey)
    {
        return XboxHmacKey.FromKey(DeriveTitleKeyBytes(certificateKey, signatureKey));
    }

    internal static byte[] DeriveTitleKeyBytes(XboxHmacKey certificateKey, ReadOnlySpan<byte> signatureKey)
    {
        byte[] digest = certificateKey.Compute(signatureKey);
        return digest.AsSpan(0, 16).ToArray();
    }

    internal static byte[] ReadNodeBytes(XboxImportNode node)
    {
        if (node.Size > int.MaxValue)
        {
            throw new IOException("The file is too large to read into memory.");
        }

        byte[] data = new byte[node.Size];
        using Stream stream = node.OpenRead();
        stream.ReadExactly(data, 0, data.Length);
        return data;
    }

    private static string? FindSubdirectory(string parent, string name)
    {
        foreach (string directory in Directory.EnumerateDirectories(parent))
        {
            string leaf = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (leaf.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return directory;
            }
        }

        return null;
    }

    private static string? FindFileIgnoreCase(string parent, string name)
    {
        foreach (string file in Directory.EnumerateFiles(parent))
        {
            if (Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    internal static bool TryParseTitleId(string name, out uint titleId)
    {
        titleId = 0;
        if (name.Length != 8)
        {
            return false;
        }

        return uint.TryParse(name, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out titleId);
    }

    internal static string CombinePath(string directoryPath, string name)
    {
        return string.Equals(directoryPath, "\\", StringComparison.Ordinal)
            ? "\\" + name
            : directoryPath + "\\" + name;
    }

    private static bool SamePath(string left, string right)
    {
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    private sealed class FatxImportTransaction : IXboxSaveImportTransaction
    {
        private readonly bool _overwrite;
        private readonly XboxHddLimits _limits;
        private long _totalBytes;
        private int _totalFiles;

        public FatxImportTransaction(bool overwrite, XboxHddLimits limits)
        {
            _overwrite = overwrite;
            _limits = limits;
        }

        public FatxFileSystem Volume { get; private set; } = null!;

        public MemoryCardWriter.Session Writer { get; private set; } = null!;

        public Dictionary<string, ExpectedFile> ExpectedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Warnings { get; } = [];

        public int FilesImported { get; set; }

        public int SignaturesResigned { get; set; }

        public int ContentMetaResigned { get; set; }

        public int UnsignedFiles { get; set; }

        public int ReencryptedFiles { get; set; }

        public void Begin(IDiskImage disk, FatxFileSystem volume)
        {
            Volume = volume;
            Writer = new MemoryCardWriter.Session(disk, volume);
        }

        public void Commit()
        {
            Writer.Commit();
        }

        public string EnsureDirectory(string parentPath, string desiredName)
        {
            return Writer.EnsureDirectory(parentPath, desiredName);
        }

        public void WriteBytes(string directoryPath, string name, byte[] data)
        {
            ValidateIncomingFile(name, data.Length);
            Writer.ImportBytes(directoryPath, name, data, _overwrite);
            RegisterExpected(CombinePath(directoryPath, name), (uint)data.Length, SHA256.HashData(data));
            FilesImported++;
        }

        public void RewriteBytes(string directoryPath, string name, byte[] data)
        {
            _ = MemoryCardWriter.ValidateName(name);
            Writer.ImportBytes(directoryPath, name, data, overwrite: true);
            RegisterExpected(CombinePath(directoryPath, name), (uint)data.Length, SHA256.HashData(data));
        }

        public void WriteStream(
            string directoryPath,
            string name,
            Stream source,
            long size)
        {
            ValidateIncomingFile(name, size);
            using var hashing = new HashingReadStream(source);
            Writer.ImportStream(
                directoryPath,
                name,
                hashing,
                size,
                _overwrite);
            byte[] hash = hashing.GetHashAndReset();
            RegisterExpected(CombinePath(directoryPath, name), (uint)size, hash);
            FilesImported++;
        }

        public void ResignContentMetaTree(
            XboxHmacKey destinationHdKey,
            string titlePath,
            int maxDepth,
            int maxBytes,
            bool markInstalled)
        {
            var contentMetaFiles = new List<(
                string Path,
                string Directory,
                string Name,
                FatxFileSystem.Entry Entry)>();
            CollectContentMetaFiles(titlePath, depth: 0, maxDepth, contentMetaFiles);
            foreach ((
                string path,
                string directory,
                string name,
                FatxFileSystem.Entry entry) in contentMetaFiles)
            {
                if (entry.Size > maxBytes)
                {
                    Warnings.Add(
                        $"The file '{path}' is too large to be content metadata and was not re-signed.");
                    continue;
                }

                byte[] data = Volume.ReadFile(entry);
                if (!SaveSignatureResigner.ResignContentMetaFile(data, destinationHdKey, markInstalled))
                {
                    continue;
                }

                RewriteBytes(directory, name, data);
                ContentMetaResigned++;
            }
        }

        private void CollectContentMetaFiles(
            string directoryPath,
            int depth,
            int maxDepth,
            List<(
                string Path,
                string Directory,
                string Name,
                FatxFileSystem.Entry Entry)> output)
        {
            foreach (FatxFileSystem.Entry entry in Volume.ListDirectory(directoryPath))
            {
                string path = CombinePath(directoryPath, entry.Name);
                if (entry.IsDirectory)
                {
                    if (depth < maxDepth)
                    {
                        CollectContentMetaFiles(path, depth + 1, maxDepth, output);
                    }

                    continue;
                }

                if (entry.Name.Equals("ContentMeta.xbx", StringComparison.OrdinalIgnoreCase))
                {
                    output.Add((path, directoryPath, entry.Name, entry));
                }
            }
        }

        private void ValidateIncomingFile(string name, long size)
        {
            string validated = MemoryCardWriter.ValidateName(name);
            _ = validated;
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

        private void RegisterExpected(string path, uint size, byte[] hash)
        {
            ExpectedFiles[path] = new ExpectedFile(size, hash);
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
    }

    private sealed class HashingReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public HashingReadStream(Stream inner)
        {
            _inner = inner;
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => throw new NotSupportedException();
        }

        public byte[] GetHashAndReset()
        {
            return _hash.GetHashAndReset();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            int read = _inner.Read(buffer);
            if (read > 0)
            {
                _hash.AppendData(buffer[..read]);
            }

            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    internal sealed record SaveTitleSource(string Area, uint TitleId, XboxImportNode Directory);

    internal sealed record ContentImportAction(
        uint TitleId,
        string? Subfolder,
        string? SingleDownloadFolder,
        XboxImportNode Source);

    internal sealed class XemuSaveSource : IDisposable
    {
        private readonly XboxHddImage _hdd;

        public XemuSaveSource(
            List<SaveTitleSource> titles,
            SourceKeySet source,
            XboxHddImage hdd)
        {
            Titles = titles;
            Source = source;
            _hdd = hdd;
        }

        public List<SaveTitleSource> Titles { get; }

        public SourceKeySet Source { get; }

        public void Dispose()
        {
            _hdd.Dispose();
        }
    }

    private sealed record ExpectedFile(uint Size, byte[] Hash);

    internal sealed record DestinationKeySet(byte[] HdKey, byte[] MacAddress, XboxHmacKey CertificateKey)
    {
        public bool HasMac => MacAddress.Length == 6;
    }

    internal sealed record SourceKeySet(
        byte[]? HdKey,
        byte[]? MacAddress,
        XboxHmacKey CertificateKey,
        bool HasEeprom,
        bool CertificateFromBios);
}
